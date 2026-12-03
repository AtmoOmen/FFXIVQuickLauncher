using System.Text.Json;
using System.Text.Json.Serialization;

namespace XIVLauncher.Core.Utilities;

/// <summary>
///     序列化时保留首尾字符、中间打码的字符串转换器.
/// </summary>
public sealed class MaskMiddleConverter : JsonConverter<string>
{
    public override string? Read
    (
        ref Utf8JsonReader    reader,
        Type                  typeToConvert,
        JsonSerializerOptions options
    ) =>
        reader.TokenType == JsonTokenType.Null ?
            null :
            reader.GetString();

    public override void Write
    (
        Utf8JsonWriter        writer,
        string                value,
        JsonSerializerOptions options
    ) =>
        writer.WriteStringValue(MaskString(value));

    internal static string MaskString
    (
        string input
    )
    {
        if (string.IsNullOrEmpty(input))
            return input;

        if (input.Length <= 2)
            return input.Length == 1 ?
                       "*" :
                       new string('*', input.Length);

        return $"{input[0]}{new string('*', input.Length - 2)}{input[^1]}";
    }
}
