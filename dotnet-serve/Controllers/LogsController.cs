using System.Globalization;
using System.Text;
using Dapper;
using DotnetServe.Data;
using DotnetServe.Json;
using DotnetServe.Models;
using DotnetServe.Security;
using DotnetServe.Utils;
using Microsoft.AspNetCore.Mvc;

namespace DotnetServe.Controllers;

[Route("api/admin")]
public class LogsController : ControllerBase
{
    // ==================== Login Logs ====================

    // GET /api/admin/logs/login
    [HttpGet("logs/login")]
    [RequirePerm("login:log:list")]
    public IActionResult ListLoginLogs()
    {
        var (whereSql, p) = BuildLoginFilter();
        var (page, size) = ParseLogPage();
        using var conn = Db.Open();
        var total = conn.ExecuteScalar<long>("SELECT COUNT(*) FROM foadmin_login_log" + whereSql, p);
        p.Add("limit", size);
        p.Add("offset", (long)(page - 1) * size);
        var items = conn.Query<LoginLog>(
            "SELECT * FROM foadmin_login_log" + whereSql + " ORDER BY id DESC LIMIT @limit OFFSET @offset", p).ToList();
        return Api.Items(items, total);
    }

    // GET /api/admin/logs/login/export
    [HttpGet("logs/login/export")]
    [RequirePerm("login:log:exportApi")]
    public async Task<IActionResult> ExportLoginLogs()
    {
        var (whereSql, p) = BuildLoginFilter();
        using var conn = Db.Open();
        var items = conn.Query<LoginLog>(
            "SELECT * FROM foadmin_login_log" + whereSql + " ORDER BY id DESC LIMIT 200000", p).ToList();

        var filename = $"login_{DateTime.Now:yyyyMMdd_HHmmss}.csv";
        Response.ContentType = "text/csv; charset=utf-8";
        Response.Headers["Content-Disposition"] = $"attachment; filename=\"{filename}\"";

        var sb = new StringBuilder();
        sb.Append(CsvLine(new[]
        {
            "id", "created_at", "status", "actor_id", "actor_name", "ip", "user_agent", "trace_id", "message",
        }));
        foreach (var item in items)
        {
            sb.Append(CsvLine(new[]
            {
                item.Id.ToString(CultureInfo.InvariantCulture),
                PythonDateTime.ToPythonStr(item.CreatedAt),
                item.Status,
                item.ActorId.HasValue ? item.ActorId.Value.ToString(CultureInfo.InvariantCulture) : "",
                item.ActorName ?? "",
                item.Ip ?? "",
                item.UserAgent ?? "",
                item.TraceId,
                item.Message ?? "",
            }));
        }
        await Response.Body.WriteAsync(Encoding.UTF8.GetBytes(sb.ToString()));
        return new EmptyResult();
    }

    // DELETE /api/admin/logs/login
    [HttpDelete("logs/login")]
    [RequirePerm("login:log:purgeApi")]
    public IActionResult PurgeLoginLogs()
    {
        var cutoff = ComputePurgeCutoff(ParseTime);
        if (cutoff == null) throw new ApiException(422, "必须提供 days 或 before");
        using var conn = Db.Open();
        var cnt = conn.ExecuteScalar<long>(
            "SELECT COUNT(*) FROM foadmin_login_log WHERE created_at < @cutoff", new { cutoff });
        conn.Execute("DELETE FROM foadmin_login_log WHERE created_at < @cutoff", new { cutoff });
        return Api.OkData(new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["deleted"] = cnt,
            ["message"] = $"已清理 {cnt} 条",
        });
    }

    // GET /api/admin/logs/login/{log_id}
    [HttpGet("logs/login/{log_id}")]
    [RequirePerm("login:log:detailApi")]
    public IActionResult LoginLogDetail([FromRoute(Name = "log_id")] string logIdRaw)
    {
        var id = ParseLogId("log_id", logIdRaw);
        using var conn = Db.Open();
        var row = conn.QueryFirstOrDefault<LoginLog>(
            "SELECT * FROM foadmin_login_log WHERE id = @id ORDER BY id LIMIT 1", new { id });
        if (row == null) return Api.NotFound("Not found");
        return Api.OkData(new Dictionary<string, object?> { ["data"] = row });
    }

    // ==================== Audit Logs ====================

    // GET /api/admin/audit/logs
    [HttpGet("audit/logs")]
    [RequirePerm("audit:log:list")]
    public IActionResult ListAuditLogs()
    {
        var (whereSql, p) = BuildAuditFilter();
        var (page, size) = ParseLogPage();
        using var conn = Db.Open();
        var total = conn.ExecuteScalar<long>("SELECT COUNT(*) FROM foadmin_audit_log" + whereSql, p);
        p.Add("limit", size);
        p.Add("offset", (long)(page - 1) * size);
        var items = conn.Query<AuditLog>(
            "SELECT * FROM foadmin_audit_log" + whereSql + " ORDER BY id DESC LIMIT @limit OFFSET @offset", p).ToList();
        return Api.Items(items, total);
    }

    // GET /api/admin/audit/logs/{log_id}
    [HttpGet("audit/logs/{log_id}")]
    [RequirePerm("audit:log:detailApi")]
    public IActionResult AuditLogDetail([FromRoute(Name = "log_id")] string logIdRaw)
    {
        var id = ParseLogId("log_id", logIdRaw);
        using var conn = Db.Open();
        var row = conn.QueryFirstOrDefault<AuditLog>(
            "SELECT * FROM foadmin_audit_log WHERE id = @id ORDER BY id LIMIT 1", new { id });
        if (row == null) return Api.NotFound("Not found");
        return Api.OkData(new Dictionary<string, object?> { ["data"] = row });
    }

    // GET /api/admin/audit/export
    [HttpGet("audit/export")]
    [RequirePerm("audit:log:exportApi")]
    public async Task<IActionResult> ExportAuditLogs()
    {
        // 先校验过滤参数（如 actor_id 非法则 422，避免进入 CSV 输出）
        BuildAuditFilter();

        var filename = $"audit_{DateTime.Now:yyyyMMdd_HHmmss}.csv";
        Response.ContentType = "text/csv; charset=utf-8";
        Response.Headers["Content-Disposition"] = $"attachment; filename=\"{filename}\"";

        var header = CsvLine(new[]
        {
            "id", "created_at", "level", "status", "action", "resource_type", "resource_id",
            "actor_id", "actor_name", "ip", "method", "path", "http_status", "latency_ms",
            "trace_id", "message", "diff_before", "diff_after", "extra",
        });
        await Response.Body.WriteAsync(Encoding.UTF8.GetBytes(header));

        const int batchSize = 1000;
        long offset = 0;
        while (true)
        {
            var (whereSql, p) = BuildAuditFilter();
            p.Add("limit", batchSize);
            var sql = "SELECT * FROM foadmin_audit_log" + whereSql + " ORDER BY id DESC LIMIT @limit";
            if (offset > 0)
            {
                sql += " OFFSET @offset";
                p.Add("offset", offset);
            }
            List<AuditLog> rows;
            using (var conn = Db.Open())
            {
                rows = conn.Query<AuditLog>(sql, p).ToList();
            }
            if (rows.Count == 0) break;

            var sb = new StringBuilder();
            foreach (var r in rows)
            {
                sb.Append(CsvLine(new[]
                {
                    r.Id.ToString(CultureInfo.InvariantCulture),
                    PythonDateTime.ToPythonStr(r.CreatedAt),
                    r.Level,
                    r.Status,
                    r.Action,
                    r.ResourceType,
                    r.ResourceId ?? "",
                    r.ActorId.HasValue ? r.ActorId.Value.ToString(CultureInfo.InvariantCulture) : "",
                    r.ActorName ?? "",
                    r.Ip ?? "",
                    r.Method ?? "",
                    r.Path ?? "",
                    r.HttpStatus.HasValue ? r.HttpStatus.Value.ToString(CultureInfo.InvariantCulture) : "",
                    r.LatencyMs.HasValue ? r.LatencyMs.Value.ToString(CultureInfo.InvariantCulture) : "",
                    r.TraceId,
                    r.Message ?? "",
                    r.DiffBefore.ToString(),
                    r.DiffAfter.ToString(),
                    r.Extra.ToString(),
                }));
            }
            await Response.Body.WriteAsync(Encoding.UTF8.GetBytes(sb.ToString()));
            offset += batchSize;
        }
        return new EmptyResult();
    }

    // DELETE /api/admin/audit/logs
    [HttpDelete("audit/logs")]
    [RequirePerm("audit:log:purgeApi")]
    public IActionResult PurgeAuditLogs()
    {
        var cutoff = ComputePurgeCutoff(ParseAuditTime);
        if (cutoff == null) throw new ApiException(422, "必须提供 days 或 before");
        using var conn = Db.Open();
        var cnt = conn.ExecuteScalar<long>(
            "SELECT COUNT(*) FROM foadmin_audit_log WHERE created_at < @cutoff", new { cutoff });
        conn.Execute("DELETE FROM foadmin_audit_log WHERE created_at < @cutoff", new { cutoff });
        return Api.OkData(new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["deleted"] = cnt,
            ["message"] = $"已清理 {cnt} 条",
        });
    }

    // ==================== Filters ====================

    private (string WhereSql, DynamicParameters Params) BuildLoginFilter()
    {
        var where = new List<string>();
        var p = new DynamicParameters();
        var status = Query("status");
        if (status != "") { where.Add("status = @status"); p.Add("status", status); }
        var actorId = QueryInt64Opt("actor_id");
        if (actorId != null) { where.Add("actor_id = @actor_id"); p.Add("actor_id", actorId.Value); }
        var ip = Query("ip");
        if (ip != "") { where.Add("ip = @ip"); p.Add("ip", ip); }
        var traceId = Query("trace_id");
        if (traceId != "") { where.Add("trace_id = @trace_id"); p.Add("trace_id", traceId); }
        var start = ParseTime(Query("start"));
        if (start != null) { where.Add("created_at >= @start"); p.Add("start", start.Value); }
        var end = ParseTime(Query("end"));
        if (end != null) { where.Add("created_at <= @end"); p.Add("end", end.Value); }
        var kw = Query("kw");
        if (kw != "")
        {
            where.Add("(actor_name LIKE @kw OR ip LIKE @kw OR user_agent LIKE @kw OR trace_id LIKE @kw)");
            p.Add("kw", "%" + kw + "%");
        }
        return (where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "", p);
    }

    private (string WhereSql, DynamicParameters Params) BuildAuditFilter()
    {
        var where = new List<string>();
        var p = new DynamicParameters();
        var level = Query("level");
        if (level != "") { where.Add("`level` = @level"); p.Add("level", level); }
        var status = Query("status");
        if (status != "") { where.Add("status = @status"); p.Add("status", status); }
        var method = Query("method");
        if (method != "") { where.Add("method = @method"); p.Add("method", method); }
        var action = Query("action");
        if (action != "") { where.Add("action = @action"); p.Add("action", action); }
        var resourceType = Query("resource_type");
        if (resourceType != "") { where.Add("resource_type = @resource_type"); p.Add("resource_type", resourceType); }
        var resourceId = Query("resource_id");
        if (resourceId != "") { where.Add("resource_id = @resource_id"); p.Add("resource_id", resourceId); }
        var actorId = QueryInt64Opt("actor_id");
        if (actorId != null) { where.Add("actor_id = @actor_id"); p.Add("actor_id", actorId.Value); }
        var httpStatus = QueryInt64Opt("http_status");
        if (httpStatus != null) { where.Add("http_status = @http_status"); p.Add("http_status", httpStatus.Value); }
        var ip = Query("ip");
        if (ip != "") { where.Add("ip = @ip"); p.Add("ip", ip); }
        var traceId = Query("trace_id");
        if (traceId != "") { where.Add("trace_id = @trace_id"); p.Add("trace_id", traceId); }
        var start = ParseAuditTime(Query("start"));
        if (start != null) { where.Add("created_at >= @start"); p.Add("start", start.Value); }
        var end = ParseAuditTime(Query("end"));
        if (end != null) { where.Add("created_at <= @end"); p.Add("end", end.Value); }
        var kw = Query("kw");
        if (kw != "")
        {
            where.Add("(actor_name LIKE @kw OR action LIKE @kw OR resource_type LIKE @kw OR resource_id LIKE @kw OR " +
                      "trace_id LIKE @kw OR message LIKE @kw OR path LIKE @kw OR ip LIKE @kw OR user_agent LIKE @kw)");
            p.Add("kw", "%" + kw + "%");
        }
        return (where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "", p);
    }

    // ==================== Helpers ====================

    /// <summary>对齐 Python _parse_dt：%Y-%m-%d %H:%M:%S、%Y-%m-%d、去首个 Z 后 ISO 解析。</summary>
    private static DateTime? ParseTime(string s)
    {
        if (s == "") return null;
        if (DateTime.TryParseExact(s, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var t))
        {
            return DateTime.SpecifyKind(t, DateTimeKind.Local);
        }
        if (DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out t))
        {
            return DateTime.SpecifyKind(t, DateTimeKind.Local);
        }
        var z = s.IndexOf('Z');
        var s2 = z >= 0 ? s.Remove(z, 1) : s;
        return PythonDateTime.Parse(s2);
    }

    /// <summary>审计日志时间解析：额外支持 yyyy/MM/dd HH:mm:ss。</summary>
    private static DateTime? ParseAuditTime(string s)
    {
        if (s == "") return null;
        if (DateTime.TryParseExact(s, "yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var t))
        {
            return DateTime.SpecifyKind(t, DateTimeKind.Local);
        }
        return ParseTime(s);
    }

    private long? QueryInt64Opt(string name)
    {
        var raw = Query(name);
        if (raw == "") return null;
        if (!long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n))
        {
            throw new ApiException(422, name + " 参数错误");
        }
        return n;
    }

    /// <summary>对齐 FastAPI Query 校验：page >= 1，1 <= size <= 200。</summary>
    private (int Page, int Size) ParseLogPage()
    {
        if (!int.TryParse(DefaultQuery("page", "1"), NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out var page) ||
            !int.TryParse(DefaultQuery("size", "10"), NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out var size) ||
            page < 1 || size < 1 || size > 200)
        {
            throw new ApiException(422, "分页参数错误");
        }
        return (page, size);
    }

    private static long ParseLogId(string name, string raw)
    {
        if (!long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var id))
        {
            throw new ApiException(422, name + " 参数错误");
        }
        return id;
    }

    private DateTime? ComputePurgeCutoff(Func<string, DateTime?> parse)
    {
        DateTime? cutoff = null;
        var daysRaw = Query("days");
        if (daysRaw != "")
        {
            if (int.TryParse(daysRaw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var d) && d > 0)
            {
                cutoff = DateTime.Now.AddDays(-d);
            }
        }
        var before = parse(Query("before"));
        if (before != null) cutoff = before;
        return cutoff;
    }

    /// <summary>对齐 Go encoding/csv（Comma=',', UseCRLF=true）的字段转义。</summary>
    private static string CsvField(string field)
    {
        if (field.Length == 0) return "";
        var needQuote = field == "\\." ||
                        field.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 ||
                        char.IsWhiteSpace(field[0]);
        if (!needQuote) return field;
        var sb = new StringBuilder(field.Length + 2);
        sb.Append('"');
        foreach (var ch in field)
        {
            switch (ch)
            {
                case '"':
                    sb.Append("\"\"");
                    break;
                case '\r':
                    // UseCRLF=true 时 Go 丢弃引号内的 \r
                    break;
                case '\n':
                    sb.Append("\r\n");
                    break;
                default:
                    sb.Append(ch);
                    break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }

    private static string CsvLine(string[] fields)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < fields.Length; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append(CsvField(fields[i]));
        }
        sb.Append("\r\n");
        return sb.ToString();
    }

    private string Query(string name) => HttpContext.Request.Query[name].FirstOrDefault() ?? "";

    private string DefaultQuery(string name, string defaultVal) =>
        HttpContext.Request.Query.TryGetValue(name, out var v) ? (v.FirstOrDefault() ?? "") : defaultVal;
}
