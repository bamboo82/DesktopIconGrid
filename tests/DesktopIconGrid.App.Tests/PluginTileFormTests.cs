using System.Windows;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Plugins;
using DesktopIconGrid.Core.SpecialIcons;
using DesktopIconGrid.Resources;
using DesktopIconGrid.SpecialIcons;
using DesktopIconGrid.ViewModels;
using DesktopIconGrid.Views;

namespace DesktopIconGrid.App.Tests;

/// <summary>The Properties of a plugin's tile (0.21.0 plan 56, review 90 B4): its plugin's form, saved as texts.</summary>
[Collection(WpfWindowsCollection.Name)]
public sealed class PluginTileFormTests(WpfThread wpf)
{
    private static readonly IReadOnlyList<PluginField> Form =
    [
        new("text", PluginFieldType.Text, "Text", Default: "as given"),
        new("number", PluginFieldType.Number, "Number", Default: "0", Min: -12, Max: 14),
        new("choice", PluginFieldType.Choice, "Choice", Default: "a", Choices: [new("a", "First"), new("b", "Second")]),
        new("tick", PluginFieldType.Tick, "Tick"),
        new("colour", PluginFieldType.Color, "Colour", Default: "#4CC2FF"),
        new("key", PluginFieldType.Secret, "Key"),
    ];

    private static SpecialIconItem Tile() => new() { Name = "One", Kind = "plugin:com.example.test/shows", Settings = { ["old"] = "kept" } };

    [Fact]
    public void What_was_not_touched_is_not_written_and_what_was_is_a_text()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var tile = Tile();
        var untouched = new PluginTileViewModel(tile, "Shows", Form, [], hasGauge: false);
        Assert.Equal("as given", ((PluginTextRow)untouched.Rows[0]).Text);
        untouched.Apply(tile);
        Assert.Equal("kept", Assert.Single(tile.Settings).Value);

        var form = new PluginTileViewModel(tile, "Shows", Form, [], hasGauge: true) { Name = " Two " };
        ((PluginTextRow)form.Rows[0]).Text = "typed";
        ((PluginTextRow)form.Rows[1]).Text = "1.5";
        ((PluginChoiceRow)form.Rows[2]).Selected = ((PluginChoiceRow)form.Rows[2]).Choices[1];
        ((PluginTickRow)form.Rows[3]).IsTicked = true;
        ((PluginTextRow)form.Rows[4]).Text = " #abcdef";
        ((PluginSecretRow)form.Rows[5]).Type("hidden");
        form.SelectedStyle = form.Styles.First(style => style.Style == GaugeStyle.Bar);
        Assert.True(form.CanSave);
        form.Apply(tile);
        Assert.Equal("Two", tile.Name);
        Assert.Equal(
            ["bar:gauge=bar", "choice=b", "colour=#ABCDEF", "number=1.5", "old=kept", "text=typed", "tick=true"],
            tile.Settings.OrderBy(setting => setting.Key, StringComparer.Ordinal).Select(setting => $"{setting.Key}={setting.Value}"));
        Assert.Equal([("key", "Key", "hidden")], form.Secrets);
    }

    [Theory]
    [InlineData(1, "15")]
    [InlineData(1, "-12.1")]
    [InlineData(1, "many")]
    [InlineData(1, "NaN")]
    [InlineData(1, "")]
    [InlineData(4, "#12345")]
    [InlineData(4, "red")]
    [InlineData(0, "a\u202Eb")]
    public void What_cannot_be_used_is_said_and_not_saved(int row, string text)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var form = new PluginTileViewModel(Tile(), "Shows", Form, [], hasGauge: false);
        ((PluginTextRow)form.Rows[row]).Text = text;
        Assert.NotNull(form.Rows[row].Problem);
        Assert.False(form.CanSave);
    }

    /// <summary>As the user's Windows writes numbers, else with a point, and never a guess (review 91 L5).</summary>
    [Theory]
    [InlineData("de-DE", "1,5", "1.5")]
    [InlineData("de-DE", "1.5", null)]
    [InlineData("de-DE", "1.500", null)]
    [InlineData("de-DE", "12", "12")]
    [InlineData("en-US", "1.5", "1.5")]
    [InlineData("en-US", "1,5", null)]
    [InlineData("en-US", "1,500", null)]
    [InlineData("fr-FR", "1.5", "1.5")]
    public void A_number_is_read_as_Windows_writes_it(string culture, string text, string? saved)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var before = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(culture);
        try
        {
            var row = new PluginNumberRow(new PluginField("n", PluginFieldType.Number, "N"), "0.25");
            Assert.Equal(culture == "en-US" ? "0.25" : "0,25", row.Text);
            row.Text = text;
            Assert.Equal(saved is null ? Strings.Plugin_NotANumber : null, row.Problem);
            Assert.Equal(saved ?? text, row.Value);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void A_tile_over_the_limit_can_be_renamed()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var tile = Tile();
        tile.Settings["long"] = new string('x', PluginTile.MaxSettingsBytes);
        foreach (var form in new[] { null, Form })
        {
            var window = new PluginTileViewModel(tile, "Shows", form, [], hasGauge: false) { Name = "Renamed" };
            Assert.True(window.CanSave);
            if (form is not null)
            {
                ((PluginTextRow)window.Rows[0]).Text = "more";
                Assert.Equal((false, Strings.Plugin_SettingsTooLong), (window.CanSave, window.Problem));
            }
        }
    }

    [Fact]
    public void A_kept_secret_shows_as_an_empty_box_with_a_hint()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var form = new PluginTileViewModel(Tile(), "Shows", Form, ["key"], hasGauge: false);
        var row = (PluginSecretRow)form.Rows[5];
        Assert.Equal((Strings.Drives_Remembered, true), (row.BoxHint, row.CanForget));
        Assert.Empty(form.Secrets);
        row.Type("new");
        Assert.Equal((null, false), (row.BoxHint, row.CanForget));
        row.Type(string.Empty); // typed and deleted again: the kept one stays
        Assert.Empty(form.Secrets);
        row.Forget();
        Assert.Equal(Strings.Plugin_WillBeForgotten, row.BoxHint);
        Assert.Equal([("key", "Key", string.Empty)], form.Secrets);
    }

    [Fact]
    public void A_form_of_forty_fields_scrolls_between_the_name_and_the_buttons()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        wpf.Invoke(() =>
        {
            var fields = Enumerable.Range(0, 40).Select(i => Form[i % Form.Count] with { Name = $"field{i}", Label = $"Field {i}", Hint = i % 3 == 0 ? "What it is for" : null }).ToList();
            var window = new PluginTileWindow { DataContext = new PluginTileViewModel(Tile(), "Shows", fields, ["field5"], hasGauge: true), ShowActivated = false };
            try
            {
                window.Show();
                window.UpdateLayout();
                Assert.True(window.FormScroll.ScrollableHeight > 500, $"{window.FormScroll.ScrollableHeight}");
                Assert.True(window.ActualHeight < 700, $"{window.ActualHeight}");
                Assert.Equal(0, window.FormScroll.ScrollableWidth);
                var button = window.OkButton.TransformToAncestor(window).Transform(new Point(0, window.OkButton.ActualHeight));
                Assert.True(button.Y < window.ActualHeight);
                Assert.False(window.RawBox.IsVisible);
            }
            finally
            {
                window.Close();
            }

            var raw = new PluginTileWindow { DataContext = new PluginTileViewModel(Tile(), "Shows", null, [], hasGauge: false), ShowActivated = false };
            try
            {
                raw.Show();
                raw.UpdateLayout();
                Assert.Equal((true, true, "old = kept"), (raw.RawBox.IsVisible, raw.RawBox.IsReadOnly, raw.RawBox.Text));
                Assert.Equal(Strings.Plugin_OnlyWhileRunning, raw.NoteText.Text);
                Assert.False(raw.StyleBox.IsVisible);
            }
            finally
            {
                raw.Close();
            }
        });
    }
}
