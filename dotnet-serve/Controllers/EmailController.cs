using System.Text;
using System.Text.Json;
using DotnetServe.Security;
using DotnetServe.Services;
using DotnetServe.Utils;
using Microsoft.AspNetCore.Mvc;

namespace DotnetServe.Controllers;

[Route("api/admin/email")]
public class EmailController : ControllerBase
{
    // POST /api/admin/email/test-connection
    [HttpPost("test-connection")]
    [RequirePerm("system:config:edit")]
    public IActionResult TestConnection()
    {
        return Api.OkData(EmailService.TestConnection());
    }

    // POST /api/admin/email/test-send
    [HttpPost("test-send")]
    [RequirePerm("system:config:edit")]
    public IActionResult TestSend()
    {
        using var body = JsonBody.Read(HttpContext);
        body.TryGetString("test_email", out var testEmail);
        testEmail ??= "";
        if (!EmailService.ValidateEmail(testEmail))
        {
            return Api.BadRequest("请输入有效的邮箱地址");
        }

        var username = AuthContext.GetCurrentUserName(HttpContext);
        try
        {
            EmailService.SendTemplateEmail(
                new List<string> { testEmail },
                "notification",
                new Dictionary<string, object?>
                {
                    ["username"] = username,
                    ["message"] = "这是一封测试邮件。如果您收到此邮件，说明邮件服务配置正确。",
                },
                false);
        }
        catch (Exception ex)
        {
            return HandleEmailError(ex, "发送测试邮件失败");
        }

        return Api.OkData(new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["message"] = "测试邮件已发送到 " + testEmail,
        });
    }

    // POST /api/admin/email/send
    [HttpPost("send")]
    [RequirePerm("system:email:send")]
    public IActionResult Send()
    {
        using var doc = ParseRequestBody();
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return Api.BadRequest("请求参数错误");

        if (!root.TryGetProperty("to_email", out var toEl) || toEl.ValueKind == JsonValueKind.Null)
        {
            return Api.BadRequest("请求参数错误");
        }
        var toEmails = ParseEmailList(toEl);
        if (toEmails == null) return Api.BadRequest("请求参数错误");

        var subject = ReadOptionalString(root, "subject");
        var content = ReadOptionalString(root, "content");
        var contentType = ReadOptionalString(root, "content_type");
        if (subject == null || content == null) return Api.BadRequest("请求参数错误");
        contentType ??= "html";

        if (!TryReadOptionalStringList(root, "cc", out var cc) ||
            !TryReadOptionalStringList(root, "bcc", out var bcc))
        {
            return Api.BadRequest("请求参数错误");
        }

        try
        {
            EmailService.SendEmail(toEmails, subject, content, contentType, cc, bcc);
        }
        catch (Exception ex)
        {
            return HandleEmailError(ex, "邮件发送失败");
        }

        return Api.OkData(new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["message"] = "邮件发送成功",
        });
    }

    // POST /api/admin/email/send-template
    [HttpPost("send-template")]
    [RequirePerm("system:email:send")]
    public IActionResult SendTemplate()
    {
        using var doc = ParseRequestBody();
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return Api.BadRequest("请求参数错误");

        if (!root.TryGetProperty("to_email", out var toEl) || toEl.ValueKind == JsonValueKind.Null)
        {
            return Api.BadRequest("请求参数错误");
        }
        var toEmails = ParseEmailList(toEl);
        if (toEmails == null) return Api.BadRequest("请求参数错误");

        var templateType = ReadOptionalString(root, "template_type");
        if (templateType == null) return Api.BadRequest("请求参数错误");

        if (!root.TryGetProperty("context", out var ctxEl) || ctxEl.ValueKind != JsonValueKind.Object)
        {
            return Api.BadRequest("请求参数错误");
        }
        var context = new Dictionary<string, object?>();
        foreach (var prop in ctxEl.EnumerateObject())
        {
            context[prop.Name] = prop.Value.Clone();
        }

        try
        {
            EmailService.SendTemplateEmail(toEmails, templateType, context, checkRate: true);
        }
        catch (Exception ex)
        {
            return HandleEmailError(ex, "邮件发送失败");
        }

        return Api.OkData(new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["message"] = "邮件发送成功",
        });
    }

    // GET /api/admin/email/templates
    [HttpGet("templates")]
    public IActionResult Templates()
    {
        var templates = new List<Dictionary<string, object?>>
        {
            new()
            {
                ["type"] = "reset_password",
                ["name"] = "重置密码",
                ["description"] = "用户重置密码时发送",
                ["required_context"] = new List<string> { "username", "reset_url", "expire_hours" },
            },
            new()
            {
                ["type"] = "welcome",
                ["name"] = "欢迎邮件",
                ["description"] = "新用户注册时发送",
                ["required_context"] = new List<string> { "username", "email", "login_url" },
            },
            new()
            {
                ["type"] = "notification",
                ["name"] = "系统通知",
                ["description"] = "发送系统通知消息",
                ["required_context"] = new List<string> { "username", "message" },
            },
            new()
            {
                ["type"] = "verification",
                ["name"] = "验证码",
                ["description"] = "发送邮箱验证码",
                ["required_context"] = new List<string> { "code", "expire_minutes" },
            },
        };
        return Api.OkData(new Dictionary<string, object?> { ["templates"] = templates });
    }

    private JsonDocument ParseRequestBody()
    {
        string text;
        using (var reader = new StreamReader(Request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true))
        {
            text = reader.ReadToEnd();
        }
        if (string.IsNullOrWhiteSpace(text)) throw JsonBody.BindError();
        try
        {
            return JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            throw JsonBody.BindError();
        }
    }

    private static string? ReadOptionalString(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var el)) return null;
        if (el.ValueKind == JsonValueKind.Null) return null;
        if (el.ValueKind != JsonValueKind.String) throw JsonBody.BindError();
        return el.GetString() ?? "";
    }

    private static bool TryReadOptionalStringList(JsonElement root, string name, out List<string>? list)
    {
        list = null;
        if (!root.TryGetProperty(name, out var el)) return true;
        if (el.ValueKind == JsonValueKind.Null) return true;
        if (el.ValueKind != JsonValueKind.Array) return false;
        var result = new List<string>();
        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String) result.Add(item.GetString() ?? "");
            else if (item.ValueKind == JsonValueKind.Null) result.Add("");
            else return false;
        }
        list = result;
        return true;
    }

    // parseEmailList 解析 to_email（支持单个字符串或字符串数组）
    private static List<string>? ParseEmailList(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.String)
        {
            return new List<string> { el.GetString() ?? "" };
        }
        if (el.ValueKind == JsonValueKind.Array)
        {
            var list = new List<string>();
            foreach (var item in el.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String) list.Add(item.GetString() ?? "");
                else if (item.ValueKind == JsonValueKind.Null) list.Add("");
                else return null;
            }
            return list;
        }
        return null;
    }

    private IActionResult HandleEmailError(Exception ex, string prefix)
    {
        if (ex is EmailServiceException)
        {
            return Api.BadRequest(ex.Message);
        }
        return Api.Error(500, prefix + ": " + ex.Message);
    }
}
