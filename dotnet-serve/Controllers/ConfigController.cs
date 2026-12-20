using System.Globalization;
using System.Text;
using System.Text.Json;
using Dapper;
using DotnetServe.Data;
using DotnetServe.Models;
using DotnetServe.Security;
using DotnetServe.Utils;
using Microsoft.AspNetCore.Mvc;

namespace DotnetServe.Controllers;

[Route("api/admin/system/config")]
public class ConfigController : ControllerBase
{
    private const string Perm = "system:config:edit";

    // GET /api/admin/system/config
    [HttpGet("")]
    [RequirePerm("system:config:view")]
    public IActionResult ListConfigs()
    {
        var where = new List<string>();
        var p = new DynamicParameters();
        var category = Query("category");
        if (category != "")
        {
            where.Add("category = @category");
            p.Add("category", category);
        }
        var kw = Query("kw");
        if (kw != "")
        {
            where.Add("(name LIKE @kw OR `key` LIKE @kw)");
            p.Add("kw", "%" + kw + "%");
        }
        var sql = "SELECT * FROM foadmin_sys_config" +
                  (where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "") +
                  " ORDER BY category, sort, id";
        using var conn = Db.Open();
        var rows = conn.Query<SysConfig>(sql, p).ToList();
        var grouped = new SortedDictionary<string, List<Dictionary<string, object?>>>(StringComparer.Ordinal);
        foreach (var r in rows)
        {
            if (!grouped.TryGetValue(r.Category, out var list))
            {
                list = new List<Dictionary<string, object?>>();
                grouped[r.Category] = list;
            }
            list.Add(new Dictionary<string, object?>
            {
                ["id"] = r.Id,
                ["category"] = r.Category,
                ["key"] = r.Key,
                ["value"] = r.Value,
                ["value_type"] = r.ValueType,
                ["name"] = r.Name,
                ["description"] = r.Description,
                ["options"] = r.Options,
                ["default_value"] = r.DefaultValue,
                ["is_public"] = r.IsPublic,
                ["sort"] = r.Sort,
            });
        }
        return Api.OkData(new Dictionary<string, object?> { ["grouped"] = grouped });
    }

    // GET /api/admin/system/config/public（无需鉴权）
    [HttpGet("public")]
    public IActionResult PublicConfigs()
    {
        return Api.OkData(ConfigCache.GetPublicConfigs());
    }

    // GET /api/admin/system/config/{key}（仅需登录）
    [HttpGet("{key}")]
    [AuthRequired]
    public IActionResult GetConfigByKey(string key)
    {
        using var conn = Db.Open();
        var cfg = conn.QueryFirstOrDefault<SysConfig>(
            "SELECT * FROM foadmin_sys_config WHERE `key` = @key ORDER BY id LIMIT 1", new { key });
        if (cfg == null) return Api.NotFound("配置不存在");
        return Api.OkData(new Dictionary<string, object?> { ["key"] = cfg.Key, ["value"] = cfg.Value });
    }

    // POST /api/admin/system/config
    [HttpPost("")]
    [RequirePerm(Perm)]
    public IActionResult CreateConfig()
    {
        using var body = JsonBody.Read(HttpContext);
        if (body.IsNull) return Api.BadRequest("请求参数错误");
        if (!body.TryGetString("category", out var category) ||
            !body.TryGetString("key", out var key) ||
            !body.TryGetString("name", out var name))
        {
            return Api.BadRequest("请求参数错误");
        }
        var hasValue = body.TryGetString("value", out var value);
        var hasValueType = body.TryGetString("value_type", out var valueType);
        var hasDescription = body.TryGetString("description", out var description);
        var hasOptions = body.TryGetString("options", out var options);
        var hasDefaultValue = body.TryGetString("default_value", out var defaultValue);
        var hasIsPublic = body.TryGetInt("is_public", out var isPublic);
        var hasSort = body.TryGetInt("sort", out var sort);

        using var conn = Db.Open();
        var exists = conn.QueryFirstOrDefault<long?>(
            "SELECT id FROM foadmin_sys_config WHERE `key` = @key ORDER BY id LIMIT 1", new { key });
        if (exists != null) return Api.BadRequest("配置键名已存在");

        var uid = AuthContext.GetCurrentUserId(HttpContext);
        conn.Execute(
            @"INSERT INTO foadmin_sys_config
              (category, `key`, `value`, value_type, name, description, options, default_value,
               is_public, is_encrypted, sort, updated_at, updated_by)
              VALUES (@Category, @Key, @Value, @ValueType, @Name, @Description, @Options, @DefaultValue,
                      @IsPublic, @IsEncrypted, @Sort, @UpdatedAt, @UpdatedBy)",
            new
            {
                Category = category,
                Key = key,
                Value = hasValue ? value : null,
                ValueType = hasValueType ? valueType : "string",
                Name = name,
                Description = hasDescription ? description : null,
                Options = hasOptions ? options : null,
                DefaultValue = hasDefaultValue ? defaultValue : null,
                IsPublic = hasIsPublic ? isPublic!.Value : 0,
                IsEncrypted = 0,
                Sort = hasSort ? sort!.Value : 0,
                UpdatedAt = DateTime.Now,
                UpdatedBy = uid,
            });
        var id = conn.ExecuteScalar<long>("SELECT LAST_INSERT_ID()");
        return Api.OkId(id);
    }

    // PUT /api/admin/system/config/{cid}
    [HttpPut("{cid}")]
    [RequirePerm(Perm)]
    public IActionResult UpdateConfig(string cidRaw)
    {
        ParseInt64(cidRaw, out var cid);
        using var body = JsonBody.Read(HttpContext);
        // Go ShouldBindJSON：null 字面量可解码为空结构体（nil 字段全部跳过，仅更新 updated_by）
        var hasCategory = body.TryGetString("category", out var category);
        var hasValue = body.TryGetString("value", out var value);
        var hasValueType = body.TryGetString("value_type", out var valueType);
        var hasName = body.TryGetString("name", out var name);
        var hasDescription = body.TryGetString("description", out var description);
        var hasOptions = body.TryGetString("options", out var options);
        var hasDefaultValue = body.TryGetString("default_value", out var defaultValue);
        var hasIsPublic = body.TryGetInt("is_public", out var isPublic);
        var hasSort = body.TryGetInt("sort", out var sort);

        using var conn = Db.Open();
        var cfg = conn.QueryFirstOrDefault<SysConfig>(
            "SELECT * FROM foadmin_sys_config WHERE id = @cid ORDER BY id LIMIT 1", new { cid });
        if (cfg == null) return Api.NotFound("配置不存在");

        var sets = new List<string>
        {
            "updated_by = @updated_by",
            "updated_at = @updated_at",
        };
        var p = new DynamicParameters();
        p.Add("cid", cid);
        p.Add("updated_by", AuthContext.GetCurrentUserId(HttpContext));
        p.Add("updated_at", DateTime.Now);
        if (hasCategory) { sets.Add("category = @category"); p.Add("category", category); }
        if (hasValue) { sets.Add("`value` = @value"); p.Add("value", value); }
        if (hasValueType) { sets.Add("value_type = @value_type"); p.Add("value_type", valueType); }
        if (hasName) { sets.Add("name = @name"); p.Add("name", name); }
        if (hasDescription) { sets.Add("description = @description"); p.Add("description", description); }
        if (hasOptions) { sets.Add("options = @options"); p.Add("options", options); }
        if (hasDefaultValue) { sets.Add("default_value = @default_value"); p.Add("default_value", defaultValue); }
        if (hasIsPublic) { sets.Add("is_public = @is_public"); p.Add("is_public", isPublic!.Value); }
        if (hasSort) { sets.Add("sort = @sort"); p.Add("sort", sort!.Value); }
        try
        {
            conn.Execute($"UPDATE foadmin_sys_config SET {string.Join(", ", sets)} WHERE id = @cid", p);
        }
        catch (Exception)
        {
            // 对齐 GORM：Updates 错误被忽略
        }
        ConfigCache.RefreshConfigCache();
        return Api.Ok();
    }

    // DELETE /api/admin/system/config/{cid}
    [HttpDelete("{cid}")]
    [RequirePerm(Perm)]
    public IActionResult DeleteConfig(string cidRaw)
    {
        ParseInt64(cidRaw, out var cid);
        using var conn = Db.Open();
        var cfg = conn.QueryFirstOrDefault<long?>(
            "SELECT id FROM foadmin_sys_config WHERE id = @cid ORDER BY id LIMIT 1", new { cid });
        if (cfg == null) return Api.NotFound("配置不存在");
        conn.Execute("DELETE FROM foadmin_sys_config WHERE id = @cid", new { cid });
        // 对齐 Go：删除配置不刷新缓存
        return Api.Ok();
    }

    // POST /api/admin/system/config/batch
    [HttpPost("batch")]
    [RequirePerm(Perm)]
    public IActionResult BatchUpdateConfigs()
    {
        using var body = JsonBody.Read(HttpContext);
        if (body.IsNull || !body.TryGetRaw("configs", out var configsEl) ||
            configsEl.ValueKind != JsonValueKind.Array)
        {
            return Api.BadRequest("请求参数错误");
        }
        // 对齐 Go json.Unmarshal 到 []map[string]interface{}：元素仅允许 object 或 null
        var items = new List<JsonElement>();
        foreach (var item in configsEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object && item.ValueKind != JsonValueKind.Null)
            {
                return Api.BadRequest("请求参数错误");
            }
            items.Add(item);
        }

        var uid = AuthContext.GetCurrentUserId(HttpContext);
        using var conn = Db.Open();
        foreach (var item in items)
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            if (!item.TryGetProperty("key", out var keyEl) || keyEl.ValueKind != JsonValueKind.String) continue;
            var key = keyEl.GetString();
            if (string.IsNullOrEmpty(key)) continue;

            object? value = null;
            if (item.TryGetProperty("value", out var vEl) && vEl.ValueKind != JsonValueKind.Null)
            {
                value = vEl.ValueKind == JsonValueKind.String ? vEl.GetString() : GoSprint(vEl);
            }
            try
            {
                conn.Execute(
                    "UPDATE foadmin_sys_config SET `value` = @value, updated_by = @updated_by, updated_at = @updated_at WHERE `key` = @key",
                    new { value, updated_by = uid, updated_at = DateTime.Now, key });
            }
            catch (Exception)
            {
                // 对齐 GORM：更新错误被忽略
            }
        }
        ConfigCache.RefreshConfigCache();
        return Api.OkData(new Dictionary<string, object?> { ["ok"] = true, ["count"] = items.Count });
    }

    /// <summary>对齐 Go fmt.Sprint(interface{})：JSON 解码后数字为 float64、数组/对象按 Go 格式展开。</summary>
    private static string GoSprint(JsonElement el)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return "<nil>";
            case JsonValueKind.True:
                return "true";
            case JsonValueKind.False:
                return "false";
            case JsonValueKind.String:
                return el.GetString() ?? "";
            case JsonValueKind.Number:
                return GoFormatFloat(el.GetDouble());
            case JsonValueKind.Array:
            {
                var parts = new List<string>();
                foreach (var e in el.EnumerateArray()) parts.Add(GoSprint(e));
                return "[" + string.Join(" ", parts) + "]";
            }
            case JsonValueKind.Object:
            {
                var props = new List<KeyValuePair<string, JsonElement>>();
                foreach (var prop in el.EnumerateObject())
                {
                    props.Add(new KeyValuePair<string, JsonElement>(prop.Name, prop.Value));
                }
                props.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
                var parts = new List<string>();
                foreach (var kv in props) parts.Add(kv.Key + ":" + GoSprint(kv.Value));
                return "map[" + string.Join(" ", parts) + "]";
            }
            default:
                return "";
        }
    }

    /// <summary>对齐 Go strconv.FormatFloat(d, 'g', -1, 64)（fmt %v 的浮点格式）。</summary>
    private static string GoFormatFloat(double d)
    {
        if (double.IsNaN(d)) return "NaN";
        if (double.IsPositiveInfinity(d)) return "+Inf";
        if (double.IsNegativeInfinity(d)) return "-Inf";
        if (d == 0) return double.IsNegative(d) ? "-0" : "0";
        var neg = d < 0;
        if (neg) d = -d;
        var raw = d.ToString("R", CultureInfo.InvariantCulture);
        var expAdjust = 0;
        var ePos = raw.IndexOfAny(new[] { 'E', 'e' });
        if (ePos >= 0)
        {
            expAdjust = int.Parse(raw.Substring(ePos + 1), CultureInfo.InvariantCulture);
            raw = raw.Substring(0, ePos);
        }
        var dot = raw.IndexOf('.');
        int dp;
        string digits;
        if (dot >= 0)
        {
            digits = raw.Remove(dot, 1);
            dp = dot;
        }
        else
        {
            digits = raw;
            dp = raw.Length;
        }
        var lead = 0;
        while (lead < digits.Length - 1 && digits[lead] == '0')
        {
            lead++;
            dp--;
        }
        digits = digits.Substring(lead).TrimEnd('0');
        if (digits.Length == 0) digits = "0";
        dp += expAdjust;
        var exp = dp - 1;

        var sb = new StringBuilder();
        if (neg) sb.Append('-');
        if (exp < -4 || exp >= 6)
        {
            sb.Append(digits[0]);
            if (digits.Length > 1) sb.Append('.').Append(digits, 1, digits.Length - 1);
            sb.Append('e');
            sb.Append(exp < 0 ? '-' : '+');
            var absExp = Math.Abs(exp);
            if (absExp < 10) sb.Append('0');
            sb.Append(absExp.ToString(CultureInfo.InvariantCulture));
        }
        else if (dp <= 0)
        {
            sb.Append("0.");
            sb.Append('0', -dp);
            sb.Append(digits);
        }
        else if (dp >= digits.Length)
        {
            sb.Append(digits);
            sb.Append('0', dp - digits.Length);
        }
        else
        {
            sb.Append(digits, 0, dp).Append('.').Append(digits, dp, digits.Length - dp);
        }
        return sb.ToString();
    }

    private string Query(string name) => HttpContext.Request.Query[name].FirstOrDefault() ?? "";

    private static void ParseInt64(string s, out long n) =>
        long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out n);
}
