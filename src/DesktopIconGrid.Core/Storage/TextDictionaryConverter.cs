using System.Text.Json;
using System.Text.Json.Serialization;

namespace DesktopIconGrid.Core.Storage;

/// <summary>
/// Reads the layout's dictionaries of texts (a special icon's settings, a shortcut's place on each PC, the window's keys) so that
/// one value of another kind does not make the whole layout unreadable (0.21.0): a number or a tick is its text as the JSON has
/// it, an object or an array drops that one entry, and something that is no object at all is a dictionary without entries.
/// Everything else is read, and all is written, as .NET does it: texts only.
/// </summary>
public sealed class TextDictionaryConverter : JsonConverter<Dictionary<string, string>>
{
    public override Dictionary<string, string> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var texts = new Dictionary<string, string>();
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            reader.Skip();
            return texts;
        }

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var name = reader.GetString()!;
            reader.Read();
            switch (reader.TokenType)
            {
                case JsonTokenType.String or JsonTokenType.Null:
                    texts[name] = reader.GetString()!; // null stays "no value"
                    break;
                case JsonTokenType.Number or JsonTokenType.True or JsonTokenType.False:
                    texts[name] = JsonElement.ParseValue(ref reader).GetRawText();
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }

        return texts;
    }

    public override void Write(Utf8JsonWriter writer, Dictionary<string, string> value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        writer.WriteStartObject();
        foreach (var (name, text) in value)
        {
            writer.WriteString(name, text); // a null text as null
        }

        writer.WriteEndObject();
    }
}
