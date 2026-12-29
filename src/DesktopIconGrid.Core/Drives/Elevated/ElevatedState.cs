using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DesktopIconGrid.Core.Drives.Elevated;

/// <summary>A letter as the helper left it.</summary>
/// <param name="Made">The helper made it (or was about to): it is the helper's to remove. Any other drive is never touched.</param>
public sealed record ElevatedDrive(char Letter, string Path, bool Made, DriveFailure Failure = DriveFailure.None, int Code = 0)
{
    public bool IsThere => Failure == DriveFailure.None;
}

/// <summary>
/// What the helper did last for a user, in <see cref="ElevatedNames.StateFile"/> (0.20.0 plan 53): administrators write it,
/// that user reads it. It has no user name and no password.
/// </summary>
/// <param name="Session">The logon session the helper ran in, for the bar to compare with its own elevated one.</param>
/// <param name="Finished">When the run ended (UTC ticks); 0 while none has.</param>
public sealed record ElevatedState(IReadOnlyList<ElevatedDrive> Drives, string Session = "", long Finished = 0)
{
    public static ElevatedState Empty { get; } = new([]);

    public ElevatedDrive? Find(char letter) => Drives.FirstOrDefault(drive => drive.Letter == letter);

    public byte[] ToBytes()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteString("session", Session);
            writer.WriteNumber("finished", Finished);
            writer.WriteStartArray("drives");
            foreach (var drive in Drives)
            {
                writer.WriteStartObject();
                writer.WriteString("letter", drive.Letter.ToString());
                writer.WriteString("path", drive.Path);
                writer.WriteBoolean("made", drive.Made);
                writer.WriteString("failure", drive.Failure.ToString());
                writer.WriteNumber("code", drive.Code);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    /// <summary>What the file says; nothing for one that is not such a file.</summary>
    public static ElevatedState From(ReadOnlySpan<byte> bytes)
    {
        try
        {
            if (bytes.Length > DriveListJson.MaxFileBytes || JsonNode.Parse(bytes) is not JsonObject root)
            {
                return Empty;
            }

            var drives = new List<ElevatedDrive>();
            foreach (var node in (root["drives"] as JsonArray ?? []).OfType<JsonObject>().Take(DriveListJson.MaxMappings))
            {
                if (DriveListJson.TextOf(node["letter"]) is { Length: 1 } letter
                    && DriveMapping.Make(letter[0], DriveListJson.TextOf(node["path"])) is { } mapping
                    && drives.All(drive => drive.Letter != mapping.Letter))
                {
                    drives.Add(new ElevatedDrive(
                        mapping.Letter,
                        mapping.Path,
                        DriveListJson.BoolOf(node["made"], false),
                        Enum.TryParse<DriveFailure>(DriveListJson.TextOf(node["failure"]), out var failure) ? failure : DriveFailure.Other,
                        node["code"] is JsonValue code && code.TryGetValue<int>(out var number) ? number : 0));
                }
            }

            return new ElevatedState(
                drives,
                DriveListJson.TextOf(root["session"]) ?? string.Empty,
                root["finished"] is JsonValue finished && finished.TryGetValue<long>(out var ticks) ? ticks : 0);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            return Empty;
        }
    }
}
