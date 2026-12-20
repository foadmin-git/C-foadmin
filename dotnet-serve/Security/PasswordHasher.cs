using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using DotnetServe.Utils;

namespace DotnetServe.Security;

/// <summary>passlib 兼容密码哈希（pbkdf2-sha256，29000 轮，ab64 编码）+ bcrypt 验证。</summary>
public static class PasswordHasher
{
    private const string Pbkdf2Scheme = "pbkdf2-sha256";
    private const int Pbkdf2Rounds = 29000;
    private const int Pbkdf2SaltSize = 16;
    private const int Pbkdf2KeySize = 32;

    private static readonly Regex UpperRegex = new("[A-Z]", RegexOptions.Compiled);
    private static readonly Regex LowerRegex = new("[a-z]", RegexOptions.Compiled);
    private static readonly Regex DigitRegex = new("[0-9]", RegexOptions.Compiled);
    private static readonly Regex SpecialRegex = new(@"[!@#$%^&*(),.?"":{}|<>]", RegexOptions.Compiled);

    public static string HashPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(Pbkdf2SaltSize);
        var key = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password), salt, Pbkdf2Rounds, HashAlgorithmName.SHA256, Pbkdf2KeySize);
        return $"${Pbkdf2Scheme}${Pbkdf2Rounds}${Ab64Encode(salt)}${Ab64Encode(key)}";
    }

    public static bool VerifyPassword(string plain, string hashed)
    {
        if (hashed == null) return false;
        if (hashed.StartsWith("$2b$") || hashed.StartsWith("$2a$") || hashed.StartsWith("$2y$"))
        {
            return VerifyBcrypt(plain, hashed);
        }
        if (hashed.StartsWith("$pbkdf2-sha256$"))
        {
            return VerifyPbkdf2Sha256(plain, hashed);
        }
        return false;
    }

    private static string Ab64Encode(byte[] data)
    {
        return Convert.ToBase64String(data).TrimEnd('=').Replace('+', '.');
    }

    private static byte[]? Ab64Decode(string s)
    {
        s = s.TrimEnd('=').Replace('.', '+');
        var mod = s.Length % 4;
        if (mod == 1) return null;
        if (mod > 0) s = s.PadRight(s.Length + (4 - mod), '=');
        try
        {
            return Convert.FromBase64String(s);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static bool VerifyPbkdf2Sha256(string plain, string hashed)
    {
        var parts = hashed.Split('$');
        // ["", "pbkdf2-sha256", rounds, salt, checksum]
        if (parts.Length != 5 || parts[1] != Pbkdf2Scheme) return false;
        if (!int.TryParse(parts[2], out var rounds) || rounds <= 0) return false;
        var salt = Ab64Decode(parts[3]);
        if (salt == null || salt.Length == 0) return false;
        var expected = Ab64Decode(parts[4]);
        if (expected == null || expected.Length == 0) return false;

        var actual = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(plain), salt, rounds, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    private static byte[] TruncateUtf8(string password, int maxBytes)
    {
        var bytes = Encoding.UTF8.GetBytes(password);
        if (bytes.Length <= maxBytes) return bytes;
        var len = maxBytes;
        while (len > 0 && (bytes[len] & 0xC0) == 0x80) len--;
        var truncated = new byte[len];
        Array.Copy(bytes, truncated, len);
        return truncated;
    }

    private static bool VerifyBcrypt(string plain, string hashed)
    {
        var pw = Encoding.UTF8.GetString(TruncateUtf8(plain, 72));
        try
        {
            if (BCrypt.Net.BCrypt.Verify(pw, hashed)) return true;
        }
        catch
        {
            // fall through to normalized prefix attempt
        }
        if (hashed.StartsWith("$2y$") || hashed.StartsWith("$2b$"))
        {
            try
            {
                var normalized = "$2a$" + hashed.Substring(4);
                if (BCrypt.Net.BCrypt.Verify(pw, normalized)) return true;
            }
            catch
            {
                // ignore
            }
        }
        return false;
    }

    /// <summary>返回错误消息（中文），校验通过返回 null。</summary>
    public static string? ValidatePasswordComplexity(string password)
    {
        var enableComplexity = ConfigCache.GetConfigBool("password_complexity_enabled", false);
        if (!enableComplexity) return null;

        var minLength = ConfigCache.GetConfigInt("password_min_length", 8);
        var requireUppercase = ConfigCache.GetConfigBool("password_require_uppercase", true);
        var requireLowercase = ConfigCache.GetConfigBool("password_require_lowercase", true);
        var requireDigit = ConfigCache.GetConfigBool("password_require_digit", true);
        var requireSpecial = ConfigCache.GetConfigBool("password_require_special", true);

        var runeCount = password.EnumerateRunes().Count();
        if (runeCount < minLength)
        {
            return "密码长度不能少于" + minLength + "位";
        }
        if (requireUppercase && !UpperRegex.IsMatch(password))
        {
            return "密码必须包含至少一个大写字母";
        }
        if (requireLowercase && !LowerRegex.IsMatch(password))
        {
            return "密码必须包含至少一个小写字母";
        }
        if (requireDigit && !DigitRegex.IsMatch(password))
        {
            return "密码必须包含至少一个数字";
        }
        if (requireSpecial && !SpecialRegex.IsMatch(password))
        {
            return "密码必须包含至少一个特殊字符(!@#$%^&*(),.?\":{}|<>)";
        }
        return null;
    }
}
