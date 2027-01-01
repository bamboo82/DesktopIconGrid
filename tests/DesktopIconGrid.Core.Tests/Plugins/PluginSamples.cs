using System.IO; // for the App tests, which share this file
using System.Text;
using System.Text.Json.Nodes;
using DesktopIconGrid.Core.Plugins;

namespace DesktopIconGrid.Core.Tests.Plugins;

/// <summary>A small plugin's manifest and package, for the tests to change.</summary>
internal static class PluginSamples
{
    public const string Json = """
        {"format":1,"id":"com.example.weather","version":"1.2.0","api":1,"minApp":"0.21.0",
         "name":{"en":"Weather","zh-Hant":"天氣"},"description":{"en":"Shows the weather."},"author":"Me",
         "assembly":"Weather.dll","type":"Example.Weather.Plugin","uses":["notices"],
         "tiles":[{"kind":"now","name":{"en":"Now"},"settings":"display"},{"kind":"alarm","name":{"en":"Alarm"},"description":{"en":"Runs things."}}]}
        """;

    public static readonly PluginVersion App = new(0, 21, 0);

    public static PluginManifest Manifest => PluginManifest.Parse(Encoding.UTF8.GetBytes(Json));

    /// <summary>The manifest with one member of its top changed; <see langword="null"/> takes it out.</summary>
    public static byte[] With(params (string Name, string? Value)[] changes)
    {
        var manifest = JsonNode.Parse(Json)!.AsObject();
        foreach (var (name, value) in changes)
        {
            manifest.Remove(name);
            if (value is not null)
            {
                manifest[name] = $"@{name}@";
            }
        }

        // Put in as text: a node would not take half a character.
        return Encoding.UTF8.GetBytes(changes.Aggregate(manifest.ToJsonString(), (json, change) => json.Replace($"\"@{change.Name}@\"", change.Value)));
    }

    /// <summary>Every path is on a drive of this kind.</summary>
    public sealed class FakeDrives(DriveType type = DriveType.Fixed) : IPluginDrives
    {
        public DriveType TypeOf(string path) => type;
    }

    public static readonly PluginFolderRules Anywhere = new(new FakeDrives(), []);

    public static byte[] Package(byte[]? manifest = null, params (string Path, byte[] Bytes)[] more) =>
        PluginPacker.Pack([("plugin.json", manifest ?? Encoding.UTF8.GetBytes(Json)), ("lib/Weather.dll", "not really"u8.ToArray()), .. more]);

    public static byte[] Version(string version, string content = "x") => Package(With(("version", $"\"{version}\"")), ("readme.txt", Encoding.UTF8.GetBytes(content)));

    public static string Write(string folder, string name, byte[] package)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, package);
        return path;
    }

    public static PluginProblem ProblemOf(Action action) => Assert.Throws<PluginException>(action).Problem;
}
