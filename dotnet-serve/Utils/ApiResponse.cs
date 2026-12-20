using DotnetServe.Json;
using Microsoft.AspNetCore.Mvc;

namespace DotnetServe.Utils;

/// <summary>
/// 直接序列化输出，绕过 MVC 输出格式化器，保证与 Python/FastAPI、Go 版本一致的 JSON 结构。
/// </summary>
public sealed class ApiJsonResult : IActionResult
{
    private readonly int _status;
    private readonly object? _data;

    public ApiJsonResult(int status, object? data)
    {
        _status = status;
        _data = data;
    }

    public async Task ExecuteResultAsync(ActionContext context)
    {
        var resp = context.HttpContext.Response;
        resp.StatusCode = _status;
        resp.ContentType = "application/json; charset=utf-8";
        var bytes = ApiJson.SerializeToUtf8Bytes(_data);
        resp.ContentLength = bytes.Length;
        await resp.Body.WriteAsync(bytes);
    }
}

public static class Api
{
    public static IActionResult Json(int statusCode, object? data) => new ApiJsonResult(statusCode, data);

    public static IActionResult Ok() =>
        Json(200, new Dictionary<string, object?> { ["ok"] = true });

    public static IActionResult OkId(long id) =>
        Json(200, new Dictionary<string, object?> { ["id"] = id });

    public static IActionResult OkData(object? data) => Json(200, data);

    public static IActionResult Items(object? items, long total) =>
        Json(200, new Dictionary<string, object?> { ["items"] = items, ["total"] = total });

    public static IActionResult ItemsPage(object? items, long total, int page, int size) =>
        Json(200, new Dictionary<string, object?>
        {
            ["items"] = items,
            ["total"] = total,
            ["page"] = page,
            ["size"] = size,
        });

    public static IActionResult Error(int statusCode, string message) =>
        Json(statusCode, new Dictionary<string, object?> { ["detail"] = message });

    public static IActionResult BadRequest(string message) => Error(400, message);
    public static IActionResult NotFound(string message) => Error(404, message);
    public static IActionResult Forbidden(string message) => Error(403, message);
    public static IActionResult Unauthorized(string message) => Error(401, message);
    public static IActionResult TooManyRequests(string message) => Error(429, message);
    public static IActionResult ServerError(string message) => Error(500, message);
}
