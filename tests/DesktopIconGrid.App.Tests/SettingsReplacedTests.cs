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
}
