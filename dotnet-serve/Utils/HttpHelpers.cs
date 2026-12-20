using System.Net;

namespace DotnetServe.Utils;

public static class HttpHelpers
{
    /// <summary>对齐 Gin c.ClientIP()：优先 X-Forwarded-For 首个合法 IP，其次 X-Real-IP，最后 RemoteIp。</summary>
    public static string ClientIp(HttpContext ctx)
    {
        var xff = ctx.Request.Headers["X-Forwarded-For"].ToString();
        if (!string.IsNullOrEmpty(xff))
        {
            foreach (var part in xff.Split(','))
            {
                var ip = part.Trim();
                if (ip.Length > 0 && IPAddress.TryParse(ip, out _)) return ip;
            }
        }
        var xri = ctx.Request.Headers["X-Real-IP"].ToString().Trim();
        if (xri.Length > 0 && IPAddress.TryParse(xri, out _)) return xri;

        var remote = ctx.Connection.RemoteIpAddress;
        if (remote == null) return "";
        if (remote.IsIPv4MappedToIPv6) remote = remote.MapToIPv4();
        return remote.ToString();
    }

    public static string TraceId(HttpContext ctx)
    {
        var tid = ctx.Request.Headers["X-Trace-Id"].ToString();
        if (string.IsNullOrEmpty(tid)) tid = Guid.NewGuid().ToString();
        return tid;
    }

    public static long ContextUserId(HttpContext ctx)
    {
        if (ctx.Items.TryGetValue("user_id", out var v) && v != null)
        {
            switch (v)
            {
                case string s:
                    return long.TryParse(s, out var n) ? n : 0;
                case long l:
                    return l;
                case int i:
                    return i;
            }
        }
        return 0;
    }

    public static bool TryContextUserId(HttpContext ctx, out long uid)
    {
        uid = 0;
        if (ctx.Items.TryGetValue("user_id", out var v) && v != null)
        {
            switch (v)
            {
                case string s:
                    if (long.TryParse(s, out var n)) { uid = n; return true; }
                    return false;
                case long l:
                    uid = l;
                    return true;
                case int i:
                    uid = i;
                    return true;
            }
        }
        return false;
    }

    public static string CurrentUserName(HttpContext ctx)
    {
        if (ctx.Items.TryGetValue("user_name", out var v) && v is string s) return s;
        return "管理员";
    }
}
