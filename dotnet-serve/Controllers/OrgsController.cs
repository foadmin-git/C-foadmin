using System.Text.Json.Serialization;
using Dapper;
using DotnetServe.Data;
using DotnetServe.Models;
using DotnetServe.Security;
using DotnetServe.Utils;
using Microsoft.AspNetCore.Mvc;

namespace DotnetServe.Controllers;

[Route("api/admin/system/orgs")]
public class OrgsController : ControllerBase
{
    private const string Perm = "central-auth-org-orgmgmt:view";

    private sealed class OrgNode
    {
        [JsonPropertyName("id")] public long Id { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("code")] public string? Code { get; set; }
        [JsonPropertyName("sort")] public int Sort { get; set; }
        [JsonPropertyName("status")] public int Status { get; set; }
        [JsonPropertyName("parent_id")] public long? ParentId { get; set; }
        [JsonPropertyName("children")] public List<OrgNode> Children { get; set; } = new();
    }

    // GET /api/admin/system/orgs/tree
    [HttpGet("tree")]
    [RequirePerm(Perm)]
    public IActionResult OrgTree()
    {
        using var conn = Db.Open();
        var rows = conn.Query<SysDept>("SELECT * FROM foadmin_sys_dept").ToList();
        var map = new Dictionary<long, OrgNode>();
        foreach (var r in rows)
        {
            map[r.Id] = new OrgNode
            {
                Id = r.Id,
                Name = r.Name,
                Code = r.Code,
                Sort = r.Sort,
                Status = r.Status,
                ParentId = r.ParentId,
                Children = new List<OrgNode>(),
            };
        }
        var roots = new List<OrgNode>();
        foreach (var r in rows)
        {
            var node = map[r.Id];
            if (r.ParentId != null && r.ParentId.Value != 0 && map.TryGetValue(r.ParentId.Value, out var parent))
            {
                parent.Children.Add(node);
                continue;
            }
            roots.Add(node);
        }
        SortOrgRecursive(roots);
        return Api.OkData(new Dictionary<string, object?> { ["items"] = roots });
    }

    private static void SortOrgRecursive(List<OrgNode> nodes)
    {
        for (var i = 0; i < nodes.Count; i++)
        {
            for (var j = i + 1; j < nodes.Count; j++)
            {
                if (nodes[i].Sort > nodes[j].Sort ||
                    (nodes[i].Sort == nodes[j].Sort && nodes[i].Id > nodes[j].Id))
                {
                    (nodes[i], nodes[j]) = (nodes[j], nodes[i]);
                }
            }
        }
        foreach (var node in nodes)
        {
            SortOrgRecursive(node.Children);
        }
    }

    // POST /api/admin/system/orgs
    [HttpPost("")]
    [RequirePerm(Perm)]
    public IActionResult CreateOrg()
    {
        using var body = JsonBody.Read(HttpContext);
        if (!body.TryGetString("name", out var name))
        {
            return Api.BadRequest("请求参数错误");
        }
        var hasParent = body.TryGetInt64("parent_id", out var parentId);
        var hasCode = body.TryGetString("code", out var code);
        var hasSort = body.TryGetInt("sort", out var sort);
        var hasStatus = body.TryGetInt("status", out var status);

        using var conn = Db.Open();
        conn.Execute(
            "INSERT INTO foadmin_sys_dept (parent_id, name, code, sort, status) VALUES (@ParentId, @Name, @Code, @Sort, @Status)",
            new
            {
                ParentId = hasParent ? parentId : null,
                Name = name,
                Code = hasCode ? code : null,
                Sort = hasSort ? sort!.Value : 0,
                Status = hasStatus ? status!.Value : 1,
            });
        var id = conn.ExecuteScalar<long>("SELECT LAST_INSERT_ID()");
        return Api.OkId(id);
    }

    // PUT /api/admin/system/orgs/{id}
    [HttpPut("{id}")]
    [RequirePerm(Perm)]
    public IActionResult UpdateOrg(long id)
    {
        using var body = JsonBody.Read(HttpContext);
        if (!body.TryGetString("name", out var name))
        {
            return Api.BadRequest("请求参数错误");
        }
        var hasParent = body.TryGetInt64("parent_id", out var parentId);
        var hasCode = body.TryGetString("code", out var code);
        var hasSort = body.TryGetInt("sort", out var sort);
        var hasStatus = body.TryGetInt("status", out var status);

        using var conn = Db.Open();
        var dept = conn.QueryFirstOrDefault<long?>(
            "SELECT id FROM foadmin_sys_dept WHERE id = @id LIMIT 1", new { id });
        if (dept == null) return Api.NotFound("组织不存在");

        conn.Execute(
            "UPDATE foadmin_sys_dept SET parent_id = @ParentId, name = @Name, code = @Code, sort = @Sort, status = @Status WHERE id = @Id",
            new
            {
                Id = id,
                ParentId = hasParent ? parentId : null,
                Name = name,
                Code = hasCode ? code : null,
                Sort = hasSort ? sort!.Value : 0,
                Status = hasStatus ? status!.Value : 1,
            });
        return Api.Ok();
    }

    // DELETE /api/admin/system/orgs/{id}
    [HttpDelete("{id}")]
    [RequirePerm(Perm)]
    public IActionResult DeleteOrg(long id)
    {
        using var conn = Db.Open();
        var child = conn.QueryFirstOrDefault<long?>(
            "SELECT id FROM foadmin_sys_dept WHERE parent_id = @id LIMIT 1", new { id });
        if (child != null) return Api.BadRequest("请先删除子节点");

        var dept = conn.QueryFirstOrDefault<long?>(
            "SELECT id FROM foadmin_sys_dept WHERE id = @id LIMIT 1", new { id });
        if (dept == null) return Api.NotFound("组织不存在");
        conn.Execute("DELETE FROM foadmin_sys_dept WHERE id = @id", new { id });
        return Api.Ok();
    }
}
