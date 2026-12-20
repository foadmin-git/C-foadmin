using DotnetServe.Config;

namespace DotnetServe.Middleware;

/// <summary>对齐 Go CORSMiddleware：回显允许的 Origin，OPTIONS 直接 204。</summary>
public sealed class CorsMiddleware
{
    private readonly RequestDelegate _next;

    public CorsMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        var origin = context.Request.Headers["Origin"].ToString();
        var allowed = false;
        foreach (var o in AppConfig.Current.CORSOrigins)
        {
            if (o == origin || o == "*")
            {
                allowed = true;
                break;
            }
        }
        if (allowed && origin.Length > 0)
        {
            context.Response.Headers["Access-Control-Allow-Origin"] = origin;
        }
        context.Response.Headers["Access-Control-Allow-Credentials"] = "true";
        context.Response.Headers["Access-Control-Allow-Methods"] = "*";
        context.Response.Headers["Access-Control-Allow-Headers"] = "*";
        context.Response.Headers["Access-Control-Expose-Headers"] = "Content-Disposition,Content-Length,Content-Range,ETag,Cache-Control";

        if (HttpMethods.IsOptions(context.Request.Method))
        {
            context.Response.StatusCode = StatusCodes.Status204NoContent;
            return;
        }
        await _next(context);
    }
}
