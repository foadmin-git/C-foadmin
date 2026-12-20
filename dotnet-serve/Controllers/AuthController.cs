using System.Globalization;
using Dapper;
using DotnetServe.Data;
using DotnetServe.Models;
using DotnetServe.Security;
using DotnetServe.Utils;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace DotnetServe.Controllers;

[Route("api/common")]
public class AuthController : ControllerBase
{
    private sealed class FailEntry
    {
        public int Count;
        public DateTime LastFail;
    }

    private sealed class RateEntry
    {
        public int Count;
        public DateTime Start;
    }

    private static readonly object Mu = new();
    private static readonly Dictionary<string, FailEntry> FailedAttempts = new();
    private static readonly Dictionary<string, DateTime> LockedUsers = new();
    private static readonly Dictionary<string, RateEntry> RateLimit = new();

    // POST /api/common/login
    [HttpPost("login")]
    public IActionResult Login()
    {
        using var body = JsonBody.Read(HttpContext);
        if (!body.TryGetString("username", out var username) || !body.TryGetString("password", out var password))
        {
            return Api.BadRequest("请求参数错误");
        }
        username ??= "";
        password ??= "";

        // Rate limit
        var rateLimitRequests = ConfigCache.GetConfigInt("login_rate_limit_requests", 20);
        if (rateLimitRequests == 0) rateLimitRequests = 20;
        var rateLimitWindow = ConfigCache.GetConfigInt("login_rate_limit_window", 60);
        if (rateLimitWindow == 0) rateLimitWindow = 60;
        var clientIp = HttpHelpers.ClientIp(HttpContext);
        var now = DateTime.Now;

        int rateCount;
        lock (Mu)
        {
            if (!RateLimit.TryGetValue(clientIp, out var entry) ||
                (now - entry.Start) > TimeSpan.FromSeconds(rateLimitWindow))
            {
                entry = new RateEntry { Count = 0, Start = now };
            }
            entry.Count++;
            RateLimit[clientIp] = entry;
            rateCount = entry.Count;
        }
        if (rateCount > rateLimitRequests)
        {
            return Api.TooManyRequests("请求过于频繁，请稍后再试");
        }

        var maxFails = ConfigCache.GetConfigInt("login_max_fails", 5);
        if (maxFails == 0) maxFails = 5;
        var lockSeconds = ConfigCache.GetConfigInt("login_lock_seconds", 600);
        if (lockSeconds == 0) lockSeconds = 600;

        // Check lock
        lock (Mu)
        {
            if (LockedUsers.TryGetValue(username, out var lockUntil) && lockUntil > now)
            {
                return Api.Forbidden("该账号已被锁定，请稍后再试");
            }
        }

        User? user = null;
        try
        {
            using var conn = Db.Open();
            user = conn.QueryFirstOrDefault<User>(
                "SELECT * FROM foadmin_sys_user WHERE username = @username ORDER BY id LIMIT 1",
                new { username });
        }
        catch
        {
            user = null;
        }

        if (user == null || !PasswordHasher.VerifyPassword(password, user.PasswordHash))
        {
            bool lockedOut;
            lock (Mu)
            {
                if (!FailedAttempts.TryGetValue(username, out var fe))
                {
                    fe = new FailEntry();
                }
                if ((now - fe.LastFail) > TimeSpan.FromSeconds(lockSeconds))
                {
                    fe.Count = 0;
                }
                fe.Count++;
                fe.LastFail = now;
                FailedAttempts[username] = fe;
                lockedOut = fe.Count >= maxFails;
                if (lockedOut)
                {
                    LockedUsers[username] = now.AddSeconds(lockSeconds);
                    FailedAttempts.Remove(username);
                }
            }
            return lockedOut
                ? Api.Forbidden("密码错误次数过多，账号已锁定，请稍后再试")
                : Api.BadRequest("用户名或密码错误");
        }

        // Success: clear failures
        lock (Mu)
        {
            FailedAttempts.Remove(username);
            LockedUsers.Remove(username);
        }

        var (roles, perms) = LoadUserPerms(user.Id);
        var isDemo = user.IsDemo == 1;
        string token;
        try
        {
            token = JwtService.CreateToken(user.Id.ToString(CultureInfo.InvariantCulture), roles, perms, user.Username, isDemo);
        }
        catch
        {
            return Api.ServerError("token creation failed");
        }

        using var conn2 = Db.Open();
        var avatarSha256 = GetAvatarSha256(conn2, user);
        return Api.OkData(new Dictionary<string, object?>
        {
            ["token"] = token,
            ["user"] = new Dictionary<string, object?>
            {
                ["id"] = user.Id,
                ["username"] = user.Username,
                ["nick_name"] = user.NickName,
                ["avatar_file_id"] = user.AvatarFileId,
                ["avatar_url"] = user.AvatarUrl,
                ["avatar_sha256"] = avatarSha256,
            },
            ["roles"] = roles,
            ["perms"] = perms,
            ["is_demo"] = isDemo,
        });
    }

    // GET /api/common/me
    [HttpGet("me")]
    [AuthRequired]
    public IActionResult Me()
    {
        var claims = AuthContext.CurrentClaims(HttpContext) ?? new JwtClaims();
        return Api.OkData(claims);
    }

    // POST /api/common/refresh
    [HttpPost("refresh")]
    [AuthRequired]
    public IActionResult Refresh()
    {
        var cl = AuthContext.CurrentClaims(HttpContext);
        long.TryParse(cl?.Sub ?? "", NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var userId);

        using var conn = Db.Open();
        var user = conn.QueryFirstOrDefault<User>(
            "SELECT * FROM foadmin_sys_user WHERE id = @userId LIMIT 1", new { userId });
        if (user == null) return Api.NotFound("用户不存在");

        var (roles, perms) = LoadUserPerms(user.Id);
        var isDemo = user.IsDemo == 1;
        string token;
        try
        {
            token = JwtService.CreateToken(user.Id.ToString(CultureInfo.InvariantCulture), roles, perms, user.Username, isDemo);
        }
        catch
        {
            return Api.ServerError("token creation failed");
        }

        var avatarSha256 = GetAvatarSha256(conn, user);
        return Api.OkData(new Dictionary<string, object?>
        {
            ["token"] = token,
            ["user"] = new Dictionary<string, object?>
            {
                ["id"] = user.Id,
                ["username"] = user.Username,
                ["nick_name"] = user.NickName,
                ["avatar_file_id"] = user.AvatarFileId,
                ["avatar_url"] = user.AvatarUrl,
                ["avatar_sha256"] = avatarSha256,
            },
            ["roles"] = roles,
            ["perms"] = perms,
            ["is_demo"] = isDemo,
        });
    }

    // GET /api/common/profile
    [HttpGet("profile")]
    [AuthRequired]
    public IActionResult GetProfile()
    {
        var cl = AuthContext.CurrentClaims(HttpContext);
        long.TryParse(cl?.Sub ?? "", NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var userId);

        using var conn = Db.Open();
        var user = conn.QueryFirstOrDefault<User>(
            "SELECT * FROM foadmin_sys_user WHERE id = @userId LIMIT 1", new { userId });
        if (user == null) return Api.NotFound("用户不存在");

        return Api.OkData(ProfileOut(user, GetAvatarSha256(conn, user)));
    }

    // PUT /api/common/profile
    [HttpPut("profile")]
    [AuthRequired]
    public IActionResult UpdateProfile()
    {
        var cl = AuthContext.CurrentClaims(HttpContext);
        long.TryParse(cl?.Sub ?? "", NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var userId);

        using var body = JsonBody.Read(HttpContext);
        var hasNick = body.TryGetString("nick_name", out var nickName);
        body.TryGetString("old_password", out var oldPassword);
        body.TryGetString("new_password", out var newPassword);
        var hasAvatarFile = body.TryGetInt64("avatar_file_id", out var avatarFileId);
        var hasAvatarUrl = body.TryGetString("avatar_url", out var avatarUrl);

        using var conn = Db.Open();
        var user = conn.QueryFirstOrDefault<User>(
            "SELECT * FROM foadmin_sys_user WHERE id = @userId LIMIT 1", new { userId });
        if (user == null) return Api.NotFound("用户不存在");

        // Update nick name
        if (hasNick)
        {
            var name = (nickName ?? "").Trim();
            user.NickName = name == "" ? null : name;
        }

        // Update avatar
        if (hasAvatarFile)
        {
            user.AvatarFileId = avatarFileId;
            user.AvatarUrl = null;
        }
        if (hasAvatarUrl)
        {
            var url = (avatarUrl ?? "").Trim();
            if (url != "")
            {
                user.AvatarUrl = url;
                user.AvatarFileId = null;
            }
            else
            {
                user.AvatarUrl = null;
            }
        }

        // Change password (empty strings are ignored)
        var oldPw = oldPassword ?? "";
        var newPw = newPassword ?? "";
        if (oldPw != "" || newPw != "")
        {
            if (oldPw == "" || newPw == "")
            {
                return Api.BadRequest("修改密码需要同时提供旧密码与新密码");
            }
            if (!PasswordHasher.VerifyPassword(oldPw, user.PasswordHash))
            {
                return Api.BadRequest("旧密码不正确");
            }
            var err = PasswordHasher.ValidatePasswordComplexity(newPw);
            if (err != null) return Api.BadRequest(err);
            user.PasswordHash = PasswordHasher.HashPassword(newPw);
        }

        conn.Execute(
            @"UPDATE foadmin_sys_user
              SET username = @Username, password_hash = @PasswordHash, nick_name = @NickName,
                  avatar_file_id = @AvatarFileId, avatar_url = @AvatarUrl, dept_id = @DeptId,
                  level_id = @LevelId, status = @Status, is_demo = @IsDemo
              WHERE id = @Id", user);

        return Api.OkData(ProfileOut(user, GetAvatarSha256(conn, user)));
    }

    private static Dictionary<string, object?> ProfileOut(User user, string? avatarSha256) => new()
    {
        ["id"] = user.Id,
        ["username"] = user.Username,
        ["nick_name"] = user.NickName,
        ["avatar_file_id"] = user.AvatarFileId,
        ["avatar_url"] = user.AvatarUrl,
        ["avatar_sha256"] = avatarSha256,
    };

    private static string? GetAvatarSha256(MySqlConnection conn, User user)
    {
        if (user.AvatarFileId == null) return null;
        try
        {
            return conn.QueryFirstOrDefault<string?>(
                "SELECT sha256 FROM foadmin_media_file WHERE id = @id LIMIT 1",
                new { id = user.AvatarFileId });
        }
        catch
        {
            return null;
        }
    }

    /// <summary>对应 Go loadUserPerms：按角色关联加载角色编码与权限（code 及 api 的 METHOD:path）。</summary>
    internal static (List<string> Roles, List<string> Perms) LoadUserPerms(long userId)
    {
        var roles = new List<string>();
        var perms = new List<string>();
        using var conn = Db.Open();

        var roleIds = conn.Query<long>(
            "SELECT role_id FROM foadmin_rel_user_role WHERE user_id = @userId", new { userId }).ToList();

        if (roleIds.Count > 0)
        {
            var roleModels = conn.Query<Role>(
                "SELECT * FROM foadmin_sys_role WHERE id IN @ids", new { ids = roleIds });
            foreach (var r in roleModels)
            {
                roles.Add(r.Code);
            }

            var permIds = conn.Query<long>(
                "SELECT perm_id FROM foadmin_rel_role_perm WHERE role_id IN @ids", new { ids = roleIds }).ToList();
            if (permIds.Count > 0)
            {
                var permissions = conn.Query<Permission>(
                    "SELECT * FROM foadmin_sys_permission WHERE id IN @ids", new { ids = permIds });
                foreach (var p in permissions)
                {
                    if (!string.IsNullOrEmpty(p.Code))
                    {
                        perms.Add(p.Code);
                    }
                    if (p.Type == "api" && p.Method != null && p.Path != null)
                    {
                        perms.Add($"{p.Method}:{p.Path}");
                    }
                }
            }
        }
        return (roles, perms);
    }
}
