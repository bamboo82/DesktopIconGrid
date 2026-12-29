using System.Text.Json.Nodes;

namespace DesktopIconGrid.Core.Drives;

/// <summary>
/// Reads a PC's block of <c>drives.json</c>, with its limits: <see cref="DriveMappings"/> for the bar, and the elevated
/// helper (0.20.0 plan 53), which takes the file as what any program of the user may have written.
/// </summary>
public static class DriveListJson
{
    public const int MaxMappings = 64;
    public const long MaxFileBytes = 1024 * 1024;

    public static DriveList ListOf(JsonObject? block) =>
        block is null
            ? DriveList.Empty
            : new DriveList(
                Entries(block).Select(entry => entry.Mapping).ToList(),
                BoolOf(block["createAtStart"], true),
                BoolOf(block["notifyFailures"], true),
                BoolOf(block["hideOthers"], false),
                new string((TextOf(block["elevated"]) ?? string.Empty).Where(char.IsAsciiLetterUpper).Distinct().Order().ToArray()));

    /// <summary>The entries this version can read, with their nodes: the first of each letter, at most <see cref="MaxMappings"/>.</summary>
    public static List<(JsonObject Node, DriveMapping Mapping)> Entries(JsonObject block)
    {
        var entries = new List<(JsonObject, DriveMapping)>();
        var letters = new HashSet<char>();
        foreach (var node in (block["drives"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (entries.Count < MaxMappings
                && TextOf(node["letter"]) is { Length: 1 } letter
                && DriveMapping.Make(letter[0], TextOf(node["path"]), TextOf(node["label"]), TextOf(node["user"]), BoolOf(node["connectAtStart"], true)) is { } mapping
                && letters.Add(mapping.Letter))
            {
                entries.Add((node, mapping));
            }
        }

        return entries;
    }

    internal static string? TextOf(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    internal static bool BoolOf(JsonNode? node, bool otherwise) => node is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : otherwise;
}
