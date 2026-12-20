using System.Text.Json.Serialization;
using DotnetServe.Json;

namespace DotnetServe.Models;

public class User
{
    public long Id { get; set; }
    public string Username { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string? NickName { get; set; }
    public long? AvatarFileId { get; set; }
    public string? AvatarUrl { get; set; }
    public long? DeptId { get; set; }
    public long? LevelId { get; set; }
    public int Status { get; set; }
    public int IsDemo { get; set; }
}

public class Role
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public int Status { get; set; }
    public int Sort { get; set; }
}

public class Permission
{
    public long Id { get; set; }
    public string Type { get; set; } = "";
    public string? Platform { get; set; }
    public string Name { get; set; } = "";
    public string? Code { get; set; }
    public string? Method { get; set; }
    public string? Path { get; set; }
    public long? ParentId { get; set; }
    public string? Icon { get; set; }
    public string? RouteName { get; set; }
    public string? RoutePath { get; set; }
    public string? RouteComponent { get; set; }
    public int RouteCache { get; set; }
    public int Visible { get; set; }
    public int Sort { get; set; }
}

public class UserRole
{
    public long UserId { get; set; }
    public long RoleId { get; set; }
}

public class RolePerm
{
    public long RoleId { get; set; }
    public long PermId { get; set; }
}

public class SysDept
{
    public long Id { get; set; }
    public long? ParentId { get; set; }
    public string Name { get; set; } = "";
    public string? Code { get; set; }
    public int Sort { get; set; }
    public int Status { get; set; }
}

public class SysLevel
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string Code { get; set; } = "";
    public int Weight { get; set; }
}

public class MediaFile
{
    public long Id { get; set; }
    public long? DirId { get; set; }
    public string Filename { get; set; } = "";
    public string? Ext { get; set; }
    public string? Mime { get; set; }
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    public int? Width { get; set; }
    public int? Height { get; set; }
    public int? Duration { get; set; }
    public string Storage { get; set; } = "";
    public string Path { get; set; } = "";
    public string? Url { get; set; }
    public long UploaderId { get; set; }
    public string? Remark { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? DeletedAt { get; set; }
}

public class MediaDir
{
    [JsonPropertyName("id")] public long Id { get; set; }
    [JsonPropertyName("parent_id")] public long? ParentId { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("sort")] public int Sort { get; set; }
}

public class MediaConvertCache
{
    public long Id { get; set; }
    public string Kind { get; set; } = "";
    public string SrcSha256 { get; set; } = "";
    public string? Html { get; set; }
    public string? FileIds { get; set; }
    public int? Pages { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class DictType
{
    [JsonPropertyName("id")] public long Id { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("code")] public string Code { get; set; } = "";
    [JsonPropertyName("description")] public string? Description { get; set; }
    [JsonPropertyName("status")] public int Status { get; set; }
    [JsonPropertyName("sort")] public int Sort { get; set; }
}

public class DictData
{
    [JsonPropertyName("id")] public long Id { get; set; }
    [JsonPropertyName("type_code")] public string TypeCode { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("value")] public string Value { get; set; } = "";
    [JsonPropertyName("tag_type")] public string? TagType { get; set; }
    [JsonPropertyName("css_class")] public string? CssClass { get; set; }
    [JsonPropertyName("remark")] public string? Remark { get; set; }
    [JsonPropertyName("status")] public int Status { get; set; }
    [JsonPropertyName("sort")] public int Sort { get; set; }
}

public class SysConfig
{
    public long Id { get; set; }
    public string Category { get; set; } = "";
    public string Key { get; set; } = "";
    public string? Value { get; set; }
    public string ValueType { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string? Options { get; set; }
    public string? DefaultValue { get; set; }
    public int IsPublic { get; set; }
    public int IsEncrypted { get; set; }
    public int Sort { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public long? UpdatedBy { get; set; }
}

public class Job
{
    [JsonPropertyName("id")] public long Id { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("job_id")] public string JobId { get; set; } = "";
    [JsonPropertyName("job_type")] public string JobType { get; set; } = "";
    [JsonPropertyName("func_name")] public string FuncName { get; set; } = "";
    [JsonPropertyName("func_args")] public string? FuncArgs { get; set; }
    [JsonPropertyName("func_kwargs")] public string? FuncKwargs { get; set; }
    [JsonPropertyName("cron_expression")] public string? CronExpression { get; set; }
    [JsonPropertyName("interval_seconds")] public int? IntervalSeconds { get; set; }
    [JsonPropertyName("run_date")] public DateTime? RunDate { get; set; }
    [JsonPropertyName("status")] public int Status { get; set; }
    [JsonPropertyName("description")] public string? Description { get; set; }
    [JsonPropertyName("remark")] public string? Remark { get; set; }
    [JsonPropertyName("last_run_time")] public DateTime? LastRunTime { get; set; }
    [JsonPropertyName("next_run_time")] public DateTime? NextRunTime { get; set; }
    [JsonPropertyName("run_count")] public int RunCount { get; set; }
    [JsonPropertyName("fail_count")] public int FailCount { get; set; }
    [JsonPropertyName("created_at")] public DateTime CreatedAt { get; set; }
    [JsonPropertyName("updated_at")] public DateTime UpdatedAt { get; set; }
}

public class JobLog
{
    [JsonPropertyName("id")] public long Id { get; set; }
    [JsonPropertyName("job_id")] public string JobId { get; set; } = "";
    [JsonPropertyName("job_name")] public string JobName { get; set; } = "";
    [JsonPropertyName("start_time")] public DateTime StartTime { get; set; }
    [JsonPropertyName("end_time")] public DateTime? EndTime { get; set; }
    [JsonPropertyName("duration")] public int? Duration { get; set; }
    [JsonPropertyName("status")] public int Status { get; set; }
    [JsonPropertyName("result")] public string? Result { get; set; }
    [JsonPropertyName("error")] public string? Error { get; set; }
    [JsonPropertyName("traceback")] public string? Traceback { get; set; }
    [JsonPropertyName("created_at")] public DateTime CreatedAt { get; set; }
}

public class LoginLog
{
    [JsonPropertyName("id")] public long Id { get; set; }
    [JsonPropertyName("trace_id")] public string TraceId { get; set; } = "";
    [JsonPropertyName("actor_id")] public long? ActorId { get; set; }
    [JsonPropertyName("actor_name")] public string? ActorName { get; set; }
    [JsonPropertyName("ip")] public string? Ip { get; set; }
    [JsonPropertyName("user_agent")] public string? UserAgent { get; set; }
    [JsonPropertyName("status")] public string Status { get; set; } = "";
    [JsonPropertyName("message")] public string? Message { get; set; }
    [JsonPropertyName("created_at")] public DateTime CreatedAt { get; set; }
}

public class AuditLog
{
    [JsonPropertyName("id")] public long Id { get; set; }
    [JsonPropertyName("trace_id")] public string TraceId { get; set; } = "";
    [JsonPropertyName("level")] public string Level { get; set; } = "";
    [JsonPropertyName("actor_id")] public long? ActorId { get; set; }
    [JsonPropertyName("actor_name")] public string? ActorName { get; set; }
    [JsonPropertyName("actor_roles")] public RawJson ActorRoles { get; set; }
    [JsonPropertyName("ip")] public string? Ip { get; set; }
    [JsonPropertyName("user_agent")] public string? UserAgent { get; set; }
    [JsonPropertyName("method")] public string? Method { get; set; }
    [JsonPropertyName("path")] public string? Path { get; set; }
    [JsonPropertyName("action")] public string Action { get; set; } = "";
    [JsonPropertyName("resource_type")] public string ResourceType { get; set; } = "";
    [JsonPropertyName("resource_id")] public string? ResourceId { get; set; }
    [JsonPropertyName("status")] public string Status { get; set; } = "";
    [JsonPropertyName("http_status")] public int? HttpStatus { get; set; }
    [JsonPropertyName("latency_ms")] public int? LatencyMs { get; set; }
    [JsonPropertyName("message")] public string? Message { get; set; }
    [JsonPropertyName("diff_before")] public RawJson DiffBefore { get; set; }
    [JsonPropertyName("diff_after")] public RawJson DiffAfter { get; set; }
    [JsonPropertyName("extra")] public RawJson Extra { get; set; }
    [JsonPropertyName("created_at")] public DateTime CreatedAt { get; set; }
}
