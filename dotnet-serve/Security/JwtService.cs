using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DotnetServe.Config;
using DotnetServe.Utils;

namespace DotnetServe.Security;

public sealed class JwtClaims
{
    [JsonPropertyName("sub")]
    public string Sub { get; set; } = "";

    [JsonPropertyName("roles")]
    public List<string> Roles { get; set; } = new();

    [JsonPropertyName("perms")]
    public List<string> Perms { get; set; } = new();

    [JsonPropertyName("username")]
    public string Username { get; set; } = "";

    [JsonPropertyName("is_demo")]
    public bool IsDemo { get; set; }

    [JsonPropertyName("exp")]
    public long Exp { get; set; }
}

/// <summary>
/// 与 Python/Go 版本完全互认的 HS256/384/512 JWT 签发与校验。
/// Payload 字段顺序：sub, roles, perms, username, is_demo, exp。
/// </summary>
public static class JwtService
{
    public static string JwtAlgo()
    {
        var algo = "HS256";
        if (AppConfig.Current != null)
        {
            algo = (AppConfig.Current.JwtAlgo ?? "").Trim().ToUpperInvariant();
        }
        return algo is "HS256" or "HS384" or "HS512" ? algo : "HS256";
    }

    public static string CreateToken(string sub, IEnumerable<string> roles, IEnumerable<string> perms, string username, bool isDemo)
    {
        var expireMinutes = ConfigCache.GetConfigInt("session_expire_minutes", 120);
        var exp = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + expireMinutes * 60L;
        var alg = JwtAlgo();

        var header = "{\"alg\":\"" + alg + "\",\"typ\":\"JWT\"}";

        string payload;
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("sub", sub);
            writer.WriteStartArray("roles");
            foreach (var r in roles) writer.WriteStringValue(r);
            writer.WriteEndArray();
            writer.WriteStartArray("perms");
            foreach (var p in perms) writer.WriteStringValue(p);
            writer.WriteEndArray();
            writer.WriteString("username", username);
            writer.WriteBoolean("is_demo", isDemo);
            writer.WriteNumber("exp", exp);
            writer.WriteEndObject();
        }
        payload = Encoding.UTF8.GetString(buffer.WrittenSpan);

        var signingInput = Base64UrlEncode(Encoding.UTF8.GetBytes(header)) + "." + Base64UrlEncode(Encoding.UTF8.GetBytes(payload));
        var sig = Sign(signingInput, alg);
        return signingInput + "." + Base64UrlEncode(sig);
    }

    public static JwtClaims? ParseToken(string token)
    {
        if (string.IsNullOrEmpty(token)) return null;
        var parts = token.Split('.');
        if (parts.Length != 3) return null;

        byte[] headerBytes;
        byte[] payloadBytes;
        byte[] sigBytes;
        try
        {
            headerBytes = Base64UrlDecode(parts[0]);
            payloadBytes = Base64UrlDecode(parts[1]);
            sigBytes = Base64UrlDecode(parts[2]);
        }
        catch
        {
            return null;
        }

        // 校验 header alg 与配置算法一致
        string? headerAlg;
        try
        {
            using var hdoc = JsonDocument.Parse(headerBytes);
            if (hdoc.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (!hdoc.RootElement.TryGetProperty("alg", out var algEl) || algEl.ValueKind != JsonValueKind.String) return null;
            headerAlg = algEl.GetString();
        }
        catch
        {
            return null;
        }

        var expectedAlg = JwtAlgo();
        if (headerAlg != expectedAlg) return null;

        // 校验签名
        var signingInput = parts[0] + "." + parts[1];
        var expectedSig = Sign(signingInput, expectedAlg);
        if (!CryptographicOperations.FixedTimeEquals(expectedSig, sigBytes)) return null;

        // 解析 payload
        try
        {
            using var doc = JsonDocument.Parse(payloadBytes);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            var claims = new JwtClaims();

            if (root.TryGetProperty("sub", out var subEl))
            {
                if (subEl.ValueKind != JsonValueKind.String && subEl.ValueKind != JsonValueKind.Null) return null;
                claims.Sub = subEl.ValueKind == JsonValueKind.String ? subEl.GetString() ?? "" : "";
            }

            claims.Roles = ReadStringArray(root, "roles") ?? new List<string>();
            claims.Perms = ReadStringArray(root, "perms") ?? new List<string>();

            if (root.TryGetProperty("username", out var userEl))
            {
                if (userEl.ValueKind != JsonValueKind.String && userEl.ValueKind != JsonValueKind.Null) return null;
                claims.Username = userEl.ValueKind == JsonValueKind.String ? userEl.GetString() ?? "" : "";
            }

            if (root.TryGetProperty("is_demo", out var demoEl))
            {
                if (demoEl.ValueKind == JsonValueKind.True) claims.IsDemo = true;
                else if (demoEl.ValueKind == JsonValueKind.False) claims.IsDemo = false;
                else if (demoEl.ValueKind != JsonValueKind.Null) return null;
            }

            if (root.TryGetProperty("exp", out var expEl))
            {
                if (expEl.ValueKind == JsonValueKind.Number && expEl.TryGetInt64(out var exp))
                {
                    claims.Exp = exp;
                    var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    if (now >= exp) return null;
                }
                else if (expEl.ValueKind != JsonValueKind.Null)
                {
                    return null;
                }
            }

            return claims;
        }
        catch
        {
            return null;
        }
    }

    private static List<string>? ReadStringArray(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var el)) return null;
        if (el.ValueKind == JsonValueKind.Null) return null;
        if (el.ValueKind != JsonValueKind.Array) throw new JsonException("not array");
        var list = new List<string>();
        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String) throw new JsonException("not string");
            list.Add(item.GetString() ?? "");
        }
        return list;
    }

    private static byte[] Sign(string signingInput, string alg)
    {
        var key = Encoding.UTF8.GetBytes(AppConfig.Current.JwtSecret);
        var data = Encoding.UTF8.GetBytes(signingInput);
        using HMAC hmac = alg switch
        {
            "HS384" => new HMACSHA384(key),
            "HS512" => new HMACSHA512(key),
            _ => new HMACSHA256(key),
        };
        return hmac.ComputeHash(data);
    }

    public static string Base64UrlEncode(byte[] data)
    {
        return Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static byte[] Base64UrlDecode(string s)
    {
        var str = s.Replace('-', '+').Replace('_', '/');
        var mod = str.Length % 4;
        if (mod == 1) throw new FormatException("invalid base64url");
        if (mod > 0) str = str.PadRight(str.Length + (4 - mod), '=');
        return Convert.FromBase64String(str);
    }
}
