using Dapper;
using DotnetServe.Data;
using DotnetServe.Models;
using DotnetServe.Security;
using DotnetServe.Utils;
using Microsoft.AspNetCore.Mvc;

namespace DotnetServe.Controllers;

[Route("api/admin/system/perms")]
public class PermsController : ControllerBase
{
    private const string Perm = "central-auth-org-catalog:view";

    // GET /api/admin/system/perms
    [HttpGet("")]
    [RequirePerm(Perm)]
    public IActionResult ListPerms()
    {
        var platform = HttpContext.Request.Query.TryGetValue("platform", out var pv)
            ? (pv.FirstOrDefault() ?? "")
            : "admin";
        using var conn = Db.Open();
        var sql = "SELECT * FROM foadmin_sys_permission" +
                  (platform != "" ? " WHERE platform = @platform" : "") +
                  " ORDER BY type, sort";
        var perms = conn.Query<Permission>(sql, new { platform }).ToList();
        var items = perms.Select(p => new Dictionary<string, object?>
        {
            ["id"] = p.Id,
            ["type"] = p.Type,
            ["platform"] = p.Platform,
            ["name"] = p.Name,
            ["code"] = p.Code,
            ["method"] = p.Method,
            ["path"] = p.Path,
            ["parent_id"] = p.ParentId,
            ["icon"] = p.Icon,
            ["route_name"] = p.RouteName,
            ["route_path"] = p.RoutePath,
            ["route_component"] = p.RouteComponent,
            ["route_cache"] = p.RouteCache,
            ["visible"] = p.Visible,
            ["sort"] = p.Sort,
        }).ToList();
        return Api.OkData(new Dictionary<string, object?> { ["items"] = items });
    }

    // POST /api/admin/system/perms
    [HttpPost("")]
    [RequirePerm(Perm)]
    public IActionResult CreatePerm()
    {
        using var body = JsonBody.Read(HttpContext);
        if (!body.TryGetString("type", out var type) ||
            !body.TryGetString("platform", out var platform) ||
            !body.TryGetString("name", out var name))
        {
            return Api.BadRequest("请求参数错误");
        }
        var hasCode = body.TryGetString("code", out var code);
        var hasMethod = body.TryGetString("method", out var method);
        var hasPath = body.TryGetString("path", out var path);
        var hasParent = body.TryGetInt64("parent_id", out var parentId);
        var hasIcon = body.TryGetString("icon", out var icon);
        var hasRouteName = body.TryGetString("route_name", out var routeName);
        var hasRoutePath = body.TryGetString("route_path", out var routePath);
        var hasRouteComponent = body.TryGetString("route_component", out var routeComponent);
        var hasRouteCache = body.TryGetInt("route_cache", out var routeCache);
        var hasVisible = body.TryGetInt("visible", out var visible);
        var hasSort = body.TryGetInt("sort", out var sort);

        using var conn = Db.Open();
        conn.Execute(
            @"INSERT INTO foadmin_sys_permission
              (type, platform, name, code, method, path, parent_id, icon,
               route_name, route_path, route_component, route_cache, visible, sort)
              VALUES (@Type, @Platform, @Name, @Code, @Method, @Path, @ParentId, @Icon,
                      @RouteName, @RoutePath, @RouteComponent, @RouteCache, @Visible, @Sort)",
            new
            {
                Type = type,
                Platform = platform,
                Name = name,
                Code = hasCode ? code : null,
                Method = hasMethod ? method : null,
                Path = hasPath ? path : null,
                ParentId = hasParent ? parentId : null,
                Icon = hasIcon ? icon : null,
                RouteName = hasRouteName ? routeName : null,
                RoutePath = hasRoutePath ? routePath : null,
                RouteComponent = hasRouteComponent ? routeComponent : null,
                RouteCache = hasRouteCache ? routeCache!.Value : 0,
                Visible = hasVisible ? visible!.Value : 1,
                Sort = hasSort ? sort!.Value : 0,
            });
        var id = conn.ExecuteScalar<long>("SELECT LAST_INSERT_ID()");
        return Api.OkId(id);
    }

    // PUT /api/admin/system/perms/{pid}
    [HttpPut("{pid}")]
    [RequirePerm(Perm)]
    public IActionResult UpdatePerm(long pid)
    {
        using var body = JsonBody.Read(HttpContext);
        if (!body.TryGetString("type", out var type) ||
            !body.TryGetString("platform", out var platform) ||
            !body.TryGetString("name", out var name))
        {
            return Api.BadRequest("请求参数错误");
        }
        var hasCode = body.TryGetString("code", out var code);
        var hasMethod = body.TryGetString("method", out var method);
        var hasPath = body.TryGetString("path", out var path);
        var hasParent = body.TryGetInt64("parent_id", out var parentId);
        var hasIcon = body.TryGetString("icon", out var icon);
        var hasRouteName = body.TryGetString("route_name", out var routeName);
        var hasRoutePath = body.TryGetString("route_path", out var routePath);
        var hasRouteComponent = body.TryGetString("route_component", out var routeComponent);
        var hasRouteCache = body.TryGetInt("route_cache", out var routeCache);
        var hasVisible = body.TryGetInt("visible", out var visible);
        var hasSort = body.TryGetInt("sort", out var sort);

        using var conn = Db.Open();
        var perm = conn.QueryFirstOrDefault<long?>(
            "SELECT id FROM foadmin_sys_permission WHERE id = @pid LIMIT 1", new { pid });
        if (perm == null) return Api.NotFound("权限不存在");

        conn.Execute(
            @"UPDATE foadmin_sys_permission
              SET type = @Type, platform = @Platform, name = @Name, code = @Code, method = @Method,
                  path = @Path, parent_id = @ParentId, icon = @Icon, route_name = @RouteName,
                  route_path = @RoutePath, route_component = @RouteComponent,
                  route_cache = @RouteCache, visible = @Visible, sort = @Sort
              WHERE id = @Id",
            new
            {
                Id = pid,
                Type = type,
                Platform = platform,
                Name = name,
                Code = hasCode ? code : null,
                Method = hasMethod ? method : null,
                Path = hasPath ? path : null,
                ParentId = hasParent ? parentId : null,
                Icon = hasIcon ? icon : null,
                RouteName = hasRouteName ? routeName : null,
                RoutePath = hasRoutePath ? routePath : null,
                RouteComponent = hasRouteComponent ? routeComponent : null,
                RouteCache = hasRouteCache ? routeCache!.Value : 0,
                Visible = hasVisible ? visible!.Value : 1,
                Sort = hasSort ? sort!.Value : 0,
            });
        return Api.Ok();
    }

    // DELETE /api/admin/system/perms/{pid}
    [HttpDelete("{pid}")]
    [RequirePerm(Perm)]
    public IActionResult DeletePerm(long pid)
    {
        using var conn = Db.Open();
        var perm = conn.QueryFirstOrDefault<long?>(
            "SELECT id FROM foadmin_sys_permission WHERE id = @pid LIMIT 1", new { pid });
        if (perm == null) return Api.NotFound("权限不存在");
        conn.Execute("DELETE FROM foadmin_sys_permission WHERE id = @pid", new { pid });
        return Api.Ok();
    }
}
