using System.Text;
using System.Text.Json;
using DotnetServe.Data;
using Dapper;
using DotnetServe.Utils;

namespace DotnetServe.Middleware;

/// <summary>对齐 Go LoginLogMiddleware：仅记录 POST /api/common/login。</summary>
public sealed class LoginLogMiddleware
{
    private readonly RequestDelegate _next;

    public LoginLogMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        if (context.Request.Method != "POST" || (context.Request.Path.Value ?? "") != "/api/common/login")
        {
            await _next(context);
            return;
        }

        // 读取并回放请求体，解析用户名
        context.Request.EnableBuffering();
        string bodyText;
        using (var reader = new StreamReader(context.Request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true))
        {
            bodyText = await reader.ReadToEndAsync();
        }
        context.Request.Body.Position = 0;

        var username = ParseLoginUsername(bodyText);

        await _next(context);

        var httpStatus = context.Response.StatusCode;
        var status = "SUCCESS";
        string? message = null;
        if (httpStatus >= 400)
        {
            status = "FAIL";
            message = $"HTTP {httpStatus}";
        }

        long? actorId = null;
        string? actorName = null;
        if (username != "")
        {
            actorName = username;
            try
            {
                using var conn = Db.Open();
                var found = conn.QueryFirstOrDefault<long?>(
                    "SELECT id FROM foadmin_sys_user WHERE username = @username LIMIT 1",
                    new { username });
                if (found != null) actorId = found;
            }
            catch
            {
                // ignore lookup failures
            }
        }
        if (context.Items.TryGetValue("user_name", out var un) && un is string s && s != "")
        {
            actorName = s;
        }
        if (actorId == null && HttpHelpers.TryContextUserId(context, out var ctxUid))
        {
            actorId = ctxUid;
        }

        var ip = HttpHelpers.ClientIp(context);
        var ua = context.Request.Headers["User-Agent"].ToString();
        string? uaValue = ua == "" ? null : ua;

        try
        {
            using var conn = Db.Open();
            conn.Execute(
                @"INSERT INTO foadmin_login_log (trace_id, actor_id, actor_name, ip, user_agent, status, message, created_at)
                  VALUES (@trace_id, @actor_id, @actor_name, @ip, @user_agent, @status, @message, @created_at)",
                new
                {
                    trace_id = HttpHelpers.TraceId(context),
                    actor_id = actorId,
                    actor_name = actorName,
                    ip,
                    user_agent = uaValue,
                    status,
                    message,
                    created_at = DateTime.Now,
                });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"LoginLogMiddleware: failed to save: {ex.Message}");
        }
    }

    private static string ParseLoginUsername(string bodyText)
    {
        if (string.IsNullOrWhiteSpace(bodyText)) return "";
        try
        {
            using var doc = JsonDocument.Parse(bodyText);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return "";
            var root = doc.RootElement;
            foreach (var key in new[] { "username", "account", "user" })
            {
                if (root.TryGetProperty(key, out var el) && el.ValueKind == JsonValueKind.String)
                {
                    var v = el.GetString() ?? "";
                    if (v != "") return v;
                }
            }
        }
        catch
        {
            // invalid JSON -> empty username
        }
        return "";
    }
}
