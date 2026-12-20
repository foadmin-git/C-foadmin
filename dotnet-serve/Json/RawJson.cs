using System.Data;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;

namespace DotnetServe.Json;

/// <summary>
/// 对应 SQLAlchemy JSON 列：数据库可空，API 响应中输出真实 JSON 值，
/// SQL NULL / 空值输出为 JSON null；ToString() 用于 CSV 导出（null 输出 "null"）。
/// </summary>
public readonly struct RawJson
{
    public string? Value { get; }

    public RawJson(string? value) => Value = value;

    public override string ToString() => string.IsNullOrEmpty(Value) ? "null" : Value!;

    public static implicit operator RawJson(string? value) => new(value);
}

public sealed class RawJsonConverter : JsonConverter<RawJson>
{
    public override RawJson Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        return new RawJson(doc.RootElement.GetRawText());
    }

    public override void Write(Utf8JsonWriter writer, RawJson value, JsonSerializerOptions options)
    {
        if (string.IsNullOrEmpty(value.Value))
        {
            writer.WriteNullValue();
            return;
        }
        try
        {
            using var doc = JsonDocument.Parse(value.Value);
            doc.RootElement.WriteTo(writer);
        }
        catch (Exception)
        {
            writer.WriteStringValue(value.Value);
        }
    }
}

public sealed class RawJsonTypeHandler : SqlMapper.TypeHandler<RawJson>
{
    public override void SetValue(IDbDataParameter parameter, RawJson value)
    {
        parameter.Value = string.IsNullOrEmpty(value.Value) ? DBNull.Value : value.Value!;
    }

    public override RawJson Parse(object value)
    {
        return value switch
        {
            null or DBNull => default,
            string s => new RawJson(s),
            byte[] b => new RawJson(Encoding.UTF8.GetString(b)),
            _ => new RawJson(value.ToString()),
        };
    }
}
