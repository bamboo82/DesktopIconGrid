using System.Buffers.Binary;
using System.Text;
using DesktopIconGrid.Core.Plugins;

namespace DesktopIconGrid.Core.Tests.Plugins;

public class PluginMessageTests
{
    private static readonly Guid Tile = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static readonly PluginTheme Theme = new(true, "#202020", "#FFFFFF", "#4CC2FF");

    private static readonly Dictionary<Guid, string> Tiles = new() { [Tile] = "now" };

    private static readonly PluginManifest All = PluginSamples.Manifest with { Uses = [PluginUse.BarRead, PluginUse.BarLaunch, PluginUse.Notices] };

    private static HostMessage? Read(HostMessage message, out string? refusal, PluginManifest? manifest = null) =>
        PluginMessages.FromHost(PluginMessages.Write(message), manifest ?? All, Tiles, out refusal);

    private static string? Refusal(HostMessage message, PluginManifest? manifest = null)
    {
        Assert.Equal(Read(message, out var refusal, manifest) is null, refusal is not null);
        return refusal;
    }

    private static byte[] Raw(string json, int? length = null, params byte[] more)
    {
        var text = Encoding.UTF8.GetBytes(json);
        var head = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(head, length ?? text.Length);
        return [.. head, .. text, .. more];
    }

    private static HostMessage? ReadRaw(byte[] bytes)
    {
        var message = PluginMessages.FromHost(bytes, All, Tiles, out var refusal);
        Assert.Equal(message is null, refusal is not null);
        return message;
    }

    [Fact]
    public void Every_message_of_a_host_comes_as_it_was_sent()
    {
        var pixels = new byte[3 * 2 * 4];
        new Random(1).NextBytes(pixels);
        var face = Assert.IsType<HostFace>(Read(new HostFace(Tile, new PluginFace("21°\nsunny", "Taipei", "👩‍💻", 0.5, PluginTone.Warning, "a\nb", 3, 2) { Pixels = pixels }), out _));
        Assert.Equal(("21°\nsunny", "Taipei", "👩‍💻", 0.5, PluginTone.Warning, "a\nb", 3, 2),
            (face.Face.Text, face.Face.Caption, face.Face.Glyph, face.Face.Gauge, face.Face.Tone, face.Face.ToolTip, face.Face.Width, face.Face.Height));
        Assert.Equal(pixels, face.Face.Pixels.ToArray());

        // The pipe's buffer is used again: the face keeps its own pixels (review 85 P13).
        var buffer = PluginMessages.Write(face);
        var kept = Assert.IsType<HostFace>(PluginMessages.FromHost(buffer, All, Tiles, out _));
        Array.Clear(buffer);
        Assert.Equal(pixels, kept.Face.Pixels.ToArray());

        foreach (var message in new HostMessage[] { new HostReady(1), new HostPong(7), new HostDebugged(true), new HostReadSecret(3, Tile, "key"), new HostNotice("Rain", "soon"), new HostReadBar(1), new HostLaunch(2, Tile), new HostLog(true, "x"), new HostFailed("y") })
        {
            Assert.Equal(message, Read(message, out _));
        }

        var menu = Assert.IsType<HostMenu>(Read(new HostMenu(Tile, [new("again", "Look again"), new("units", "Fahrenheit", true, false)]), out _));
        Assert.Equal([new("again", "Look again"), new PluginMenuLine("units", "Fahrenheit", true, false)], menu.Lines);
        Assert.Null(Refusal(new HostMenu(Tile, [])));
        Assert.Null(Refusal(new HostForm("now", Form())));
    }

    [Fact]
    public void Every_message_of_the_bar_comes_as_it_was_sent()
    {
        foreach (var message in new BarMessage[] { new BarStart(1, @"C:\p", @"C:\d", "zh-TW", Theme, 48), new BarLook("en", Theme, 64), new BarDropText(Tile, "text"), new BarSecret(4), new BarSecret(5, "x"), new BarTileGone(Tile), new BarClick(Tile, Ctrl: true), new BarWheel(Tile, -2), new BarMenuLine(Tile, "again"), new BarPing(5), new BarAnswer(3, false), new BarStop() })
        {
            Assert.Equal(message, PluginMessages.FromBar(PluginMessages.Write(message)));
        }

        var tile = Assert.IsType<BarTile>(PluginMessages.FromBar(PluginMessages.Write(new BarTile(Tile, "now", "Here", new Dictionary<string, string> { ["Place"] = "台北" }))));
        Assert.Equal("台北", tile.Settings["Place"]);
        Assert.Equal(["a", "b"], Assert.IsType<BarDrop>(PluginMessages.FromBar(PluginMessages.Write(new BarDrop(Tile, ["a", "b"])))).Paths);
        Assert.Equal(new BarItem(Tile, "Word", "shortcut"), Assert.Single(Assert.IsType<BarItems>(PluginMessages.FromBar(PluginMessages.Write(new BarItems(1, [new(Tile, "Word", "shortcut")])))).Items));
        Assert.Throws<ArgumentException>(() => PluginMessages.Write(new BarTile(Tile, "now", "Here", new Dictionary<string, string> { ["a"] = new('x', PluginTile.MaxSettingsBytes) })));
        Assert.Throws<ArgumentException>(() => PluginMessages.Write(new BarDrop(Tile, [new string('x', PluginMessages.MaxBytes)])));
        Assert.Null(PluginMessages.FromBar(PluginMessages.Write(new HostReady(1)))); // one side's words are not the other's
    }

    [Fact]
    public void A_host_gets_only_what_its_manifest_uses_and_only_its_own_tiles_and_kinds()
    {
        var none = All with { Uses = [] };
        Assert.NotNull(Refusal(new HostNotice("a", "b"), none));
        Assert.NotNull(Refusal(new HostReadBar(1), none));
        Assert.NotNull(Refusal(new HostLaunch(1, Tile), none));
        Assert.NotNull(Refusal(new HostFace(Guid.NewGuid(), new PluginFace("a"))));
        Assert.NotNull(Refusal(new HostMenu(Guid.NewGuid(), [])));
        Assert.NotNull(Refusal(new HostForm("other", [])));
        Assert.NotNull(Refusal(new HostReady(2)));
        Assert.NotNull(Refusal(new HostReady(0)));
    }

    [Fact]
    public void A_face_over_a_limit_is_refused_and_not_cut()
    {
        string? Face(PluginFace face) => Refusal(new HostFace(Tile, face));
        Assert.Null(Face(new PluginFace()));
        Assert.Null(Face(new PluginFace(new string('a', 200), new string('b', 40), "★", 1, ToolTip: new string('c', 500))));
        Assert.Null(Face(new PluginFace(Width: 256, Height: 256) { Pixels = new byte[256 * 256 * 4] }));
        foreach (var bad in new[]
        {
            new PluginFace(new string('a', 201)), new("a\nb\nc"), new("a\u202Eb"), new("a\tb"), new("a\r\nb"), new("\u00A0"),
            new(Caption: new string('b', 41)), new(Caption: "a\nb"), new(Caption: " "),
            new(Glyph: "ab"), new(Glyph: ""), new(Glyph: " "), new(Glyph: "\u200D"), new(Glyph: "\u202E"),
            new(Gauge: -0.01), new(Gauge: 1.01),
            new(ToolTip: new string('c', 501)), new(ToolTip: new string('\n', 12)), new(ToolTip: "a\0"),
            new(Width: 257, Height: 1) { Pixels = new byte[257 * 4] }, new(Width: 1) { Pixels = new byte[4] }, new(Width: -1, Height: -1) { Pixels = new byte[4] },
            new(Width: 2, Height: 2), new(Width: 2, Height: 2) { Pixels = new byte[15] }, new(Width: 2, Height: 2) { Pixels = new byte[17] },
            new("a") { Pixels = new byte[4] },
        })
        {
            Assert.NotNull(Face(bad));
        }
    }

    [Fact]
    public void A_menu_and_a_notice_over_a_limit_are_refused()
    {
        string? Menu(params PluginMenuLine[] lines) => Refusal(new HostMenu(Tile, lines));
        PluginMenuLine[] Lines(int count) => [.. Enumerable.Range(0, count).Select(i => new PluginMenuLine($"l{i}", "a"))];
        Assert.Null(Menu(Lines(10)));
        Assert.NotNull(Menu(Lines(11)));
        Assert.NotNull(Menu(new PluginMenuLine("a", "")));
        Assert.NotNull(Menu(new PluginMenuLine("A", "a")));
        Assert.NotNull(Menu(new PluginMenuLine("a", new string('a', 61))));
        Assert.NotNull(Menu(new PluginMenuLine("a", "a\nb")));
        Assert.NotNull(Menu(new("a", "a"), new("a", "b")));
        Assert.NotNull(Refusal(new HostNotice("", "b")));
        Assert.NotNull(Refusal(new HostNotice(new string('a', 61), "b")));
        Assert.NotNull(Refusal(new HostNotice("a", new string('b', 201))));
        Assert.NotNull(Refusal(new HostNotice("a", "\u2028")));
    }

    private static PluginField[] Form() =>
    [
        new("Place", PluginFieldType.Text, "Place", "Where?\nA town.", "Taipei"), new("Every", PluginFieldType.Number, "Minutes", Default: "5", Min: 1, Max: 60),
        new("Unit", PluginFieldType.Choice, "Unit", Default: "c", Choices: [new("c", "°C"), new("f", "°F")]), new("Loud", PluginFieldType.Tick, "Loud", Default: "true"),
        new("Ink", PluginFieldType.Color, "Colour", Default: "#A0b1C2"), new("Key", PluginFieldType.Secret, "Key"),
    ];

    [Fact]
    public void A_form_over_a_limit_or_against_itself_is_refused()
    {
        string? Of(params PluginField[] fields) => Refusal(new HostForm("now", fields));
        PluginField[] Many(int count) => [.. Enumerable.Range(0, count).Select(i => new PluginField($"f{i}", PluginFieldType.Text, "a"))];
        PluginChoice[] Choices(int count) => [.. Enumerable.Range(0, count).Select(i => new PluginChoice($"{i}", "a"))];
        Assert.Null(Of(Many(40)));
        Assert.NotNull(Of(Many(41)));
        Assert.Null(Of(new PluginField("a", PluginFieldType.Choice, "a", Choices: Choices(50))));
        foreach (var bad in new PluginField[]
        {
            new("", PluginFieldType.Text, "a"), new("1a", PluginFieldType.Text, "a"), new("a b", PluginFieldType.Text, "a"), new(new string('a', 33), PluginFieldType.Text, "a"),
            new("a", PluginFieldType.Text, ""), new("a", PluginFieldType.Text, new string('a', 61)), new("a", PluginFieldType.Text, "a", new string('a', 201)),
            new("a", PluginFieldType.Text, "a", Default: new string('a', 1001)), new("a", PluginFieldType.Text, "a", Choices: Choices(1)),
            new("a", PluginFieldType.Choice, "a"), new("a", PluginFieldType.Choice, "a", Choices: Choices(51)), new("a", PluginFieldType.Choice, "a", Choices: [new("x", "a"), new("x", "b")]),
            new("a", PluginFieldType.Choice, "a", Default: "9", Choices: Choices(2)),
            new("a", PluginFieldType.Number, "a", Min: 2, Max: 1), new("a", PluginFieldType.Text, "a", Min: 2), new("a", PluginFieldType.Number, "a", Default: "x"),
            new("a", PluginFieldType.Number, "a", Default: "NaN"), new("a", PluginFieldType.Number, "a", Default: "9", Max: 5),
            new("a", PluginFieldType.Tick, "a", Default: "yes"), new("a", PluginFieldType.Color, "a", Default: "red"), new("a", PluginFieldType.Secret, "a", Default: "x"),
        })
        {
            Assert.NotNull(Of(bad));
        }

        Assert.NotNull(Of(new PluginField("a", PluginFieldType.Text, "a"), new PluginField("A", PluginFieldType.Text, "a"))); // one setting in the layout
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("5")]
    [InlineData("{}")]
    [InlineData("{\"is\":\"format-disk\"}")]
    [InlineData("{\"is\":\"ping\",\"number\":1}")] // the bar's
    [InlineData("{\"is\":\"pong\"}")]
    [InlineData("{\"is\":\"pong\",\"number\":\"1\"}")]
    [InlineData("{\"is\":\"pong\",\"number\":1,\"more\":2}")]
    [InlineData("{\"is\":\"pong\",\"number\":1,\"number\":2}")]
    [InlineData("{\"is\":\"log\",\"isProblem\":true,\"text\":null}")]
    [InlineData("{\"is\":\"log\",\"isProblem\":true,\"text\":\"\\ud800\"}")]
    [InlineData("{\"is\":\"menu\",\"tile\":\"11111111-1111-1111-1111-111111111111\",\"lines\":[null]}")]
    [InlineData("{\"is\":\"menu\",\"tile\":\"11111111-1111-1111-1111-111111111111\",\"lines\":null}")]
    [InlineData("{\"is\":\"form\",\"kind\":\"now\",\"fields\":[null]}")]
    [InlineData("{\"is\":\"form\",\"kind\":\"now\",\"fields\":[{\"name\":\"a\",\"type\":0,\"label\":\"a\"}]}")]
    [InlineData("{\"is\":\"form\",\"kind\":\"now\",\"fields\":[{\"name\":\"a\",\"type\":\"choice\",\"label\":\"a\",\"choices\":[null]}]}")]
    [InlineData("{\"is\":\"face\",\"tile\":\"11111111-1111-1111-1111-111111111111\",\"face\":null}")]
    [InlineData("{\"is\":\"face\",\"tile\":\"11111111-1111-1111-1111-111111111111\",\"face\":{\"tone\":\"loud\"}}")]
    [InlineData("{\"is\":\"face\",\"tile\":\"11111111-1111-1111-1111-111111111111\",\"face\":{\"gauge\":1e999}}")]
    [InlineData("{\"is\":\"form\",\"kind\":\"now\",\"fields\":[{\"name\":\"a\",\"type\":\"number\",\"label\":\"a\",\"min\":-1e999}]}")]
    [InlineData("{\"is\":\"form\",\"kind\":\"now\",\"fields\":[{\"name\":\"a\",\"type\":\"number\",\"label\":\"a\",\"max\":1e999}]}")]
    [InlineData("[[[[[[[[[[[[[[[[[[[[1]]]]]]]]]]]]]]]]]]]]")]
    public void Anything_that_is_no_message_is_refused(string json) => Assert.Null(ReadRaw(Raw(json)));

    [Fact]
    public void The_bytes_around_the_json_are_checked()
    {
        const string Pong = """{"is":"pong","number":1}""";
        Assert.NotNull(ReadRaw(Raw(Pong)));
        Assert.Null(ReadRaw([]));
        Assert.Null(ReadRaw([1, 0, 0]));
        Assert.Null(ReadRaw(Raw(Pong, -1)));
        Assert.Null(ReadRaw(Raw(Pong, int.MaxValue)));
        Assert.Null(ReadRaw(Raw(Pong, Pong.Length + 1)));
        Assert.Null(ReadRaw(Raw(Pong, null, 0))); // only a face has bytes after it
        Assert.Null(ReadRaw(new byte[PluginMessages.MaxBytes + 1]));
        Assert.Throws<ArgumentException>(() => PluginMessages.Write(new HostLog(false, new string('a', PluginMessages.MaxBytes))));
    }

    [Fact]
    public void A_log_line_is_the_one_thing_that_is_mended()
    {
        var log = Assert.IsType<HostLog>(Read(new HostLog(true, "Error\r\n\tat A\u202E\0"), out _));
        Assert.Equal("Error\n    at A\uFFFD\uFFFD", log.Text);
        Assert.Equal(2001, Assert.IsType<HostFailed>(Read(new HostFailed(new string('a', 5000)), out _)).Text.Length);
        Assert.Equal("👍", Assert.IsType<HostLog>(Read(new HostLog(false, "👍"), out _)).Text);
    }
}
