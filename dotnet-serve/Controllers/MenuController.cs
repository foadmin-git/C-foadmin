using System.Text.Json.Serialization;
using Dapper;
using DotnetServe.Data;
using DotnetServe.Models;
using DotnetServe.Security;
using DotnetServe.Utils;
using Microsoft.AspNetCore.Mvc;

namespace DotnetServe.Controllers;

[Route("api/admin")]
public class MenuController : ControllerBase
{
    private sealed class MenuItem
    {
        [JsonPropertyName("id")] public long Id { get; set; }
        [JsonPropertyName("title")] public string Title { get; set; } = "";
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("icon")] public string? Icon { get; set; }
        [JsonPropertyName("path")] public string? Path { get; set; }
        [JsonPropertyName("route_component")] public string? RouteComponent { get; set; }
        [JsonPropertyName("parent_id")] public long? ParentId { get; set; }
        [JsonPropertyName("sort")] public int Sort { get; set; }
        [JsonPropertyName("children")] public List<MenuItem> Children { get; set; } = new();
    }

    // GET /api/admin/menus
    [HttpGet("menus")]
    [AuthRequired]
    public IActionResult MyMenus()
    {
        using var conn = Db.Open();
        var rows = conn.Query<Permission>(
            "SELECT * FROM foadmin_sys_permission WHERE type = 'menu' AND platform = 'admin'").ToList();

        var permSet = new HashSet<string>();
        if (HttpContext.Items.TryGetValue("user_perms", out var raw) && raw is List<string> userPerms)
        {
            foreach (var p in userPerms) permSet.Add(p);
        }

        var items = new List<MenuItem>();
        foreach (var p in rows)
        {
            if (!string.IsNullOrEmpty(p.Code) && !permSet.Contains(p.Code))
            {
                continue;
            }
            items.Add(new MenuItem
            {
                Id = p.Id,
                Title = p.Name,
                Name = p.RouteName,
                Icon = p.Icon,
                Path = p.RoutePath,
                RouteComponent = p.RouteComponent,
                Sort = p.Sort,
                ParentId = p.ParentId,
                Children = new List<MenuItem>(),
            });
        }

        return Api.OkData(new Dictionary<string, object?> { ["items"] = BuildMenuTree(items) });
    }

    private static List<MenuItem> BuildMenuTree(List<MenuItem> items)
    {
        var byId = new Dictionary<long, MenuItem>();
        foreach (var item in items)
        {
            byId[item.Id] = item;
        }

        var roots = new List<MenuItem>();
        foreach (var item in items)
        {
            if (item.ParentId != null && byId.TryGetValue(item.ParentId.Value, out var parent))
            {
                parent.Children.Add(item);
                continue;
            }
            roots.Add(item);
        }

        SortMenuRecursive(roots);
        return roots;
    }

    private static void SortMenuRecursive(List<MenuItem> nodes)
    {
        for (var i = 0; i < nodes.Count; i++)
        {
            for (var j = i + 1; j < nodes.Count; j++)
            {
                if (nodes[i].Sort > nodes[j].Sort)
                {
                    (nodes[i], nodes[j]) = (nodes[j], nodes[i]);
                }
            }
        }
        foreach (var node in nodes)
        {
            if (node.Children.Count > 0)
            {
                SortMenuRecursive(node.Children);
            }
        }
    }
}
