using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using DotnetServe.Data;
using DotnetServe.Json;
using DotnetServe.Models;
using DotnetServe.Security;
using DotnetServe.Utils;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.StaticFiles;
using MySqlConnector;

namespace DotnetServe.Controllers;

[Route("api/admin/media")]
public class MediaController : ControllerBase
{
    private static readonly FileExtensionContentTypeProvider ContentTypeProvider = new();

    private sealed class DirNode
    {
        [JsonPropertyName("id")] public long Id { get; set; }
        [JsonPropertyName("parent_id")] public long? ParentId { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("sort")] public int Sort { get; set; }
        [JsonPropertyName("children")] public List<DirNode> Children { get; set; } = new();
    }

    private sealed class TagPair
    {
        public long FileId { get; set; }
        public string Name { get; set; } = "";
    }

    private sealed class MediaTagRow
    {
        public long Id { get; set; }
        public string Name { get; set; } = "";
    }

    private sealed class TagCountRow
    {
        public long Id { get; set; }
        public string Name { get; set; } = "";
        public long Count { get; set; }
    }

    private sealed class MoveBody
    {
        public List<long>? FileIds;
        public long? DirId;
        public bool DirSet;
    }

    // ---------- Dirs ----------

    // GET /api/admin/media/dirs
    [HttpGet("dirs")]
    [RequirePerm("media:dir")]
    public IActionResult ListDirs()
    {
        using var conn = Db.Open();
        var dirs = conn.Query<MediaDir>("SELECT * FROM foadmin_media_dir ORDER BY sort ASC, id ASC").ToList();

        var mp = new Dictionary<long, DirNode>();
        foreach (var d in dirs)
        {
            mp[d.Id] = new DirNode
            {
                Id = d.Id,
                ParentId = d.ParentId,
                Name = d.Name,
                Sort = d.Sort,
                Children = new List<DirNode>(),
            };
        }

        var roots = new List<DirNode>();
        foreach (var d in dirs)
        {
            var node = mp[d.Id];
            if (d.ParentId != null && mp.TryGetValue(d.ParentId.Value, out var parent))
            {
                parent.Children.Add(node);
                continue;
            }
            roots.Add(node);
        }
        SortDirNodes(roots);

        return Api.OkData(new Dictionary<string, object?> { ["items"] = roots });
    }

    private static void SortDirNodes(List<DirNode> nodes)
    {
        for (var i = 0; i < nodes.Count; i++)
        {
            for (var j = i + 1; j < nodes.Count; j++)
            {
                if (nodes[i].Sort > nodes[j].Sort ||
                    (nodes[i].Sort == nodes[j].Sort && nodes[i].Id > nodes[j].Id))
                {
                    (nodes[i], nodes[j]) = (nodes[j], nodes[i]);
                }
            }
        }
        foreach (var n in nodes)
        {
            SortDirNodes(n.Children);
        }
    }

    // POST /api/admin/media/dirs
    [HttpPost("dirs")]
    [RequirePerm("media:dir")]
    public IActionResult CreateDir()
    {
        using var body = JsonBody.Read(HttpContext);
        body.TryGetString("name", out var name);
        body.TryGetInt64("parent_id", out var parentId);
        body.TryGetInt("sort", out var sort);

        var dir = new MediaDir
        {
            Name = name ?? "",
            ParentId = parentId,
            Sort = sort ?? 0,
        };
        using var conn = Db.Open();
        try
        {
            conn.Execute(
                "INSERT INTO foadmin_media_dir (name, parent_id, sort) VALUES (@Name, @ParentId, @Sort)",
                dir);
            dir.Id = conn.ExecuteScalar<long>("SELECT LAST_INSERT_ID()");
        }
        catch
        {
            // 对齐 GORM：Create 错误被忽略
        }
        return Api.OkId(dir.Id);
    }

    // PUT /api/admin/media/dirs/{id}
    [HttpPut("dirs/{id}")]
    [RequirePerm("media:dir")]
    public IActionResult UpdateDir([FromRoute] string id)
    {
        ParseInt64OrZero(id, out var dirId);
        using var body = JsonBody.Read(HttpContext);
        var hasName = body.TryGetString("name", out var name);
        var hasParent = body.TryGetInt64("parent_id", out var parentId);
        var hasSort = body.TryGetInt("sort", out var sort);

        using var conn = Db.Open();
        var dir = conn.QueryFirstOrDefault<MediaDir>(
            "SELECT * FROM foadmin_media_dir WHERE id = @id ORDER BY id LIMIT 1", new { id = dirId });
        if (dir == null) return Api.NotFound("目录不存在");

        var sets = new List<string>();
        var p = new DynamicParameters();
        if (hasName) { sets.Add("name = @name"); p.Add("name", name); }
        if (hasParent) { sets.Add("parent_id = @parent_id"); p.Add("parent_id", parentId); }
        if (hasSort) { sets.Add("sort = @sort"); p.Add("sort", sort); }
        if (sets.Count > 0)
        {
            p.Add("id", dirId);
            try
            {
                conn.Execute($"UPDATE foadmin_media_dir SET {string.Join(", ", sets)} WHERE id = @id", p);
            }
            catch
            {
                // 对齐 GORM：Updates 错误被忽略
            }
        }
        return Api.Ok();
    }

    // DELETE /api/admin/media/dirs/{id}
    [HttpDelete("dirs/{id}")]
    [RequirePerm("media:dir")]
    public IActionResult DeleteDir([FromRoute] string id)
    {
        ParseInt64OrZero(id, out var dirId);
        using var conn = Db.Open();

        var count = conn.ExecuteScalar<long>(
            "SELECT COUNT(*) FROM foadmin_media_dir WHERE parent_id = @id", new { id = dirId });
        if (count > 0) return Api.BadRequest("请先删除子目录");

        count = conn.ExecuteScalar<long>(
            "SELECT COUNT(*) FROM foadmin_media_file WHERE dir_id = @id AND deleted_at IS NULL", new { id = dirId });
        if (count > 0) return Api.BadRequest("目录下存在文件");

        var dir = conn.QueryFirstOrDefault<MediaDir>(
            "SELECT * FROM foadmin_media_dir WHERE id = @id ORDER BY id LIMIT 1", new { id = dirId });
        if (dir == null) return Api.NotFound("目录不存在");

        try
        {
            conn.Execute("DELETE FROM foadmin_media_dir WHERE id = @id", new { id = dirId });
        }
        catch
        {
            // 对齐 GORM：Delete 错误被忽略
        }
        return Api.Ok();
    }

    // ---------- Tags ----------

    // GET /api/admin/media/tags
    [HttpGet("tags")]
    [RequirePerm("media:view")]
    public IActionResult ListTags()
    {
        using var conn = Db.Open();
        var rows = conn.Query<TagCountRow>(
            @"SELECT foadmin_media_tag.id, foadmin_media_tag.name, COUNT(foadmin_rel_media_file_tag.file_id) as count
              FROM foadmin_media_tag
              LEFT JOIN foadmin_rel_media_file_tag ON foadmin_rel_media_file_tag.tag_id = foadmin_media_tag.id
              GROUP BY foadmin_media_tag.id
              ORDER BY foadmin_media_tag.name ASC").ToList();
        var items = new List<Dictionary<string, object?>>(rows.Count);
        foreach (var r in rows)
        {
            items.Add(new Dictionary<string, object?>
            {
                ["id"] = r.Id,
                ["name"] = r.Name,
                ["count"] = r.Count,
            });
        }
        return Api.OkData(new Dictionary<string, object?> { ["items"] = items });
    }

    // POST /api/admin/media/tags
    [HttpPost("tags")]
    [RequirePerm("media:upload")]
    public async Task<IActionResult> CreateTag()
    {
        var name = "";
        if (Request.HasFormContentType)
        {
            try
            {
                var form = await Request.ReadFormAsync();
                name = FormValue(form, "name");
            }
            catch
            {
                name = "";
            }
        }
        if (name == "")
        {
            string text;
            try
            {
                using var reader = new StreamReader(Request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
                text = await reader.ReadToEndAsync();
            }
            catch
            {
                text = "";
            }
            if (TryParseJsonStringMap(text, out var map) && map.TryGetValue("name", out var jsonName))
            {
                name = jsonName;
            }
        }
        name = name.Trim();
        if (name == "") return Api.BadRequest("标签名不能为空");

        using var conn = Db.Open();
        var exists = conn.QueryFirstOrDefault<MediaTagRow>(
            "SELECT * FROM foadmin_media_tag WHERE name = @name ORDER BY id LIMIT 1", new { name });
        if (exists != null) return Api.BadRequest("标签已存在");

        var tag = new MediaTagRow { Name = name };
        try
        {
            conn.Execute("INSERT INTO foadmin_media_tag (name) VALUES (@Name)", tag);
            tag.Id = conn.ExecuteScalar<long>("SELECT LAST_INSERT_ID()");
        }
        catch
        {
            // 对齐 GORM：Create 错误被忽略
        }
        return Api.OkData(new Dictionary<string, object?>
        {
            ["id"] = tag.Id,
            ["name"] = tag.Name,
        });
    }

    private static bool TryParseJsonStringMap(string text, out Dictionary<string, string> map)
    {
        map = new Dictionary<string, string>();
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(text);
        }
        catch
        {
            return false;
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Null) return true;
            if (root.ValueKind != JsonValueKind.Object) return false;
            foreach (var prop in root.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.String)
                {
                    map[prop.Name] = prop.Value.GetString() ?? "";
                }
                else if (prop.Value.ValueKind == JsonValueKind.Null)
                {
                    map[prop.Name] = "";
                }
                else
                {
                    return false;
                }
            }
            return true;
        }
    }

    // DELETE /api/admin/media/tags/{tid}
    [HttpDelete("tags/{tid}")]
    [RequirePerm("media:upload")]
    public IActionResult DeleteTag([FromRoute] string tid)
    {
        ParseInt64OrZero(tid, out var tagId);
        using var conn = Db.Open();
        var tag = conn.QueryFirstOrDefault<MediaTagRow>(
            "SELECT * FROM foadmin_media_tag WHERE id = @tagId ORDER BY id LIMIT 1", new { tagId });
        if (tag == null) return Api.NotFound("标签不存在");

        var count = conn.ExecuteScalar<long>(
            "SELECT COUNT(*) FROM foadmin_rel_media_file_tag WHERE tag_id = @tagId", new { tagId });
        if (count > 0)
        {
            return Api.BadRequest($"标签正在被 {count} 个文件使用，无法删除");
        }
        try
        {
            conn.Execute("DELETE FROM foadmin_media_tag WHERE id = @tagId", new { tagId });
        }
        catch
        {
            // 对齐 GORM：Delete 错误被忽略
        }
        return Api.Ok();
    }

    // PUT /api/admin/media/{fid}/tags
    [HttpPut("{fid}/tags")]
    [RequirePerm("media:upload")]
    public IActionResult SetFileTags([FromRoute] string fid)
    {
        ParseInt64OrZero(fid, out var fileId);
        using var body = JsonBody.Read(HttpContext);
        var tags = new List<string>();
        if (body.TryGetRaw("tags", out var tagsEl) && tagsEl.ValueKind != JsonValueKind.Null)
        {
            if (tagsEl.ValueKind != JsonValueKind.Array) throw JsonBody.BindError();
            foreach (var item in tagsEl.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String) tags.Add(item.GetString() ?? "");
                else if (item.ValueKind == JsonValueKind.Null) tags.Add("");
                else throw JsonBody.BindError();
            }
        }

        using var conn = Db.Open();
        var f = conn.QueryFirstOrDefault<MediaFile>(
            "SELECT * FROM foadmin_media_file WHERE id = @fileId ORDER BY id LIMIT 1", new { fileId });
        if (f == null) return Api.NotFound("文件不存在");

        var names = new List<string>();
        foreach (var t in tags)
        {
            var trimmed = t.Trim();
            if (trimmed != "") names.Add(trimmed);
        }

        // 清除旧关联
        try
        {
            conn.Execute("DELETE FROM foadmin_rel_media_file_tag WHERE file_id = @fileId", new { fileId });
        }
        catch
        {
            // 对齐 GORM
        }

        // 查询已存在标签
        var existingMap = new Dictionary<string, long>();
        if (names.Count > 0)
        {
            var existingTags = conn.Query<MediaTagRow>(
                "SELECT * FROM foadmin_media_tag WHERE name IN @names", new { names });
            foreach (var t in existingTags)
            {
                existingMap[t.Name] = t.Id;
            }
        }

        // 创建新标签
        var newTagIds = new Dictionary<string, long>();
        foreach (var name in names)
        {
            if (!existingMap.ContainsKey(name))
            {
                long newId = 0;
                try
                {
                    conn.Execute("INSERT INTO foadmin_media_tag (name) VALUES (@name)", new { name });
                    newId = conn.ExecuteScalar<long>("SELECT LAST_INSERT_ID()");
                }
                catch
                {
                    newId = 0;
                }
                newTagIds[name] = newId;
            }
        }

        // 创建关联
        var tagIds = new List<long>();
        foreach (var name in names)
        {
            existingMap.TryGetValue(name, out var tid);
            if (tid == 0)
            {
                newTagIds.TryGetValue(name, out tid);
            }
            if (tid != 0)
            {
                try
                {
                    conn.Execute(
                        "INSERT INTO foadmin_rel_media_file_tag (file_id, tag_id) VALUES (@fileId, @tid)",
                        new { fileId, tid });
                }
                catch
                {
                    // 对齐 GORM：Create 错误被忽略
                }
                tagIds.Add(tid);
            }
        }

        RecordMediaAudit(conn, fileId, "set_tags", CurrentUid(), ClientIp(), UserAgent());
        return Api.OkData(new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["tag_ids"] = tagIds,
        });
    }

    // ---------- Upload ----------

    // POST /api/admin/media/upload
    [HttpPost("upload")]
    [RequirePerm("media:upload")]
    public async Task<IActionResult> UploadFile()
    {
        var maxSizeMB = ConfigCache.GetConfigInt("upload_max_size", 10);
        var allowedExtStr = ConfigCache.GetConfigStr("upload_allowed_exts", "jpg,jpeg,png,gif,pdf,doc,docx,xls,xlsx,zip");
        var uploadStorage = ConfigCache.GetConfigStr("upload_storage", "local");

        var allowedExts = new HashSet<string>();
        foreach (var raw in allowedExtStr.Split(','))
        {
            var e = raw.Trim().ToLowerInvariant();
            if (e != "") allowedExts.Add(e);
        }

        IFormCollection? form = null;
        if (Request.HasFormContentType)
        {
            try
            {
                form = await Request.ReadFormAsync();
            }
            catch
            {
                form = null;
            }
        }
        var file = form?.Files.GetFile("file");
        if (form == null || file == null) return Api.BadRequest("请选择文件");

        Stream src;
        try
        {
            src = file.OpenReadStream();
        }
        catch
        {
            return Api.BadRequest("无法读取文件");
        }
        byte[] buf;
        try
        {
            using (src)
            using (var ms = new MemoryStream())
            {
                await src.CopyToAsync(ms);
                buf = ms.ToArray();
            }
        }
        catch
        {
            return Api.BadRequest("空文件");
        }
        if (buf.Length == 0) return Api.BadRequest("空文件");

        var filename = GoBaseName(file.FileName ?? "");
        var dotIdx = filename.LastIndexOf('.');
        var extRaw = dotIdx >= 0 ? filename.Substring(dotIdx) : "";
        var ext = extRaw.Length > 0 ? extRaw.Substring(1).ToLowerInvariant() : "";
        var mime = file.ContentType ?? "";
        var size = (long)buf.Length;

        if (size > (long)maxSizeMB * 1024 * 1024)
        {
            return Api.BadRequest($"文件大小超过限制（最大{maxSizeMB}MB）");
        }
        if (allowedExts.Count > 0 && ext != "" && !allowedExts.Contains(ext))
        {
            return Api.BadRequest($"不支持的文件类型，允许的后缀：{allowedExtStr}");
        }

        var sha256Hex = Convert.ToHexString(SHA256.HashData(buf)).ToLowerInvariant();

        using var conn = Db.Open();
        var uid = CurrentUid();
        var ip = ClientIp();
        var ua = UserAgent();

        // 已软删除的相同文件 → 恢复
        var existingFile = conn.QueryFirstOrDefault<MediaFile>(
            @"SELECT * FROM foadmin_media_file
              WHERE sha256 = @sha256Hex AND size = @size AND deleted_at IS NOT NULL
              ORDER BY id LIMIT 1",
            new { sha256Hex, size });
        if (existingFile != null)
        {
            var remarkVal = StrPtr(FormValue(form, "remark"));
            try
            {
                conn.Execute(
                    "UPDATE foadmin_media_file SET deleted_at = NULL, uploader_id = @uid, remark = @remark WHERE id = @id",
                    new { uid, remark = remarkVal, id = existingFile.Id });
            }
            catch
            {
                // 对齐 GORM：Save 错误被忽略
            }
            RecordMediaAudit(conn, existingFile.Id, "restore", uid, ip, ua);
            return Api.OkData(new Dictionary<string, object?>
            {
                ["id"] = existingFile.Id,
                ["sha256"] = existingFile.Sha256,
            });
        }

        // 保存到磁盘
        var uploadRoot = GetUploadRoot();
        var now = DateTime.Now;
        var relDir = Path.Combine(
            "media",
            now.ToString("yyyy", CultureInfo.InvariantCulture),
            now.ToString("MM", CultureInfo.InvariantCulture),
            now.ToString("dd", CultureInfo.InvariantCulture));
        var absDir = Path.Combine(uploadRoot, relDir);
        try
        {
            Directory.CreateDirectory(absDir);
        }
        catch
        {
            // 对齐 Go ensureDir：忽略错误
        }
        var safeName = sha256Hex.Substring(0, 16) + (ext != "" ? "." + ext : "");
        var absPath = Path.Combine(absDir, safeName);
        try
        {
            System.IO.File.WriteAllBytes(absPath, buf);
        }
        catch (Exception ex)
        {
            return Api.BadRequest("保存文件失败: " + ex.Message);
        }

        // 图片宽高
        int? width = null;
        int? height = null;
        if (mime.StartsWith("image/", StringComparison.Ordinal))
        {
            var dims = GetImageDimensions(absPath);
            if (dims != null)
            {
                width = dims.Value.W;
                height = dims.Value.H;
            }
        }

        long? dirId = null;
        var dirIdRaw = FormValue(form, "dir_id");
        if (dirIdRaw != "" && TryParseInt64(dirIdRaw, out var parsedDirId))
        {
            dirId = parsedDirId;
        }

        var mf = new MediaFile
        {
            DirId = dirId,
            Filename = filename,
            Ext = ext,
            Mime = mime,
            Size = size,
            Sha256 = sha256Hex,
            Width = width,
            Height = height,
            Duration = null,
            Storage = uploadStorage,
            Path = Path.Combine(relDir, safeName),
            Url = null,
            UploaderId = uid,
            Remark = StrPtr(FormValue(form, "remark")),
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

        // 标签
        var tagsRaw = FormValue(form, "tags");
        if (tagsRaw != "")
        {
            foreach (var rawTag in tagsRaw.Split(','))
            {
                var tagName = rawTag.Trim();
                if (tagName == "") continue;
                long tagId = 0;
                try
                {
                    var tag = conn.QueryFirstOrDefault<MediaTagRow>(
                        "SELECT * FROM foadmin_media_tag WHERE name = @tagName ORDER BY id LIMIT 1",
                        new { tagName });
                    if (tag != null)
                    {
                        tagId = tag.Id;
                    }
                    else
                    {
                        try
                        {
                            conn.Execute("INSERT INTO foadmin_media_tag (name) VALUES (@tagName)", new { tagName });
                            tagId = conn.ExecuteScalar<long>("SELECT LAST_INSERT_ID()");
                        }
                        catch
                        {
                            tagId = 0;
                        }
                    }
                }
                catch
                {
                    tagId = 0;
                }
                try
                {
                    conn.Execute(
                        "INSERT INTO foadmin_rel_media_file_tag (file_id, tag_id) VALUES (@fileId, @tagId)",
                        new { fileId = mf.Id, tagId });
                }
                catch
                {
                    // 对齐 GORM：Create 错误被忽略
                }
            }
        }

        RecordMediaAudit(conn, mf.Id, "upload", uid, ip, ua);
        return Api.OkData(new Dictionary<string, object?>
        {
            ["id"] = mf.Id,
            ["sha256"] = mf.Sha256,
        });
    }

    // ---------- List Files ----------

    // GET /api/admin/media/list
    [HttpGet("list")]
    [RequirePerm("media:view")]
    public IActionResult ListFiles()
    {
        var joins = new List<string>();
        var where = new List<string>();
        var p = new DynamicParameters();

        var kw = Query("kw");
        if (kw != "")
        {
            where.Add("filename LIKE @kw");
            p.Add("kw", "%" + kw + "%");
        }
        var dirId = Query("dir_id");
        if (dirId != "")
        {
            where.Add("dir_id = @dir_id");
            p.Add("dir_id", dirId);
        }
        if (DefaultQuery("with_deleted", "0") == "0")
        {
            where.Add("deleted_at IS NULL");
        }

        var tag = Query("tag");
        var tagId = Query("tag_id");
        var tagsRaw = Query("tags");
        if (tag != "" || tagId != "" || tagsRaw.Trim() != "")
        {
            joins.Add("JOIN foadmin_rel_media_file_tag ON foadmin_rel_media_file_tag.file_id = foadmin_media_file.id");
            joins.Add("JOIN foadmin_media_tag ON foadmin_media_tag.id = foadmin_rel_media_file_tag.tag_id");
            if (tag != "")
            {
                where.Add("foadmin_media_tag.name = @tag");
                p.Add("tag", tag);
            }
            if (tagId != "")
            {
                where.Add("foadmin_media_tag.id = @tag_id");
                p.Add("tag_id", tagId);
            }
            if (tagsRaw.Trim() != "")
            {
                var cleanNames = new List<string>();
                foreach (var n in tagsRaw.Split(','))
                {
                    var trimmed = n.Trim();
                    if (trimmed != "") cleanNames.Add(trimmed);
                }
                if (cleanNames.Count > 0)
                {
                    where.Add("foadmin_media_tag.name IN @names");
                    p.Add("names", cleanNames);
                }
            }
        }

        var page = Atoi(DefaultQuery("page", "1"));
        var size = Atoi(DefaultQuery("size", "20"));
        var joinSql = joins.Count > 0 ? " " + string.Join(" ", joins) : "";
        var whereSql = where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "";

        using var conn = Db.Open();
        var total = conn.ExecuteScalar<long>(
            "SELECT COUNT(*) FROM foadmin_media_file" + joinSql + whereSql, p);

        var sql = "SELECT foadmin_media_file.* FROM foadmin_media_file" + joinSql + whereSql +
                  " ORDER BY foadmin_media_file.id DESC";
        var offset = (long)(page - 1) * size;
        if (size >= 0)
        {
            sql += " LIMIT @limit";
            p.Add("limit", size);
        }
        if (offset > 0)
        {
            sql += " OFFSET @offset";
            p.Add("offset", offset);
        }
        var rows = conn.Query<MediaFile>(sql, p).ToList();

        // 批量查询标签
        var fileIds = new List<long>(rows.Count);
        foreach (var r in rows) fileIds.Add(r.Id);
        var tagMap = new Dictionary<long, List<string>>();
        if (fileIds.Count > 0)
        {
            var pairs = conn.Query<TagPair>(
                @"SELECT foadmin_rel_media_file_tag.file_id, foadmin_media_tag.name
                  FROM foadmin_rel_media_file_tag
                  JOIN foadmin_media_tag ON foadmin_media_tag.id = foadmin_rel_media_file_tag.tag_id
                  WHERE foadmin_rel_media_file_tag.file_id IN @fileIds",
                new { fileIds });
            foreach (var pair in pairs)
            {
                if (!tagMap.TryGetValue(pair.FileId, out var list))
                {
                    list = new List<string>();
                    tagMap[pair.FileId] = list;
                }
                list.Add(pair.Name);
            }
        }

        var items = new List<Dictionary<string, object?>>(rows.Count);
        foreach (var r in rows)
        {
            var tagList = tagMap.TryGetValue(r.Id, out var tl) ? tl : new List<string>();
            items.Add(new Dictionary<string, object?>
            {
                ["id"] = r.Id,
                ["sha256"] = r.Sha256,
                ["filename"] = r.Filename,
                ["mime"] = r.Mime,
                ["size"] = r.Size,
                ["ext"] = r.Ext,
                ["dir_id"] = r.DirId,
                ["path"] = r.Path,
                ["url"] = r.Url,
                ["uploader_id"] = r.UploaderId,
                ["created_at"] = r.CreatedAt,
                ["width"] = r.Width,
                ["height"] = r.Height,
                ["deleted_at"] = r.DeletedAt,
                ["tags"] = tagList,
            });
        }
        return Api.OkData(new Dictionary<string, object?>
        {
            ["items"] = items,
            ["total"] = total,
        });
    }

    // ---------- File Operations ----------

    // DELETE /api/admin/media/{fid}
    [HttpDelete("{fid}")]
    [RequirePerm("media:delete")]
    public IActionResult SoftDeleteFile([FromRoute] string fid)
    {
        ParseInt64OrZero(fid, out var fileId);
        using var conn = Db.Open();
        var f = conn.QueryFirstOrDefault<MediaFile>(
            "SELECT * FROM foadmin_media_file WHERE id = @fileId ORDER BY id LIMIT 1", new { fileId });
        if (f == null) return Api.NotFound("文件不存在");
        if (f.DeletedAt != null) return Api.Ok();

        var now = PythonDateTime.UtcNowWallClock();
        try
        {
            conn.Execute("UPDATE foadmin_media_file SET deleted_at = @now WHERE id = @fileId", new { now, fileId });
        }
        catch
        {
            // 对齐 GORM：Update 错误被忽略
        }
        RecordMediaAudit(conn, fileId, "soft_delete", CurrentUid(), ClientIp(), UserAgent());
        return Api.Ok();
    }

    // DELETE /api/admin/media/{fid}/permanent
    [HttpDelete("{fid}/permanent")]
    [RequirePerm("media:delete")]
    public IActionResult HardDeleteFile([FromRoute] string fid)
    {
        ParseInt64OrZero(fid, out var fileId);
        using var conn = Db.Open();
        var f = conn.QueryFirstOrDefault<MediaFile>(
            "SELECT * FROM foadmin_media_file WHERE id = @fileId ORDER BY id LIMIT 1", new { fileId });
        if (f == null) return Api.NotFound("文件不存在");

        var uid = CurrentUid();
        var ip = ClientIp();
        var ua = UserAgent();

        if (f.Storage == "local" && f.Path != "")
        {
            var uploadRoot = GetUploadRoot();
            var absPath = Path.Combine(uploadRoot, f.Path);
            if (System.IO.File.Exists(absPath))
            {
                try
                {
                    System.IO.File.Delete(absPath);
                }
                catch
                {
                    // 对齐 Go os.Remove：忽略错误
                }
                RecordMediaAudit(conn, fileId, "delete_physical", uid, ip, ua);
            }
        }

        try
        {
            conn.Execute("DELETE FROM foadmin_rel_media_file_tag WHERE file_id = @fileId", new { fileId });
        }
        catch
        {
            // 对齐 GORM
        }
        try
        {
            conn.Execute("DELETE FROM foadmin_media_file WHERE id = @fileId", new { fileId });
        }
        catch
        {
            // 对齐 GORM
        }
        RecordMediaAudit(conn, fileId, "hard_delete", uid, ip, ua);
        return Api.Ok();
    }

    // PUT /api/admin/media/{fid}/restore
    [HttpPut("{fid}/restore")]
    [RequirePerm("media:delete")]
    public IActionResult RestoreFile([FromRoute] string fid)
    {
        ParseInt64OrZero(fid, out var fileId);
        using var conn = Db.Open();
        var f = conn.QueryFirstOrDefault<MediaFile>(
            "SELECT * FROM foadmin_media_file WHERE id = @fileId ORDER BY id LIMIT 1", new { fileId });
        if (f == null) return Api.NotFound("文件不存在");

        if (f.Storage == "local" && f.Path != "")
        {
            var uploadRoot = GetUploadRoot();
            var absPath = Path.Combine(uploadRoot, f.Path);
            if (!System.IO.File.Exists(absPath))
            {
                return Api.BadRequest("物理文件已被删除，无法恢复");
            }
        }

        try
        {
            conn.Execute("UPDATE foadmin_media_file SET deleted_at = NULL WHERE id = @fileId", new { fileId });
        }
        catch
        {
            // 对齐 GORM：Save 错误被忽略
        }
        RecordMediaAudit(conn, fileId, "restore", CurrentUid(), ClientIp(), UserAgent());
        return Api.Ok();
    }

    // PUT /api/admin/media/{fid}/rename
    [HttpPut("{fid}/rename")]
    [RequirePerm("media:rename")]
    public IActionResult RenameFile([FromRoute] string fid)
    {
        ParseInt64OrZero(fid, out var fileId);
        using var body = JsonBody.Read(HttpContext);
        body.TryGetString("name", out var name);
        var newName = name ?? "";

        using var conn = Db.Open();
        var f = conn.QueryFirstOrDefault<MediaFile>(
            "SELECT * FROM foadmin_media_file WHERE id = @fileId ORDER BY id LIMIT 1", new { fileId });
        if (f == null) return Api.NotFound("文件不存在");

        try
        {
            conn.Execute("UPDATE foadmin_media_file SET filename = @newName WHERE id = @fileId", new { newName, fileId });
        }
        catch
        {
            // 对齐 GORM：Save 错误被忽略
        }
        RecordMediaAudit(conn, fileId, "rename", CurrentUid(), ClientIp(), UserAgent());
        return Api.Ok();
    }

    // ---------- Batch Operations ----------

    // POST /api/admin/media/batch/soft-delete
    [HttpPost("batch/soft-delete")]
    [RequirePerm("media:delete")]
    public IActionResult BatchSoftDelete()
    {
        var fileIds = BindFileIDs();
        if (fileIds.Count == 0) return Api.BadRequest("文件ID列表不能为空");

        using var conn = Db.Open();
        var files = conn.Query<MediaFile>(
            "SELECT * FROM foadmin_media_file WHERE id IN @ids", new { ids = fileIds }).ToList();
        if (files.Count == 0) return Api.NotFound("文件不存在");

        var uid = CurrentUid();
        var ip = ClientIp();
        var ua = UserAgent();
        var now = PythonDateTime.UtcNowWallClock();
        foreach (var f in files)
        {
            if (f.DeletedAt == null)
            {
                try
                {
                    conn.Execute("UPDATE foadmin_media_file SET deleted_at = @now WHERE id = @id",
                        new { now, id = f.Id });
                }
                catch
                {
                    // 对齐 GORM：Save 错误被忽略
                }
                RecordMediaAudit(conn, f.Id, "soft_delete", uid, ip, ua);
            }
        }
        return Api.OkData(new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["count"] = files.Count,
        });
    }

    // POST /api/admin/media/batch/hard-delete
    [HttpPost("batch/hard-delete")]
    [RequirePerm("media:delete")]
    public IActionResult BatchHardDelete()
    {
        var fileIds = BindFileIDs();
        if (fileIds.Count == 0) return Api.BadRequest("文件ID列表不能为空");

        using var conn = Db.Open();
        var files = conn.Query<MediaFile>(
            "SELECT * FROM foadmin_media_file WHERE id IN @ids", new { ids = fileIds }).ToList();
        if (files.Count == 0) return Api.NotFound("文件不存在");

        var uploadRoot = GetUploadRoot();
        var uid = CurrentUid();
        var ip = ClientIp();
        var ua = UserAgent();
        var deletedCount = 0;
        foreach (var f in files)
        {
            if (f.Storage == "local" && f.Path != "")
            {
                var absPath = Path.Combine(uploadRoot, f.Path);
                try
                {
                    System.IO.File.Delete(absPath);
                }
                catch
                {
                    // 对齐 Go os.Remove：忽略错误
                }
            }
            try
            {
                conn.Execute("DELETE FROM foadmin_rel_media_file_tag WHERE file_id = @id", new { id = f.Id });
            }
            catch
            {
                // 对齐 GORM
            }
            try
            {
                conn.Execute("DELETE FROM foadmin_media_file WHERE id = @id", new { id = f.Id });
            }
            catch
            {
                // 对齐 GORM
            }
            RecordMediaAudit(conn, f.Id, "hard_delete", uid, ip, ua);
            deletedCount++;
        }
        return Api.OkData(new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["count"] = deletedCount,
        });
    }

    // POST /api/admin/media/batch/restore
    [HttpPost("batch/restore")]
    [RequirePerm("media:delete")]
    public IActionResult BatchRestore()
    {
        var fileIds = BindFileIDs();
        if (fileIds.Count == 0) return Api.BadRequest("文件ID列表不能为空");

        using var conn = Db.Open();
        var files = conn.Query<MediaFile>(
            "SELECT * FROM foadmin_media_file WHERE id IN @ids", new { ids = fileIds }).ToList();
        if (files.Count == 0) return Api.NotFound("文件不存在");

        var uploadRoot = GetUploadRoot();
        var uid = CurrentUid();
        var ip = ClientIp();
        var ua = UserAgent();
        var restoredCount = 0;
        foreach (var f in files)
        {
            if (f.Storage == "local" && f.Path != "")
            {
                var absPath = Path.Combine(uploadRoot, f.Path);
                if (!System.IO.File.Exists(absPath)) continue;
            }
            try
            {
                conn.Execute("UPDATE foadmin_media_file SET deleted_at = NULL WHERE id = @id", new { id = f.Id });
            }
            catch
            {
                // 对齐 GORM：Save 错误被忽略
            }
            RecordMediaAudit(conn, f.Id, "restore", uid, ip, ua);
            restoredCount++;
        }
        return Api.OkData(new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["count"] = restoredCount,
        });
    }

    // POST /api/admin/media/batch/move
    [HttpPost("batch/move")]
    [RequirePerm("media:upload")]
    public IActionResult BatchMove()
    {
        var mb = BindMoveBody();
        var dirId = mb.DirId;
        if (!mb.DirSet)
        {
            var q = Query("dir_id");
            if (q != "")
            {
                if (!TryParseInt64(q, out var parsedDir))
                {
                    return Api.BadRequest("请求参数错误");
                }
                dirId = parsedDir;
            }
        }
        if (mb.FileIds == null || mb.FileIds.Count == 0) return Api.BadRequest("文件ID列表不能为空");

        using var conn = Db.Open();
        if (dirId != null)
        {
            var dir = conn.QueryFirstOrDefault<MediaDir>(
                "SELECT * FROM foadmin_media_dir WHERE id = @id ORDER BY id LIMIT 1", new { id = dirId.Value });
            if (dir == null) return Api.NotFound("目录不存在");
        }

        var files = conn.Query<MediaFile>(
            "SELECT * FROM foadmin_media_file WHERE id IN @ids", new { ids = mb.FileIds }).ToList();
        if (files.Count == 0) return Api.NotFound("文件不存在");

        var uid = CurrentUid();
        var ip = ClientIp();
        var ua = UserAgent();
        foreach (var f in files)
        {
            try
            {
                conn.Execute("UPDATE foadmin_media_file SET dir_id = @dirId WHERE id = @id",
                    new { dirId, id = f.Id });
            }
            catch
            {
                // 对齐 GORM：Save 错误被忽略
            }
            RecordMediaAudit(conn, f.Id, "move", uid, ip, ua);
        }
        return Api.OkData(new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["count"] = files.Count,
        });
    }

    // ---------- Download & Preview ----------

    // GET /api/admin/media/download/{sha256}
    [HttpGet("download/{sha256}")]
    public IActionResult DownloadFile([FromRoute] string sha256)
    {
        using var conn = Db.Open();
        var f = conn.QueryFirstOrDefault<MediaFile>(
            "SELECT * FROM foadmin_media_file WHERE sha256 = @sha256 AND deleted_at IS NULL ORDER BY id LIMIT 1",
            new { sha256 });
        if (f == null) return Api.NotFound("文件不存在或已删除");

        var uploadRoot = GetUploadRoot();
        var absPath = Path.Combine(uploadRoot, f.Path);
        if (!System.IO.File.Exists(absPath)) return Api.NotFound("物理文件不存在");

        var mime = f.Mime ?? "application/octet-stream";
        if (mime == "") mime = GuessContentType(absPath);

        Response.Headers["Content-Disposition"] = ContentDisposition("attachment", f.Filename);
        Response.Headers["Content-Type"] = mime;
        Response.Headers["Cache-Control"] = "public, max-age=3600";
        return new PhysicalFileResult(absPath, mime) { EnableRangeProcessing = true };
    }

    // GET /api/admin/media/preview/{sha256}
    [HttpGet("preview/{sha256}")]
    public async Task<IActionResult> PreviewFile([FromRoute] string sha256)
    {
        using var conn = Db.Open();
        var f = conn.QueryFirstOrDefault<MediaFile>(
            "SELECT * FROM foadmin_media_file WHERE sha256 = @sha256 AND deleted_at IS NULL ORDER BY id LIMIT 1",
            new { sha256 });
        if (f == null) return Api.NotFound("文件不存在或已删除");

        var uploadRoot = GetUploadRoot();
        var absPath = Path.Combine(uploadRoot, f.Path);
        if (!System.IO.File.Exists(absPath)) return Api.NotFound("物理文件不存在");

        var fi = new FileInfo(absPath);
        var fileSize = fi.Length;
        var lastModified = fi.LastWriteTimeUtc;
        var shaPrefix = sha256.Substring(0, Math.Min(16, sha256.Length));
        var etag = "W/\"" + shaPrefix + "-" + fileSize + "\"";
        var lastModStr = lastModified.ToString("r", CultureInfo.InvariantCulture);
        var mime = f.Mime ?? "application/octet-stream";

        // 缓存校验
        if (Header("If-None-Match") == etag)
        {
            Response.Headers["ETag"] = etag;
            Response.Headers["Last-Modified"] = lastModStr;
            Response.Headers["Cache-Control"] = "public, max-age=31536000, immutable";
            Response.StatusCode = StatusCodes.Status304NotModified;
            return new EmptyResult();
        }
        if (Header("If-Modified-Since") == lastModStr)
        {
            Response.Headers["ETag"] = etag;
            Response.Headers["Last-Modified"] = lastModStr;
            Response.Headers["Cache-Control"] = "public, max-age=31536000, immutable";
            Response.StatusCode = StatusCodes.Status304NotModified;
            return new EmptyResult();
        }

        Response.Headers["Accept-Ranges"] = "bytes";
        Response.Headers["ETag"] = etag;
        Response.Headers["Last-Modified"] = lastModStr;
        Response.Headers["Cache-Control"] = "public, max-age=31536000, immutable";
        Response.Headers["Content-Disposition"] = ContentDisposition("inline", f.Filename);

        var rangeHeader = Header("Range");
        if (rangeHeader.StartsWith("bytes=", StringComparison.Ordinal))
        {
            var rangeVal = rangeHeader.Substring("bytes=".Length);
            var parts = SplitN(rangeVal, '-', 2);
            long start = 0;
            var end = fileSize - 1;
            if (parts[0] != "")
            {
                start = ParseInt64OrZero(parts[0]);
            }
            if (parts.Length > 1 && parts[1] != "")
            {
                end = ParseInt64OrZero(parts[1]);
            }
            if (end >= fileSize) end = fileSize - 1;
            if (start > end)
            {
                return Api.Error(416, "Range 无效");
            }

            var contentLength = end - start + 1;
            Response.Headers["Content-Range"] = $"bytes {start}-{end}/{fileSize}";
            Response.Headers["Content-Length"] = contentLength.ToString(CultureInfo.InvariantCulture);

            FileStream fs;
            try
            {
                fs = new FileStream(absPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            }
            catch
            {
                return Api.NotFound("无法读取文件");
            }
            using (fs)
            {
                try
                {
                    fs.Seek(start, SeekOrigin.Begin);
                }
                catch
                {
                    // 对齐 Go：Seek 错误忽略
                }
                Response.StatusCode = StatusCodes.Status206PartialContent;
                Response.ContentType = mime;
                Response.ContentLength = contentLength;
                var buffer = new byte[64 * 1024];
                var remaining = contentLength;
                while (remaining > 0)
                {
                    var toRead = (int)Math.Min(buffer.Length, remaining);
                    int n;
                    try
                    {
                        n = await fs.ReadAsync(buffer.AsMemory(0, toRead));
                    }
                    catch
                    {
                        break;
                    }
                    if (n <= 0) break;
                    await Response.Body.WriteAsync(buffer.AsMemory(0, n));
                    remaining -= n;
                }
            }
            return new EmptyResult();
        }

        // 完整文件
        Response.Headers["Content-Length"] = fileSize.ToString(CultureInfo.InvariantCulture);
        var fullType = GuessContentType(absPath);
        return new PhysicalFileResult(absPath, fullType);
    }

    // ---------- Helpers ----------

    private string Header(string name)
    {
        var v = Request.Headers[name];
        return v.Count > 0 ? (v[0] ?? "") : "";
    }

    private string Query(string name) => Request.Query[name].FirstOrDefault() ?? "";

    private string DefaultQuery(string name, string defaultVal) =>
        Request.Query.TryGetValue(name, out var v) ? (v.FirstOrDefault() ?? "") : defaultVal;

    private static string FormValue(IFormCollection form, string key) =>
        form.TryGetValue(key, out var v) && v.Count > 0 ? (v[0] ?? "") : "";

    private static int Atoi(string s) =>
        int.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? n : 0;

    private static bool TryParseInt64(string s, out long n) =>
        long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out n);

    private static long ParseInt64OrZero(string s) =>
        long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? n : 0;

    private static void ParseInt64OrZero(string s, out long n) => n = ParseInt64OrZero(s);

    private long CurrentUid() => AuthContext.GetCurrentUserId(HttpContext);

    private string ClientIp() => HttpHelpers.ClientIp(HttpContext);

    private string UserAgent() => Header("User-Agent");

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

    private static void RecordMediaAudit(MySqlConnection conn, long fileId, string action, long actorId, string ip, string ua)
    {
        try
        {
            conn.Execute(
                @"INSERT INTO foadmin_media_audit (file_id, action, actor_id, ip, ua, created_at)
                  VALUES (@fileId, @action, @actorId, @ip, @ua, @createdAt)",
                new { fileId, action, actorId, ip, ua, createdAt = PythonDateTime.UtcNowWallClock() });
        }
        catch
        {
            // 对齐 GORM：Create 错误被忽略
        }
    }

    private static string? StrPtr(string s) => s == "" ? null : s;

    private static string ContentDisposition(string dispType, string filename)
    {
        var ascii = new StringBuilder(filename.Length);
        foreach (var ch in filename)
        {
            if (ch < 128) ascii.Append(ch);
        }
        var asciiStr = ascii.ToString();
        if (asciiStr == filename)
        {
            return dispType + "; filename=\"" + filename + "\"";
        }
        return dispType + "; filename=\"" + asciiStr + "\"; filename*=UTF-8''" + UrlEncode(filename);
    }

    private static string UrlEncode(string s)
    {
        var sb = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(s))
        {
            if ((b >= 'A' && b <= 'Z') || (b >= 'a' && b <= 'z') || (b >= '0' && b <= '9') ||
                b == '-' || b == '_' || b == '.' || b == '~')
            {
                sb.Append((char)b);
            }
            else
            {
                sb.Append('%');
                sb.Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }
        return sb.ToString();
    }

    private static string GoBaseName(string name)
    {
        if (name == "")
        {
            return ".";
        }
        var end = name.Length;
        while (end > 0 && (name[end - 1] == '/' || name[end - 1] == '\\')) end--;
        if (end == 0) return name.Substring(0, 1);
        var idx = name.LastIndexOfAny(new[] { '/', '\\' }, end - 1);
        return name.Substring(idx + 1, end - idx - 1);
    }

    private static string[] SplitN(string s, char sep, int n)
    {
        if (n == 1) return new[] { s };
        var idx = s.IndexOf(sep);
        if (idx < 0) return new[] { s };
        return new[] { s.Substring(0, idx), s.Substring(idx + 1) };
    }

    private static string GuessContentType(string absPath)
    {
        var ext = Path.GetExtension(absPath).ToLowerInvariant();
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

    private static List<long> ParseInt64Array(JsonElement arr)
    {
        var list = new List<long>();
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Null)
            {
                list.Add(0);
                continue;
            }
            if (item.ValueKind == JsonValueKind.Number && item.TryGetInt64(out var v))
            {
                list.Add(v);
                continue;
            }
            throw new ApiException(400, "请求参数错误");
        }
        return list;
    }

    // 对齐 Go bindFileIDs：接受 [1,2,3] 或 {"file_ids":[1,2,3]}
    private List<long> BindFileIDs()
    {
        string text;
        using (var reader = new StreamReader(Request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true))
        {
            text = reader.ReadToEnd();
        }
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(text);
        }
        catch
        {
            throw new ApiException(400, "请求参数错误");
        }
        using (doc)
        {
            var root = doc.RootElement;
            switch (root.ValueKind)
            {
                case JsonValueKind.Null:
                    return new List<long>();
                case JsonValueKind.Array:
                    return ParseInt64Array(root);
                case JsonValueKind.Object:
                    if (root.TryGetProperty("file_ids", out var prop))
                    {
                        if (prop.ValueKind == JsonValueKind.Null) return new List<long>();
                        if (prop.ValueKind == JsonValueKind.Array) return ParseInt64Array(prop);
                        throw new ApiException(400, "请求参数错误");
                    }
                    return new List<long>();
                default:
                    throw new ApiException(400, "请求参数错误");
            }
        }
    }

    private MoveBody BindMoveBody()
    {
        string text;
        using (var reader = new StreamReader(Request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true))
        {
            text = reader.ReadToEnd();
        }
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(text);
        }
        catch
        {
            throw new ApiException(400, "请求参数错误");
        }
        using (doc)
        {
            var root = doc.RootElement;
            switch (root.ValueKind)
            {
                case JsonValueKind.Null:
                    return new MoveBody { FileIds = new List<long>() };
                case JsonValueKind.Array:
                    return new MoveBody { FileIds = ParseInt64Array(root) };
                case JsonValueKind.Object:
                {
                    var mb = new MoveBody { FileIds = new List<long>() };
                    if (root.TryGetProperty("file_ids", out var fidsEl))
                    {
                        if (fidsEl.ValueKind == JsonValueKind.Null) mb.FileIds = new List<long>();
                        else if (fidsEl.ValueKind == JsonValueKind.Array) mb.FileIds = ParseInt64Array(fidsEl);
                        else throw new ApiException(400, "请求参数错误");
                    }
                    if (root.TryGetProperty("dir_id", out var dirEl))
                    {
                        mb.DirSet = true;
                        if (dirEl.ValueKind != JsonValueKind.Null)
                        {
                            if (dirEl.ValueKind != JsonValueKind.Number || !dirEl.TryGetInt64(out var d))
                            {
                                throw new ApiException(400, "请求参数错误");
                            }
                            mb.DirId = d;
                        }
                    }
                    return mb;
                }
                default:
                    throw new ApiException(400, "请求参数错误");
            }
        }
    }

    private static (int W, int H)? GetImageDimensions(string path)
    {
        FileStream f;
        try
        {
            f = System.IO.File.OpenRead(path);
        }
        catch
        {
            return null;
        }
        using (f)
        {
            var header = new byte[24];
            if (!ReadFull(f, header, 24)) return null;

            // PNG
            if (header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47)
            {
                var w = (header[16] << 24) | (header[17] << 16) | (header[18] << 8) | header[19];
                var h = (header[20] << 24) | (header[21] << 16) | (header[22] << 8) | header[23];
                return (w, h);
            }

            // JPEG
            if (header[0] == 0xFF && header[1] == 0xD8)
            {
                try
                {
                    f.Seek(2, SeekOrigin.Begin);
                }
                catch
                {
                    return null;
                }
                while (true)
                {
                    var marker = new byte[2];
                    if (!ReadFull(f, marker, 2)) break;
                    if (marker[0] != 0xFF) break;
                    var m = marker[1];
                    if (m == 0xD8 || m == 0x01 || (m >= 0xD0 && m <= 0xD9)) continue;
                    var lenBuf = new byte[2];
                    if (!ReadFull(f, lenBuf, 2)) break;
                    var segLen = (lenBuf[0] << 8) | lenBuf[1];
                    if (segLen < 2) break;
                    if (m >= 0xC0 && m <= 0xCF && m != 0xC4 && m != 0xC8 && m != 0xCC)
                    {
                        var sof = new byte[5];
                        if (!ReadFull(f, sof, 5)) break;
                        var h = (sof[1] << 8) | sof[2];
                        var w = (sof[3] << 8) | sof[4];
                        return (w, h);
                    }
                    try
                    {
                        f.Seek(segLen - 2, SeekOrigin.Current);
                    }
                    catch
                    {
                        break;
                    }
                }
                return null;
            }

            // GIF
            if (header[0] == (byte)'G' && header[1] == (byte)'I' && header[2] == (byte)'F')
            {
                var w = header[6] | (header[7] << 8);
                var h = header[8] | (header[9] << 8);
                return (w, h);
            }
            return null;
        }
    }

    private static bool ReadFull(Stream s, byte[] buf, int count)
    {
        var off = 0;
        while (off < count)
        {
            var n = s.Read(buf, off, count - off);
            if (n <= 0) return false;
            off += n;
        }
        return true;
    }
}
