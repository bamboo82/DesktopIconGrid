using System.Text.Json;
using DesktopIconGrid.Core.Models;

namespace DesktopIconGrid.Core.Tests;

/// <summary>
/// 0.19.0 plan 46 WP1: what a window changed in the settings it was handed goes onto a bar replaced meanwhile, and nothing
/// else of the window's.
/// </summary>
public sealed class SettingsChangesTests
{
    private static (LauncherSettings Handed, LauncherSettings Edited, LauncherSettings Loaded) Three()
    {
        var handed = new LauncherSettings { IconSize = 32, Theme = ThemeCatalog.ClassicId, LockGrid = false };
        var loaded = new LauncherSettings
        {
            IconSize = 64,
            Theme = ThemeCatalog.CustomId,
            LockGrid = true,
            TextScale = 125,
            BackgroundImage = new BackgroundImage { File = new string('a', 32) + ".png", Zoom = 150 },
            PointerAnchor = new PointerAnchor(10, 90),
            WindowKeys = new Dictionary<string, string> { ["Hide"] = "Escape" },
        };
        return (handed, handed.Clone(), loaded);
    }

    [Fact]
    public void Nothing_changed_takes_nothing_and_the_loaded_bar_stays_whole()
    {
        var (handed, edited, loaded) = Three();
        var before = JsonSerializer.Serialize(loaded);
        Assert.Empty(edited.ChangesSince(handed));
        Assert.Empty(loaded.ApplyChanges(handed, edited));
        Assert.Equal(before, JsonSerializer.Serialize(loaded));
    }

    [Fact]
    public void A_plain_setting_changed_is_the_only_one_taken()
    {
        var (handed, edited, loaded) = Three();
        edited.Opacity = 70;
        Assert.Equal([nameof(LauncherSettings.Opacity)], loaded.ApplyChanges(handed, edited));
        Assert.Equal((70, 64, ThemeCatalog.CustomId, true), (loaded.Opacity, loaded.IconSize, loaded.Theme, loaded.LockGrid));
    }

    [Fact]
    public void A_nullable_setting_set_or_cleared_is_taken()
    {
        var (handed, edited, loaded) = Three();
        edited.HoverStrength = 40;
        edited.HoverColor = "#112233";
        loaded.ApplyChanges(handed, edited);
        Assert.Equal((40, "#112233", 125), (loaded.HoverStrength, loaded.HoverColor, loaded.TextScale));

        handed = new LauncherSettings { TextScale = 110 };
        edited = handed.Clone();
        edited.TextScale = null;
        Assert.Equal([nameof(LauncherSettings.TextScale)], loaded.ApplyChanges(handed, edited));
        Assert.Null(loaded.TextScale);
    }

    [Fact]
    public void A_dictionary_is_compared_by_its_contents_and_copied()
    {
        var (handed, edited, loaded) = Three();
        handed.WindowKeys = new Dictionary<string, string> { ["Hide"] = "Escape" };
        edited.WindowKeys = new Dictionary<string, string> { ["Hide"] = "Escape" }; // another dictionary, the same keys
        Assert.Empty(edited.ChangesSince(handed));

        edited.WindowKeys["Hide"] = "F12";
        Assert.Equal([nameof(LauncherSettings.WindowKeys)], loaded.ApplyChanges(handed, edited));
        Assert.Equal("F12", loaded.WindowKeys!["Hide"]);
        edited.WindowKeys["Hide"] = "F11";
        Assert.Equal("F12", loaded.WindowKeys["Hide"]); // a copy, not the window's dictionary
    }

    [Fact]
    public void A_record_is_compared_by_value()
    {
        var (handed, edited, loaded) = Three();
        handed.PointerAnchor = new PointerAnchor(50, 50);
        edited.PointerAnchor = new PointerAnchor(50, 50);
        Assert.Empty(edited.ChangesSince(handed));

        edited.BackgroundImage = new BackgroundImage { File = new string('b', 32) + ".jpg" };
        Assert.Equal([nameof(LauncherSettings.BackgroundImage)], loaded.ApplyChanges(handed, edited));
        Assert.Equal(new string('b', 32) + ".jpg", loaded.BackgroundImage!.File);
        Assert.Equal(new PointerAnchor(10, 90), loaded.PointerAnchor);
    }

    [Fact]
    public void Unknown_JSON_is_never_taken_from_the_window_side()
    {
        var (handed, edited, loaded) = Three();
        loaded.ExtensionData = new Dictionary<string, JsonElement> { ["barSize"] = JsonDocument.Parse("""{"width":571}""").RootElement.Clone() };
        edited.ExtensionData = new Dictionary<string, JsonElement> { ["stale"] = JsonDocument.Parse("1").RootElement.Clone() };
        Assert.Empty(edited.ChangesSince(handed));
        loaded.ApplyChanges(handed, edited);
        Assert.Equal(["barSize"], loaded.ExtensionData!.Keys);
    }

    [Fact]
    public void Every_setting_the_file_holds_is_compared()
    {
        // A property added later is compared without being listed: every property JSON writes, but the unknown ones.
        var names = JsonSerializer.SerializeToElement(new LauncherSettings { HideFromTaskbar = true }, new JsonSerializerOptions())
            .EnumerateObject().Select(property => property.Name).ToList();
        var a = new LauncherSettings();
        foreach (var name in names)
        {
            var property = typeof(LauncherSettings).GetProperty(name)!;
            var b = a.Clone();
            object? other = property.PropertyType switch
            {
                var type when type == typeof(int) => (int)property.GetValue(a)! + 1,
                var type when type == typeof(int?) => 123,
                var type when type == typeof(bool) => !(bool)property.GetValue(a)!,
                var type when type == typeof(string) => "x" + property.GetValue(a),
                var type when type == typeof(PointerAnchor) => new PointerAnchor(1, 2),
                var type when type == typeof(BarSize) => new BarSize(400, 200), // plan 46 WP2
                var type when type == typeof(BackgroundImage) => new BackgroundImage { File = "x" },
                var type when type == typeof(Dictionary<string, string>) => new Dictionary<string, string> { ["k"] = "v" },
                _ => throw new InvalidOperationException($"{name}: a kind this test does not know; teach it"),
            };
            property.SetValue(b, other);
            Assert.Equal([name], b.ChangesSince(a));
        }
    }
}
