using System.Text.Json;
using System.Text.Json.Nodes;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Storage;
using DesktopIconGrid.Core.Sync;

namespace DesktopIconGrid.Core.Tests;

/// <summary>An item that cannot be read costs itself only, and is written back as it was (0.21.0).</summary>
public sealed class UnreadableItemTests : IDisposable
{
    private const string Id = "11111111-1111-1111-1111-111111111111";

    private readonly string _folder = Directory.CreateTempSubdirectory("dig-unreadable-").FullName;

    private string File_ => Path.Combine(_folder, "layout.json");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static string Layout(string item, string child = "") => $$"""
        {"version":1,"settings":{"iconSize":48},"items":[
         {{item}},
         {"$type":"group","id":"31111111-1111-1111-1111-111111111111","name":"G","items":[
          {"$type":"shortcut","id":"21111111-1111-1111-1111-111111111111","name":"S","location":"C:\\x"}{{(child.Length == 0 ? "" : "," + child)}}]}]}
        """;

    /// <summary>Loads, makes the bar, saves, and gives the bar and the file as saved.</summary>
    private (LauncherModel Model, string Saved) RoundTrip(string json)
    {
        File.WriteAllText(File_, json);
        var storage = new LayoutStorage(File_);
        var loaded = storage.Load();
        Assert.Null(loaded.Error);
        Assert.False(loaded.RecoveredFromBackup);
        var model = LauncherModel.FromLayout(loaded.Layout);
        Assert.Equal(48, model.Settings.IconSize);
        storage.Save(model.ToLayout());
        return (model, File.ReadAllText(File_));
    }

    /// <summary>The items' own text in the file, comments and white space aside.</summary>
    private static string Item(string json, int index)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("items")[index].GetRawText();
    }

    [Theory]
    [InlineData($$$"""{"$type":"shortcut","id":"{{{Id}}}","name":5,"location":"C:\\a"}""", "")]
    [InlineData($$$"""{"$type":"shortcut","id":"{{{Id}}}","name":"Word","location":["C:\\a"],"later":{"a":1.50}}""", "Word")]
    [InlineData($$$"""{"$type":"group","id":"{{{Id}}}","name":"Tools","items":5}""", "Tools")]
    [InlineData($$$"""{"$type":"special","id":"{{{Id}}}","name":"CPU","kind":{}}""", "CPU")]
    [InlineData($$$"""{"$type":"shortcut","id":"{{{Id}}}","name":"half \ud800 a character"}""", "")]
    [InlineData($$$"""{"$type":"shortcut","id":"{{{Id}}}","name":"Word","later":"\ud800"}""", "Word")]
    [InlineData($$$"""{"$type":"shortcut","id":"{{{Id}}}","name":"Word","\ud800":{"b":[null,"\udc00"]}}""", "Word")]
    [InlineData($$$"""{"$type":"\ud800","id":"{{{Id}}}","name":"Word"}""", "Word")]
    [InlineData($$$"""{"$type":7,"id":"{{{Id}}}","name":"Word"}""", "Word")]
    public void It_is_a_placeholder_and_is_saved_as_it_was_on_the_bar_and_in_a_group(string item, string name)
    {
        var (model, saved) = RoundTrip(Layout(item, item.Replace(Id, "41111111-1111-1111-1111-111111111111")));
        var unknown = Assert.IsType<UnknownItem>(model.Items[0]);
        Assert.True(unknown.IsUnreadable);
        Assert.True(((UnknownItem)unknown.Clone()).IsUnreadable);
        Assert.Equal(Guid.Parse(Id), unknown.Id);
        Assert.Equal(name, unknown.Name);
        Assert.Equal(item, Item(saved, 0));

        var group = Assert.IsType<GroupItem>(model.Items[1]);
        Assert.Equal("S", Assert.IsType<ShortcutItem>(group.Items[0]).Name);
        Assert.IsType<UnknownItem>(group.Items[1]);
        Assert.Contains(item.Replace(Id, "41111111-1111-1111-1111-111111111111"), saved, StringComparison.Ordinal);
        Assert.Equal(saved, RoundTrip(saved).Saved);
    }

    [Theory]
    [InlineData("5")]
    [InlineData("\"text\"")]
    [InlineData("[1,{\"a\":2}]")]
    [InlineData("true")]
    public void Something_that_is_no_item_at_all_stays_too(string item)
    {
        var (model, saved) = RoundTrip(Layout(item, item));
        Assert.True(Assert.IsType<UnknownItem>(model.Items[0]).IsUnreadable);
        Assert.Equal(item, Item(saved, 0));
        Assert.Equal(2, Assert.IsType<GroupItem>(model.Items[1]).Items.Count);
        Assert.Equal(saved, RoundTrip(saved).Saved);
    }

    [Fact]
    public void Nulls_for_a_groups_items_or_an_icons_settings_do_not_keep_the_bar_from_starting()
    {
        var (model, _) = RoundTrip(Layout("""{"$type":"group","name":"G","items":null}""", "null"));
        Assert.Empty(Assert.IsType<GroupItem>(model.Items[0]).Items);
        Assert.Single(Assert.IsType<GroupItem>(model.Items[1]).Items);
        Assert.Empty(Assert.IsType<SpecialIconItem>(RoundTrip(Layout("""{"$type":"special","kind":"clock","settings":null}""")).Model.Items[0]).Settings);
    }

    [Fact]
    public void An_item_of_a_newer_version_is_kept_as_before_also_with_a_comment_or_a_doubled_name()
    {
        var (model, saved) = RoundTrip(Layout($$"""{"$type":"hologram","id":"{{Id}}","name":"H",/* mine */"a":[1,2,],"b":1,"b":2}"""));
        Assert.False(Assert.IsType<UnknownItem>(model.Items[0]).IsUnreadable);
        Assert.Equal($$"""{"$type":"hologram","id":"{{Id}}","name":"H","a":[1,2],"b":1,"b":2}""", Item(saved, 0));
    }

    [Fact]
    public void Two_with_one_id_get_two_and_one_without_an_id_gets_one()
    {
        var bad = $$"""{"$type":"shortcut","id":"{{Id}}","name":5}""";
        var (model, saved) = RoundTrip(Layout(bad + "," + bad + """,{"$type":"shortcut","name":5}"""));
        Assert.Equal(4, model.Items.Select(item => item.Id).Distinct().Count());
        Assert.Equal(model.Items.Select(item => item.Id), RoundTrip(saved).Model.Items.Select(item => item.Id));
    }

    [Fact]
    public void A_sync_copy_an_import_and_the_history_carry_it_on()
    {
        const string Bad = $$"""{"$type":"shortcut","id":"{{Id}}","name":5,"location":"%APPDRIVE%\\a"}""";
        var model = RoundTrip(Layout(Bad, "7")).Model;
        var copy = SyncProfile.FromJson(SyncProfile.FromLayout("Home", model.ToLayout(), "PC", DateTimeOffset.UnixEpoch, null).ToJson()).Layout;
        Assert.Equal(Bad, VerbatimOf(copy.Items[0]));
        Assert.Equal(2, ((GroupItem)copy.Items[1]).Items.Count);

        Assert.Null(DataImport.Run(_folder, Path.Combine(_folder, "copy"), "E:", DateTimeOffset.UnixEpoch).Problem);
        Assert.Equal(Bad, VerbatimOf(new LayoutStorage(Path.Combine(_folder, "copy", "layout.json")).Load().Layout.Items[0]));
        Assert.Equal(Bad, VerbatimOf(LayoutHistory.Read(File_)!.Items[0]));

        static string VerbatimOf(LauncherItem item) => Assert.IsType<UnknownItem>(item).Raw.GetRawText();
    }

    /// <summary>Review 85 L5: one id, given once, whatever stood there and however it was spelled.</summary>
    [Theory]
    [InlineData("\"id\":5", false)]
    [InlineData("\"Id\":\"none\"", false)]
    [InlineData("\"ID\":\"41111111-1111-1111-1111-111111111111\"", true)]
    [InlineData("\"x\":1", false)]
    public void An_unreadable_item_keeps_one_id(string id, bool isItsOwn)
    {
        var (model, saved) = RoundTrip($$$"""{"settings":{"iconSize":48},"items":[{"$type":"shortcut",{{{id}}},"Name":"Word","location":5}]}""");
        var given = model.Items[0].Id;
        Assert.Equal("Word", model.Items[0].Name);
        Assert.Equal(isItsOwn, given == Guid.Parse("41111111-1111-1111-1111-111111111111"));
        var (again, savedAgain) = RoundTrip(saved);
        Assert.Equal(given, again.Items[0].Id);
        Assert.Equal(saved, savedAgain);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(saved, "\"id\":", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
    }

    /// <summary>
    /// Every value in the items of a full layout, one after another, made into something else: the bar always starts and saves,
    /// and only the item the value is in changes.
    /// </summary>
    [Fact]
    public void Whatever_one_value_is_the_bar_starts_and_saves_and_the_other_items_stay()
    {
        const string Full = """
            {"settings":{"iconSize":48},"items":[
             {"$type":"shortcut","id":"11111111-1111-1111-1111-111111111111","name":"A","iconPath":"a.ico","textIcon":{"text":"A","background":"#112233","overImage":true,"offsetY":3},"modifiedAt":"2026-01-01T00:00:00+00:00","colorTag":"red","alsoSay":"b; c","location":"C:\\a","locations":{"pc":"D:\\a" },"parameters":"/x","startIn":"C:\\","multiLaunch":true,"healthCheck":"http://pc/","healthInterval":60,"healthNotify":true,"later":{"a":[1]}},
             {"$type":"special","id":"12111111-1111-1111-1111-111111111111","name":"T","kind":"clock","settings":{"zone":"UTC"},"textLook":{"font":"Arial","size":12,"bold":true,"color":"#112233","offsetY":1},"nameLook":{"font":"Arial"}},
             {"$type":"separator","id":"13111111-1111-1111-1111-111111111111","name":"Row","kind":"rowline","captionLook":{"font":"Arial","later":2}},
             {"$type":"group","id":"14111111-1111-1111-1111-111111111111","name":"G","items":[{"$type":"shortcut","id":"15111111-1111-1111-1111-111111111111","name":"S","location":"C:\\s"}]},
             {"$type":"hologram","id":"16111111-1111-1111-1111-111111111111","name":"H","size":[1,2]}]}
            """;
        var paths = new List<(int Item, string Path)>();
        Walk(JsonNode.Parse(Full)!["items"]!, "");
        Assert.InRange(paths.Count, 50, 100);
        var before = RoundTrip(Full).Saved;
        foreach (var (item, path) in paths)
        {
            foreach (var value in new[] { "null", "5", "-1.5e300", "\"x\"", "\"\\ud800\"", "true", "[]", "{}", "[{\"a\":null}]" })
            {
                // Put in as text: a node would not take half a character.
                var changed = JsonNode.Parse(Full)!;
                Set(changed["items"]!, path, "@@");
                var (_, saved) = RoundTrip(changed.ToJsonString().Replace("\"@@\"", value));
                for (var other = 0; other < 5; other++)
                {
                    if (other != item)
                    {
                        Assert.Equal(Item(before, other), Item(saved, other));
                    }
                }

                if (path.EndsWith(".id", StringComparison.Ordinal))
                {
                    saved = RoundTrip(saved).Saved; // an id of its own was all it lacked: now it is an item like the others
                }

                var again = RoundTrip(saved).Saved;
                Assert.True(saved == again, $"{path} = {value}: saved again differently");
            }
        }

        void Walk(JsonNode? node, string path)
        {
            if (path.Length > 0 && path.Contains('.'))
            {
                paths.Add((path[1] - '0', path));
            }

            switch (node)
            {
                case JsonObject members:
                    foreach (var (name, child) in members)
                    {
                        Walk(child, $"{path}.{name}");
                    }

                    break;
                case JsonArray list:
                    for (var i = 0; i < list.Count; i++)
                    {
                        Walk(list[i], $"{path}/{i}");
                    }

                    break;
            }
        }

        static void Set(JsonNode root, string path, string value)
        {
            var steps = System.Text.RegularExpressions.Regex.Matches(path, @"([./])([^./]+)").Select(m => (IsName: m.Groups[1].Value == ".", Text: m.Groups[2].Value)).ToList();
            var node = root;
            foreach (var (isName, text) in steps.SkipLast(1))
            {
                node = isName ? node[text]! : node[int.Parse(text)]!;
            }

            if (steps[^1].IsName)
            {
                node[steps[^1].Text] = value;
            }
            else
            {
                node[int.Parse(steps[^1].Text)] = value;
            }
        }
    }
}
