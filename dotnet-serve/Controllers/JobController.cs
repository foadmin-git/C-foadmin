using System.Globalization;
using System.Text.Json;
using Dapper;
using DotnetServe.Data;
using DotnetServe.Json;
using DotnetServe.Models;
using DotnetServe.Security;
using DotnetServe.Services;
using DotnetServe.Utils;
using Microsoft.AspNetCore.Mvc;

namespace DotnetServe.Controllers;

[Route("api/admin/system/job")]
public class JobController : ControllerBase
{
    // GET /api/admin/system/job/list
    [HttpGet("list")]
    [RequirePerm("job:list")]
    public IActionResult ListJobs()
    {
        var where = new List<string>();
        var p = new DynamicParameters();
        var name = Query("name");
        if (name != "")
        {
            where.Add("name LIKE @name");
            p.Add("name", "%" + name + "%");
        }
        var jobType = Query("job_type");
        if (jobType != "")
        {
            where.Add("job_type = @job_type");
            p.Add("job_type", jobType);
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
        var total = conn.ExecuteScalar<long>("SELECT COUNT(*) FROM foadmin_sys_job" + whereSql, p);
        var sql = "SELECT * FROM foadmin_sys_job" + whereSql + " ORDER BY id DESC";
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
        var items = conn.Query<Job>(sql, p).ToList();
        foreach (var item in items)
        {
            if (JobScheduler.GetJobNextRun(item.JobId) is { } next)
            {
                item.NextRunTime = next;
            }
        }
        return Api.ItemsPage(items, total, page, size);
    }

    // POST /api/admin/system/job/create
    [HttpPost("create")]
    [RequirePerm("job:create")]
    public IActionResult CreateJob()
    {
        using var body = JsonBody.Read(HttpContext);
        // 对齐 Go ShouldBindJSON：null 解码为空结构体，必填校验失败返回 400
        body.TryGetString("name", out var name);
        body.TryGetString("job_id", out var jobId);
        body.TryGetString("job_type", out var jobType);
        body.TryGetString("func_name", out var funcName);
        body.TryGetString("func_args", out var funcArgs);
        body.TryGetString("func_kwargs", out var funcKwargs);
        body.TryGetString("cron_expression", out var cronExpression);
        var hasInterval = body.TryGetInt("interval_seconds", out var intervalSeconds);
        var hasRunDate = TryGetDateTime(body, "run_date", out var runDate);
        var hasStatus = body.TryGetInt("status", out var status);
        body.TryGetString("description", out var description);
        body.TryGetString("remark", out var remark);

        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(jobId) ||
            string.IsNullOrEmpty(jobType) || string.IsNullOrEmpty(funcName))
        {
            return Api.BadRequest("请求参数错误");
        }
        var jid = jobId!;
        var jtype = jobType!;

        using var conn = Db.Open();
        var exists = conn.QueryFirstOrDefault<long?>(
            "SELECT id FROM foadmin_sys_job WHERE job_id = @jid ORDER BY id LIMIT 1", new { jid });
        if (exists != null) return Api.BadRequest("任务ID " + jid + " 已存在");

        if (jtype == "cron" && string.IsNullOrEmpty(cronExpression))
        {
            return Api.BadRequest("cron类型任务必须提供cron表达式");
        }
        if (jtype == "interval" && (!hasInterval || intervalSeconds!.Value == 0))
        {
            return Api.BadRequest("interval类型任务必须提供间隔秒数");
        }
        if (jtype == "date" && !hasRunDate)
        {
            return Api.BadRequest("date类型任务必须提供执行时间");
        }

        var now = DateTime.Now;
        var job = new Job
        {
            Name = name!,
            JobId = jid,
            JobType = jtype,
            FuncName = funcName!,
            FuncArgs = funcArgs,
            FuncKwargs = funcKwargs,
            CronExpression = cronExpression,
            IntervalSeconds = hasInterval ? intervalSeconds : null,
            RunDate = hasRunDate ? runDate : null,
            Status = hasStatus ? status!.Value : 1,
            Description = description,
            Remark = remark,
            RunCount = 0,
            FailCount = 0,
            CreatedAt = now,
            UpdatedAt = now,
        };
        conn.Execute(
            @"INSERT INTO foadmin_sys_job
              (name, job_id, job_type, func_name, func_args, func_kwargs, cron_expression,
               interval_seconds, run_date, status, description, remark, run_count, fail_count,
               created_at, updated_at)
              VALUES
              (@Name, @JobId, @JobType, @FuncName, @FuncArgs, @FuncKwargs, @CronExpression,
               @IntervalSeconds, @RunDate, @Status, @Description, @Remark, @RunCount, @FailCount,
               @CreatedAt, @UpdatedAt)", job);
        job.Id = conn.ExecuteScalar<long>("SELECT LAST_INSERT_ID()");

        if (job.Status == 1)
        {
            var err = JobScheduler.AddJob(job);
            if (err != null)
            {
                return Api.Error(500, "添加任务到调度器失败: " + err);
            }
        }
        return Api.OkData(job);
    }

    // PUT /api/admin/system/job/update/{job_id}
    [HttpPut("update/{job_id}")]
    [RequirePerm("job:update")]
    public IActionResult UpdateJob([FromRoute(Name = "job_id")] string jobIdRaw)
    {
        ParseInt64(jobIdRaw, out var id);
        using var body = JsonBody.Read(HttpContext);
        // 对齐 Go json.Unmarshal：null 字面量视为空更新
        var hasName = body.HasProperty("name");
        var valName = body.TryGetString("name", out var name);
        var hasFuncName = body.HasProperty("func_name");
        var valFuncName = body.TryGetString("func_name", out var funcName);
        var hasFuncArgs = body.HasProperty("func_args");
        var valFuncArgs = body.TryGetString("func_args", out var funcArgs);
        var hasFuncKwargs = body.HasProperty("func_kwargs");
        var valFuncKwargs = body.TryGetString("func_kwargs", out var funcKwargs);
        var hasCron = body.HasProperty("cron_expression");
        var valCron = body.TryGetString("cron_expression", out var cronExpression);
        var hasInterval = body.HasProperty("interval_seconds");
        var valInterval = body.TryGetInt("interval_seconds", out var intervalSeconds);
        var hasRunDate = body.HasProperty("run_date");
        var valRunDate = TryGetDateTime(body, "run_date", out var runDate);
        var hasStatus = body.HasProperty("status");
        var valStatus = body.TryGetInt("status", out var status);
        var hasDescription = body.HasProperty("description");
        var valDescription = body.TryGetString("description", out var description);
        var hasRemark = body.HasProperty("remark");
        var valRemark = body.TryGetString("remark", out var remark);

        using var conn = Db.Open();
        var job = conn.QueryFirstOrDefault<Job>(
            "SELECT * FROM foadmin_sys_job WHERE id = @id ORDER BY id LIMIT 1", new { id });
        if (job == null) return Api.NotFound("任务不存在");

        var sets = new List<string>();
        var p = new DynamicParameters();
        if (hasName && valName) { sets.Add("name = @name"); p.Add("name", name); }
        if (hasFuncName && valFuncName) { sets.Add("func_name = @func_name"); p.Add("func_name", funcName); }
        if (hasFuncArgs) AddSet(sets, p, "func_args", valFuncArgs, funcArgs);
        if (hasFuncKwargs) AddSet(sets, p, "func_kwargs", valFuncKwargs, funcKwargs);
        if (hasCron) AddSet(sets, p, "cron_expression", valCron, cronExpression);
        if (hasInterval) AddSet(sets, p, "interval_seconds", valInterval, intervalSeconds);
        if (hasRunDate) AddSet(sets, p, "run_date", valRunDate, runDate);
        if (hasStatus && valStatus) { sets.Add("status = @status"); p.Add("status", status!.Value); }
        if (hasDescription) AddSet(sets, p, "description", valDescription, description);
        if (hasRemark) AddSet(sets, p, "remark", valRemark, remark);

        if (sets.Count > 0)
        {
            sets.Add("updated_at = @updated_at");
            p.Add("id", id);
            p.Add("updated_at", DateTime.Now);
            try
            {
                conn.Execute($"UPDATE foadmin_sys_job SET {string.Join(", ", sets)} WHERE id = @id", p);
            }
            catch (Exception)
            {
                // 对齐 GORM：Updates 错误被忽略
            }
        }
        var reloaded = conn.QueryFirstOrDefault<Job>(
            "SELECT * FROM foadmin_sys_job WHERE id = @id ORDER BY id LIMIT 1", new { id }) ?? job;

        JobScheduler.RemoveJob(reloaded.JobId);
        if (reloaded.Status == 1)
        {
            var err = JobScheduler.AddJob(reloaded);
            if (err != null)
            {
                return Api.Error(500, "更新调度器失败: " + err);
            }
        }
        return Api.OkData(reloaded);
    }

    // DELETE /api/admin/system/job/delete/{job_id}
    [HttpDelete("delete/{job_id}")]
    [RequirePerm("job:del")]
    public IActionResult DeleteJob([FromRoute(Name = "job_id")] string jobIdRaw)
    {
        ParseInt64(jobIdRaw, out var id);
        using var conn = Db.Open();
        var job = conn.QueryFirstOrDefault<Job>(
            "SELECT * FROM foadmin_sys_job WHERE id = @id ORDER BY id LIMIT 1", new { id });
        if (job == null) return Api.NotFound("任务不存在");
        JobScheduler.RemoveJob(job.JobId);
        conn.Execute("DELETE FROM foadmin_sys_job WHERE id = @id", new { id });
        return Api.OkData(new Dictionary<string, object?> { ["message"] = "删除成功" });
    }

    // POST /api/admin/system/job/pause/{job_id}
    [HttpPost("pause/{job_id}")]
    [RequirePerm("job:pause")]
    public IActionResult PauseJob([FromRoute(Name = "job_id")] string jobIdRaw)
    {
        ParseInt64(jobIdRaw, out var id);
        using var conn = Db.Open();
        var job = conn.QueryFirstOrDefault<Job>(
            "SELECT * FROM foadmin_sys_job WHERE id = @id ORDER BY id LIMIT 1", new { id });
        if (job == null) return Api.NotFound("任务不存在");
        conn.Execute(
            "UPDATE foadmin_sys_job SET status = 0, updated_at = @now WHERE id = @id",
            new { now = DateTime.Now, id });
        JobScheduler.PauseJob(job.JobId);
        return Api.OkData(new Dictionary<string, object?> { ["message"] = "任务已暂停" });
    }

    // POST /api/admin/system/job/resume/{job_id}
    [HttpPost("resume/{job_id}")]
    [RequirePerm("job:resume")]
    public IActionResult ResumeJob([FromRoute(Name = "job_id")] string jobIdRaw)
    {
        ParseInt64(jobIdRaw, out var id);
        using var conn = Db.Open();
        var job = conn.QueryFirstOrDefault<Job>(
            "SELECT * FROM foadmin_sys_job WHERE id = @id ORDER BY id LIMIT 1", new { id });
        if (job == null) return Api.NotFound("任务不存在");
        conn.Execute(
            "UPDATE foadmin_sys_job SET status = 1, updated_at = @now WHERE id = @id",
            new { now = DateTime.Now, id });
        job.Status = 1;
        var err = JobScheduler.AddJob(job);
        if (err != null)
        {
            return Api.Error(500, "恢复任务失败: " + err);
        }
        return Api.OkData(new Dictionary<string, object?> { ["message"] = "任务已恢复" });
    }

    // POST /api/admin/system/job/run/{job_id}
    [HttpPost("run/{job_id}")]
    [RequirePerm("job:exec")]
    public IActionResult RunJobNow([FromRoute(Name = "job_id")] string jobIdRaw)
    {
        ParseInt64(jobIdRaw, out var id);
        using var conn = Db.Open();
        var job = conn.QueryFirstOrDefault<Job>(
            "SELECT * FROM foadmin_sys_job WHERE id = @id ORDER BY id LIMIT 1", new { id });
        if (job == null) return Api.NotFound("任务不存在");
        var err = JobScheduler.RunJobNow(job.JobId);
        if (err != null)
        {
            return Api.Error(500, "执行任务失败: " + err);
        }
        return Api.OkData(new Dictionary<string, object?> { ["message"] = "任务已提交执行" });
    }

    // GET /api/admin/system/job/logs
    [HttpGet("logs")]
    [RequirePerm("job:log:list")]
    public IActionResult ListJobLogs()
    {
        var where = new List<string>();
        var p = new DynamicParameters();
        var jobId = Query("job_id");
        if (jobId != "")
        {
            where.Add("job_id = @job_id");
            p.Add("job_id", jobId);
        }
        var status = Query("status");
        if (status != "")
        {
            where.Add("status = @status");
            p.Add("status", status);
        }
        var page = Atoi(DefaultQuery("page", "1"));
        var size = Atoi(DefaultQuery("size", "50"));
        var whereSql = where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "";

        using var conn = Db.Open();
        var total = conn.ExecuteScalar<long>("SELECT COUNT(*) FROM foadmin_sys_job_log" + whereSql, p);
        var sql = "SELECT * FROM foadmin_sys_job_log" + whereSql + " ORDER BY id DESC";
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
        var items = conn.Query<JobLog>(sql, p).ToList();
        return Api.ItemsPage(items, total, page, size);
    }

    // DELETE /api/admin/system/job/logs/clear
    [HttpDelete("logs/clear")]
    [RequirePerm("job:log:clear")]
    public IActionResult ClearJobLogs()
    {
        var days = Atoi(DefaultQuery("days", "30"));
        var cutoff = DateTime.Now.AddDays(-days);
        using var conn = Db.Open();
        var deleted = conn.Execute("DELETE FROM foadmin_sys_job_log WHERE created_at < @cutoff", new { cutoff });
        return Api.OkData(new Dictionary<string, object?>
        {
            ["message"] = $"已清理 {deleted} 条日志",
        });
    }

    /// <summary>对齐 Go models.DateTime 的 JSON 解码：null 视为未提供；空串为零值；数字为 Unix 秒。</summary>
    private static bool TryGetDateTime(JsonBody body, string name, out DateTime? value)
    {
        value = null;
        if (!body.TryGetRaw(name, out var el)) return false;
        switch (el.ValueKind)
        {
            case JsonValueKind.Null:
                return false;
            case JsonValueKind.String:
            {
                var s = el.GetString() ?? "";
                if (s.Trim().Length == 0)
                {
                    value = DateTime.MinValue;
                    return true;
                }
                var dt = PythonDateTime.Parse(s);
                if (dt == null) throw JsonBody.BindError();
                value = dt;
                return true;
            }
            case JsonValueKind.Number:
            {
                if (!el.TryGetDouble(out var num)) throw JsonBody.BindError();
                try
                {
                    value = DateTimeOffset.FromUnixTimeSeconds((long)num).LocalDateTime;
                }
                catch (Exception)
                {
                    throw JsonBody.BindError();
                }
                return true;
            }
            default:
                throw JsonBody.BindError();
        }
    }

    private static void AddSet(List<string> sets, DynamicParameters p, string column, bool hasValue, object? value)
    {
        if (hasValue)
        {
            sets.Add($"{column} = @{column}");
            p.Add(column, value);
        }
        else
        {
            sets.Add($"{column} = NULL");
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
