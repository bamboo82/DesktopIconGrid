using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DesktopIconGrid.Core.Remote;

/// <summary>
/// Reads the layout's <c>pads</c> so that it can always be written again (review 82 D3). JSON may name half of a character
/// (<c>"\uD800"</c>), which .NET reads and then refuses to give as text or to write: one in the section would stop every save of the
/// bar. Such a half becomes U+FFFD, "not a character", here, before anything else sees it.
/// </summary>
public sealed class PadSectionConverter : JsonConverter<JsonElement>
{
    public override JsonElement Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        Whole(JsonElement.ParseValue(ref reader)) ?? JsonElement.Parse("[]");

    public override void Write(Utf8JsonWriter writer, JsonElement value, JsonSerializerOptions options) => value.WriteTo(writer);

    /// <summary>The element without half characters, itself when it has none; <see langword="null"/> when its text cannot be read at all.</summary>
    internal static JsonElement? Whole(JsonElement element)
    {
        try
        {
            var text = element.GetRawText();
            var whole = WithoutHalves(text);
            return ReferenceEquals(whole, text) ? element : JsonElement.Parse(whole, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException or DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>JSON text with <c>\uFFFD</c> for each escape that names half a character without the other half beside it.</summary>
    internal static string WithoutHalves(string json)
    {
        StringBuilder? changed = null;
        for (var i = 0; i < json.Length; i++)
        {
            if (json[i] != '\\')
            {
                continue;
            }

            if (Unit(json, i) is not { } unit)
            {
                i++; // another escape: its second character is none's first
                continue;
            }

            if (char.IsHighSurrogate(unit) && Unit(json, i + 6) is { } next && char.IsLowSurrogate(next))
            {
                i += 11;
                continue;
            }

            if (char.IsSurrogate(unit))
            {
                changed ??= new StringBuilder(json);
                changed.Remove(i + 2, 4).Insert(i + 2, "FFFD");
            }

            i += 5;
        }

        return changed?.ToString() ?? json;
    }

    private static char? Unit(string json, int at) =>
        at + 6 <= json.Length && json[at] == '\\' && json[at + 1] == 'u' && ushort.TryParse(json.AsSpan(at + 2, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var unit)
            ? (char)unit : null;
}
