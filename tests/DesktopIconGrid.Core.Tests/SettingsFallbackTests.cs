using System.Text.Json.Nodes;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Storage;
using DesktopIconGrid.Core.Sync;

namespace DesktopIconGrid.Core.Tests;

/// <summary>A setting that cannot be read costs itself, not the bar, and no content stops a save (review 85).</summary>
public sealed class SettingsFallbackTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("dig-fallback-").FullName;

    private LayoutStorage Storage => new(Path.Combine(_folder, "layout.json"));

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private LoadResult Load(string json)
    {
        File.WriteAllText(Storage.FilePath, json);
        return Storage.Load();
    }

    /// <summary>Every setting and every number of the window, one after another, with nine odd values: the bar and every other setting stay.</summary>
    [Fact]
    public void One_bad_member_has_its_default_and_the_others_stay()
    {
        var settings = new LauncherSettings
        {
            IconSize = 64, Theme = "dark", HoverColor = "#112233", HoverStrength = 50, FocusColor = "#445566", TextScale = 120, DialogFont = "Arial", DialogTextScale = 110, UiFont = "Arial",
            ChineseFont = "system", ToggleHotkey = "Ctrl+Alt+A", ShowAtPointerHotkey = "Ctrl+Alt+B", HoldAtPointerHotkey = "Ctrl+Alt+C", Language = "zh-Hant", StartWithWindows = true, LockGrid = true,
            BackgroundImage = new BackgroundImage { File = new string('a', 64) + ".png" },
        };
        Storage.Save(new LauncherLayout { Settings = settings, Window = new WindowPlacement { Left = 1, Top = 2, Width = 300, Height = 200, Monitor = "M", PixelLeft = 1 }, Items = [new ShortcutItem { Name = "Word", Location = "x" }] });
        var good = File.ReadAllText(Storage.FilePath);
        var names = new List<(string Part, string Name)>();
        foreach (var part in new[] { "settings", "window" })
        {
            names.AddRange(JsonNode.Parse(good)![part]!.AsObject().Where(member => member.Key is not ("isUsable" or "hasPixels")).Select(member => (part, member.Key)));
        }

        Assert.InRange(names.Count, 30, 60);
        foreach (var (part, name) in names)
        {
            foreach (var value in new[] { "null", "5", "-1.5e300", "\"x\"", "\"\\ud800\"", "true", "[]", "{}", "[{\"a\":null}]" })
            {
                var changed = JsonNode.Parse(good)!;
                changed[part]![name] = "@@";
                var load = Load(changed.ToJsonString().Replace("\"@@\"", value));
                Assert.True(load is { Error: null, IsUnconfirmed: false }, $"{part}.{name} = {value}");
                Assert.Equal("Word", Assert.Single(load.Layout.Items).Name);
                Storage.Save(load.Layout);
                var saved = JsonNode.Parse(File.ReadAllText(Storage.FilePath))!;
                foreach (var (otherPart, other) in names.Where(other => other != (part, name)))
                {
                    Assert.True(JsonNode.DeepEquals(JsonNode.Parse(good)![otherPart]![other], saved[otherPart]![other]), $"{other} beside {name} = {value}");
                }

                if (name.EndsWith("Hotkey", StringComparison.Ordinal) && value == "5")
                {
                    Assert.Null(saved[part]![name]);
                }

                Assert.Equal(name is "startWithWindows" or "startHidden" && value != "true", load.Layout.Settings.IsStartupUnread);
            }
        }
    }

    [Theory]
    [InlineData("{\"version\":\"x\"}")]
    [InlineData("{\"items\":5}")]
    [InlineData("{\"settings\":5}")]
    [InlineData("{\"settings\":[]}")]
    public void The_version_the_items_and_the_settings_themselves_still_cost_the_layout(string json) => Assert.NotNull(Load(json).Error);

    /// <summary>Half a character where this version knows nothing ended the program at the next save.</summary>
    [Theory]
    [InlineData("{\"later\":{\"a\":[\"\\ud800\"]},\"items\":[{\"$type\":\"shortcut\",\"name\":\"Word\"}]}")]
    [InlineData("{\"settings\":{\"later\":\"\\udc00\",\"theme\":\"dark\"},\"items\":[{\"$type\":\"shortcut\",\"name\":\"Word\"}]}")]
    [InlineData("{\"settings\":{\"\\ud800\":1},\"items\":[{\"$type\":\"shortcut\",\"name\":\"Word\"}]}")]
    [InlineData("{\"items\":[{\"$type\":\"group\",\"items\":[{\"$type\":\"group\",\"items\":[{\"$type\":\"shortcut\",\"name\":\"\\ud800\"}]}]}]}")]
    public void Half_a_character_anywhere_stops_no_save_and_no_reader(string json)
    {
        var load = Load(json);
        Assert.Null(load.Error);
        Storage.Save(load.Layout);
        Assert.Single(Storage.Load().Layout.Items);

        File.WriteAllText(Storage.FilePath, json);
        Assert.Single(LayoutHistory.Read(Storage.FilePath)!.Items);
        Assert.Null(DataImport.Run(_folder, Path.Combine(_folder, "target"), "E:", DateTimeOffset.UnixEpoch).Problem);
        Assert.Null(new LayoutStorage(Path.Combine(_folder, "target", "layout.json")).Load().Error);

        var profile = SyncProfile.FromJson($"{{\"name\":\"Home\",\"later\":\"\\ud800\",\"layout\":{json}}}");
        Assert.Single(SyncProfile.FromJson(profile.ToJson()).Layout.Items);
    }

    [Fact]
    public void What_no_reader_can_take_is_told_as_such()
    {
        const string Json = "{\"\\ud800\":1}"; // a name at the top
        Assert.NotNull(Load(Json).Error);
        File.WriteAllText(Storage.FilePath, Json);
        Assert.Null(LayoutHistory.Read(Storage.FilePath));
        Assert.Throws<FormatException>(() => SyncProfile.FromJson(Json));
        Assert.Null(DataImport.Run(_folder, Path.Combine(_folder, "target"), null, DateTimeOffset.UnixEpoch).Problem);

        var bad = new LauncherLayout { ExtensionData = new() { ["a"] = System.Text.Json.JsonElement.Parse("\"\\ud800\"") } };
        Assert.Throws<IOException>(() => Storage.Save(bad)); // the one kind every caller of a save expects
    }

    [Fact]
    public void An_import_leaves_an_unreadable_item_and_what_a_failed_load_left_behind()
    {
        var icon = Path.Combine(_folder, "icons", "a.png");
        var json = $$"""{"items":[{"$type":"shortcut","id":"41111111-1111-1111-1111-111111111111","iconPath":{{System.Text.Json.JsonSerializer.Serialize(icon)}},"location":5}]}""";
        File.WriteAllText(Storage.FilePath, json);
        var target = Path.Combine(_folder, "target");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "layout.json.chosen"), "{\"items\":[]}");
        Assert.Null(DataImport.Run(_folder, target, null, DateTimeOffset.UnixEpoch).Problem);
        Assert.Equal(json, File.ReadAllText(Path.Combine(target, "layout.json"))); // copied, not saved again
        Assert.Single(new LayoutStorage(Path.Combine(target, "layout.json")).Load().Layout.Items);
    }
}
