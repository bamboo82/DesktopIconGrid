using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace DesktopIconGrid.Core.Storage;

/// <summary>
/// JSON written back as it was read, escapes included. What .NET writes of a <see cref="JsonElement"/> is decoded first, and
/// that throws for a text with half a character (<c>"\ud800"</c>), which a layout can hold: the save would end the program.
/// </summary>
internal static class VerbatimJson
{
    /// <summary>The name of a property, or <see langword="null"/> when it holds half a character.</summary>
    public static string? NameOf(JsonProperty property)
    {
        try
        {
            return property.Name;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>A text's value; <see langword="null"/> for anything else and for a text with half a character.</summary>
    public static string? TextOf(JsonElement element)
    {
        try
        {
            return element.ValueKind == JsonValueKind.String ? element.GetString() : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Whether .NET can write <paramref name="element"/>: no name and no text in it holds half a character.</summary>
    public static bool IsWritable(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => TextOf(element) is not null,
        JsonValueKind.Array => element.EnumerateArray().All(IsWritable),
        JsonValueKind.Object => element.EnumerateObject().All(property => NameOf(property) is not null && IsWritable(property.Value)),
        _ => true,
    };

    /// <summary>
    /// <paramref name="element"/> on one line, without the file's comments and trailing commas. Of the outermost object
    /// <paramref name="replace"/> may give another value for a property it names, and <paramref name="add"/> follow at its end.
    /// </summary>
    public static byte[] Of(JsonElement element, Func<string, JsonElement, string?>? replace = null, IReadOnlyList<(string Name, string Value)>? add = null)
    {
        using var bytes = new MemoryStream();
        Append(bytes, element, replace, add ?? []);
        return bytes.ToArray();
    }

    private static void Append(MemoryStream to, JsonElement element, Func<string, JsonElement, string?>? replace, IReadOnlyList<(string Name, string Value)> add)
    {
        var isFirst = true;
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                to.WriteByte((byte)'{');
                foreach (var property in element.EnumerateObject())
                {
                    Comma();
                    to.WriteByte((byte)'"');
                    to.Write(JsonMarshal.GetRawUtf8PropertyName(property));
                    to.Write("\":"u8);
                    if (replace is not null && NameOf(property) is { } name && replace(name, property.Value) is { } other)
                    {
                        to.Write(JsonSerializer.SerializeToUtf8Bytes(other));
                    }
                    else
                    {
                        Append(to, property.Value, null, []);
                    }
                }

                foreach (var (name, value) in add)
                {
                    Comma();
                    to.Write(JsonSerializer.SerializeToUtf8Bytes(name));
                    to.WriteByte((byte)':');
                    to.Write(JsonSerializer.SerializeToUtf8Bytes(value));
                }

                to.WriteByte((byte)'}');
                break;
            case JsonValueKind.Array:
                to.WriteByte((byte)'[');
                foreach (var item in element.EnumerateArray())
                {
                    Comma();
                    Append(to, item, null, []);
                }

                to.WriteByte((byte)']');
                break;
            default:
                to.Write(JsonMarshal.GetRawUtf8Value(element));
                break;
        }

        void Comma()
        {
            if (!isFirst)
            {
                to.WriteByte((byte)',');
            }

            isFirst = false;
        }
    }
}
