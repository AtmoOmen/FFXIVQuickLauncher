using System.Text.Json;
using System.Text.Json.Serialization;

namespace XIVLauncher.Core.Utilities;

/// <summary>
///     序列化字符串集合时逐项打码的转换器.
/// </summary>
public sealed class MaskMiddleListConverter : JsonConverter<List<string>>
{
    public override List<string>? Read
    (
        ref Utf8JsonReader    reader,
        Type                  typeToConvert,
        JsonSerializerOptions options
    ) =>
        reader.TokenType == JsonTokenType.Null ?
            null :
            JsonSerializer.Deserialize<List<string>>(ref reader, options);

    public override void Write
    (
        Utf8JsonWriter        writer,
        List<string>          value,
        JsonSerializerOptions options
    )
    {
        writer.WriteStartArray();

        foreach (var item in value)
            writer.WriteStringValue(MaskMiddleConverter.MaskString(item));

        writer.WriteEndArray();
    }
}
