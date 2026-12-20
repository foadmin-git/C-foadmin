using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DotnetServe.Json;

public static class ApiJson
{
    public static readonly JsonSerializerOptions Options = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = null,
            DictionaryKeyPolicy = null,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            PropertyNameCaseInsensitive = true,
        };
        options.Converters.Add(new PythonDateTimeConverterFactory());
        options.Converters.Add(new RawJsonConverter());
        return options;
    }

    public static string Serialize(object? value) => JsonSerializer.Serialize(value, Options);

    public static byte[] SerializeToUtf8Bytes(object? value) => JsonSerializer.SerializeToUtf8Bytes(value, Options);
}
