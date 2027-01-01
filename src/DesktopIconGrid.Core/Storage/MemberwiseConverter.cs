using System.Text.Json;
using System.Text.Json.Serialization;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Remote;

namespace DesktopIconGrid.Core.Storage;

/// <summary>
/// Reads the layout's settings and window so that a member of the wrong kind costs itself, not the bar (0.21.0, review 85):
/// it has its default, which for a shortcut key is none, and the log names it. What can be read whole is read as always.
/// Used on the properties that hold them, never on the classes, which it reads itself.
/// </summary>
public sealed class MemberwiseConverter<T> : JsonConverter<T>
    where T : class, new()
{
    public override T? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var text = document.RootElement.GetRawText();
        var whole = PadSectionConverter.WithoutHalves(text); // .NET reads half a character in an unknown member and then cannot write it
        if (!ReferenceEquals(whole, text))
        {
            Diagnostics.AppLog.Default.Warning("Layout", $"Half a character in the layout file's {typeof(T).Name} was replaced");
        }

        if (Parse(whole, options) is { } value)
        {
            return value;
        }

        using var mended = JsonDocument.Parse(whole, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        if (mended.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException($"{typeof(T).Name} is no object.");
        }

        List<string> good = [];
        List<string> bad = [];
        foreach (var property in mended.RootElement.EnumerateObject())
        {
            var member = $"{JsonSerializer.Serialize(property.Name)}:{property.Value.GetRawText()}";
            if (Parse($"{{{member}}}", options) is null)
            {
                bad.Add(property.Name);
                Diagnostics.AppLog.Default.Warning("Layout", $"\"{Sync.Direct.DirectStory.PrintableName(property.Name)}\" in the layout file's {typeof(T).Name} could not be read and has its default");
            }
            else
            {
                good.Add(member);
            }
        }

        var read = Parse($"{{{string.Join(',', good)}}}", options) ?? new T();
        if (read is LauncherSettings settings)
        {
            settings.IsStartupUnread = bad.Exists(name => name.Equals(nameof(settings.StartWithWindows), StringComparison.OrdinalIgnoreCase)
                || name.Equals(nameof(settings.StartHidden), StringComparison.OrdinalIgnoreCase));
        }

        return read;
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => JsonSerializer.Serialize(writer, value, options);

    private static T? Parse(string json, JsonSerializerOptions options)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, options);
        }
        catch (Exception ex) when (LayoutStorage.IsContentError(ex))
        {
            return null;
        }
    }
}
