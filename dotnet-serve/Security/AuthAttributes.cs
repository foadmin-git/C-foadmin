using DotnetServe.Utils;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace DotnetServe.Security;

/// <summary>对应 Go middleware.AuthRequired()：校验 Bearer JWT 并写入 HttpContext.Items。</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
public class AuthRequiredAttribute : Attribute, IAsyncAuthorizationFilter
{
    public virtual Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var http = context.HttpContext;
        var auth = http.Request.Headers["Authorization"].ToString();
        if (!auth.StartsWith("Bearer ", StringComparison.Ordinal))
        {
            context.Result = Api.Unauthorized("No token");
            return Task.CompletedTask;
        }

        var token = auth.Substring(7);
        var claims = JwtService.ParseToken(token);
        if (claims == null)
        {
            context.Result = Api.Unauthorized("Invalid token");
            return Task.CompletedTask;
        }

        http.Items["user_id"] = claims.Sub;
        http.Items["user_name"] = claims.Username;
        http.Items["user_roles"] = claims.Roles;
        http.Items["user_perms"] = claims.Perms;
        http.Items["is_demo"] = claims.IsDemo;
        http.Items["claims"] = claims;
        return Task.CompletedTask;
    }
}

/// <summary>对应 Go middleware.RequirePerm(code)：先鉴权，再校验权限码。</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
public sealed class RequirePermAttribute : AuthRequiredAttribute
{
    public string Code { get; }

    public RequirePermAttribute(string code) => Code = code;

    public override async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        await base.OnAuthorizationAsync(context);
        if (context.Result != null) return;

        if (context.HttpContext.Items.TryGetValue("user_perms", out var perms) &&
            perms is List<string> list && list.Contains(Code))
        {
            return;
        }
        context.Result = Api.Forbidden("No permission");
    }
}

public static class AuthContext
{
    public static JwtClaims? CurrentClaims(HttpContext ctx) =>
        ctx.Items.TryGetValue("claims", out var v) ? v as JwtClaims : null;

    public static long GetCurrentUserId(HttpContext ctx) => HttpHelpers.ContextUserId(ctx);

    public static string GetCurrentUserName(HttpContext ctx) => HttpHelpers.CurrentUserName(ctx);
}
