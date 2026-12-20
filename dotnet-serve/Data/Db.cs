using Dapper;
using DotnetServe.Json;
using MySqlConnector;

namespace DotnetServe.Data;

public static class Db
{
    public static string ConnectionString { get; private set; } = "";

    public static void Init(string dsn)
    {
        DefaultTypeMap.MatchNamesWithUnderscores = true;
        SqlMapper.AddTypeHandler(new RawJsonTypeHandler());
        ConnectionString = BuildConnectionString(dsn);
    }

    public static MySqlConnection Open()
    {
        var conn = new MySqlConnection(ConnectionString);
        conn.Open();
        return conn;
    }

    /// <summary>
    /// 解析 Go 风格 DSN（user:pass@tcp(host:port)/dbname?params）为 MySqlConnector 连接串；
    /// 若已是 .NET 风格连接串则原样返回。
    /// </summary>
    public static string BuildConnectionString(string dsn)
    {
        dsn = (dsn ?? "").Trim();
        if (dsn.Length == 0) return "";
        if (dsn.StartsWith("Server=", StringComparison.OrdinalIgnoreCase) ||
            dsn.StartsWith("Data Source=", StringComparison.OrdinalIgnoreCase) ||
            dsn.StartsWith("Host=", StringComparison.OrdinalIgnoreCase))
        {
            return dsn;
        }

        string user = "", pass = "", host = "127.0.0.1", dbName = "";
        int port = 3306;

        var atIdx = dsn.IndexOf("@tcp(", StringComparison.OrdinalIgnoreCase);
        if (atIdx < 0) atIdx = dsn.IndexOf("@unix(", StringComparison.OrdinalIgnoreCase);
        if (atIdx >= 0)
        {
            var userPass = dsn.Substring(0, atIdx);
            var colon = userPass.IndexOf(':');
            if (colon >= 0)
            {
                user = userPass.Substring(0, colon);
                pass = userPass.Substring(colon + 1);
            }
            else
            {
                user = userPass;
            }

            var open = dsn.IndexOf('(', atIdx);
            var close = open >= 0 ? dsn.IndexOf(')', open) : -1;
            if (open >= 0 && close > open)
            {
                var addr = dsn.Substring(open + 1, close - open - 1).Trim();
                if (addr.Length > 0)
                {
                    if (addr.StartsWith('/')) addr = addr.Substring(1); // unix socket path
                    var lastColon = addr.LastIndexOf(':');
                    if (lastColon > 0 && !addr.StartsWith('/') &&
                        int.TryParse(addr.Substring(lastColon + 1), out var parsedPort))
                    {
                        host = addr.Substring(0, lastColon);
                        port = parsedPort;
                    }
                    else if (!addr.StartsWith('/'))
                    {
                        host = addr;
                    }
                }

                var rest = dsn.Substring(close + 1);
                if (rest.StartsWith('/'))
                {
                    rest = rest.Substring(1);
                    var q = rest.IndexOf('?');
                    dbName = q >= 0 ? rest.Substring(0, q) : rest;
                }
            }
        }
        else
        {
            // 普通 fallback: [user:pass@]host/db
            var slash = dsn.IndexOf('/');
            var creds = slash >= 0 ? dsn.Substring(0, slash) : dsn;
            var at = creds.LastIndexOf('@');
            if (at >= 0)
            {
                var up = creds.Substring(0, at);
                host = creds.Substring(at + 1);
                var colon = up.IndexOf(':');
                if (colon >= 0)
                {
                    user = up.Substring(0, colon);
                    pass = up.Substring(colon + 1);
                }
                else
                {
                    user = up;
                }
            }
            if (slash >= 0)
            {
                var rest = dsn.Substring(slash + 1);
                var q = rest.IndexOf('?');
                dbName = q >= 0 ? rest.Substring(0, q) : rest;
            }
            var hostColon = host.LastIndexOf(':');
            if (hostColon > 0 && int.TryParse(host.Substring(hostColon + 1), out var p2))
            {
                host = host.Substring(0, hostColon);
                port = p2;
            }
        }

        var builder = new MySqlConnectionStringBuilder
        {
            Server = string.IsNullOrEmpty(host) ? "127.0.0.1" : host,
            Port = (uint)port,
            UserID = user,
            Password = pass,
            Database = dbName,
            CharacterSet = "utf8mb4",
            TreatTinyAsBoolean = false,
            AllowZeroDateTime = false,
        };
        return builder.ConnectionString;
    }
}
