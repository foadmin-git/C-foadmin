using System.Globalization;
using Cronos;
using Dapper;
using DotnetServe.Data;
using DotnetServe.Models;

namespace DotnetServe.Services;

/// <summary>
/// 对齐 gin-serve/scheduler：Cronos 负责 cron 表达式解析与下次触发计算，
/// 内置 ~100ms tick 循环驱动 cron/interval/date 三类任务触发；
/// 定时触发只执行函数（不写 job_log、不更新统计），手动 RunJobNow 才写日志与统计。
/// </summary>
public static class JobScheduler
{
    private sealed class CronEntry
    {
        public Func<string?> Fn = null!;
        public bool IsInterval;
        public int IntervalSeconds;
        public CronExpression? Expr;
        public DateTime Next; // wall-clock（调度器时区）
    }

    private static readonly object Mu = new();
    private static readonly Dictionary<string, Func<string?>> FuncRegistry = new();
    private static readonly Dictionary<string, CronEntry> Entries = new();
    private static readonly Dictionary<string, (DateTime RunAt, Func<string?> Fn)> DateEntries = new();
    private static readonly TimeZoneInfo Tz = LoadTz();

    private static CancellationTokenSource? _cts;
    private static Task? _tickTask;

    static JobScheduler()
    {
        // 内置示例任务，对齐 serve/app/tasks/demo.py 与 gin-serve/scheduler
        FuncRegistry["app.tasks.demo.hello_task"] = () =>
        {
            var msg = "Hello, World! Current time: " +
                      DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture);
            Console.WriteLine(msg);
            return msg;
        };
        FuncRegistry["app.tasks.demo.cleanup_old_logs"] = () =>
        {
            long deleted = 0;
            try
            {
                using var conn = Db.Open();
                deleted = conn.Execute(
                    "DELETE FROM foadmin_sys_job_log WHERE created_at < @cutoff",
                    new { cutoff = DateTime.Now.AddDays(-30) });
            }
            catch (Exception)
            {
                deleted = 0;
            }
            var msg = $"Cleaned up {deleted} old job logs";
            Console.WriteLine(msg);
            return msg;
        };
        FuncRegistry["app.tasks.demo.database_backup"] = () =>
        {
            const string msg = "Database backup task executed";
            Console.WriteLine(msg);
            return msg;
        };
        FuncRegistry["app.tasks.demo.send_daily_report"] = () =>
        {
            const string msg = "Daily report sent";
            Console.WriteLine(msg);
            return msg;
        };
    }

    private static TimeZoneInfo LoadTz()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
        }
        catch (Exception)
        {
            return TimeZoneInfo.Local;
        }
    }

    /// <summary>调度器时区的当前 wall-clock 时间（Kind=Unspecified）。</summary>
    private static DateTime NowInTz() =>
        TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Tz).DateTime;

    private static DateTime TruncateToSecond(DateTime dt) =>
        new(dt.Ticks - dt.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Unspecified);

    private static DateTime? CronNext(CronExpression expr)
    {
        var dto = expr.GetNextOccurrence(DateTimeOffset.UtcNow, Tz, false);
        if (dto == null) return null;
        return TimeZoneInfo.ConvertTime(dto.Value, Tz).DateTime;
    }

    // translateDow 将 APScheduler day_of_week（0=Monday..6=Sunday）转换为
    // robfig/cron 语义（0=Sunday..6=Saturday）。名称保持不变。
    private static string TranslateDow(string field)
    {
        if (field == "" || field == "*" || field == "?") return field;

        static (string Value, bool Ok) ConvertNum(string s)
        {
            if (!int.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ||
                n < 0 || n > 6)
            {
                return (s, false);
            }
            return (((n + 1) % 7).ToString(CultureInfo.InvariantCulture), true);
        }

        static string ConvertPart(string part)
        {
            var step = "";
            var @base = part;
            var slash = part.IndexOf('/');
            if (slash >= 0)
            {
                @base = part.Substring(0, slash);
                step = part.Substring(slash);
            }
            var dash = @base.IndexOf('-');
            if (dash > 0)
            {
                var (a, ok1) = ConvertNum(@base.Substring(0, dash));
                var (b, ok2) = ConvertNum(@base.Substring(dash + 1));
                if (ok1 && ok2)
                {
                    if (string.CompareOrdinal(a, b) <= 0)
                    {
                        return a + "-" + b + step;
                    }
                    int.TryParse(@base.Substring(0, dash), NumberStyles.AllowLeadingSign,
                        CultureInfo.InvariantCulture, out var origA);
                    int.TryParse(@base.Substring(dash + 1), NumberStyles.AllowLeadingSign,
                        CultureInfo.InvariantCulture, out var origB);
                    var vals = new List<string>();
                    for (var v = origA; v <= origB; v++)
                    {
                        vals.Add(((v + 1) % 7).ToString(CultureInfo.InvariantCulture));
                    }
                    return string.Join(",", vals);
                }
            }
            var (n, ok) = ConvertNum(@base);
            if (ok) return n + step;
            return part;
        }

        var parts = field.Split(',');
        for (var i = 0; i < parts.Length; i++)
        {
            parts[i] = ConvertPart(parts[i]);
        }
        return string.Join(",", parts);
    }

    // 将 APScheduler cron 表达式（5 或 6 段）转换为 6 段（秒在前）表达式。
    private static string BuildCronSpec(string expr)
    {
        var parts = expr.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch
        {
            5 => $"0 {parts[0]} {parts[1]} {parts[2]} {parts[3]} {TranslateDow(parts[4])}",
            6 => $"{parts[0]} {parts[1]} {parts[2]} {parts[3]} {parts[4]} {TranslateDow(parts[5])}",
            _ => throw new FormatException($"invalid cron expression: {expr}"),
        };
    }

    private static void UpdateNextRunTime(string jobId, DateTime next)
    {
        try
        {
            using var conn = Db.Open();
            conn.Execute(
                "UPDATE foadmin_sys_job SET next_run_time = @next, updated_at = @now WHERE job_id = @jobId",
                new { next, now = DateTime.Now, jobId });
        }
        catch (Exception)
        {
            // 对齐 GORM：更新错误被忽略
        }
    }

    public static void StartScheduler()
    {
        lock (Mu)
        {
            if (_tickTask == null)
            {
                _cts = new CancellationTokenSource();
                var token = _cts.Token;
                _tickTask = Task.Run(() => TickLoop(token));
            }
        }
        Console.WriteLine("Cron scheduler started");
        LoadJobsFromDB();
    }

    public static void ShutdownScheduler()
    {
        CancellationTokenSource? cts;
        Task? tick;
        lock (Mu)
        {
            cts = _cts;
            tick = _tickTask;
            _cts = null;
            _tickTask = null;
        }
        if (cts == null) return;
        try
        {
            cts.Cancel();
        }
        catch (Exception)
        {
            // ignore
        }
        try
        {
            tick?.Wait(TimeSpan.FromSeconds(5));
        }
        catch (Exception)
        {
            // ignore
        }
        cts.Dispose();
        Console.WriteLine("Cron scheduler stopped");
    }

    private static void LoadJobsFromDB()
    {
        List<Job> jobs;
        try
        {
            using var conn = Db.Open();
            jobs = conn.Query<Job>("SELECT * FROM foadmin_sys_job WHERE status = 1").ToList();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[scheduler] Failed to load jobs: {ex.Message}");
            return;
        }
        foreach (var job in jobs)
        {
            var err = AddJob(job);
            if (err != null)
            {
                Console.WriteLine($"Failed to load job {job.JobId}: {err}");
            }
        }
    }

    /// <summary>排程任务；成功返回 null，失败返回错误文案。</summary>
    public static string? AddJob(Job job)
    {
        RemoveJob(job.JobId);

        if (!FuncRegistry.TryGetValue(job.FuncName, out var fn))
        {
            return $"函数 {job.FuncName} 未注册";
        }

        switch (job.JobType)
        {
            case "cron":
            {
                if (job.CronExpression == null)
                {
                    return "cron类型任务必须提供cron表达式";
                }
                string spec;
                try
                {
                    spec = BuildCronSpec(job.CronExpression);
                }
                catch (Exception ex)
                {
                    return ex.Message;
                }
                CronExpression expr;
                try
                {
                    expr = CronExpression.Parse(spec, CronFormat.IncludeSeconds);
                }
                catch (CronFormatException ex)
                {
                    return ex.Message;
                }
                var next = CronNext(expr);
                lock (Mu)
                {
                    Entries[job.JobId] = new CronEntry
                    {
                        Fn = fn,
                        IsInterval = false,
                        Expr = expr,
                        Next = next ?? DateTime.MinValue,
                    };
                }
                if (next != null)
                {
                    UpdateNextRunTime(job.JobId, next.Value);
                }
                return null;
            }
            case "interval":
            {
                if (job.IntervalSeconds == null)
                {
                    return "interval类型任务必须提供间隔秒数";
                }
                var secs = job.IntervalSeconds.Value;
                if (secs <= 0)
                {
                    return "interval_seconds must be positive";
                }
                var next = TruncateToSecond(NowInTz()).AddSeconds(secs);
                lock (Mu)
                {
                    Entries[job.JobId] = new CronEntry
                    {
                        Fn = fn,
                        IsInterval = true,
                        IntervalSeconds = secs,
                        Next = next,
                    };
                }
                UpdateNextRunTime(job.JobId, next);
                return null;
            }
            case "date":
            {
                if (job.RunDate == null)
                {
                    return "date类型任务必须提供run_date";
                }
                var rd = job.RunDate.Value;
                var runAt = new DateTime(rd.Ticks, DateTimeKind.Unspecified);
                if (runAt <= NowInTz())
                {
                    // 过期 run_date：不排程
                    return null;
                }
                lock (Mu)
                {
                    DateEntries[job.JobId] = (runAt, fn);
                }
                UpdateNextRunTime(job.JobId, runAt);
                return null;
            }
            default:
                return $"invalid job type: {job.JobType}";
        }
    }

    public static void RemoveJob(string jobId)
    {
        lock (Mu)
        {
            Entries.Remove(jobId);
            DateEntries.Remove(jobId);
        }
    }

    public static void PauseJob(string jobId) => RemoveJob(jobId);

    /// <summary>返回任务下次运行时间（wall-clock）；无排程返回 null。</summary>
    public static DateTime? GetJobNextRun(string jobId)
    {
        lock (Mu)
        {
            if (Entries.TryGetValue(jobId, out var entry))
            {
                return entry.Next;
            }
            if (DateEntries.TryGetValue(jobId, out var d))
            {
                return d.RunAt;
            }
        }
        return null;
    }

    private static void RunJobFunc(Func<string?> fn)
    {
        try
        {
            fn();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Job execution failed: {ex.Message}");
        }
    }

    private static async Task TickLoop(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(100, token);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            var toRun = new List<Func<string?>>();
            try
            {
                var now = NowInTz();
                lock (Mu)
                {
                    foreach (var e in Entries.Values)
                    {
                        if (e.Next == DateTime.MinValue) continue;
                        if (e.Next <= now)
                        {
                            toRun.Add(e.Fn);
                            if (e.IsInterval)
                            {
                                e.Next = TruncateToSecond(now).AddSeconds(e.IntervalSeconds);
                            }
                            else
                            {
                                e.Next = CronNext(e.Expr!) ?? DateTime.MinValue;
                            }
                        }
                    }
                    if (DateEntries.Count > 0)
                    {
                        foreach (var kv in DateEntries.ToList())
                        {
                            if (kv.Value.RunAt <= now)
                            {
                                DateEntries.Remove(kv.Key);
                                toRun.Add(kv.Value.Fn);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[scheduler] tick error: {ex.Message}");
            }

            foreach (var fn in toRun)
            {
                var f = fn;
                _ = Task.Run(() => RunJobFunc(f));
            }
        }
    }

    /// <summary>立即执行任务（记录 JobLog 并更新统计）；成功返回 null，失败返回错误文案。</summary>
    public static string? RunJobNow(string jobId)
    {
        Job? job;
        try
        {
            using var conn = Db.Open();
            job = conn.QueryFirstOrDefault<Job>(
                "SELECT * FROM foadmin_sys_job WHERE job_id = @jobId ORDER BY id LIMIT 1", new { jobId });
        }
        catch (Exception)
        {
            job = null;
        }
        if (job == null)
        {
            return $"Job {jobId} not found";
        }
        if (!FuncRegistry.TryGetValue(job.FuncName, out var fn))
        {
            return $"函数 {job.FuncName} 未注册";
        }
        ExecuteJob(job, fn);
        return null;
    }

    private static void ExecuteJob(Job job, Func<string?> fn)
    {
        var startTime = DateTime.Now;

        var status = 1;
        var result = "";
        var errMsg = "";
        var traceback = "";

        try
        {
            var res = fn();
            if (!string.IsNullOrEmpty(res))
            {
                result = res!;
            }
            else
            {
                result = "执行成功";
            }
        }
        catch (Exception ex)
        {
            status = 0;
            errMsg = ex.Message;
            traceback = errMsg;
        }

        var endTime = DateTime.Now;
        var duration = (int)(endTime - startTime).TotalMilliseconds;

        string? resultPtr = null, errorPtr = null, tracebackPtr = null;
        if (status == 1)
        {
            resultPtr = result;
        }
        else
        {
            errorPtr = errMsg;
            tracebackPtr = traceback;
        }

        try
        {
            using var conn = Db.Open();
            conn.Execute(
                @"INSERT INTO foadmin_sys_job_log
                  (job_id, job_name, start_time, end_time, duration, status, result, error, traceback, created_at)
                  VALUES (@JobId, @JobName, @StartTime, @EndTime, @Duration, @Status, @Result, @Error, @Traceback, @CreatedAt)",
                new
                {
                    job.JobId,
                    job.Name,
                    StartTime = startTime,
                    EndTime = endTime,
                    Duration = duration,
                    Status = status,
                    Result = resultPtr,
                    Error = errorPtr,
                    Traceback = tracebackPtr,
                    CreatedAt = DateTime.Now,
                });

            // 更新任务统计（对齐 GORM：创建/更新时自动刷新 updated_at）
            conn.Execute(
                @"UPDATE foadmin_sys_job
                  SET last_run_time = @startTime, run_count = run_count + 1, updated_at = @now
                  WHERE job_id = @jobId",
                new { startTime, now = DateTime.Now, jobId = job.JobId });
            if (status == 0)
            {
                conn.Execute(
                    "UPDATE foadmin_sys_job SET fail_count = fail_count + 1, updated_at = @now WHERE job_id = @jobId",
                    new { now = DateTime.Now, jobId = job.JobId });
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[scheduler] executeJob db error: {ex.Message}");
        }
    }
}

/// <summary>宿主生命周期钩子：启动时启动调度器并加载启用任务，关闭时停止。</summary>
public sealed class SchedulerHostedService : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        JobScheduler.StartScheduler();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        JobScheduler.ShutdownScheduler();
        return Task.CompletedTask;
    }
}
