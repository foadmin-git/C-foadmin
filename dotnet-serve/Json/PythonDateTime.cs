using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace DotnetServe.Json;

/// <summary>
/// 对齐 Python naive datetime 的 JSON 输出格式：
/// "YYYY-MM-DDTHH:MM:SS"，仅当微秒非零时追加 6 位小数。
/// 保持 wall-clock 值，不做时区转换（与 MySQL DATETIME 语义一致）。
/// </summary>
public static partial class PythonDateTime
{
    private static readonly Regex NaiveRegex = new(
        @"^(\d{4})-(\d{2})-(\d{2})(?:[T ](\d{2}):(\d{2})(?::(\d{2})(?:\.(\d{1,9}))?)?)?$",
        RegexOptions.Compiled);

    private static readonly Regex AwareRegex = new(
        @"^(\d{4})-(\d{2})-(\d{2})[T ](\d{2}):(\d{2})(?::(\d{2})(?:\.(\d{1,9}))?)?(?:Z|[+-]\d{2}:?\d{2})$",
        RegexOptions.Compiled);

    public static string ToIso(DateTime dt)
    {
        var baseStr = dt.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
        var us = (int)((dt.Ticks % TimeSpan.TicksPerSecond) / 10);
        if (us == 0) return baseStr;
        return baseStr + "." + us.ToString("D6", CultureInfo.InvariantCulture);
    }

    public static string ToPythonStr(DateTime dt)
    {
        var baseStr = dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        var us = (int)((dt.Ticks % TimeSpan.TicksPerSecond) / 10);
        if (us == 0) return baseStr;
        return baseStr + "." + us.ToString("D6", CultureInfo.InvariantCulture);
    }

    public static DateTime? Parse(string? s)
    {
        if (s == null) return null;
        s = s.Trim();
        if (s.Length == 0) return null;

        var m = NaiveRegex.Match(s);
        if (!m.Success) m = AwareRegex.Match(s);
        if (!m.Success) return null;

        try
        {
            var year = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var month = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            var day = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            var hour = m.Groups[4].Success ? int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture) : 0;
            var minute = m.Groups[5].Success ? int.Parse(m.Groups[5].Value, CultureInfo.InvariantCulture) : 0;
            var second = m.Groups[6].Success ? int.Parse(m.Groups[6].Value, CultureInfo.InvariantCulture) : 0;
            long ticks = 0;
            if (m.Groups[7].Success)
            {
                var frac = m.Groups[7].Value.PadRight(7, '0').Substring(0, 7);
                ticks = long.Parse(frac, CultureInfo.InvariantCulture);
            }
            var dt = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Local).AddTicks(ticks);
            return dt;
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>Python datetime.utcnow() 的 wall-clock 值（UTC 字段，按本地时间承载）。</summary>
    public static DateTime UtcNowWallClock()
    {
        var u = DateTime.UtcNow;
        return DateTime.SpecifyKind(
            new DateTime(u.Year, u.Month, u.Day, u.Hour, u.Minute, u.Second, u.Millisecond, DateTimeKind.Local).AddTicks(u.Ticks % TimeSpan.TicksPerMillisecond),
            DateTimeKind.Local);
    }
}

public sealed class PythonDateTimeConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert) =>
        typeToConvert == typeof(DateTime) || typeToConvert == typeof(DateTime?);

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
        typeToConvert == typeof(DateTime?) ? new NullableConverter() : new Converter();

    private sealed class Converter : JsonConverter<DateTime>
    {
        public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.Null:
                    return default;
                case JsonTokenType.String:
                {
                    var s = reader.GetString();
                    if (string.IsNullOrWhiteSpace(s)) return default;
                    var dt = PythonDateTime.Parse(s);
                    if (dt == null) throw new JsonException("invalid datetime");
                    return dt.Value;
                }
                case JsonTokenType.Number:
                    if (reader.TryGetDouble(out var num))
                    {
                        return DateTimeOffset.FromUnixTimeSeconds((long)num).LocalDateTime;
                    }
                    break;
            }
            throw new JsonException("invalid datetime");
        }

        public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)
        {
            writer.WriteStringValue(PythonDateTime.ToIso(value));
        }
    }

    private sealed class NullableConverter : JsonConverter<DateTime?>
    {
        public override DateTime? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.Null:
                    return null;
                case JsonTokenType.String:
                {
                    var s = reader.GetString();
                    if (string.IsNullOrWhiteSpace(s)) return null;
                    var dt = PythonDateTime.Parse(s);
                    if (dt == null) throw new JsonException("invalid datetime");
                    return dt;
                }
                case JsonTokenType.Number:
                    if (reader.TryGetDouble(out var num))
                    {
                        return DateTimeOffset.FromUnixTimeSeconds((long)num).LocalDateTime;
                    }
                    break;
            }
            throw new JsonException("invalid datetime");
        }

        public override void Write(Utf8JsonWriter writer, DateTime? value, JsonSerializerOptions options)
        {
            if (value == null)
            {
                writer.WriteNullValue();
                return;
            }
            writer.WriteStringValue(PythonDateTime.ToIso(value.Value));
        }
    }
}
