using DotnetServe.Utils;
using Microsoft.AspNetCore.StaticFiles;

namespace DotnetServe.Middleware;

/// <summary>对齐 Go StaticFileMiddleware：按 sys_config 动态决定是否允许通过 URL 访问上传文件。</summary>
public sealed class StaticFileMiddleware
{
    private static readonly FileExtensionContentTypeProvider ContentTypeProvider = new();

    private readonly RequestDelegate _next;

    public StaticFileMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        if (!ConfigCache.GetConfigBool("enable_static_access", false))
        {
            await _next(context);
            return;
        }

        var path = context.Request.Path.Value ?? "/";
        if (path == "/")
        {
            await _next(context);
            return;
        }
        var staticPrefix = ConfigCache.GetConfigStr("static_url_prefix", "/runtime/uploads");
        if (!path.StartsWith(staticPrefix, StringComparison.Ordinal))
        {
            await _next(context);
            return;
        }

        var relativePath = path.Substring(staticPrefix.Length).TrimStart('/');
        if (relativePath.Length == 0)
        {
            await _next(context);
            return;
        }

        var uploadPath = ConfigCache.GetConfigStr("upload_path", "./runtime/uploads");
        var filePath = Path.Combine(uploadPath, relativePath.Replace('/', Path.DirectorySeparatorChar));

        // 安全检查：解析真实路径，确保只能访问上传目录内的文件
        var uploadRoot = ResolvePath(uploadPath);
        var resolvedFile = ResolvePath(filePath);
        if (!PathWithin(resolvedFile, uploadRoot) || !File.Exists(resolvedFile))
        {
            await _next(context);
            return;
        }

        // 文件类型检查（如果配置了允许的类型）
        var allowedTypesStr = ConfigCache.GetConfigStr("static_allowed_types", "");
        if (allowedTypesStr != "")
        {
            var allowedTypes = new List<string>();
            foreach (var item in allowedTypesStr.Split(','))
            {
                var ext = item.Trim().ToLowerInvariant();
                if (ext != "") allowedTypes.Add(ext);
            }
            if (allowedTypes.Count > 0 && !allowedTypes.Contains(PythonSuffix(resolvedFile)))
            {
                await _next(context);
                return;
            }
        }

        var contentType = GetMimeType(resolvedFile);
        context.Response.Headers["Content-Type"] = contentType;
        var result = Results.File(resolvedFile, contentType, enableRangeProcessing: true);
        await result.ExecuteAsync(context);
    }

    private static string ResolvePath(string p)
    {
        try
        {
            var abs = Path.GetFullPath(p);
            if (Directory.Exists(abs))
            {
                var di = new DirectoryInfo(abs);
                var target = di.ResolveLinkTarget(true);
                if (target != null) return Path.GetFullPath(target.FullName);
                return abs;
            }
            if (File.Exists(abs))
            {
                var fi = new FileInfo(abs);
                var target = fi.ResolveLinkTarget(true);
                if (target != null) return Path.GetFullPath(target.FullName);
                return abs;
            }
            return abs;
        }
        catch
        {
            try { return Path.GetFullPath(p); } catch { return p; }
        }
    }

    private static bool PathWithin(string file, string root)
    {
        try
        {
            var rel = Path.GetRelativePath(root, file);
            if (rel == "." || rel == ".." || Path.IsPathRooted(rel)) return false;
            if (rel.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                rel.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
            {
                return false;
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string PythonSuffix(string p)
    {
        var name = Path.GetFileName(p);
        var i = name.LastIndexOf('.');
        if (i <= 0 || i == name.Length - 1) return "";
        return name.Substring(i + 1).ToLowerInvariant();
    }

    private static string GetMimeType(string filePath)
    {
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (ext != "" && ContentTypeProvider.TryGetContentType(ext, out var mime) && !string.IsNullOrEmpty(mime))
        {
            if (mime.StartsWith("text/", StringComparison.OrdinalIgnoreCase) &&
                !mime.Contains("charset", StringComparison.OrdinalIgnoreCase))
            {
                mime += "; charset=utf-8";
            }
            return mime;
        }
        return "application/octet-stream";
    }
}
