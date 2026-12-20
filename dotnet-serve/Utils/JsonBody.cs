using System.Text;
using System.Text.Json;

namespace DotnetServe.Utils;

/// <summary>业务异常，由 ApiExceptionFilter 统一转为 {"detail": message}。</summary>
public sealed class ApiException : Exception
{
    public int StatusCode { get; }

    public ApiException(int statusCode, string message) : base(message)
    {
        StatusCode = statusCode;
    }
}

/// <summary>
/// 对齐 Go 版本 ShouldBindJSON 到指针结构体的行为：
/// 缺失字段与显式 null 等价（视为未提供）；字段类型不符视为绑定失败（400 请求参数错误）。
/// </summary>
public sealed class JsonBody : IDisposable
{
    private readonly JsonDocument? _doc;

    public JsonElement Root => _doc?.RootElement ?? default;

    /// <summary>请求体为 JSON null 字面量（Go 可将其解码为空结构体/空 map）。</summary>
    public bool IsNull => _doc == null;

    /// <summary>读取顶层原始属性（含显式 null）；不存在或 body 为 null 时返回 false。</summary>
    public bool TryGetRaw(string name, out JsonElement element)
    {
        element = default;
        if (_doc == null) return false;
        if (Root.ValueKind != JsonValueKind.Object) return false;
        return Root.TryGetProperty(name, out element);
    }

    /// <summary>顶层是否包含指定 key（含显式 null 值），用于 exclude_unset 语义。</summary>
    public bool HasProperty(string name) => TryGetRaw(name, out _);

    private JsonBody(JsonDocument? doc) => _doc = doc;

    public static JsonBody Read(HttpContext ctx)
    {
        string text;
        using (var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true))
        {
            text = reader.ReadToEnd();
        }
        if (string.IsNullOrWhiteSpace(text)) throw BindError();
        try
        {
            var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Null)
            {
                return new JsonBody(null);
            }
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                doc.Dispose();
                throw BindError();
            }
            return new JsonBody(doc);
        }
        catch (JsonException)
        {
            throw BindError();
        }
    }

    public static ApiException BindError() => new(400, "请求参数错误");

    public bool TryGetProperty(string name, out JsonElement element)
    {
        element = default;
        if (_doc == null) return false;
        if (Root.ValueKind != JsonValueKind.Object) return false;
        if (!Root.TryGetProperty(name, out element)) return false;
        if (element.ValueKind == JsonValueKind.Null)
        {
            return false;
        }
        return true;
    }

    public bool TryGetString(string name, out string? value)
    {
        value = null;
        if (!TryGetProperty(name, out var el)) return false;
        if (el.ValueKind != JsonValueKind.String) throw BindError();
        value = el.GetString() ?? "";
        return true;
    }

    public bool TryGetInt64(string name, out long? value)
    {
        value = null;
        if (!TryGetProperty(name, out var el)) return false;
        if (el.ValueKind != JsonValueKind.Number || !el.TryGetInt64(out var v)) throw BindError();
        value = v;
        return true;
    }

    public bool TryGetInt(string name, out int? value)
    {
        value = null;
        if (!TryGetInt64(name, out var v) || v == null) return false;
        if (v < int.MinValue || v > int.MaxValue) throw BindError();
        value = (int)v;
        return true;
    }

    public bool TryGetBool(string name, out bool? value)
    {
        value = null;
        if (!TryGetProperty(name, out var el)) return false;
        if (el.ValueKind == JsonValueKind.True) { value = true; return true; }
        if (el.ValueKind == JsonValueKind.False) { value = false; return true; }
        throw BindError();
    }

    public bool TryGetInt64Array(string name, out List<long>? value)
    {
        value = null;
        if (!TryGetProperty(name, out var el)) return false;
        if (el.ValueKind != JsonValueKind.Array) throw BindError();
        var list = new List<long>();
        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt64(out var v)) throw BindError();
            list.Add(v);
        }
        value = list;
        return true;
    }

    public bool TryGetStringArray(string name, out List<string>? value)
    {
        value = null;
        if (!TryGetProperty(name, out var el)) return false;
        if (el.ValueKind != JsonValueKind.Array) throw BindError();
        var list = new List<string>();
        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String) throw BindError();
            list.Add(item.GetString() ?? "");
        }
        value = list;
        return true;
    }

    public void Dispose() => _doc?.Dispose();
}
