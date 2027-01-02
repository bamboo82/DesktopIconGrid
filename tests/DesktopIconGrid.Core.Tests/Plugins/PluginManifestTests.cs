using System.Globalization;
using System.Text;
using DesktopIconGrid.Core.Plugins;
using static DesktopIconGrid.Core.Tests.Plugins.PluginSamples;

namespace DesktopIconGrid.Core.Tests.Plugins;

public class PluginManifestTests
{
    [Fact]
    public void A_manifest_is_read_with_its_languages_and_defaults()
    {
        var manifest = Manifest;
        Assert.Equal(("com.example.weather", new PluginVersion(1, 2, 0), 1, "Me", "Weather.dll", "Example.Weather.Plugin"),
            (manifest.Id, manifest.Version, manifest.Api, manifest.Author, manifest.Assembly, manifest.Type));
        Assert.Equal("天氣", manifest.Name.For(CultureInfo.GetCultureInfo("zh-TW")));
        Assert.Equal("Weather", manifest.Name.For(CultureInfo.GetCultureInfo("zh-CN"))); // not given: English
        Assert.Equal("Weather", manifest.Name.For(CultureInfo.GetCultureInfo("fr-FR")));
        Assert.Equal([PluginUse.Notices], manifest.Uses);
        Assert.Equal([("now", false), ("alarm", true)], manifest.Tiles.Select(tile => (tile.Kind, tile.Acts))); // acts unless it says display
        Assert.Equal("1.2.0", manifest.Version.ToString());
        Assert.True(manifest.RunsOn(new(0, 21, 0)) && manifest.RunsOn(new(1, 0, 0)) && !manifest.RunsOn(new(0, 20, 9)));

        var bare = PluginManifest.Parse([.. "\uFEFF"u8, .. With(("uses", null), ("description", null))]); // Notepad's mark at the start is no mistake
        Assert.Empty(bare.Uses);
        Assert.All(manifest.Tiles, tile => Assert.Equal(PluginTakes.None, tile.Takes));
        var taking = PluginManifest.Parse(With(("tiles", "[{\"kind\":\"a\",\"name\":{\"en\":\"a\"},\"takes\":[\"text\",\"wheel\"]},{\"kind\":\"b\",\"name\":{\"en\":\"b\"},\"takes\":[\"files\"]}]")));
        Assert.Equal([PluginTakes.Text | PluginTakes.Wheel, PluginTakes.Files], taking.Tiles.Select(tile => tile.Takes));
        Assert.Null(bare.Description);
    }

    [Theory]
    [InlineData("id", "\"weather\"")]
    [InlineData("id", "\"Com.Example\"")]
    [InlineData("id", "\"com..example\"")]
    [InlineData("id", "\"com.example.\"")]
    [InlineData("id", "\"-com.example\"")]
    [InlineData("id", "\"com.ex/ample\"")]
    [InlineData("id", "\"con.example\"")]
    [InlineData("id", "\"com.example\\n\"")]
    [InlineData("id", "5")]
    [InlineData("id", null)]
    [InlineData("version", "\"1.2\"")]
    [InlineData("version", "\"1.2.0-beta\"")]
    [InlineData("version", "\"01.2.0\"")]
    [InlineData("version", "\"1.2.1234567\"")]
    [InlineData("version", "1.2")]
    [InlineData("version", null)]
    [InlineData("api", "0")]
    [InlineData("api", "1.5")]
    [InlineData("api", "\"1\"")]
    [InlineData("api", null)]
    [InlineData("minApp", "\"new\"")]
    [InlineData("minApp", null)]
    [InlineData("name", "{\"zh-Hant\":\"天氣\"}")]
    [InlineData("name", "{\"en\":\"\"}")]
    [InlineData("name", "{\"en\":\" Weather\"}")]
    [InlineData("name", "{\"en\":\"a\\u202Eb\"}")]
    [InlineData("name", "{\"en\":\"a\\nb\"}")]
    [InlineData("name", "{\"en\":\"\\ud800\"}")]
    [InlineData("name", "{\"en\":null}")]
    [InlineData("name", "{\"en\":\"a\",\"zh-Hans\":\"\"}")]
    [InlineData("name", "{\"en\":\"a\",\"fr\":\"b\"}")]
    [InlineData("name", "{\"en\":\"12345678901234567890123456789012345678901\"}")]
    [InlineData("name", "\"Weather\"")]
    [InlineData("name", null)]
    [InlineData("author", "\"\"")]
    [InlineData("author", null)]
    [InlineData("assembly", "\"lib/Weather.dll\"")]
    [InlineData("assembly", "\"..\\\\Weather.dll\"")]
    [InlineData("assembly", "\"Weather.exe\"")]
    [InlineData("assembly", null)]
    [InlineData("type", "\"Weather, mscorlib\"")]
    [InlineData("type", "\"\"")]
    [InlineData("type", null)]
    [InlineData("uses", "[\"files\"]")]
    [InlineData("uses", "[\"notices\",\"notices\"]")]
    [InlineData("uses", "\"notices\"")]
    [InlineData("tiles", "[]")]
    [InlineData("tiles", "[null]")]
    [InlineData("tiles", "[{\"kind\":\"a\",\"name\":{\"en\":\"a\"},\"takes\":[\"keys\"]}]")]
    [InlineData("tiles", "[{\"kind\":\"a\",\"name\":{\"en\":\"a\"},\"takes\":[\"wheel\",\"wheel\"]}]")]
    [InlineData("tiles", "[{\"kind\":\"a\",\"name\":{\"en\":\"a\"},\"takes\":[null]}]")]
    [InlineData("tiles", "[{\"kind\":\"Now\",\"name\":{\"en\":\"a\"}}]")]
    [InlineData("tiles", "[{\"kind\":\"a/b\",\"name\":{\"en\":\"a\"}}]")]
    [InlineData("tiles", "[{\"kind\":\"123456789012345678901234567890123\",\"name\":{\"en\":\"a\"}}]")]
    [InlineData("tiles", "[{\"kind\":\"a\",\"name\":{\"en\":\"a\"}},{\"kind\":\"a\",\"name\":{\"en\":\"b\"}}]")]
    [InlineData("tiles", "[{\"kind\":\"a\",\"name\":{\"en\":\"a\"},\"settings\":\"Display\"}]")]
    [InlineData("tiles", "[{\"kind\":\"a\"}]")]
    [InlineData("tiles", null)]
    [InlineData("format", "0")]
    [InlineData("format", null)]
    [InlineData("asks", "[]")]
    [InlineData("x", "5")]
    [InlineData("x", "[]")]
    [InlineData("x", "{\"a\":{\"a\":{\"a\":{\"a\":{\"a\":{\"a\":{\"a\":{}}}}}}}}")]
    [InlineData("api", "99999999999999999999")]
    [InlineData("version", "\"1.2.99999999999999999999\"")]
    public void Anything_else_is_refused(string name, string? value) =>
        Assert.Equal(PluginProblem.BadManifest, ProblemOf(() => PluginManifest.Parse(With((name, value)))));

    [Fact]
    public void The_limits_hold_at_their_edge()
    {
        string Tiles(int count) => "[" + string.Join(",", Enumerable.Range(0, count).Select(i => $$$"""{"kind":"k{{{i}}}","name":{"en":"a"}}""")) + "]";
        Assert.Equal(8, PluginManifest.Parse(With(("tiles", Tiles(8)))).Tiles.Count);
        Assert.Equal(PluginProblem.BadManifest, ProblemOf(() => PluginManifest.Parse(With(("tiles", Tiles(9))))));

        string Text(int length) => $$"""{"en":"{{new string('x', length)}}"}""";
        _ = PluginManifest.Parse(With(("name", Text(40)), ("description", Text(200))));
        Assert.Equal(PluginProblem.BadManifest, ProblemOf(() => PluginManifest.Parse(With(("description", Text(201))))));

        var id = "a." + new string('b', 62);
        Assert.Equal(64, PluginManifest.Parse(With(("id", $"\"{id}\""))).Id.Length);
        Assert.False(PluginManifest.IsId(id + "b"));

        var long_ = new byte[PluginManifest.MaxBytes + 1];
        long_.AsSpan().Fill((byte)' ');
        Encoding.UTF8.GetBytes(Json).CopyTo(long_, 0);
        _ = PluginManifest.Parse(long_.AsSpan(0, PluginManifest.MaxBytes));
        Assert.Equal(PluginProblem.TooLarge, ProblemOf(() => PluginManifest.Parse(long_)));
    }

    [Theory]
    [InlineData("name", 40)]
    [InlineData("zh-Hant", 40)]
    [InlineData("zh-Hans", 40)]
    [InlineData("description", 200)]
    [InlineData("author", 80)]
    [InlineData("assembly", 100)]
    [InlineData("type", 200)]
    [InlineData("tile", 40)]
    [InlineData("tile description", 200)]
    [InlineData("kind", 32)]
    public void Every_length_has_its_limit(string what, int most)
    {
        byte[] Of(int length)
        {
            var text = new string('x', length);
            return what switch
            {
                "name" => With(("name", $$"""{"en":"{{text}}"}""")),
                "zh-Hant" or "zh-Hans" => With(("name", $$"""{"en":"a","{{what}}":"{{text}}"}""")),
                "description" => With(("description", $$"""{"en":"{{text}}"}""")),
                "author" or "type" => With((what, $"\"{text}\"")),
                "assembly" => With(("assembly", $"\"{text[4..]}.dll\"")),
                "tile" => With(("tiles", $$$"""[{"kind":"a","name":{"en":"{{{text}}}"}}]""")),
                "tile description" => With(("tiles", $$$"""[{"kind":"a","name":{"en":"a"},"description":{"en":"{{{text}}}"}}]""")),
                _ => With(("tiles", $$$"""[{"kind":"{{{text}}}","name":{"en":"a"}}]""")),
            };
        }

        _ = PluginManifest.Parse(Of(most));
        Assert.Equal(PluginProblem.BadManifest, ProblemOf(() => PluginManifest.Parse(Of(most + 1))));
    }

    [Fact]
    public void The_authors_own_member_is_not_looked_at()
    {
        _ = PluginManifest.Parse(With(("x", """{"note":"a\nb","list":[1,null]}""")));
        Assert.False(PluginManifest.Parse(With(("api", "2147483647"))).RunsOn(new(99, 0, 0)));
        Assert.Equal(PluginProblem.BadManifest, ProblemOf(() => PluginManifest.Parse([.. Encoding.UTF8.GetBytes(Json), .. "{}"u8]))); // something after it
        Assert.Equal(PluginProblem.BadManifest, ProblemOf(() => PluginManifest.Parse(Encoding.UTF8.GetBytes(new string('[', 60_000)))));
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"format\":1,\"format\":1}")]
    [InlineData("{\"format\":1,}")]
    [InlineData("{\"format\":1,\"format\":2}")] // not "needs a newer bar"
    [InlineData("{\"format\":2,\"format\":1}")]
    [InlineData("// c\n{\"format\":1}")]
    public void Something_that_is_no_manifest_is_refused(string json) =>
        Assert.Equal(PluginProblem.BadManifest, ProblemOf(() => PluginManifest.Parse(Encoding.UTF8.GetBytes(json))));

    [Fact]
    public void A_later_format_asks_for_a_newer_bar_whatever_else_it_holds() =>
        Assert.Equal(PluginProblem.NeedsNewerBar, ProblemOf(() => PluginManifest.Parse(With(("format", "2"), ("cage", "{}")))));

    [Fact]
    public void Versions_are_compared_as_numbers()
    {
        Assert.True(PluginVersion.Parse("1.10.0") > PluginVersion.Parse("1.9.9"));
        Assert.True(PluginVersion.Parse("0.0.1") < PluginVersion.Parse("0.1.0"));
        Assert.Null(PluginVersion.Parse("1.0.0\n"));
        Assert.Null(PluginVersion.Parse("１.0.0")); // a full-width one
    }
}
