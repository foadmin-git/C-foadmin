using Dapper;
using DotnetServe.Data;
using DotnetServe.Models;
using DotnetServe.Security;
using DotnetServe.Utils;
using Microsoft.AspNetCore.Mvc;

namespace DotnetServe.Controllers;

[Route("api/admin/system/levels")]
public class LevelsController : ControllerBase
{
    private const string Perm = "central-auth-org-level:view";

    // GET /api/admin/system/levels
    [HttpGet("")]
    [RequirePerm(Perm)]
    public IActionResult ListLevels()
    {
        using var conn = Db.Open();
        var levels = conn.Query<SysLevel>(
            "SELECT * FROM foadmin_sys_level ORDER BY weight DESC, id ASC").ToList();
        var items = levels.Select(l => new Dictionary<string, object?>
        {
            ["id"] = l.Id,
            ["name"] = l.Name,
            ["code"] = l.Code,
            ["weight"] = l.Weight,
        }).ToList();
        return Api.OkData(new Dictionary<string, object?> { ["items"] = items });
    }

    // POST /api/admin/system/levels
    [HttpPost("")]
    [RequirePerm(Perm)]
    public IActionResult CreateLevel()
    {
        using var body = JsonBody.Read(HttpContext);
        if (!body.TryGetString("name", out var name) || !body.TryGetString("code", out var code))
        {
            return Api.BadRequest("请求参数错误");
        }
        var hasWeight = body.TryGetInt("weight", out var weight);

        using var conn = Db.Open();
        var exists = conn.QueryFirstOrDefault<long?>(
            "SELECT id FROM foadmin_sys_level WHERE code = @code LIMIT 1", new { code = code ?? "" });
        if (exists != null) return Api.BadRequest("层级编码已存在");

        conn.Execute(
            "INSERT INTO foadmin_sys_level (name, code, weight) VALUES (@name, @code, @weight)",
            new { name = name ?? "", code = code ?? "", weight = hasWeight ? weight!.Value : 0 });
        var id = conn.ExecuteScalar<long>("SELECT LAST_INSERT_ID()");
        return Api.OkId(id);
    }

    // PUT /api/admin/system/levels/{id}
    [HttpPut("{id}")]
    [RequirePerm(Perm)]
    public IActionResult UpdateLevel(long id)
    {
        using var body = JsonBody.Read(HttpContext);
        if (!body.TryGetString("name", out var name) || !body.TryGetString("code", out var code))
        {
            return Api.BadRequest("请求参数错误");
        }
        var hasWeight = body.TryGetInt("weight", out var weight);

        using var conn = Db.Open();
        var lv = conn.QueryFirstOrDefault<long?>(
            "SELECT id FROM foadmin_sys_level WHERE id = @id LIMIT 1", new { id });
        if (lv == null) return Api.NotFound("层级不存在");

        conn.Execute(
            "UPDATE foadmin_sys_level SET name = @name, code = @code, weight = @weight WHERE id = @id",
            new { id, name = name ?? "", code = code ?? "", weight = hasWeight ? weight!.Value : 0 });
        return Api.Ok();
    }

    // DELETE /api/admin/system/levels/{id}
    [HttpDelete("{id}")]
    [RequirePerm(Perm)]
    public IActionResult DeleteLevel(long id)
    {
        using var conn = Db.Open();
        var lv = conn.QueryFirstOrDefault<long?>(
            "SELECT id FROM foadmin_sys_level WHERE id = @id LIMIT 1", new { id });
        if (lv == null) return Api.NotFound("层级不存在");
        conn.Execute("DELETE FROM foadmin_sys_level WHERE id = @id", new { id });
        return Api.Ok();
    }
}
