using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using DotnetServe.Data;
using DotnetServe.Json;
using DotnetServe.Models;
using DotnetServe.Security;
using DotnetServe.Utils;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace DotnetServe.Controllers;

[Route("api/convert")]
public class ConvertController : ControllerBase
{
    // ---------- DOCX ----------

    // POST /api/convert/docx
    [HttpPost("docx")]
    [RequirePerm("docx:import")]
    public async Task<IActionResult> ConvertDocx()
    {
        var form = await ReadFormOrNullAsync();
        var file = form?.Files.GetFile("file");
        if (form == null || file == null) return Api.BadRequest("请求参数错误");

        var data = await ReadFileOrNullAsync(file);
        if (data == null) return Api.BadRequest("请求参数错误");
        if (data.Length == 0) return Api.BadRequest("空文件");

        var sha = Sha256Hex(data);
        if (!FormInt(form, "inline", 1, out var inlineVal)) return Api.BadRequest("请求参数错误");
        var inline = inlineVal != 0;

        var uid = AuthContext.GetCurrentUserId(HttpContext);
        using var conn = Db.Open();

        // Check cache
        var cache = GetConvertCache(conn, "docx", sha);
        if (cache != null)
        {
            if (!string.IsNullOrEmpty(cache.Html))
            {
                object? pages = cache.Pages.HasValue && cache.Pages.Value != 0 ? cache.Pages.Value : null;
                return Api.OkData(new Dictionary<string, object?>
                {
                    ["html"] = cache.Html,
                    ["pages"] = pages,
                });
            }
            if (!string.IsNullOrEmpty(cache.FileIds))
            {
                var ids = ParseIds(cache.FileIds);
                var cachedHtml = HtmlFromFileIds(conn, ids, inline);
                object pages = ids.Count;
                if (cache.Pages.HasValue && cache.Pages.Value != 0) pages = cache.Pages.Value;
                return Api.OkData(new Dictionary<string, object?>
                {
                    ["html"] = cachedHtml,
                    ["pages"] = pages,
                });
            }
        }

        // Convert using soffice
        var soffice = FindSoffice();
        if (soffice == "")
        {
            return Api.Error(500, "后端未安装 LibreOffice（soffice），无法转换 PPTX/PDF/HTML");
        }

        var tmpDir = MakeTempDir("docx-convert-");
        if (tmpDir == null) return Api.Error(500, "DOCX 转换 HTML 失败");
        try
        {
            var srcPath = Path.Combine(tmpDir, "in.docx");
            try
            {
                System.IO.File.WriteAllBytes(srcPath, data);
            }
            catch
            {
                // 对齐 Go：忽略写入错误
            }

            if (!RunCmd(soffice, new[] { "--headless", "--convert-to", "html", "--outdir", tmpDir, srcPath }))
            {
                return Api.Error(500, "DOCX 转换 HTML 失败");
            }

            var htmlPath = Path.Combine(tmpDir, "in.html");
            byte[] htmlBytes;
            try
            {
                htmlBytes = System.IO.File.ReadAllBytes(htmlPath);
            }
            catch
            {
                return Api.Error(500, "DOCX 转换 HTML 失败");
            }
            var html = Encoding.UTF8.GetString(htmlBytes);

            // Replace images
            var mediaDir = Path.Combine(tmpDir, "media");
            var createdIds = new List<long>();
            if (Directory.Exists(mediaDir))
            {
                string[] entries;
                try
                {
                    entries = Directory.GetFiles(mediaDir);
                }
                catch
                {
                    entries = Array.Empty<string>();
                }
                Array.Sort(entries, (a, b) => string.CompareOrdinal(Path.GetFileName(a), Path.GetFileName(b)));
                foreach (var imgPath in entries)
                {
                    var name = Path.GetFileName(imgPath);
                    byte[] imgData;
                    try
                    {
                        imgData = System.IO.File.ReadAllBytes(imgPath);
                    }
                    catch
                    {
                        continue;
                    }

                    var mime = "image/png";
                    var lower = name.ToLowerInvariant();
                    if (lower.EndsWith(".jpg", StringComparison.Ordinal) ||
                        lower.EndsWith(".jpeg", StringComparison.Ordinal))
                    {
                        mime = "image/jpeg";
                    }

                    var (fid, fileSha, ok) = SaveBytesAsMedia(conn, imgData, name, mime, uid);
                    if (!ok) continue;
                    createdIds.Add(fid);

                    var url = "";
                    if (inline)
                    {
                        url = DataUrl(mime, imgData);
                    }
                    else if (fileSha != "")
                    {
                        url = PreviewUrl(fileSha);
                    }
                    html = html.Replace($"src=\"media/{name}\"", $"src=\"{url}\"", StringComparison.Ordinal);
                }
            }

            SaveConvertCache(conn, "docx", sha, html, createdIds, 0);
            return Api.OkData(new Dictionary<string, object?> { ["html"] = html });
        }
        finally
        {
            RemoveDirQuietly(tmpDir);
        }
    }

    // ---------- PDF ----------

    // POST /api/convert/pdf
    [HttpPost("pdf")]
    [RequirePerm("pdf:import")]
    public async Task<IActionResult> ConvertPdf()
    {
        var form = await ReadFormOrNullAsync();
        var file = form?.Files.GetFile("file");
        if (form == null || file == null) return Api.BadRequest("请求参数错误");

        var data = await ReadFileOrNullAsync(file);
        if (data == null) return Api.BadRequest("请求参数错误");
        if (data.Length == 0) return Api.BadRequest("空文件");

        var sha = Sha256Hex(data);
        if (!FormInt(form, "inline", 1, out var inlineVal)) return Api.BadRequest("请求参数错误");
        var inline = inlineVal != 0;
        if (!FormInt(form, "dpi", 144, out var dpi)) return Api.BadRequest("请求参数错误");

        var uid = AuthContext.GetCurrentUserId(HttpContext);
        using var conn = Db.Open();

        // Check cache
        var cache = GetConvertCache(conn, "pdf", sha);
        if (cache != null && !string.IsNullOrEmpty(cache.FileIds))
        {
            var ids = ParseIds(cache.FileIds);
            var cachedHtml = HtmlFromFileIds(conn, ids, inline);
            object pages = ids.Count;
            if (cache.Pages.HasValue && cache.Pages.Value != 0) pages = cache.Pages.Value;
            return Api.OkData(new Dictionary<string, object?>
            {
                ["html"] = cachedHtml,
                ["pages"] = pages,
            });
        }

        var tmpDir = MakeTempDir("pdf-convert-");
        if (tmpDir == null) return Api.Error(500, "PDF 转换失败");
        try
        {
            var srcPath = Path.Combine(tmpDir, "in.pdf");
            try
            {
                System.IO.File.WriteAllBytes(srcPath, data);
            }
            catch
            {
                // 对齐 Go：忽略写入错误
            }

            // Try pdftoppm first
            var outputPrefix = Path.Combine(tmpDir, "page");
            var dpiStr = dpi.ToString(CultureInfo.InvariantCulture);
            if (!RunCmd("pdftoppm", new[] { "-png", "-r", dpiStr, srcPath, outputPrefix }))
            {
                // Try ghostscript as fallback
                if (!RunCmd("gs", new[]
                    {
                        "-dNOPAUSE", "-dBATCH", "-sDEVICE=png16m",
                        "-r" + dpiStr,
                        "-sOutputFile=" + outputPrefix + "-%d.png",
                        srcPath,
                    }))
                {
                    // Try ImageMagick as last resort
                    if (!RunCmd("convert", new[] { "-density", dpiStr, srcPath, outputPrefix + "-%d.png" }))
                    {
                        return Api.Error(500, "PDF 转换失败：需要安装 poppler-utils(pdftoppm)、ghostscript 或 ImageMagick");
                    }
                }
            }

            var names = CollectRenderedPages(tmpDir);
            if (names.Count == 0) return Api.BadRequest("PDF 无页面");

            var ids = new List<long>();
            var parts = new List<string>();
            for (var i = 0; i < names.Count; i++)
            {
                var imgPath = Path.Combine(tmpDir, names[i]);
                byte[] imgData;
                try
                {
                    imgData = System.IO.File.ReadAllBytes(imgPath);
                }
                catch
                {
                    continue;
                }

                var filename = $"pdf_{i + 1}.png";
                var (fid, fileSha, ok) = SaveBytesAsMedia(conn, imgData, filename, "image/png", uid);
                if (!ok) continue;
                ids.Add(fid);

                var srcUrl = "";
                if (inline)
                {
                    srcUrl = DataUrl("image/png", imgData);
                }
                else if (fileSha != "")
                {
                    srcUrl = PreviewUrl(fileSha);
                }
                parts.Add(ImgTag(srcUrl));
            }

            var html = string.Join("\n", parts);
            SaveConvertCache(conn, "pdf", sha, "", ids, ids.Count);
            return Api.OkData(new Dictionary<string, object?>
            {
                ["html"] = html,
                ["pages"] = ids.Count,
            });
        }
        finally
        {
            RemoveDirQuietly(tmpDir);
        }
    }

    // ---------- PPTX ----------

    // POST /api/convert/pptx
    [HttpPost("pptx")]
    [RequirePerm("pptx:import")]
    public async Task<IActionResult> ConvertPptx()
    {
        var form = await ReadFormOrNullAsync();
        var file = form?.Files.GetFile("file");
        if (form == null || file == null) return Api.BadRequest("请求参数错误");

        var data = await ReadFileOrNullAsync(file);
        if (data == null) return Api.BadRequest("请求参数错误");
        if (data.Length == 0) return Api.BadRequest("空文件");

        var sha = Sha256Hex(data);
        if (!FormInt(form, "inline", 1, out var inlineVal)) return Api.BadRequest("请求参数错误");
        var inline = inlineVal != 0;
        if (!FormInt(form, "dpi", 144, out var dpi)) return Api.BadRequest("请求参数错误");

        var uid = AuthContext.GetCurrentUserId(HttpContext);
        using var conn = Db.Open();

        // Check cache
        var cache = GetConvertCache(conn, "pptx", sha);
        if (cache != null && !string.IsNullOrEmpty(cache.FileIds))
        {
            var ids = ParseIds(cache.FileIds);
            var cachedHtml = HtmlFromFileIds(conn, ids, inline);
            object pages = ids.Count;
            if (cache.Pages.HasValue && cache.Pages.Value != 0) pages = cache.Pages.Value;
            return Api.OkData(new Dictionary<string, object?>
            {
                ["html"] = cachedHtml,
                ["pages"] = pages,
            });
        }

        // Step 1: soffice PPTX -> PDF
        var soffice = FindSoffice();
        if (soffice == "")
        {
            return Api.Error(500, "后端未安装 LibreOffice（soffice），无法转换 PPTX/PDF/HTML");
        }

        var tmpDir = MakeTempDir("pptx-convert-");
        if (tmpDir == null) return Api.Error(500, "PPTX 转 PDF 失败");
        try
        {
            var srcPath = Path.Combine(tmpDir, "in.pptx");
            try
            {
                System.IO.File.WriteAllBytes(srcPath, data);
            }
            catch
            {
                // 对齐 Go：忽略写入错误
            }

            if (!RunCmdCapture(soffice, new[] { "--headless", "--convert-to", "pdf", "--outdir", tmpDir, srcPath }, out var stderr))
            {
                return Api.Error(500, "PPTX 转 PDF 失败：" + TruncateRunes(stderr, 200));
            }

            var pdfPath = Path.Combine(tmpDir, "in.pdf");
            if (!System.IO.File.Exists(pdfPath))
            {
                return Api.Error(500, "PPTX 转 PDF 失败（未生成文件）");
            }

            // Step 2: PDF -> images
            byte[] pdfData;
            try
            {
                pdfData = System.IO.File.ReadAllBytes(pdfPath);
            }
            catch
            {
                return Api.Error(500, "PPTX 转 PDF 失败（未生成文件）");
            }

            var pdfTmpDir = MakeTempDir("pptx-pdf-");
            if (pdfTmpDir == null) return Api.Error(500, "PPTX 转 PDF 失败");
            try
            {
                var pdfSrcPath = Path.Combine(pdfTmpDir, "in.pdf");
                try
                {
                    System.IO.File.WriteAllBytes(pdfSrcPath, pdfData);
                }
                catch
                {
                    // 对齐 Go：忽略写入错误
                }

                var outputPrefix = Path.Combine(pdfTmpDir, "page");
                var dpiStr = dpi.ToString(CultureInfo.InvariantCulture);
                if (!RunCmd("pdftoppm", new[] { "-png", "-r", dpiStr, pdfSrcPath, outputPrefix }))
                {
                    // Fallback: gs
                    if (!RunCmd("gs", new[]
                        {
                            "-dNOPAUSE", "-dBATCH", "-sDEVICE=png16m",
                            "-r" + dpiStr,
                            "-sOutputFile=" + outputPrefix + "-%d.png",
                            pdfSrcPath,
                        }))
                    {
                        // Fallback: ImageMagick
                        if (!RunCmd("convert", new[] { "-density", dpiStr, pdfSrcPath, outputPrefix + "-%d.png" }))
                        {
                            return Api.Error(500, "PPTX 转换失败：需要安装 poppler-utils、ghostscript 或 ImageMagick");
                        }
                    }
                }

                var names = CollectRenderedPages(pdfTmpDir);
                var ids = new List<long>();
                var parts = new List<string>();
                for (var i = 0; i < names.Count; i++)
                {
                    var imgPath = Path.Combine(pdfTmpDir, names[i]);
                    byte[] imgData;
                    try
                    {
                        imgData = System.IO.File.ReadAllBytes(imgPath);
                    }
                    catch
                    {
                        continue;
                    }

                    var filename = $"ppt_{i + 1}.png";
                    var (fid, fileSha, ok) = SaveBytesAsMedia(conn, imgData, filename, "image/png", uid);
                    if (!ok) continue;
                    ids.Add(fid);

                    var srcUrl = "";
                    if (inline)
                    {
                        srcUrl = DataUrl("image/png", imgData);
                    }
                    else if (fileSha != "")
                    {
                        srcUrl = PreviewUrl(fileSha);
                    }
                    parts.Add(ImgTag(srcUrl));
                }

                var html = string.Join("\n", parts);
                SaveConvertCache(conn, "pptx", sha, "", ids, ids.Count);
                return Api.OkData(new Dictionary<string, object?>
                {
                    ["html"] = html,
                    ["pages"] = ids.Count,
                });
            }
            finally
            {
                RemoveDirQuietly(pdfTmpDir);
            }
        }
        finally
        {
            RemoveDirQuietly(tmpDir);
        }
    }

    // ---------- Helpers ----------

    private async Task<IFormCollection?> ReadFormOrNullAsync()
    {
        if (!Request.HasFormContentType) return null;
        try
        {
            return await Request.ReadFormAsync();
        }
        catch
        {
            return null;
        }
    }

    private static async Task<byte[]?> ReadFileOrNullAsync(IFormFile file)
    {
        try
        {
            await using var src = file.OpenReadStream();
            using var ms = new MemoryStream();
            await src.CopyToAsync(ms);
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private static string Sha256Hex(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    // 对齐 Go formInt：字段缺失使用默认值，存在但不是整数则 400。
    private static bool FormInt(IFormCollection form, string name, long def, out long value)
    {
        value = def;
        if (!form.TryGetValue(name, out var vals) || vals.Count == 0) return true;
        var raw = vals[0] ?? "";
        if (!long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value))
        {
            value = 0;
            return false;
        }
        return true;
    }

    private string PreviewUrl(string sha256Hex)
    {
        var scheme = Request.IsHttps ? "https" : "http";
        return $"{scheme}://{Request.Host}/api/admin/media/preview/{sha256Hex}";
    }

    private static string DataUrl(string mime, byte[] buf) =>
        $"data:{mime};base64,{Convert.ToBase64String(buf)}";

    private static string ImgTag(string src) =>
        $"<p><img src=\"{src}\" style=\"max-width:100%;display:block;margin:8px 0;\" /></p>";

    private static string GetUploadRoot()
    {
        var uploadPath = ConfigCache.GetConfigStr("upload_path", "./runtime/uploads");
        string absPath;
        try
        {
            absPath = Path.GetFullPath(uploadPath);
        }
        catch
        {
            absPath = Path.GetFullPath("./runtime/uploads");
        }
        try
        {
            Directory.CreateDirectory(absPath);
        }
        catch
        {
            // 对齐 Go ensureDir：忽略错误
        }
        return absPath;
    }

    // 对齐 Go filepath.Ext：返回最后一个点及其后的后缀（含点），无则返回空串。
    private static string GoFileExt(string path)
    {
        for (var i = path.Length - 1; i >= 0 && path[i] != '/' && path[i] != '\\'; i--)
        {
            if (path[i] == '.') return path.Substring(i);
        }
        return "";
    }

    private static (long Id, string Sha, bool Ok) SaveBytesAsMedia(MySqlConnection conn, byte[] data,
        string filename, string mimeType, long uploaderId)
    {
        var sha = Sha256Hex(data);
        var ext = GoFileExt(filename);
        if (ext.StartsWith('.')) ext = ext.Substring(1);
        ext = ext.ToLowerInvariant();

        var now = DateTime.Now;
        var relDir = Path.Combine(
            "convert",
            now.ToString("yyyy", CultureInfo.InvariantCulture),
            now.ToString("MM", CultureInfo.InvariantCulture),
            now.ToString("dd", CultureInfo.InvariantCulture));
        var uploadRoot = GetUploadRoot();
        var absDir = Path.Combine(uploadRoot, relDir);
        try
        {
            Directory.CreateDirectory(absDir);
        }
        catch
        {
            // 对齐 Go ensureDir：忽略错误
        }

        var safeName = sha.Substring(0, 16);
        if (ext != "") safeName += "." + ext;
        var absPath = Path.Combine(absDir, safeName);

        try
        {
            System.IO.File.WriteAllBytes(absPath, data);
        }
        catch
        {
            return (0, "", false);
        }

        var mf = new MediaFile
        {
            DirId = null,
            Filename = filename,
            Ext = ext,
            Mime = mimeType,
            Size = data.Length,
            Sha256 = sha,
            Width = null,
            Height = null,
            Duration = null,
            Storage = "local",
            Path = Path.Combine(relDir, safeName),
            Url = null,
            UploaderId = uploaderId,
            Remark = "convert",
            CreatedAt = PythonDateTime.UtcNowWallClock(),
            DeletedAt = null,
        };
        try
        {
            conn.Execute(
                @"INSERT INTO foadmin_media_file
                  (dir_id, filename, ext, mime, size, sha256, width, height, duration, storage, path, url, uploader_id, remark, created_at, deleted_at)
                  VALUES
                  (@DirId, @Filename, @Ext, @Mime, @Size, @Sha256, @Width, @Height, @Duration, @Storage, @Path, @Url, @UploaderId, @Remark, @CreatedAt, @DeletedAt)",
                mf);
            mf.Id = conn.ExecuteScalar<long>("SELECT LAST_INSERT_ID()");
        }
        catch
        {
            // 对齐 GORM：Create 错误被忽略
        }
        return (mf.Id, sha, true);
    }

    private static MediaConvertCache? GetConvertCache(MySqlConnection conn, string kind, string sha)
    {
        return conn.QueryFirstOrDefault<MediaConvertCache>(
            "SELECT * FROM foadmin_media_convert_cache WHERE kind = @kind AND src_sha256 = @sha ORDER BY id LIMIT 1",
            new { kind, sha });
    }

    private static void SaveConvertCache(MySqlConnection conn, string kind, string sha, string html,
        List<long> fileIDs, int pages)
    {
        var cache = GetConvertCache(conn, kind, sha);
        var isNew = cache == null;
        if (cache == null)
        {
            var now = PythonDateTime.UtcNowWallClock();
            cache = new MediaConvertCache
            {
                Kind = kind,
                SrcSha256 = sha,
                CreatedAt = now,
                UpdatedAt = now,
            };
        }
        else
        {
            // GORM 更新时自动将 UpdatedAt 设为本地当前时间（NowFunc = time.Now().Local()）
            cache.Kind = kind;
            cache.SrcSha256 = sha;
            cache.UpdatedAt = DateTime.Now;
        }
        cache.Html = html != "" ? html : null;
        if (fileIDs.Count > 0)
        {
            cache.FileIds = string.Join(",", fileIDs.Select(id => id.ToString(CultureInfo.InvariantCulture)));
        }
        else
        {
            cache.FileIds = null;
        }
        cache.Pages = pages > 0 ? pages : null;

        try
        {
            if (isNew)
            {
                conn.Execute(
                    @"INSERT INTO foadmin_media_convert_cache
                      (kind, src_sha256, html, file_ids, pages, created_at, updated_at)
                      VALUES
                      (@Kind, @SrcSha256, @Html, @FileIds, @Pages, @CreatedAt, @UpdatedAt)",
                    cache);
                cache.Id = conn.ExecuteScalar<long>("SELECT LAST_INSERT_ID()");
            }
            else
            {
                conn.Execute(
                    @"UPDATE foadmin_media_convert_cache
                      SET kind = @Kind, src_sha256 = @SrcSha256, html = @Html, file_ids = @FileIds, pages = @Pages,
                          created_at = @CreatedAt, updated_at = @UpdatedAt
                      WHERE id = @Id",
                    cache);
            }
        }
        catch
        {
            // 对齐 GORM：Save/Create 错误被忽略
        }
    }

    private string HtmlFromFileIds(MySqlConnection conn, List<long> ids, bool inline)
    {
        var parts = new List<string>();
        if (inline)
        {
            var uploadRoot = GetUploadRoot();
            foreach (var fid in ids)
            {
                var mf = conn.QueryFirstOrDefault<MediaFile>(
                    "SELECT * FROM foadmin_media_file WHERE id = @fid ORDER BY id LIMIT 1", new { fid });
                if (mf == null) continue;
                var absPath = Path.Combine(uploadRoot, mf.Path);
                byte[] data;
                try
                {
                    data = System.IO.File.ReadAllBytes(absPath);
                }
                catch
                {
                    continue;
                }
                var mime = mf.Mime ?? "image/png";
                parts.Add(ImgTag(DataUrl(mime, data)));
            }
        }
        else
        {
            foreach (var fid in ids)
            {
                var mf = conn.QueryFirstOrDefault<MediaFile>(
                    "SELECT * FROM foadmin_media_file WHERE id = @fid ORDER BY id LIMIT 1", new { fid });
                if (mf == null || mf.Sha256 == "") continue;
                parts.Add(ImgTag(PreviewUrl(mf.Sha256)));
            }
        }
        return string.Join("\n", parts);
    }

    private static List<long> ParseIds(string s)
    {
        var ids = new List<long>();
        foreach (var raw in s.Split(','))
        {
            var p = raw.Trim();
            if (long.TryParse(p, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n))
            {
                ids.Add(n);
            }
        }
        return ids;
    }

    private static string FindSoffice()
    {
        foreach (var name in new[] { "soffice", "soffice.exe", "/usr/bin/soffice", "/usr/bin/libreoffice" })
        {
            var p = LookPath(name);
            if (p != "") return p;
        }
        // Common Windows paths
        foreach (var p in new[]
        {
            @"C:\Program Files\LibreOffice\program\soffice.exe",
            @"C:\Program Files (x86)\LibreOffice\program\soffice.exe",
        })
        {
            try
            {
                if (System.IO.File.Exists(p)) return p;
            }
            catch
            {
                // ignore
            }
        }
        return "";
    }

    // 对齐 Go exec.LookPath：带路径分隔符时直接检查，否则搜索 PATH。
    private static string LookPath(string name)
    {
        if (name.IndexOfAny(new[] { '/', '\\' }) >= 0)
        {
            return IsExecutableFile(name) ? name : "";
        }
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator))
        {
            if (dir == "") continue;
            string candidate;
            try
            {
                candidate = Path.Combine(dir, name);
            }
            catch
            {
                continue;
            }
            if (IsExecutableFile(candidate)) return candidate;
        }
        return "";
    }

    private static bool IsExecutableFile(string path)
    {
        try
        {
            if (!System.IO.File.Exists(path)) return false;
            if (OperatingSystem.IsWindows()) return true;
            var mode = System.IO.File.GetUnixFileMode(path);
            return (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
        }
        catch
        {
            return false;
        }
    }

    private static string? MakeTempDir(string prefix)
    {
        try
        {
            return Directory.CreateTempSubdirectory(prefix).FullName;
        }
        catch
        {
            return null;
        }
    }

    private static void RemoveDirQuietly(string? dir)
    {
        if (string.IsNullOrEmpty(dir)) return;
        try
        {
            Directory.Delete(dir, true);
        }
        catch
        {
            // 对齐 Go os.RemoveAll：忽略错误
        }
    }

    private static bool RunCmd(string fileName, IReadOnlyList<string> args) =>
        RunCmdCapture(fileName, args, out _);

    private static bool RunCmdCapture(string fileName, IReadOnlyList<string> args, out string stderr)
    {
        stderr = "";
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var a in args)
            {
                psi.ArgumentList.Add(a);
            }
            using var p = Process.Start(psi);
            if (p == null) return false;
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            p.WaitForExit();
            outTask.GetAwaiter().GetResult();
            stderr = errTask.GetAwaiter().GetResult();
            return p.ExitCode == 0;
        }
        catch
        {
            stderr = "";
            return false;
        }
    }

    // 对齐 Go truncateRunes(s, 200)。
    private static string TruncateRunes(string s, int n)
    {
        var count = 0;
        var idx = 0;
        while (idx < s.Length && count < n)
        {
            if (char.IsHighSurrogate(s[idx]) && idx + 1 < s.Length && char.IsLowSurrogate(s[idx + 1]))
            {
                idx += 2;
            }
            else
            {
                idx++;
            }
            count++;
        }
        return idx >= s.Length ? s : s.Substring(0, idx);
    }

    private static int PageNumber(string name)
    {
        var ext = GoFileExt(name);
        var baseName = ext.Length > 0 ? name.Substring(0, name.Length - ext.Length) : name;
        var i = baseName.Length;
        while (i > 0 && baseName[i - 1] >= '0' && baseName[i - 1] <= '9') i--;
        var digits = baseName.Substring(i);
        if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var n)) return 0;
        return n;
    }

    // 对齐 Go collectRenderedPages：按文件名排序后按页号稳定升序。
    private static List<string> CollectRenderedPages(string dir)
    {
        string[] entries;
        try
        {
            entries = Directory.GetFiles(dir);
        }
        catch
        {
            return new List<string>();
        }
        var files = new List<(string Name, int Num)>();
        foreach (var full in entries)
        {
            var name = Path.GetFileName(full);
            if (!name.ToLowerInvariant().EndsWith(".png", StringComparison.Ordinal)) continue;
            files.Add((name, PageNumber(name)));
        }
        files.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return files.OrderBy(f => f.Num).Select(f => f.Name).ToList();
    }
}
