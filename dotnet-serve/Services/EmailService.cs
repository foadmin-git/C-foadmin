using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DotnetServe.Utils;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace DotnetServe.Services;

/// <summary>邮件服务异常（对应 Go EmailServiceException）。</summary>
public sealed class EmailServiceException : Exception
{
    public EmailServiceException(string message) : base(message)
    {
    }
}

/// <summary>对齐 Go services/email.go 的邮件发送、模板与 SMTP 测试。</summary>
public static class EmailService
{
    private sealed class RateLimitEntry
    {
        public int Count;
        public DateTime Start;
    }

    private static readonly object RateLimitMu = new();
    private static readonly Dictionary<string, RateLimitEntry> RateLimitStore = new();

    private static bool CheckRateLimit(string email)
    {
        const int maxCount = 10;
        var window = TimeSpan.FromHours(1);

        var now = DateTime.Now;
        lock (RateLimitMu)
        {
            if (RateLimitStore.TryGetValue(email, out var entry))
            {
                // 如果时间窗口已过，重置计数
                if (now - entry.Start > window)
                {
                    entry.Count = 1;
                    entry.Start = now;
                    return true;
                }
                // 检查是否超过限制
                if (entry.Count >= maxCount)
                {
                    Console.WriteLine($"Email ratelimit: {email} sent {entry.Count} emails in 1h0m0s");
                    return false;
                }
                entry.Count++;
                return true;
            }

            RateLimitStore[email] = new RateLimitEntry { Count = 1, Start = now };
            return true;
        }
    }

    // Go: ^[a-zA-Z0-9._%+\-]+@[a-zA-Z0-9.\-]+\.[a-zA-Z]{2,}$
    // Go 的 $ 仅匹配文本结尾，.NET 默认 $ 还会匹配结尾换行前，故用 \A...\z。
    private static readonly Regex EmailRegex = new(
        @"\A[a-zA-Z0-9._%+\-]+@[a-zA-Z0-9.\-]+\.[a-zA-Z]{2,}\z",
        RegexOptions.Compiled);

    public static bool ValidateEmail(string email) => EmailRegex.IsMatch(email);

    private static int SmtpPort()
    {
        var port = ConfigCache.GetConfigInt("smtp_port", 465);
        if (port == 0) port = 465;
        return port;
    }

    private static SmtpClient CreateClient(bool sslVerify)
    {
        var client = new SmtpClient
        {
            Timeout = 15000,
        };
        if (!sslVerify)
        {
            client.ServerCertificateValidationCallback = (sender, certificate, chain, errors) => true;
        }
        return client;
    }

    // Go gomail: SSL=true 直接 TLS 连接；SSL=false 明文连接，服务器支持 STARTTLS 时升级。
    private static SecureSocketOptions SocketOptions(bool ssl) =>
        ssl ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTlsWhenAvailable;

    private static string ErrorText(Exception ex)
    {
        var sb = new StringBuilder();
        for (var e = ex; e != null; e = e.InnerException)
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(e.Message);
        }
        return sb.ToString();
    }

    private static bool IsSmtpAuthError(Exception? err)
    {
        if (err == null) return false;
        var msg = ErrorText(err);
        return msg.Contains("535", StringComparison.Ordinal) ||
               msg.Contains("authentication failed", StringComparison.OrdinalIgnoreCase);
    }

    public static Dictionary<string, object?> TestConnection()
    {
        var host = ConfigCache.GetConfigStr("smtp_host", "");
        var port = SmtpPort();
        var user = ConfigCache.GetConfigStr("smtp_user", "");
        var password = ConfigCache.GetConfigStr("smtp_password", "");
        var ssl = ConfigCache.GetConfigBool("smtp_ssl", true);
        var sslVerify = ConfigCache.GetConfigBool("smtp_ssl_verify", false);

        if (host == "" || user == "" || password == "")
        {
            return new Dictionary<string, object?>
            {
                ["success"] = false,
                ["message"] = "SMTP配置不完整",
                ["details"] = new Dictionary<string, object?>
                {
                    ["smtp_host"] = host != "",
                    ["smtp_user"] = user != "",
                    ["smtp_password"] = password != "",
                },
            };
        }

        try
        {
            using var client = CreateClient(sslVerify);
            client.Connect(host, port, SocketOptions(ssl));
            if (user != "")
            {
                client.Authenticate(user, password);
            }
            client.Disconnect(true);
        }
        catch (Exception ex)
        {
            if (IsSmtpAuthError(ex))
            {
                return new Dictionary<string, object?>
                {
                    ["success"] = false,
                    ["message"] = "SMTP认证失败，用户名或密码错误",
                    ["details"] = null,
                };
            }
            return new Dictionary<string, object?>
            {
                ["success"] = false,
                ["message"] = "连接失败: " + ex.Message,
                ["details"] = null,
            };
        }

        return new Dictionary<string, object?>
        {
            ["success"] = true,
            ["message"] = "SMTP连接测试成功",
            ["details"] = new Dictionary<string, object?>
            {
                ["host"] = host,
                ["port"] = port,
                ["user"] = user,
                ["ssl"] = ssl,
            },
        };
    }

    /// <summary>发送邮件，收件人支持多个。</summary>
    public static void SendEmail(List<string> toEmails, string subject, string content, string contentType,
        List<string>? cc = null, List<string>? bcc = null)
    {
        SendEmailInternal(toEmails, subject, content, contentType, cc, bcc, checkRate: true);
    }

    private static void SendEmailInternal(List<string> toEmails, string subject, string content, string contentType,
        List<string>? cc, List<string>? bcc, bool checkRate)
    {
        var host = ConfigCache.GetConfigStr("smtp_host", "");
        var port = SmtpPort();
        var user = ConfigCache.GetConfigStr("smtp_user", "");
        var password = ConfigCache.GetConfigStr("smtp_password", "");
        var from = ConfigCache.GetConfigStr("smtp_from", "");
        var ssl = ConfigCache.GetConfigBool("smtp_ssl", true);
        var sslVerify = ConfigCache.GetConfigBool("smtp_ssl_verify", false);

        // 检查配置是否完整
        if (host == "" || user == "" || password == "")
        {
            throw new EmailServiceException("SMTP配置不完整，请先在系统配置中设置邮件服务器信息");
        }

        // 验证收件人邮箱格式
        foreach (var email in toEmails)
        {
            if (!ValidateEmail(email))
            {
                throw new EmailServiceException("无效的邮箱地址: " + email);
            }
        }

        // 检查速率限制（防止滥用）
        if (checkRate)
        {
            foreach (var email in toEmails)
            {
                if (!CheckRateLimit(email))
                {
                    throw new EmailServiceException("邮件发送过于频繁，请稍后再试");
                }
            }
        }

        MimeMessage message;
        try
        {
            message = new MimeMessage();
            if (from == "") from = user;
            message.From.Add(MailboxAddress.Parse(from));
            foreach (var email in toEmails)
            {
                message.To.Add(MailboxAddress.Parse(email));
            }
            message.Subject = subject;
            if (cc is { Count: > 0 })
            {
                foreach (var email in cc)
                {
                    message.Cc.Add(MailboxAddress.Parse(email));
                }
            }
            if (bcc is { Count: > 0 })
            {
                foreach (var email in bcc)
                {
                    message.Bcc.Add(MailboxAddress.Parse(email));
                }
            }
            var body = new BodyBuilder();
            if (contentType.ToLowerInvariant() == "html")
            {
                body.HtmlBody = content;
            }
            else
            {
                body.TextBody = content;
            }
            message.Body = body.ToMessageBody();
        }
        catch (Exception ex)
        {
            throw WrapSmtpSendError(ex);
        }

        try
        {
            using var client = CreateClient(sslVerify);
            client.Connect(host, port, SocketOptions(ssl));
            if (user != "")
            {
                client.Authenticate(user, password);
            }
            client.Send(message);
            client.Disconnect(true);
        }
        catch (Exception ex)
        {
            throw WrapSmtpSendError(ex);
        }
        Console.WriteLine($"Email sent: {subject} -> {string.Join(", ", toEmails)}");
    }

    private static EmailServiceException WrapSmtpSendError(Exception err)
    {
        if (IsSmtpAuthError(err))
        {
            return new EmailServiceException("邮件服务器认证失败，请检查用户名和密码");
        }
        var msg = ErrorText(err).ToLowerInvariant();
        if (msg.Contains("tls:", StringComparison.Ordinal) ||
            msg.Contains("x509:", StringComparison.Ordinal) ||
            msg.Contains("certificate", StringComparison.Ordinal))
        {
            return new EmailServiceException("SSL连接失败: " + err.Message + "，建议检查端口配置或禁用SSL证书验证");
        }
        return new EmailServiceException("邮件发送失败: " + err.Message);
    }

    private sealed class EmailTemplate
    {
        public string Subject { get; }
        public string Content { get; }

        public EmailTemplate(string subject, string content)
        {
            Subject = subject;
            Content = content;
        }
    }

    // 模板原文与 Go 源码反引号字符串一致：以 "\n" 开头，行缩进 20/24/28 空格，末行 16 空格。
    private static readonly string ResetPasswordContent = string.Join("\n", new[]
    {
        "",
        "                    <div style=\"font-family: Arial, sans-serif; max-width: 600px; margin: 0 auto;\">",
        "                        <h2>重置密码</h2>",
        "                        <p>您好，{username}！</p>",
        "                        <p>您请求重置密码。请点击下面的链接重置您的密码：</p>",
        "                        <p><a href=\"{reset_url}\" style=\"background-color: #4CAF50; color: white; padding: 10px 20px; text-decoration: none; border-radius: 5px;\">重置密码</a></p>",
        "                        <p>此链接将在 {expire_hours} 小时后失效。</p>",
        "                        <p>如果您没有请求重置密码，请忽略此邮件。</p>",
        "                        <hr>",
        "                        <p style=\"color: #888; font-size: 12px;\">此邮件由系统自动发送，请勿回复。</p>",
        "                    </div>",
        "                ",
    });

    private static readonly string WelcomeContent = string.Join("\n", new[]
    {
        "",
        "                    <div style=\"font-family: Arial, sans-serif; max-width: 600px; margin: 0 auto;\">",
        "                        <h2>欢迎加入！</h2>",
        "                        <p>您好，{username}！</p>",
        "                        <p>感谢您注册 {site_name}。</p>",
        "                        <p>您的账号信息：</p>",
        "                        <ul>",
        "                            <li>用户名: {username}</li>",
        "                            <li>邮箱: {email}</li>",
        "                        </ul>",
        "                        <p><a href=\"{login_url}\" style=\"background-color: #2196F3; color: white; padding: 10px 20px; text-decoration: none; border-radius: 5px;\">立即登录</a></p>",
        "                        <hr>",
        "                        <p style=\"color: #888; font-size: 12px;\">此邮件由系统自动发送，请勿回复。</p>",
        "                    </div>",
        "                ",
    });

    private static readonly string NotificationContent = string.Join("\n", new[]
    {
        "",
        "                    <div style=\"font-family: Arial, sans-serif; max-width: 600px; margin: 0 auto;\">",
        "                        <h2>系统通知</h2>",
        "                        <p>您好，{username}！</p>",
        "                        <p>{message}</p>",
        "                        <hr>",
        "                        <p style=\"color: #888; font-size: 12px;\">此邮件由系统自动发送，请勿回复。</p>",
        "                    </div>",
        "                ",
    });

    private static readonly string VerificationContent = string.Join("\n", new[]
    {
        "",
        "                    <div style=\"font-family: Arial, sans-serif; max-width: 600px; margin: 0 auto;\">",
        "                        <h2>邮箱验证</h2>",
        "                        <p>您好！</p>",
        "                        <p>您的验证码是：</p>",
        "                        <h1 style=\"color: #4CAF50; letter-spacing: 5px;\">{code}</h1>",
        "                        <p>验证码将在 {expire_minutes} 分钟后失效。</p>",
        "                        <hr>",
        "                        <p style=\"color: #888; font-size: 12px;\">此邮件由系统自动发送，请勿回复。</p>",
        "                    </div>",
        "                ",
    });

    private static readonly Dictionary<string, EmailTemplate> EmailTemplates = new()
    {
        ["reset_password"] = new EmailTemplate("【{site_name}】重置密码", ResetPasswordContent),
        ["welcome"] = new EmailTemplate("欢迎加入【{site_name}】", WelcomeContent),
        ["notification"] = new EmailTemplate("【{site_name}】系统通知", NotificationContent),
        ["verification"] = new EmailTemplate("【{site_name}】邮箱验证", VerificationContent),
    };

    /// <summary>使用模板发送邮件。</summary>
    public static void SendTemplateEmail(List<string> toEmails, string templateType,
        Dictionary<string, object?>? context, bool checkRate)
    {
        if (!EmailTemplates.TryGetValue(templateType, out var tmpl))
        {
            throw new EmailServiceException("未知的邮件模板类型: " + templateType);
        }

        context ??= new Dictionary<string, object?>();
        // 添加系统配置的网站名称
        if (!context.ContainsKey("site_name"))
        {
            context["site_name"] = ConfigCache.GetConfigStr("site_name", "Foadmin");
        }

        var subject = FormatTemplate(tmpl.Subject, context);
        var content = FormatTemplate(tmpl.Content, context);

        SendEmailInternal(toEmails, subject, content, "html", null, null, checkRate);
    }

    /// <summary>实现 Python str.format 的占位符替换，缺失 key 返回与 KeyError 一致的错误。</summary>
    private static string FormatTemplate(string tmpl, Dictionary<string, object?> context)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < tmpl.Length;)
        {
            var ch = tmpl[i];
            switch (ch)
            {
                case '{':
                    if (i + 1 < tmpl.Length && tmpl[i + 1] == '{')
                    {
                        sb.Append('{');
                        i += 2;
                        continue;
                    }
                    var end = tmpl.IndexOf('}', i + 1);
                    if (end < 0)
                    {
                        throw new FormatException("Single '{' encountered in format string");
                    }
                    var key = tmpl.Substring(i + 1, end - i - 1);
                    if (!context.TryGetValue(key, out var val))
                    {
                        throw new InvalidOperationException("'" + key + "'");
                    }
                    sb.Append(FormatContextValue(val));
                    i = end + 1;
                    break;
                case '}':
                    if (i + 1 < tmpl.Length && tmpl[i + 1] == '}')
                    {
                        sb.Append('}');
                        i += 2;
                        continue;
                    }
                    throw new FormatException("Single '}' encountered in format string");
                default:
                    sb.Append(ch);
                    i++;
                    break;
            }
        }
        return sb.ToString();
    }

    private static string FormatContextValue(object? v)
    {
        switch (v)
        {
            case null:
                return "None";
            case string s:
                return s;
            case bool b:
                return b ? "True" : "False";
            case double d:
                return GoFormatFloatF(d);
            case float f:
                return GoFormatFloatF(f);
            case decimal m:
                return GoFormatFloatF((double)m);
            case JsonElement el:
                return FormatJsonElementTop(el);
            default:
                return Convert.ToString(v, CultureInfo.InvariantCulture) ?? "";
        }
    }

    private static string FormatJsonElementTop(JsonElement el)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return "None";
            case JsonValueKind.String:
                return el.GetString() ?? "";
            case JsonValueKind.True:
                return "True";
            case JsonValueKind.False:
                return "False";
            case JsonValueKind.Number:
                if (el.TryGetDouble(out var d))
                {
                    return GoFormatFloatF(d);
                }
                return el.GetRawText();
            default:
                return GoFmtSprint(el);
        }
    }

    // 对齐 Go fmt.Sprint 对 interface{} 值（slice/map）的格式化规则。
    private static string GoFmtSprint(JsonElement el)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return "<nil>";
            case JsonValueKind.String:
                return el.GetString() ?? "";
            case JsonValueKind.True:
                return "true";
            case JsonValueKind.False:
                return "false";
            case JsonValueKind.Number:
                if (el.TryGetDouble(out var d))
                {
                    return GoFormatFloatG(d);
                }
                return el.GetRawText();
            case JsonValueKind.Array:
            {
                var parts = new List<string>();
                foreach (var item in el.EnumerateArray())
                {
                    parts.Add(GoFmtSprint(item));
                }
                return "[" + string.Join(" ", parts) + "]";
            }
            case JsonValueKind.Object:
            {
                var props = new List<KeyValuePair<string, JsonElement>>();
                foreach (var p in el.EnumerateObject())
                {
                    props.Add(new KeyValuePair<string, JsonElement>(p.Name, p.Value));
                }
                props.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
                var parts = new List<string>(props.Count);
                foreach (var p in props)
                {
                    parts.Add(p.Key + ":" + GoFmtSprint(p.Value));
                }
                return "map[" + string.Join(" ", parts) + "]";
            }
            default:
                return el.GetRawText();
        }
    }

    private static (bool Neg, string Digits, int Dp) DecomposeDouble(double v)
    {
        var neg = double.IsNegative(v);
        var s = Math.Abs(v).ToString("R", CultureInfo.InvariantCulture);
        var exp = 0;
        var eIdx = s.IndexOfAny(new[] { 'E', 'e' });
        if (eIdx >= 0)
        {
            exp = int.Parse(s.Substring(eIdx + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            s = s.Substring(0, eIdx);
        }
        var dot = s.IndexOf('.');
        string intPart;
        string fracPart;
        if (dot >= 0)
        {
            intPart = s.Substring(0, dot);
            fracPart = s.Substring(dot + 1);
        }
        else
        {
            intPart = s;
            fracPart = "";
        }
        var digits = intPart + fracPart;
        var intLen = intPart.Length;
        var lead = 0;
        while (lead < digits.Length && digits[lead] == '0') lead++;
        if (lead == digits.Length)
        {
            return (neg, "0", 1);
        }
        digits = digits.Substring(lead);
        var dp = intLen - lead + exp;
        var end = digits.Length;
        while (end > 1 && digits[end - 1] == '0') end--;
        if (end < digits.Length) digits = digits.Substring(0, end);
        return (neg, digits, dp);
    }

    private static string FormatFixed(string digits, int dp)
    {
        if (dp <= 0)
        {
            return "0." + new string('0', -dp) + digits;
        }
        if (dp >= digits.Length)
        {
            return digits + new string('0', dp - digits.Length);
        }
        return digits.Substring(0, dp) + "." + digits.Substring(dp);
    }

    // 对齐 Go strconv.FormatFloat(v, 'f', -1, 64)。
    private static string GoFormatFloatF(double v)
    {
        if (double.IsNaN(v)) return "NaN";
        if (double.IsPositiveInfinity(v)) return "+Inf";
        if (double.IsNegativeInfinity(v)) return "-Inf";
        if (v == 0) return double.IsNegative(v) ? "-0" : "0";
        var (neg, digits, dp) = DecomposeDouble(v);
        var body = FormatFixed(digits, dp);
        return neg ? "-" + body : body;
    }

    // 对齐 Go strconv.FormatFloat(v, 'g', -1, 64)（即 fmt %v 对 float64 的输出）。
    private static string GoFormatFloatG(double v)
    {
        if (double.IsNaN(v)) return "NaN";
        if (double.IsPositiveInfinity(v)) return "+Inf";
        if (double.IsNegativeInfinity(v)) return "-Inf";
        if (v == 0) return double.IsNegative(v) ? "-0" : "0";
        var (neg, digits, dp) = DecomposeDouble(v);
        var exp = dp - 1;
        string body;
        if (exp < -4 || exp >= 6)
        {
            body = digits.Substring(0, 1);
            if (digits.Length > 1)
            {
                body += "." + digits.Substring(1);
            }
            var sign = exp < 0 ? "-" : "+";
            var absExp = Math.Abs(exp);
            var expStr = absExp < 10
                ? "0" + absExp.ToString(CultureInfo.InvariantCulture)
                : absExp.ToString(CultureInfo.InvariantCulture);
            body += "e" + sign + expStr;
        }
        else
        {
            body = FormatFixed(digits, dp);
        }
        return neg ? "-" + body : body;
    }
}
