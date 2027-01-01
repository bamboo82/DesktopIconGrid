using System.Text.Json;
using System.Text.Json.Serialization;

namespace DesktopIconGrid.Core.Storage;

/// <summary>
/// Reads the layout's dictionaries of texts (a special icon's settings, a shortcut's place on each PC, the window's keys) so that
/// one value of another kind does not make the whole layout unreadable (0.21.0): a number or a tick is its text as the JSON has
/// it, an object or an array drops that one entry, and something that is no object at all is a dictionary without entries.
/// Everything else is read, and all is written, as .NET does it: texts only.
/// </summary>
public class TextDictionaryConverter : JsonConverter<Dictionary<string, string>>
{
    /// <summary>Whether two names that differ only in capitals are one: the later one is kept, as .NET keeps the later of two same names.</summary>
    protected virtual bool IgnoresCase => false;

    public override Dictionary<string, string> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var texts = new Dictionary<string, string>();
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            reader.Skip();
            return texts;
        }

        var written = IgnoresCase ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) : null;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var name = reader.GetString()!;
            reader.Read();
            switch (reader.TokenType)
            {
                case JsonTokenType.String or JsonTokenType.Null:
                    DropOther(name);
                    texts[name] = reader.GetString()!; // null stays "no value"
                    break;
                case JsonTokenType.Number or JsonTokenType.True or JsonTokenType.False:
                    DropOther(name);
                    texts[name] = JsonElement.ParseValue(ref reader).GetRawText();
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }

        return texts;

        void DropOther(string name)
        {
            if (written is not null)
            {
                if (written.TryGetValue(name, out var before) && before != name)
                {
                    texts.Remove(before);
                }

                written[name] = name;
            }
        }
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

/// <summary>
/// The same for a special icon's settings, whose names are one whatever their capitals: two such names were read, and the copy
/// every start makes of them failed, so the bar did not start (0.21.0). A shortcut's places and the window's keys tell capitals
/// apart and keep both, as before.
/// </summary>
public sealed class SettingsDictionaryConverter : TextDictionaryConverter
{
    protected override bool IgnoresCase => true;
}
