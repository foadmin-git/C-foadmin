using Dapper;
using DotnetServe.Data;
using DotnetServe.Models;
using DotnetServe.Security;
using DotnetServe.Utils;
using Microsoft.AspNetCore.Mvc;

namespace DotnetServe.Controllers;

[Route("api/admin/system/roles")]
public class RolesController : ControllerBase
{
    private const string Perm = "central-auth-org-role:view";

    // GET /api/admin/system/roles
    [HttpGet("")]
    [RequirePerm(Perm)]
    public IActionResult ListRoles()
    {
        using var conn = Db.Open();
        var roles = conn.Query<Role>("SELECT * FROM foadmin_sys_role ORDER BY sort, id").ToList();
        var items = roles.Select(r => new Dictionary<string, object?>
        {
            ["id"] = r.Id,
            ["code"] = r.Code,
            ["name"] = r.Name,
            ["sort"] = r.Sort,
        }).ToList();
        return Api.OkData(new Dictionary<string, object?> { ["items"] = items });
    }

    // POST /api/admin/system/roles
    [HttpPost("")]
    [RequirePerm(Perm)]
    public IActionResult CreateRole()
    {
        using var body = JsonBody.Read(HttpContext);
        if (!body.TryGetString("code", out var code) || !body.TryGetString("name", out var name))
        {
            return Api.BadRequest("请求参数错误");
        }
        var hasSort = body.TryGetInt("sort", out var sort);

        using var conn = Db.Open();
        var exists = conn.QueryFirstOrDefault<long?>(
            "SELECT id FROM foadmin_sys_role WHERE code = @code LIMIT 1", new { code = code ?? "" });
        if (exists != null) return Api.BadRequest("角色编码已存在");

        conn.Execute(
            "INSERT INTO foadmin_sys_role (code, name, sort) VALUES (@code, @name, @sort)",
            new { code = code ?? "", name = name ?? "", sort = hasSort ? sort!.Value : 0 });
        var id = conn.ExecuteScalar<long>("SELECT LAST_INSERT_ID()");
        return Api.OkId(id);
    }

    // PUT /api/admin/system/roles/{rid}
    [HttpPut("{rid}")]
    [RequirePerm(Perm)]
    public IActionResult UpdateRole(long rid)
    {
        using var body = JsonBody.Read(HttpContext);
        if (!body.TryGetString("code", out _) || !body.TryGetString("name", out var name))
        {
            return Api.BadRequest("请求参数错误");
        }
        var hasSort = body.TryGetInt("sort", out var sort);

        using var conn = Db.Open();
        var role = conn.QueryFirstOrDefault<Role>(
            "SELECT * FROM foadmin_sys_role WHERE id = @rid LIMIT 1", new { rid });
        if (role == null) return Api.NotFound("角色不存在");

        role.Name = name ?? "";
        role.Sort = hasSort ? sort!.Value : 0;
        conn.Execute(
            "UPDATE foadmin_sys_role SET code = @Code, name = @Name, status = @Status, sort = @Sort WHERE id = @Id",
            role);
        return Api.Ok();
    }

    // DELETE /api/admin/system/roles/{rid}
    [HttpDelete("{rid}")]
    [RequirePerm(Perm)]
    public IActionResult DeleteRole(long rid)
    {
        using var conn = Db.Open();
        var role = conn.QueryFirstOrDefault<long?>(
            "SELECT id FROM foadmin_sys_role WHERE id = @rid LIMIT 1", new { rid });
        if (role == null) return Api.NotFound("角色不存在");
        conn.Execute("DELETE FROM foadmin_rel_role_perm WHERE role_id = @rid", new { rid });
        conn.Execute("DELETE FROM foadmin_sys_role WHERE id = @rid", new { rid });
        return Api.Ok();
    }

    // GET /api/admin/system/roles/{rid}/perms
    [HttpGet("{rid}/perms")]
    [RequirePerm(Perm)]
    public IActionResult GetRolePerms(long rid)
    {
        using var conn = Db.Open();
        var role = conn.QueryFirstOrDefault<long?>(
            "SELECT id FROM foadmin_sys_role WHERE id = @rid LIMIT 1", new { rid });
        if (role == null) return Api.NotFound("角色不存在");

        var selected = conn.Query<long>(
            "SELECT perm_id FROM foadmin_rel_role_perm WHERE role_id = @rid", new { rid }).ToList();
        var allPerms = conn.Query<Permission>(
            "SELECT * FROM foadmin_sys_permission WHERE platform = @platform ORDER BY type, sort",
            new { platform = "admin" }).ToList();
        var all = allPerms.Select(p => new Dictionary<string, object?>
        {
            ["id"] = p.Id,
            ["type"] = p.Type,
            ["name"] = p.Name,
            ["code"] = p.Code,
            ["parent_id"] = p.ParentId,
        }).ToList();
        return Api.OkData(new Dictionary<string, object?> { ["all"] = all, ["selected"] = selected });
    }

    // PUT /api/admin/system/roles/{rid}/perms
    [HttpPut("{rid}/perms")]
    [RequirePerm(Perm)]
    public IActionResult BindRolePerms(long rid)
    {
        using var body = JsonBody.Read(HttpContext);
        if (!body.TryGetInt64Array("perm_ids", out var permIds))
        {
            return Api.BadRequest("请求参数错误");
        }

        using var conn = Db.Open();
        var role = conn.QueryFirstOrDefault<long?>(
            "SELECT id FROM foadmin_sys_role WHERE id = @rid LIMIT 1", new { rid });
        if (role == null) return Api.NotFound("角色不存在");

        conn.Execute("DELETE FROM foadmin_rel_role_perm WHERE role_id = @rid", new { rid });
        var seen = new HashSet<long>();
        foreach (var pid in permIds!)
        {
            if (!seen.Add(pid)) continue;
            conn.Execute(
                "INSERT INTO foadmin_rel_role_perm (role_id, perm_id) VALUES (@rid, @pid)", new { rid, pid });
        }
        return Api.Ok();
    }
}
