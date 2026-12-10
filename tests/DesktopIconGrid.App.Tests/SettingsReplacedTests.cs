using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Storage;
using DesktopIconGrid.ViewModels;

namespace DesktopIconGrid.App.Tests;

/// <summary>0.19.0 plan 46 W1.1: after a copy was loaded from the Sync window over Settings, Settings shows the copy's settings.</summary>
public class SettingsReplacedTests
{
    [Fact]
    public void The_window_shows_the_loaded_bars_settings_drops_what_was_typed_for_the_bar_and_keeps_this_PCs_own()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var viewModel = new SettingsViewModel(
            new LauncherSettings { IconSize = 32, Theme = ThemeCatalog.ClassicId },
            new LocalSettings { VoiceHotkey = "Ctrl+Alt+V" });
        viewModel.IconSize = 48; // typed for the bar before the Sync window opened
        viewModel.VoiceHotkey = "Ctrl+Alt+M"; // this PC's own
        Assert.False(viewModel.IsReplaced);

        var loaded = new LauncherSettings
        {
            IconSize = 64,
            Theme = ThemeCatalog.CustomId,
            LockGrid = true,
            Opacity = 80,
            PointerAnchor = new PointerAnchor(10, 90),
            BackgroundImage = new BackgroundImage { File = new string('a', 32) + ".png" },
        };
        viewModel.ReplaceBar(loaded);

        Assert.True(viewModel.IsReplaced);
        Assert.Equal(64, viewModel.IconSize);
        Assert.True(viewModel.IsCustomTheme);
        Assert.Equal(new PointerAnchor(10, 90), viewModel.PointerAnchor);
        Assert.Equal("Ctrl+Alt+M", viewModel.VoiceHotkey);
        var saved = viewModel.ToSettings();
        Assert.Equal((64, ThemeCatalog.CustomId, true, 80), (saved.IconSize, saved.Theme, saved.LockGrid, saved.Opacity));
        Assert.Equal(new string('a', 32) + ".png", saved.BackgroundImage?.File);
        Assert.Empty(saved.ChangesSince(viewModel.Original)); // OK now changes nothing of the loaded bar
        Assert.Equal("Ctrl+Alt+M", viewModel.ToLocalSettings().VoiceHotkey);
    }

    /// <summary>A bar as review 63 X1 asks: every optional setting absent, every one set, or stored as a hand edit has them.</summary>
    private static LauncherSettings Bar(string which)
    {
        var settings = which switch
        {
            "none" => new LauncherSettings(),
            "all" => new LauncherSettings
            {
                IconSize = 48,
                CellPadding = 12,
                ShowLabels = false,
                DoubleClickToLaunch = true,
                AlwaysOnTop = true,
                Theme = ThemeCatalog.CustomId,
                BackgroundColor = "#203040",
                HoverColor = "#112233",
                HoverStrength = 40,
                FocusColor = "#445566",
                BackgroundImage = new BackgroundImage { File = new string('b', 32) + ".jpg" },
                BarBackdrop = LauncherSettings.BackdropAcrylic,
                FluentDialogs = false,
                ChineseFont = LauncherSettings.ChineseFontSystem,
                ToggleHotkey = "Ctrl+Alt+D",
                ShowAtPointerHotkey = "Ctrl+Alt+P",
                HoldAtPointerHotkey = "Ctrl+Alt+H",
                PointerAnchor = new PointerAnchor(10, 90),
                WindowKeys = new Dictionary<string, string> { [nameof(WindowKeyAction.NewShortcut)] = "Ctrl+Shift+N", [nameof(WindowKeyAction.Find)] = string.Empty },
                Opacity = 80,
                UiFont = "Segoe UI",
                TextScale = 110,
                DialogFont = string.Empty,
                DialogTextScale = 100,
                CloseToTray = true,
                HideFromTaskbar = true,
                StartWithWindows = true,
                StartHidden = true,
                DockEdge = LauncherSettings.DockTop,
                AutoHide = true,
                Language = LauncherSettings.LanguageEnglish,
                LockGrid = true,
                BarSize = new BarSize(640, 220),
            },
            _ => new LauncherSettings
            {
                Theme = ThemeCatalog.CustomId,
                HoverColor = "#aabbcc", // lower case, and no strength of its own
                UiFont = "segoe ui", // as Windows lists it, but in other letters
                DialogFont = "SEGOE UI",
            },
        };
        settings.Normalize(); // as a bar is held once it is loaded
        return settings;
    }

    [Theory]
    [InlineData("none")]
    [InlineData("all")]
    [InlineData("by hand")]
    public void Save_without_a_change_changes_nothing_after_opening_and_after_a_load(string which)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var viewModel = new SettingsViewModel(Bar(which), new LocalSettings());
        Assert.Empty(viewModel.ToSettings().ChangesSince(viewModel.Original)); // right after the constructor

        viewModel.ReplaceBar(Bar(which));
        Assert.Empty(viewModel.ToSettings().ChangesSince(viewModel.Original)); // right after a load of the same

        var other = new SettingsViewModel(Bar(which == "all" ? "none" : "all"), new LocalSettings());
        other.ReplaceBar(Bar(which));
        Assert.Empty(other.ToSettings().ChangesSince(other.Original)); // right after a load of another bar
    }
}
