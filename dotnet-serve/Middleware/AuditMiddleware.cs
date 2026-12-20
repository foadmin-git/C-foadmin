using System.Diagnostics;
using DotnetServe.Data;
using DotnetServe.Json;
using Dapper;
using DotnetServe.Utils;

namespace DotnetServe.Middleware;

/// <summary>对齐 Go AuditMiddleware：记录所有非 GET 写操作（排除文档/静态/登录路径）。</summary>
public sealed class AuditMiddleware
{
    private static readonly string[] ExcludePrefixes = { "/docs", "/redoc", "/openapi", "/static" };
    private static readonly string[] ResourceKeys = { "id", "rid", "pid", "uid", "file_id", "user_id" };

    private readonly RequestDelegate _next;

    public AuditMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        var method = context.Request.Method;
        var path = context.Request.Path.Value ?? "/";

        if (method == "GET") { await _next(context); return; }
        foreach (var prefix in ExcludePrefixes)
        {
            if (path.StartsWith(prefix, StringComparison.Ordinal)) { await _next(context); return; }
        }
        if (path == "/api/common/login") { await _next(context); return; }

        var sw = Stopwatch.StartNew();
        await _next(context);
        sw.Stop();

        var httpStatus = context.Response.StatusCode;
        var latencyMs = (int)sw.ElapsedMilliseconds;

        string? actorName = null;
        long? actorId = null;
        string? actorRolesJson = null;

        if (context.Items.TryGetValue("user_name", out var un) && un is string s && s != "")
        {
            actorName = s;
        }
        if (HttpHelpers.TryContextUserId(context, out var uid))
        {
            actorId = uid;
        }
        if (context.Items.TryGetValue("user_roles", out var ur) && ur is List<string> roles)
        {
            actorRolesJson = ApiJson.Serialize(roles);
        }

        string? resourceId = null;
        foreach (var key in ResourceKeys)
        {
            if (context.Request.RouteValues.TryGetValue(key, out var rv) && rv != null)
            {
                var val = rv.ToString();
                if (!string.IsNullOrEmpty(val)) { resourceId = val; break; }
            }
        }
        if (resourceId == null)
        {
            foreach (var key in ResourceKeys)
            {
                var q = context.Request.Query[key].FirstOrDefault();
                if (!string.IsNullOrEmpty(q)) { resourceId = q; break; }
            }
        }

        var ip = HttpHelpers.ClientIp(context);
        var ua = context.Request.Headers["User-Agent"].ToString();
        string? uaValue = ua == "" ? null : ua;

        try
        {
            using var conn = Db.Open();
            conn.Execute(
                @"INSERT INTO foadmin_audit_log
                  (trace_id, level, status, action, resource_type, actor_id, actor_name, actor_roles, ip, user_agent,
                   method, path, resource_id, http_status, latency_ms, message, created_at)
                  VALUES
                  (@trace_id, 'BUSINESS', 'SUCCESS', 'operate', 'system', @actor_id, @actor_name, @actor_roles, @ip, @user_agent,
                   @method, @path, @resource_id, @http_status, @latency_ms, @message, @created_at)",
                new
                {
                    trace_id = HttpHelpers.TraceId(context),
                    actor_id = actorId,
                    actor_name = actorName,
                    actor_roles = actorRolesJson,
                    ip,
                    user_agent = uaValue,
                    method,
                    path,
                    resource_id = resourceId,
                    http_status = httpStatus,
                    latency_ms = latencyMs,
                    message = (string?)null,
                    created_at = DateTime.Now,
                });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"AuditMiddleware: failed to save: {ex.Message}");
        }
    }
}
