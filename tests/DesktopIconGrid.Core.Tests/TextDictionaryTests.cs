using System.Text.Json;
using System.Text.Json.Nodes;
using DesktopIconGrid.Core.Health;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.SpecialIcons;
using DesktopIconGrid.Core.Storage;
using DesktopIconGrid.Core.Sync;

namespace DesktopIconGrid.Core.Tests;

/// <summary>One value of another kind in the layout's dictionaries of texts costs that value at most (0.21.0).</summary>
public sealed class TextDictionaryTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("dig-texts-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static string Layout(string settings, string locations = "{}", string windowKeys = "{}") => $$"""
        {"version":1,"settings":{"iconSize":48,"windowKeys":{{windowKeys}}},"items":[
         {"$type":"special","id":"11111111-1111-1111-1111-111111111111","name":"Tile","kind":"command","settings":{{settings}}},
         {"$type":"group","id":"31111111-1111-1111-1111-111111111111","name":"G","items":[
          {"$type":"shortcut","id":"21111111-1111-1111-1111-111111111111","name":"S","location":"C:\\x","locations":{{locations}},"healthCheck":"http://pc/","healthInterval":60}]}]}
        """;

    private LauncherLayout Load(string json)
    {
        var file = Path.Combine(_folder, "layout.json");
        File.WriteAllText(file, json);
        var loaded = new LayoutStorage(file).Load();
        Assert.Null(loaded.Error);
        Assert.False(loaded.RecoveredFromBackup);
        Assert.Equal(48, loaded.Layout.Settings.IconSize);
        Assert.Empty(Directory.GetFiles(_folder, "*.corrupt-*"));
        return loaded.Layout;
    }

    private static Dictionary<string, string> SettingsOf(LauncherLayout layout) => layout.Items.OfType<SpecialIconItem>().Single().Settings;

    private static ShortcutItem ShortcutOf(LauncherLayout layout) => (ShortcutItem)layout.Items.OfType<GroupItem>().Single().Items.Single();

    private const string Mixed = """{"text":"a","whole":5,"part":1.50,"large":1e400,"minus":-0,"yes":true,"no":false,"none":null,"object":{"a":[1,{"b":2}]},"array":[1,[2]],"last":"z"}""";

    private static readonly Dictionary<string, string> MixedRead = new()
    {
        ["text"] = "a", ["whole"] = "5", ["part"] = "1.50", ["large"] = "1e400", ["minus"] = "-0", ["yes"] = "true", ["no"] = "false", ["none"] = null!, ["last"] = "z",
    };

    [Fact]
    public void A_number_or_a_tick_is_its_text_and_anything_else_drops_that_entry()
    {
        var layout = Load(Layout(Mixed, Mixed, Mixed));
        Assert.Equal(MixedRead, SettingsOf(layout));
        Assert.Equal(MixedRead, ShortcutOf(layout).Locations!);
        Assert.Equal(MixedRead, layout.Settings.WindowKeys!);

        // Written as texts only, and then the same again.
        var file = Path.Combine(_folder, "layout.json");
        new LayoutStorage(file).Save(LauncherModel.FromLayout(layout).ToLayout());
        var written = JsonNode.Parse(File.ReadAllText(file))!["items"]![0]!["settings"]!.AsObject();
        Assert.All(written, member => Assert.True(member.Value is null || member.Value.GetValueKind() == JsonValueKind.String));
        Assert.Equal(MixedRead, SettingsOf(Load(File.ReadAllText(file))));
    }

    [Theory]
    [InlineData("5")]
    [InlineData("\"x\"")]
    [InlineData("true")]
    [InlineData("[1,{\"a\":2}]")]
    public void Something_that_is_no_object_has_no_entries(string value)
    {
        var layout = Load(Layout(value, value, value));
        Assert.Empty(SettingsOf(layout));
        Assert.Empty(ShortcutOf(layout).Locations!);
        Assert.Empty(layout.Settings.WindowKeys!);
        Assert.Equal(@"C:\x", ShortcutOf(layout).EffectiveLocation);
    }

    [Fact]
    public void Sync_import_and_history_read_it_the_same_way()
    {
        var json = Layout(Mixed);
        var profile = SyncProfile.FromJson($$"""{"name":"Home","savedBy":"PC","layout":{{json}}}""");
        Assert.Equal(MixedRead, SettingsOf(profile.Layout));
        Assert.Equal(MixedRead, SettingsOf(SyncProfile.FromJson(SyncProfile.FromLayout("Home", profile.Layout, "PC", DateTimeOffset.UnixEpoch, null).ToJson()).Layout));

        Load(json);
        Assert.Equal(MixedRead, SettingsOf(LayoutHistory.Read(Path.Combine(_folder, "layout.json"))!));
        Assert.Null(DataImport.Run(_folder, Path.Combine(_folder, "copy"), "E:", DateTimeOffset.UnixEpoch).Problem);
        Assert.Equal(MixedRead, SettingsOf(new LayoutStorage(Path.Combine(_folder, "copy", "layout.json")).Load().Layout));
    }

    /// <summary>What read fine before reads, writes and hashes as before: the two hashes were taken with the version before this converter.</summary>
    [Fact]
    public void What_was_read_before_is_read_written_and_approved_as_before()
    {
        const string Settings = """{"program":"C:\\Tools\\a b.exe","arguments":"<&中🙂 \"q\"","startIn":"C:\\Work","interval":"60","timeout":"5","display":"ring","click":"open","open":"C:\\Work","warningAt":"60.5","criticalAt":"85","later":"x","empty":"","none":null,"dup":"1","dup":"2"}""";
        var layout = Load(Layout(Settings, """{"a":"D:\\y","n":null}"""));
        Assert.Equal("af2cba7abf1112487c655f850e737cf65e07a9d2aeb22a1e57e7be58b1a64fbd", CommandTileSettings.From(layout.Items.OfType<SpecialIconItem>().Single()).Hash());
        Assert.Equal("f8163db26eb099bd32ecdcad5a66a3a5bff2a49045a4dc0f58e02a0c72152e3e", HealthCheck.HashOf(ShortcutOf(layout)));

        // .NET's own reading and writing, without the converter.
        var plain = JsonSerializer.Deserialize<Dictionary<string, string>>(Settings, LayoutStorage.JsonOptions)!;
        Assert.Equal(plain, SettingsOf(layout));
        Assert.Equal(plain.Comparer, SettingsOf(layout).Comparer);
        var own = new JsonSerializerOptions(LayoutStorage.JsonOptions);
        own.Converters.Add(new TextDictionaryConverter());
        Assert.Equal(JsonSerializer.Serialize(plain, LayoutStorage.JsonOptions), JsonSerializer.Serialize(plain, own));
    }

    [Fact]
    public void Of_two_settings_whose_names_differ_only_in_capitals_the_later_one_is_kept_and_the_bar_starts()
    {
        const string Twice = """{"program":"a","x":"1","Program":"b","PROGRAM":5,"program":{"dropped":1},"X":null,"é":"e","É":"E"}""";
        var layout = Load(Layout(Twice, Twice, Twice));
        Assert.Equal(new Dictionary<string, string> { ["PROGRAM"] = "5", ["X"] = null!, ["É"] = "E" }, SettingsOf(layout));
        var model = LauncherModel.FromLayout(layout); // threw before
        Assert.Equal("5", ((SpecialIconItem)model.Items[0]).GetSetting("program"));
        Assert.Equal(SettingsOf(layout), SettingsOf(model.ToLayout()));

        // The other two tell capitals apart, as before.
        Assert.Equal(["a", "1", "b", "5", null, "e", "E"], ShortcutOf(layout).Locations!.Values);
        Assert.Equal(6, model.Settings.WindowKeys!.Count); // without the one that has no value, as Normalize always did

        var profile = SyncProfile.FromJson($$"""{"name":"Home","savedBy":"PC","layout":{{Layout(Twice)}}}""");
        Assert.Equal("5", ((SpecialIconItem)LauncherModel.FromLayout(profile.Layout).Items[0]).GetSetting("program"));
        Assert.Null(DataImport.Run(_folder, Path.Combine(_folder, "copy"), "E:", DateTimeOffset.UnixEpoch).Problem);
        _ = LauncherModel.FromLayout(new LayoutStorage(Path.Combine(_folder, "copy", "layout.json")).Load().Layout);
    }

    [Fact]
    public void A_command_tile_runs_what_its_hash_covers_also_when_a_setting_was_dropped()
    {
        string HashOf(string settings) => CommandTileSettings.From(Load(Layout(settings)).Items.OfType<SpecialIconItem>().Single()).Hash();
        var alone = HashOf("""{"program":"C:\\a.exe","interval":"60"}""");
        Assert.Equal(alone, HashOf("""{"program":"C:\\a.exe","interval":60}"""));
        Assert.Equal(alone, HashOf("""{"program":"C:\\a.exe","interval":"60","arguments":{"x":"/s"}}"""));
        Assert.NotEqual(alone, HashOf("""{"program":"C:\\a.exe","interval":"60","arguments":5}"""));
    }
}
