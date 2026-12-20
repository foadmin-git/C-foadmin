using System.Security.Cryptography;

namespace DotnetServe.Config;

public class AppConfig
{
    public static AppConfig Current { get; private set; } = new();

    public string MysqlDSN { get; set; } = "";
    public string JwtSecret { get; set; } = "";
    public string JwtAlgo { get; set; } = "HS256";
    public int AccessExpireMin { get; set; } = 120;
    public List<string> CORSOrigins { get; set; } = new();
    public int Port { get; set; } = 8012;

    public static void Load()
    {
        // 与 godotenv.Load() 一致：读取当前目录 .env（不覆盖已有环境变量），
        // 发布目录中可执行文件旁边的 .env 作为补充。
        LoadDotEnv(Path.Combine(Directory.GetCurrentDirectory(), ".env"));
        var baseEnv = Path.Combine(AppContext.BaseDirectory, ".env");
        if (!string.Equals(Path.GetFullPath(baseEnv), Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), ".env")), StringComparison.OrdinalIgnoreCase))
        {
            LoadDotEnv(baseEnv);
        }

        var cfg = new AppConfig
        {
            MysqlDSN = GetEnv("MYSQL_DSN", ""),
            JwtAlgo = GetEnv("JWT_ALGO", "HS256"),
            AccessExpireMin = 120,
            CORSOrigins = ParseCORSOrigins(GetEnv("CORS_ORIGINS", "http://localhost:5173,http://127.0.0.1:5173")),
        };

        var jwtSecret = Environment.GetEnvironmentVariable("JWT_SECRET");
        if (string.IsNullOrEmpty(jwtSecret))
        {
            jwtSecret = GenerateRandomString(32);
        }
        cfg.JwtSecret = jwtSecret;

        var portStr = Environment.GetEnvironmentVariable("APP_PORT");
        if (!string.IsNullOrEmpty(portStr) && int.TryParse(portStr.Trim(), out var port) && port > 0 && port < 65536)
        {
            cfg.Port = port;
        }

        Current = cfg;
    }

    private static void LoadDotEnv(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            foreach (var rawLine in File.ReadAllLines(path))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                if (line.StartsWith("export ", StringComparison.Ordinal))
                {
                    line = line.Substring(7).TrimStart();
                }
                var idx = line.IndexOf('=');
                if (idx <= 0) continue;
                var key = line.Substring(0, idx).Trim();
                var val = line.Substring(idx + 1).Trim();
                if (val.Length >= 2 && ((val.StartsWith('"') && val.EndsWith('"')) || (val.StartsWith('\'') && val.EndsWith('\''))))
                {
                    val = val.Substring(1, val.Length - 2);
                }
                if (key.Length == 0) continue;
                if (Environment.GetEnvironmentVariable(key) == null)
                {
                    Environment.SetEnvironmentVariable(key, val);
                }
            }
        }
        catch
        {
            // ignore malformed .env
        }
    }

    private static string GetEnv(string key, string defaultVal)
    {
        var v = Environment.GetEnvironmentVariable(key);
        return string.IsNullOrEmpty(v) ? defaultVal : v;
    }

    public static List<string> ParseCORSOrigins(string s)
    {
        s = (s ?? "").Trim();
        if (s.StartsWith('[') && s.EndsWith(']'))
        {
            s = s.Substring(1, s.Length - 2);
        }
        var result = new List<string>();
        foreach (var raw in s.Split(','))
        {
            var p = raw.Trim().Trim('"');
            if (p != "") result.Add(p);
        }
        return result;
    }

    private static string GenerateRandomString(int length)
    {
        const string charset = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
        var bytes = RandomNumberGenerator.GetBytes(length);
        var chars = new char[length];
        for (var i = 0; i < length; i++)
        {
            chars[i] = charset[bytes[i] % charset.Length];
        }
        return new string(chars);
    }
}
