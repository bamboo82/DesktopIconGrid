using System.Text.Json;

namespace DesktopIconGrid.Core.Storage;

/// <summary>
/// The JSON properties a newer version wrote and this one does not know, held by
/// <see cref="System.Text.Json.Serialization.JsonExtensionDataAttribute"/> properties so that loading and saving
/// (here, or on another PC through a sync copy) never drops them.
/// </summary>
public static class UnknownProperties
{
    /// <summary>
    /// A copy of <paramref name="properties"/> for a cloned object, so two objects never share one dictionary;
    /// <see langword="null"/> when there is nothing to keep. The values are immutable and are shared.
    /// </summary>
    public static Dictionary<string, JsonElement>? Copy(Dictionary<string, JsonElement>? properties) =>
        properties is null || properties.Count == 0 ? null : new Dictionary<string, JsonElement>(properties, properties.Comparer);

    /// <summary>Replaces half a character in a value, which .NET reads and then cannot write: it would stop every save (review 85 L6).</summary>
    internal static void Mend(Dictionary<string, JsonElement>? properties)
    {
        foreach (var (name, value) in properties?.ToList() ?? [])
        {
            if (VerbatimJson.IsWritable(value))
            {
                continue;
            }

            Diagnostics.AppLog.Default.Warning("Layout", $"Half a character in \"{Sync.Direct.DirectStory.PrintableName(name)}\", which this version does not know, was replaced");
            if (Remote.PadSectionConverter.Whole(value) is { } whole)
            {
                properties![name] = whole;
            }
            else
            {
                properties!.Remove(name);
            }
        }
    }
}
