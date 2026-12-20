using DotnetServe.Data;
using Dapper;

namespace DotnetServe.Utils;

/// <summary>sys_config 配置缓存（对应 Go utils/response.go 中的 configCache）。</summary>
public static class ConfigCache
{
    private static readonly object Mu = new();
    private static Dictionary<string, string> _cache = new();

    private sealed class CfgRow
    {
        public string? Value { get; set; }
        public string? DefaultValue { get; set; }
    }

    public static bool GetConfigValue(string key, out string value)
    {
        lock (Mu)
        {
            if (_cache.TryGetValue(key, out var cached))
            {
                value = cached;
                return true;
            }
        }

        try
        {
            using var conn = Db.Open();
            var row = conn.QueryFirstOrDefault<CfgRow>(
                "SELECT `value`, default_value FROM foadmin_sys_config WHERE `key` = @key LIMIT 1",
                new { key });
            if (row == null)
            {
                value = "";
                return false;
            }
            var val = row.Value ?? row.DefaultValue ?? "";
            lock (Mu)
            {
                _cache[key] = val;
            }
            value = val;
            return true;
        }
        catch
        {
            value = "";
            return false;
        }
    }

    public static string GetConfigStr(string key, string defaultVal)
    {
        if (GetConfigValue(key, out var val) && val != "") return val;
        return defaultVal;
    }

    public static int GetConfigInt(string key, int defaultVal)
    {
        if (GetConfigValue(key, out var val) && val != "" && int.TryParse(val, out var n))
        {
            return n;
        }
        return defaultVal;
    }

    public static bool GetConfigBool(string key, bool defaultVal)
    {
        if (GetConfigValue(key, out var val) && val != "")
        {
            return val.ToLowerInvariant() switch
            {
                "true" or "1" or "yes" or "on" => true,
                _ => false,
            };
        }
        return defaultVal;
    }

    public static void RefreshConfigCache()
    {
        lock (Mu)
        {
            _cache = new Dictionary<string, string>();
        }
    }

    private sealed class PublicCfgRow
    {
        public string Key { get; set; } = "";
        public string? Value { get; set; }
    }

    /// <summary>返回 is_public = 1 的扁平 key→value 映射（原始 value，可空；按 key 字典序输出，对齐 Go map 序列化）。</summary>
    public static SortedDictionary<string, object?> GetPublicConfigs()
    {
        var result = new SortedDictionary<string, object?>(StringComparer.Ordinal);
        try
        {
            using var conn = Db.Open();
            var rows = conn.Query<PublicCfgRow>(
                "SELECT `key`, `value` FROM foadmin_sys_config WHERE is_public = 1");
            foreach (var r in rows)
            {
                result[r.Key] = r.Value;
            }
        }
        catch
        {
            // 对齐 Go：GORM Find 忽略错误，返回空映射
        }
        return result;
    }
}
