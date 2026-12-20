using System.Text.Json;
using DotnetServe.Security;
using DotnetServe.Utils;
using Microsoft.AspNetCore.Mvc;

namespace DotnetServe.Controllers;

[Route("api/admin/system/info")]
public class SystemInfoController : ControllerBase
{
    private const string CurrentVersion = "v1.0.0";
    private const string RemoteVersionCheckUrl = "https://version.www.foadmin.com/api/version/check";

    private static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(10),
    };

    // GET /api/admin/system/info/version
    [HttpGet("version")]
    [AuthRequired]
    public IActionResult GetVersion()
    {
        return Api.OkData(new Dictionary<string, object?>
        {
            ["code"] = 200,
            ["data"] = new Dictionary<string, object?>
            {
                ["current_version"] = CurrentVersion,
                ["build_time"] = "2025-11-02 10:00:00",
                ["release_notes"] = new List<string>
                {
                    "新增系统信息展示页面",
                    "优化权限管理模块",
                    "修复已知bug若干",
                    "提升系统性能",
                },
            },
        });
    }

    // GET /api/admin/system/info/check-update
    [HttpGet("check-update")]
    [AuthRequired]
    public async Task<IActionResult> CheckUpdate()
    {
        var url = RemoteVersionCheckUrl + "?current_version=" + Uri.EscapeDataString(CurrentVersion);
        int statusCode;
        string text;
        try
        {
            using var resp = await Http.GetAsync(url);
            statusCode = (int)resp.StatusCode;
            text = await resp.Content.ReadAsStringAsync();
        }
        catch (Exception ex)
        {
            return Api.Error(502, "网络请求错误: " + ex.Message);
        }

        if (statusCode == 200)
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object && root.ValueKind != JsonValueKind.Null)
                {
                    throw new JsonException(
                        "json: cannot unmarshal value into Go value of type map[string]interface {}");
                }

                object? hasUpdate = false;
                object? latestVersion = CurrentVersion;
                object? releaseNotes = new List<object?>();
                object? downloadUrl = "";
                if (root.ValueKind == JsonValueKind.Object)
                {
                    if (root.TryGetProperty("has_update", out var v)) hasUpdate = v.Clone();
                    if (root.TryGetProperty("latest_version", out v)) latestVersion = v.Clone();
                    if (root.TryGetProperty("release_notes", out v)) releaseNotes = v.Clone();
                    if (root.TryGetProperty("download_url", out v)) downloadUrl = v.Clone();
                }

                return Api.OkData(new Dictionary<string, object?>
                {
                    ["code"] = 200,
                    ["data"] = new Dictionary<string, object?>
                    {
                        ["has_update"] = hasUpdate,
                        ["current_version"] = CurrentVersion,
                        ["latest_version"] = latestVersion,
                        ["release_notes"] = releaseNotes,
                        ["download_url"] = downloadUrl,
                    },
                });
            }
            catch (Exception ex)
            {
                return Api.Error(500, "检查更新时发生错误: " + ex.Message);
            }
        }

        // 对齐 Python/Go 行为：非 200 也返回 500 且消息为 "502: ..."
        return Api.Error(500, "检查更新时发生错误: 502: 无法连接到版本检查服务器");
    }
}
