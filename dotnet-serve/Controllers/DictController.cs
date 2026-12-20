using System.Globalization;
using Dapper;
using DotnetServe.Data;
using DotnetServe.Models;
using DotnetServe.Security;
using DotnetServe.Utils;
using Microsoft.AspNetCore.Mvc;

namespace DotnetServe.Controllers;

[Route("api/admin/system/dict")]
public class DictController : ControllerBase
{
    // ---------- Dict Types ----------

    // GET /api/admin/system/dict/types
    [HttpGet("types")]
    [RequirePerm("dict:type:view")]
    public IActionResult ListTypes()
    {
        var where = new List<string>();
        var p = new DynamicParameters();
        var name = Query("name");
        if (name != "")
        {
            where.Add("name LIKE @name");
            p.Add("name", "%" + name + "%");
        }
        var code = Query("code");
        if (code != "")
        {
            where.Add("code LIKE @code");
            p.Add("code", "%" + code + "%");
        }
        var status = Query("status");
        if (status != "")
        {
            where.Add("status = @status");
            p.Add("status", status);
        }
        var page = Atoi(DefaultQuery("page", "1"));
        var size = Atoi(DefaultQuery("size", "20"));
        var whereSql = where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "";

        using var conn = Db.Open();
        var total = conn.ExecuteScalar<long>("SELECT COUNT(*) FROM foadmin_sys_dict_type" + whereSql, p);
        var sql = "SELECT * FROM foadmin_sys_dict_type" + whereSql + " ORDER BY sort ASC, id DESC";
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
        var items = conn.Query<DictType>(sql, p).ToList();
        return Api.ItemsPage(items, total, page, size);
    }

    // POST /api/admin/system/dict/types
    [HttpPost("types")]
    [RequirePerm("dict:type:add")]
    public IActionResult CreateType()
    {
        using var body = JsonBody.Read(HttpContext);
        if (body.IsNull) return Api.BadRequest("请求参数错误");
        if (!body.TryGetString("name", out var name) || !body.TryGetString("code", out var code))
        {
            return Api.BadRequest("请求参数错误");
        }
        var hasDescription = body.TryGetString("description", out var description);
        var hasStatus = body.TryGetInt("status", out var status);
        var hasSort = body.TryGetInt("sort", out var sort);

        using var conn = Db.Open();
        var exists = conn.QueryFirstOrDefault<long?>(
            "SELECT id FROM foadmin_sys_dict_type WHERE code = @code ORDER BY id LIMIT 1", new { code });
        if (exists != null) return Api.BadRequest("字典编码 " + code + " 已存在");

        var dt = new DictType
        {
            Name = name!,
            Code = code!,
            Description = hasDescription ? description : null,
            Status = hasStatus ? status!.Value : 1,
            Sort = hasSort ? sort!.Value : 0,
        };
        conn.Execute(
            @"INSERT INTO foadmin_sys_dict_type (name, code, description, status, sort)
              VALUES (@Name, @Code, @Description, @Status, @Sort)", dt);
        dt.Id = conn.ExecuteScalar<long>("SELECT LAST_INSERT_ID()");
        return Api.OkData(dt);
    }

    // PUT /api/admin/system/dict/types/{type_id}
    [HttpPut("types/{type_id}")]
    [RequirePerm("dict:type:edit")]
    public IActionResult UpdateType([FromRoute(Name = "type_id")] string typeIdRaw)
    {
        ParseInt64(typeIdRaw, out var id);
        using var body = JsonBody.Read(HttpContext);
        if (body.IsNull) return Api.BadRequest("请求参数错误");

        var hasName = body.HasProperty("name");
        var valName = body.TryGetString("name", out var name);
        var hasCode = body.HasProperty("code");
        var valCode = body.TryGetString("code", out var code);
        var hasDescription = body.HasProperty("description");
        var valDescription = body.TryGetString("description", out var description);
        var hasStatus = body.HasProperty("status");
        var valStatus = body.TryGetInt("status", out var status);
        var hasSort = body.HasProperty("sort");
        var valSort = body.TryGetInt("sort", out var sort);

        using var conn = Db.Open();
        var dt = conn.QueryFirstOrDefault<DictType>(
            "SELECT * FROM foadmin_sys_dict_type WHERE id = @id ORDER BY id LIMIT 1", new { id });
        if (dt == null) return Api.NotFound("字典类型不存在");

        if (valCode && !string.IsNullOrEmpty(code) && code != dt.Code)
        {
            var exists = conn.QueryFirstOrDefault<long?>(
                "SELECT id FROM foadmin_sys_dict_type WHERE code = @code ORDER BY id LIMIT 1", new { code });
            if (exists != null) return Api.BadRequest("字典编码 " + code + " 已存在");
        }

        var sets = new List<string>();
        var p = new DynamicParameters();
        p.Add("id", id);
        if (hasName) AddSet(sets, p, "name", valName, name);
        if (hasCode) AddSet(sets, p, "code", valCode, code);
        if (hasDescription) AddSet(sets, p, "description", valDescription, description);
        if (hasStatus) AddSet(sets, p, "status", valStatus, status);
        if (hasSort) AddSet(sets, p, "sort", valSort, sort);

        if (sets.Count > 0)
        {
            try
            {
                conn.Execute($"UPDATE foadmin_sys_dict_type SET {string.Join(", ", sets)} WHERE id = @id", p);
            }
            catch (Exception)
            {
                // 对齐 GORM：Updates 错误被忽略，随后重载当前数据
            }
        }
        var reloaded = conn.QueryFirstOrDefault<DictType>(
            "SELECT * FROM foadmin_sys_dict_type WHERE id = @id ORDER BY id LIMIT 1", new { id }) ?? dt;
        return Api.OkData(reloaded);
    }

    // DELETE /api/admin/system/dict/types/{type_id}
    [HttpDelete("types/{type_id}")]
    [RequirePerm("dict:type:delete")]
    public IActionResult DeleteType([FromRoute(Name = "type_id")] string typeIdRaw)
    {
        ParseInt64(typeIdRaw, out var id);
        using var conn = Db.Open();
        var dt = conn.QueryFirstOrDefault<DictType>(
            "SELECT * FROM foadmin_sys_dict_type WHERE id = @id ORDER BY id LIMIT 1", new { id });
        if (dt == null) return Api.NotFound("字典类型不存在");
        conn.Execute("DELETE FROM foadmin_sys_dict_data WHERE type_code = @code", new { code = dt.Code });
        conn.Execute("DELETE FROM foadmin_sys_dict_type WHERE id = @id", new { id });
        return Api.OkData(new Dictionary<string, object?> { ["message"] = "删除成功" });
    }

    // ---------- Dict Data ----------

    // GET /api/admin/system/dict/data
    [HttpGet("data")]
    [RequirePerm("dict:data:view")]
    public IActionResult ListData()
    {
        var typeCode = Query("type_code");
        var where = new List<string> { "type_code = @type_code" };
        var p = new DynamicParameters();
        p.Add("type_code", typeCode);
        var label = Query("label");
        if (label != "")
        {
            where.Add("label LIKE @label");
            p.Add("label", "%" + label + "%");
        }
        var status = Query("status");
        if (status != "")
        {
            where.Add("status = @status");
            p.Add("status", status);
        }
        var page = Atoi(DefaultQuery("page", "1"));
        var size = Atoi(DefaultQuery("size", "50"));
        var whereSql = " WHERE " + string.Join(" AND ", where);

        using var conn = Db.Open();
        var total = conn.ExecuteScalar<long>("SELECT COUNT(*) FROM foadmin_sys_dict_data" + whereSql, p);
        var sql = "SELECT * FROM foadmin_sys_dict_data" + whereSql + " ORDER BY sort ASC, id ASC";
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
        var items = conn.Query<DictData>(sql, p).ToList();
        return Api.ItemsPage(items, total, page, size);
    }

    // GET /api/admin/system/dict/data/by-code/{type_code}（无需鉴权）
    [HttpGet("data/by-code/{type_code}")]
    public IActionResult DataByCode([FromRoute(Name = "type_code")] string typeCode)
    {
        using var conn = Db.Open();
        var items = conn.Query<DictData>(
            "SELECT * FROM foadmin_sys_dict_data WHERE type_code = @typeCode AND status = @status ORDER BY sort ASC, id ASC",
            new { typeCode, status = 1 }).ToList();
        return Api.OkData(items);
    }

    // POST /api/admin/system/dict/data
    [HttpPost("data")]
    [RequirePerm("dict:data:add")]
    public IActionResult CreateData()
    {
        using var body = JsonBody.Read(HttpContext);
        if (body.IsNull) return Api.BadRequest("请求参数错误");
        if (!body.TryGetString("type_code", out var typeCode) ||
            !body.TryGetString("label", out var label) ||
            !body.TryGetString("value", out var value))
        {
            return Api.BadRequest("请求参数错误");
        }
        var hasTagType = body.TryGetString("tag_type", out var tagType);
        var hasCssClass = body.TryGetString("css_class", out var cssClass);
        var hasRemark = body.TryGetString("remark", out var remark);
        var hasStatus = body.TryGetInt("status", out var status);
        var hasSort = body.TryGetInt("sort", out var sort);

        using var conn = Db.Open();
        var typeExists = conn.QueryFirstOrDefault<long?>(
            "SELECT id FROM foadmin_sys_dict_type WHERE code = @typeCode ORDER BY id LIMIT 1", new { typeCode });
        if (typeExists == null) return Api.BadRequest("字典类型 " + typeCode + " 不存在");
        var exists = conn.QueryFirstOrDefault<long?>(
            "SELECT id FROM foadmin_sys_dict_data WHERE type_code = @typeCode AND `value` = @value ORDER BY id LIMIT 1",
            new { typeCode, value });
        if (exists != null) return Api.BadRequest("字典值 " + value + " 已存在");

        var dd = new DictData
        {
            TypeCode = typeCode!,
            Label = label!,
            Value = value!,
            TagType = hasTagType ? tagType : null,
            CssClass = hasCssClass ? cssClass : null,
            Remark = hasRemark ? remark : null,
            Status = hasStatus ? status!.Value : 1,
            Sort = hasSort ? sort!.Value : 0,
        };
        conn.Execute(
            @"INSERT INTO foadmin_sys_dict_data (type_code, label, `value`, tag_type, css_class, remark, status, sort)
              VALUES (@TypeCode, @Label, @Value, @TagType, @CssClass, @Remark, @Status, @Sort)", dd);
        dd.Id = conn.ExecuteScalar<long>("SELECT LAST_INSERT_ID()");
        return Api.OkData(dd);
    }

    // PUT /api/admin/system/dict/data/{data_id}
    [HttpPut("data/{data_id}")]
    [RequirePerm("dict:data:edit")]
    public IActionResult UpdateData([FromRoute(Name = "data_id")] string dataIdRaw)
    {
        ParseInt64(dataIdRaw, out var id);
        using var body = JsonBody.Read(HttpContext);
        if (body.IsNull) return Api.BadRequest("请求参数错误");

        var hasLabel = body.HasProperty("label");
        var valLabel = body.TryGetString("label", out var label);
        var hasValue = body.HasProperty("value");
        var valValue = body.TryGetString("value", out var value);
        var hasTagType = body.HasProperty("tag_type");
        var valTagType = body.TryGetString("tag_type", out var tagType);
        var hasCssClass = body.HasProperty("css_class");
        var valCssClass = body.TryGetString("css_class", out var cssClass);
        var hasRemark = body.HasProperty("remark");
        var valRemark = body.TryGetString("remark", out var remark);
        var hasStatus = body.HasProperty("status");
        var valStatus = body.TryGetInt("status", out var status);
        var hasSort = body.HasProperty("sort");
        var valSort = body.TryGetInt("sort", out var sort);

        using var conn = Db.Open();
        var dd = conn.QueryFirstOrDefault<DictData>(
            "SELECT * FROM foadmin_sys_dict_data WHERE id = @id ORDER BY id LIMIT 1", new { id });
        if (dd == null) return Api.NotFound("字典数据不存在");

        if (valValue && !string.IsNullOrEmpty(value) && value != dd.Value)
        {
            var exists = conn.QueryFirstOrDefault<long?>(
                "SELECT id FROM foadmin_sys_dict_data WHERE type_code = @typeCode AND `value` = @value ORDER BY id LIMIT 1",
                new { typeCode = dd.TypeCode, value });
            if (exists != null) return Api.BadRequest("字典值 " + value + " 已存在");
        }

        var sets = new List<string>();
        var p = new DynamicParameters();
        p.Add("id", id);
        if (hasLabel) AddSet(sets, p, "label", valLabel, label);
        if (hasValue) AddSet(sets, p, "value", valValue, value);
        if (hasTagType) AddSet(sets, p, "tag_type", valTagType, tagType);
        if (hasCssClass) AddSet(sets, p, "css_class", valCssClass, cssClass);
        if (hasRemark) AddSet(sets, p, "remark", valRemark, remark);
        if (hasStatus) AddSet(sets, p, "status", valStatus, status);
        if (hasSort) AddSet(sets, p, "sort", valSort, sort);

        if (sets.Count > 0)
        {
            try
            {
                conn.Execute($"UPDATE foadmin_sys_dict_data SET {string.Join(", ", sets)} WHERE id = @id", p);
            }
            catch (Exception)
            {
                // 对齐 GORM：Updates 错误被忽略，随后重载当前数据
            }
        }
        var reloaded = conn.QueryFirstOrDefault<DictData>(
            "SELECT * FROM foadmin_sys_dict_data WHERE id = @id ORDER BY id LIMIT 1", new { id }) ?? dd;
        return Api.OkData(reloaded);
    }

    // DELETE /api/admin/system/dict/data/{data_id}
    [HttpDelete("data/{data_id}")]
    [RequirePerm("dict:data:delete")]
    public IActionResult DeleteData([FromRoute(Name = "data_id")] string dataIdRaw)
    {
        ParseInt64(dataIdRaw, out var id);
        using var conn = Db.Open();
        var dd = conn.QueryFirstOrDefault<DictData>(
            "SELECT * FROM foadmin_sys_dict_data WHERE id = @id ORDER BY id LIMIT 1", new { id });
        if (dd == null) return Api.NotFound("字典数据不存在");
        conn.Execute("DELETE FROM foadmin_sys_dict_data WHERE id = @id", new { id });
        return Api.OkData(new Dictionary<string, object?> { ["message"] = "删除成功" });
    }

    private static void AddSet(List<string> sets, DynamicParameters p, string column, bool hasValue, object? value)
    {
        if (hasValue)
        {
            sets.Add($"`{column}` = @{column}");
            p.Add(column, value);
        }
        else
        {
            sets.Add($"`{column}` = NULL");
        }
    }

    private string Query(string name) => HttpContext.Request.Query[name].FirstOrDefault() ?? "";

    private string DefaultQuery(string name, string defaultVal) =>
        HttpContext.Request.Query.TryGetValue(name, out var v) ? (v.FirstOrDefault() ?? "") : defaultVal;

    private static int Atoi(string s) =>
        int.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? n : 0;

    private static void ParseInt64(string s, out long n) =>
        long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out n);
}
