using System.Globalization;
using Dapper;
using DotnetServe.Data;
using DotnetServe.Models;
using DotnetServe.Security;
using DotnetServe.Utils;
using Microsoft.AspNetCore.Mvc;

namespace DotnetServe.Controllers;

[Route("api/admin/system/users")]
public class UsersController : ControllerBase
{
    private const string Perm = "central-auth-org-user:view";

    private sealed class UserRow
    {
        public long Id { get; set; }
        public string Username { get; set; } = "";
        public string? NickName { get; set; }
        public long? DeptId { get; set; }
        public string? DeptName { get; set; }
        public long? LevelId { get; set; }
        public string? LevelName { get; set; }
        public int Status { get; set; }
        public int IsDemo { get; set; }
        public long? AvatarFileId { get; set; }
        public string? AvatarUrl { get; set; }
    }

    // GET /api/admin/system/users
    [HttpGet("")]
    [RequirePerm(Perm)]
    public IActionResult ListUsers()
    {
        var where = new List<string>();
        var p = new DynamicParameters();

        var kw = Query("kw");
        if (kw != "")
        {
            var like = "%" + kw + "%";
            where.Add("(u.username LIKE @kw OR u.nick_name LIKE @kw)");
            p.Add("kw", like);
        }
        var levelId = Query("level_id");
        if (levelId != "")
        {
            where.Add("u.level_id = @level_id");
            p.Add("level_id", levelId);
        }
        var status = Query("status");
        if (status != "")
        {
            where.Add("u.status = @status");
            p.Add("status", status);
        }
        var deptIdStr = Query("dept_id");
        if (deptIdStr != "")
        {
            ParseInt64(deptIdStr, out var did);
            var includeChild = true;
            var ic = Query("include_child");
            if (ic != "") includeChild = Atoi(ic) != 0;
            if (includeChild)
            {
                var ids = CollectDeptIds(did);
                if (ids.Count > 0)
                {
                    where.Add("u.dept_id IN @deptIds");
                    p.Add("deptIds", ids);
                }
                else
                {
                    where.Add("u.dept_id = @deptId");
                    p.Add("deptId", did);
                }
            }
            else
            {
                where.Add("u.dept_id = @deptId");
                p.Add("deptId", did);
            }
        }

        var page = Atoi(DefaultQuery("page", "1"));
        var size = Atoi(DefaultQuery("size", "10"));
        var whereSql = where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "";
        const string fromSql = " FROM foadmin_sys_user AS u" +
                               " LEFT JOIN foadmin_sys_dept d ON d.id = u.dept_id" +
                               " LEFT JOIN foadmin_sys_level l ON l.id = u.level_id";

        using var conn = Db.Open();
        var total = conn.ExecuteScalar<long>("SELECT COUNT(*)" + fromSql + whereSql, p);

        var sql = "SELECT u.*, d.name AS dept_name, l.name AS level_name" + fromSql + whereSql + " ORDER BY u.id DESC";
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

        var rows = conn.Query<UserRow>(sql, p).ToList();
        var items = rows.Select(r => new Dictionary<string, object?>
        {
            ["id"] = r.Id,
            ["username"] = r.Username,
            ["nick_name"] = r.NickName,
            ["dept_id"] = r.DeptId,
            ["dept_name"] = r.DeptName,
            ["level_id"] = r.LevelId,
            ["level_name"] = r.LevelName,
            ["status"] = r.Status,
            ["is_demo"] = r.IsDemo,
            ["avatar_file_id"] = r.AvatarFileId,
            ["avatar_url"] = r.AvatarUrl,
        }).ToList();
        return Api.Items(items, total);
    }

    // POST /api/admin/system/users
    [HttpPost("")]
    [RequirePerm(Perm)]
    public IActionResult CreateUser()
    {
        using var body = JsonBody.Read(HttpContext);
        if (!body.TryGetString("username", out var username))
        {
            return Api.BadRequest("请求参数错误");
        }
        username ??= "";
        var hasNick = body.TryGetString("nick_name", out var nickName);
        var hasPassword = body.TryGetString("password", out var password);
        var hasDept = body.TryGetInt64("dept_id", out var deptId);
        var hasLevel = body.TryGetInt64("level_id", out var levelId);
        var hasStatus = body.TryGetInt("status", out var status);
        var hasIsDemo = body.TryGetInt("is_demo", out var isDemo);
        var hasAvatarFile = body.TryGetInt64("avatar_file_id", out var avatarFileId);
        var hasAvatarUrl = body.TryGetString("avatar_url", out var avatarUrl);

        using var conn = Db.Open();
        var exists = conn.QueryFirstOrDefault<long?>(
            "SELECT id FROM foadmin_sys_user WHERE username = @username LIMIT 1", new { username });
        if (exists != null) return Api.BadRequest("用户名已存在");

        var pw = "123456";
        if (hasPassword && !string.IsNullOrEmpty(password))
        {
            pw = password!;
        }
        var err = PasswordHasher.ValidatePasswordComplexity(pw);
        if (err != null) return Api.BadRequest(err);

        var hashed = PasswordHasher.HashPassword(pw);
        var nick = username;
        if (hasNick && !string.IsNullOrEmpty(nickName))
        {
            nick = nickName!;
        }
        var st = 1;
        if (hasStatus) st = status!.Value;
        var demo = 0;
        if (hasIsDemo) demo = isDemo!.Value;

        conn.Execute(
            @"INSERT INTO foadmin_sys_user
              (username, password_hash, nick_name, avatar_file_id, avatar_url, dept_id, level_id, status, is_demo)
              VALUES (@Username, @PasswordHash, @NickName, @AvatarFileId, @AvatarUrl, @DeptId, @LevelId, @Status, @IsDemo)",
            new
            {
                Username = username,
                PasswordHash = hashed,
                NickName = nick,
                AvatarFileId = hasAvatarFile ? avatarFileId : null,
                AvatarUrl = hasAvatarUrl ? avatarUrl : null,
                DeptId = hasDept ? deptId : null,
                LevelId = hasLevel ? levelId : null,
                Status = st,
                IsDemo = demo,
            });
        var id = conn.ExecuteScalar<long>("SELECT LAST_INSERT_ID()");
        return Api.OkId(id);
    }

    // PUT /api/admin/system/users/{uid}
    [HttpPut("{uid}")]
    [RequirePerm(Perm)]
    public IActionResult UpdateUser(long uid)
    {
        using var body = JsonBody.Read(HttpContext);
        var hasUsername = body.TryGetString("username", out var username);
        var hasNick = body.TryGetString("nick_name", out var nickName);
        var hasPassword = body.TryGetString("password", out var password);
        var hasDept = body.TryGetInt64("dept_id", out var deptId);
        var hasLevel = body.TryGetInt64("level_id", out var levelId);
        var hasStatus = body.TryGetInt("status", out var status);
        var hasIsDemo = body.TryGetInt("is_demo", out var isDemo);
        var hasAvatarFile = body.TryGetInt64("avatar_file_id", out var avatarFileId);
        var hasAvatarUrl = body.TryGetString("avatar_url", out var avatarUrl);

        using var conn = Db.Open();
        var user = conn.QueryFirstOrDefault<User>(
            "SELECT * FROM foadmin_sys_user WHERE id = @uid LIMIT 1", new { uid });
        if (user == null) return Api.NotFound("用户不存在");

        if (hasUsername)
        {
            var dup = conn.QueryFirstOrDefault<long?>(
                "SELECT id FROM foadmin_sys_user WHERE username = @username AND id != @uid LIMIT 1",
                new { username = username ?? "", uid });
            if (dup != null) return Api.BadRequest("用户名已被占用");
            user.Username = username ?? "";
        }
        if (hasNick)
        {
            user.NickName = nickName;
        }
        if (hasDept) user.DeptId = deptId;
        if (hasLevel) user.LevelId = levelId;
        if (hasStatus) user.Status = status!.Value;
        if (hasIsDemo) user.IsDemo = isDemo!.Value;
        if (hasPassword && !string.IsNullOrEmpty(password))
        {
            var err = PasswordHasher.ValidatePasswordComplexity(password!);
            if (err != null) return Api.BadRequest(err);
            user.PasswordHash = PasswordHasher.HashPassword(password!);
        }
        if (hasAvatarFile) user.AvatarFileId = avatarFileId;
        if (hasAvatarUrl)
        {
            user.AvatarUrl = avatarUrl == "" ? null : avatarUrl;
        }

        conn.Execute(
            @"UPDATE foadmin_sys_user
              SET username = @Username, password_hash = @PasswordHash, nick_name = @NickName,
                  avatar_file_id = @AvatarFileId, avatar_url = @AvatarUrl, dept_id = @DeptId,
                  level_id = @LevelId, status = @Status, is_demo = @IsDemo
              WHERE id = @Id", user);
        return Api.Ok();
    }

    // DELETE /api/admin/system/users/{uid}
    [HttpDelete("{uid}")]
    [RequirePerm(Perm)]
    public IActionResult DeleteUser(long uid)
    {
        using var conn = Db.Open();
        var user = conn.QueryFirstOrDefault<long?>(
            "SELECT id FROM foadmin_sys_user WHERE id = @uid LIMIT 1", new { uid });
        if (user == null) return Api.NotFound("用户不存在");
        conn.Execute("DELETE FROM foadmin_rel_user_role WHERE user_id = @uid", new { uid });
        conn.Execute("DELETE FROM foadmin_sys_user WHERE id = @uid", new { uid });
        return Api.Ok();
    }

    // GET /api/admin/system/users/{uid}/roles
    [HttpGet("{uid}/roles")]
    [RequirePerm(Perm)]
    public IActionResult GetUserRoles(long uid)
    {
        using var conn = Db.Open();
        var roleIds = conn.Query<long>(
            "SELECT role_id FROM foadmin_rel_user_role WHERE user_id = @uid", new { uid }).ToList();
        var roles = conn.Query<Role>("SELECT * FROM foadmin_sys_role").ToList();
        var all = roles.Select(r => new Dictionary<string, object?>
        {
            ["id"] = r.Id,
            ["code"] = r.Code,
            ["name"] = r.Name,
        }).ToList();
        return Api.OkData(new Dictionary<string, object?> { ["all"] = all, ["selected"] = roleIds });
    }

    // PUT /api/admin/system/users/{uid}/roles
    [HttpPut("{uid}/roles")]
    [RequirePerm(Perm)]
    public IActionResult BindUserRoles(long uid)
    {
        using var body = JsonBody.Read(HttpContext);
        if (!body.TryGetInt64Array("role_ids", out var roleIds))
        {
            return Api.BadRequest("请求参数错误");
        }

        using var conn = Db.Open();
        var user = conn.QueryFirstOrDefault<long?>(
            "SELECT id FROM foadmin_sys_user WHERE id = @uid LIMIT 1", new { uid });
        if (user == null) return Api.NotFound("用户不存在");

        conn.Execute("DELETE FROM foadmin_rel_user_role WHERE user_id = @uid", new { uid });
        var seen = new HashSet<long>();
        foreach (var rid in roleIds!)
        {
            if (!seen.Add(rid)) continue;
            conn.Execute(
                "INSERT INTO foadmin_rel_user_role (user_id, role_id) VALUES (@uid, @rid)", new { uid, rid });
        }
        return Api.Ok();
    }

    private List<long> CollectDeptIds(long rootId)
    {
        using var conn = Db.Open();
        var rows = conn.Query<SysDept>("SELECT * FROM foadmin_sys_dept").ToList();
        var childrenMap = new Dictionary<long, List<long>>();
        foreach (var r in rows)
        {
            if (r.ParentId != null)
            {
                if (!childrenMap.TryGetValue(r.ParentId.Value, out var list))
                {
                    list = new List<long>();
                    childrenMap[r.ParentId.Value] = list;
                }
                list.Add(r.Id);
            }
        }
        var output = new List<long>();
        var stack = new Stack<long>();
        stack.Push(rootId);
        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            output.Add(cur);
            if (childrenMap.TryGetValue(cur, out var children))
            {
                foreach (var c in children) stack.Push(c);
            }
        }
        return output;
    }

    private string Query(string name) => HttpContext.Request.Query[name].FirstOrDefault() ?? "";

    private string DefaultQuery(string name, string defaultVal) =>
        HttpContext.Request.Query.TryGetValue(name, out var v) ? (v.FirstOrDefault() ?? "") : defaultVal;

    private static int Atoi(string s) =>
        int.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? n : 0;

    private static void ParseInt64(string s, out long n) =>
        long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out n);
}
