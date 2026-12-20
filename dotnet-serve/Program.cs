using DotnetServe.Config;
using DotnetServe.Data;
using DotnetServe.Middleware;
using DotnetServe.Services;
using DotnetServe.Utils;
using Microsoft.AspNetCore.Http.Features;

AppConfig.Load();
Db.Init(AppConfig.Current.MysqlDSN);

try
{
    using var conn = Db.Open();
}
catch (Exception ex)
{
    Console.Error.WriteLine($"[warn] database connect failed: {ex.Message}");
}
ConfigCache.RefreshConfigCache();

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(o =>
{
    o.SingleLine = true;
    o.TimestampFormat = "HH:mm:ss ";
});

builder.WebHost.ConfigureKestrel(o =>
{
    // 对齐 Go/FastAPI：同步读请求体不受限，上传大小不受限
    o.AllowSynchronousIO = true;
    o.Limits.MaxRequestBodySize = null;
    // 用 IPv4 Any（0.0.0.0）监听：部分服务器禁用 IPv6，ListenAnyIP 绑定 [::] 会直接失败
    o.Listen(System.Net.IPAddress.Any, AppConfig.Current.Port);
});

builder.Services.AddControllers(o => o.Filters.Add<ApiExceptionFilter>());
builder.Services.Configure<FormOptions>(o =>
{
    o.MultipartBodyLengthLimit = long.MaxValue;
    o.ValueLengthLimit = int.MaxValue;
});
builder.Services.AddHostedService<SchedulerHostedService>();

var app = builder.Build();

// 中间件顺序与 Go/Python 版本一致：
// CORS -> Audit -> LoginLog -> DemoUser -> StaticFile
app.UseMiddleware<CorsMiddleware>();
app.UseMiddleware<AuditMiddleware>();
app.UseMiddleware<LoginLogMiddleware>();
app.UseMiddleware<DemoUserMiddleware>();
app.UseMiddleware<StaticFileMiddleware>();

app.MapControllers();

app.MapGet("/api/health", async ctx =>
{
    ctx.Response.StatusCode = StatusCodes.Status200OK;
    ctx.Response.ContentType = "application/json; charset=utf-8";
    await ctx.Response.WriteAsync("{\"status\":\"ok\"}");
});

Console.WriteLine($"Dotnet-serve (Foadmin API) running on :{AppConfig.Current.Port}");
app.Run();
