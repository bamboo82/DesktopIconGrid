using System.Text.Json;
using System.Text.Json.Serialization;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Storage;

namespace DesktopIconGrid.Core.Tests;

/// <summary>0.19.0 plan 46 WP2: the free bar's size, the same on every PC, as the settings store and sync it.</summary>
public class BarSizeTests
{
    private static LauncherSettings Read(string json) => JsonSerializer.Deserialize<LauncherSettings>(json, LayoutStorage.JsonOptions)!;

    [Fact]
    public void It_is_written_only_when_set_and_read_back()
    {
        var plain = JsonSerializer.Serialize(new LauncherSettings(), LayoutStorage.JsonOptions);
        Assert.DoesNotContain("barSize", plain, StringComparison.Ordinal);

        var chosen = new LauncherSettings { BarSize = new BarSize(640, 180) };
        Assert.False(chosen.Normalize());
        var json = JsonSerializer.Serialize(chosen, LayoutStorage.JsonOptions);
        using (var document = JsonDocument.Parse(json))
        {
            var size = document.RootElement.GetProperty("barSize");
            Assert.Equal((640, 180), (size.GetProperty("width").GetInt32(), size.GetProperty("height").GetInt32()));
            Assert.Equal(2, size.EnumerateObject().Count());
        }

        Assert.Equal(new BarSize(640, 180), Read(json).BarSize);
        Assert.Null(Read(plain).BarSize);
    }

    [Theory]
    [InlineData("{\"width\":79,\"height\":200}")] // below the least
    [InlineData("{\"width\":400,\"height\":10001}")] // above the most
    [InlineData("{\"width\":-400,\"height\":200}")]
    [InlineData("{\"width\":400.5,\"height\":200}")] // not a whole number
    [InlineData("{\"width\":400}")] // one missing
    [InlineData("{\"height\":200}")]
    [InlineData("{}")]
    [InlineData("{\"width\":\"400\",\"height\":200}")] // text
    [InlineData("{\"width\":{\"deep\":[1,2]},\"height\":200}")]
    [InlineData("[400,200]")]
    [InlineData("400")]
    [InlineData("\"large\"")]
    [InlineData("true")]
    [InlineData("null")]
    public void Anything_but_two_whole_numbers_in_range_is_absent_and_the_rest_is_still_read(string size)
    {
        var settings = Read($"{{\"iconSize\":48,\"barSize\":{size},\"showAtPointerHotkey\":\"Ctrl+Alt+P\"}}");
        Assert.Null(settings.BarSize);
        Assert.Equal(48, settings.IconSize);
        Assert.Equal("Ctrl+Alt+P", settings.ShowAtPointerHotkey);
    }

    [Theory]
    [InlineData("{\"width\":80,\"height\":80}", 80, 80)]
    [InlineData("{\"width\":10000,\"height\":10000}", 10000, 10000)]
    [InlineData("{\"height\":300,\"width\":900,\"note\":\"kept out\"}", 900, 300)] // order and other properties do not matter
    [InlineData("{\"Width\":500,\"HEIGHT\":120}", 500, 120)]
    public void Two_whole_numbers_from_80_to_10000_are_a_size(string size, int width, int height)
    {
        Assert.Equal(new BarSize(width, height), Read($"{{\"barSize\":{size}}}").BarSize);
    }

    [Fact]
    public void Normalising_drops_one_out_of_range_and_a_copy_keeps_it()
    {
        var settings = new LauncherSettings { BarSize = new BarSize(50, 400) };
        Assert.True(settings.Normalize());
        Assert.Null(settings.BarSize);

        var kept = new LauncherSettings { BarSize = new BarSize(720, 240) };
        Assert.False(kept.Normalize());
        var copy = new LauncherSettings();
        copy.CopyFrom(kept); // what a sync or a restore brings in
        Assert.Equal(new BarSize(720, 240), copy.BarSize);
        Assert.Equal(new BarSize(720, 240), copy.Clone().BarSize);
    }

    [Theory]
    [InlineData(640.4, 180.5, 640, 181)] // whole units
    [InlineData(12.0, 20000.0, 80, 10000)] // kept in range
    public void A_window_size_is_stored_in_whole_units_in_range(double width, double height, int storedWidth, int storedHeight)
    {
        Assert.Equal(new BarSize(storedWidth, storedHeight), BarSize.Of(width, height));
    }

    [Fact]
    public void A_size_that_is_not_a_number_is_not_stored()
    {
        Assert.Null(BarSize.Of(double.NaN, 200));
        Assert.Null(BarSize.Of(400, double.PositiveInfinity));
    }

    [Fact]
    public void A_resize_writes_the_size_it_ended_at_and_a_move_writes_nothing()
    {
        Assert.Equal(new BarSize(500, 200), BarSize.AfterResize(null, 500, 200)); // the first: written
        Assert.Equal(new BarSize(520, 200), BarSize.AfterResize(new BarSize(500, 200), 520.2, 200)); // wider
        Assert.Null(BarSize.AfterResize(new BarSize(500, 200), 500, 200)); // moved only
        Assert.Null(BarSize.AfterResize(new BarSize(500, 200), 499.6, 200.4)); // the same in whole units
    }

    [Fact]
    public void The_bar_keeps_its_corner_and_is_pulled_inside_a_work_area_no_larger_than_it()
    {
        var area = new BarBounds(0, 0, 1920, 1040);
        Assert.Equal(new BarBounds(100, 50, 600, 200), new BarSize(600, 200).PlaceAt(100, 50, area)); // fits: corner kept

        Assert.Equal(new BarBounds(1320, 50, 600, 200), new BarSize(600, 200).PlaceAt(1500, 50, area)); // would stick out on the right
        Assert.Equal(new BarBounds(100, 840, 600, 200), new BarSize(600, 200).PlaceAt(100, 900, area)); // at the bottom

        var small = new BarBounds(0, 0, 800, 600);
        Assert.Equal(new BarBounds(0, 0, 800, 600), new BarSize(3000, 2000).PlaceAt(200, 100, small)); // no larger than the area

        var second = new BarBounds(1920, 0, 1280, 984); // a second monitor's work area to the right
        Assert.Equal(new BarBounds(1920, 10, 640, 300), new BarSize(640, 300).PlaceAt(1800, 10, second));
    }

    [Fact]
    public void Without_a_work_area_the_size_is_taken_as_it_is()
    {
        Assert.Equal(new BarBounds(30, 40, 640, 300), new BarSize(640, 300).PlaceAt(30, 40, default));
    }

    /// <summary>The settings as 0.18.0 has them: no size, and what it does not know kept as it came.</summary>
    private sealed class OlderSettings
    {
        public int IconSize { get; set; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? ExtensionData { get; set; }
    }

    [Fact]
    public void An_older_version_keeps_it_untouched()
    {
        var json = JsonSerializer.Serialize(new LauncherSettings { IconSize = 48, BarSize = new BarSize(900, 260) }, LayoutStorage.JsonOptions);
        var older = JsonSerializer.Deserialize<OlderSettings>(json, LayoutStorage.JsonOptions)!;
        var back = Read(JsonSerializer.Serialize(older, LayoutStorage.JsonOptions));
        Assert.Equal(new BarSize(900, 260), back.BarSize);
        Assert.Equal(48, back.IconSize);
    }
}
