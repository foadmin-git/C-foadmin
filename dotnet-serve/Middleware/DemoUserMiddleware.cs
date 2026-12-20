using DotnetServe.Json;
using DotnetServe.Security;
using DotnetServe.Utils;

namespace DotnetServe.Middleware;

/// <summary>对齐 Go DemoUserMiddleware：禁止演示账号执行写操作。</summary>
public sealed class DemoUserMiddleware
{
    private static readonly HashSet<string> WriteMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        "POST", "PUT", "PATCH", "DELETE",
    };

    private static readonly HashSet<string> Whitelist = new(StringComparer.Ordinal)
    {
        "/api/common/login",
        "/api/common/refresh",
        "/api/common/logout",
    };

    private readonly RequestDelegate _next;

    public DemoUserMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        var method = context.Request.Method;
        var path = context.Request.Path.Value ?? "/";

        if (!WriteMethods.Contains(method) || Whitelist.Contains(path))
        {
            await _next(context);
            return;
        }

        var auth = context.Request.Headers["Authorization"].ToString();
        if (auth.StartsWith("Bearer ", StringComparison.Ordinal))
        {
            var claims = JwtService.ParseToken(auth.Substring(7));
            if (claims != null && claims.IsDemo)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                context.Response.ContentType = "application/json; charset=utf-8";
                await context.Response.WriteAsync(ApiJson.Serialize(new Dictionary<string, object?> { ["detail"] = "演示账号无操作权限" }));
                return;
            }
        }
        await _next(context);
    }
}
