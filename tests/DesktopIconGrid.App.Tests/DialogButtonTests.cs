using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.SpecialIcons;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;
using DesktopIconGrid.ViewModels;
using DesktopIconGrid.Views;

namespace DesktopIconGrid.App.Tests;

/// <summary>The buttons of the dialogs (review 93): whole in every language and size, as pictures too.</summary>
[Collection(WpfWindowsCollection.Name)]
public sealed class DialogButtonTests(WpfThread wpf)
{
    public static TheoryData<string, double, bool> Looks()
    {
        var looks = new TheoryData<string, double, bool>();
        foreach (var language in new[] { "en-US", "zh-Hant", "zh-Hans" })
        {
            looks.Add(language, 1.0, true);
            looks.Add(language, 1.5, true);
            looks.Add(language, 1.0, false);
        }

        return looks;
    }

    [Theory]
    [MemberData(nameof(Looks))]
    public void The_buttons_of_four_dialogs_are_whole(string language, double scale, bool isFluent)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        wpf.Invoke(() =>
        {
            var before = Thread.CurrentThread.CurrentUICulture;
            var wasFluent = DialogTheme.UseFluent;
            Thread.CurrentThread.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            UiFonts.Configure(null, null, scale);
            DialogTheme.Configure(isFluent);
            try
            {
                foreach (var (name, make) in Dialogs())
                {
                    var window = make();
                    try
                    {
                        window.Show();
                        window.UpdateLayout();
                        PluginsWindowTests.Picture(window, $"Buttons-{name}-{language}-{scale * 100:0}{(isFluent ? "-fluent" : string.Empty)}");
                        PluginsWindowTests.ButtonsAreWhole(window, withScrolled: false);
                        HasTheLook(window, name, isFluent);
                    }
                    finally
                    {
                        window.Close();
                    }
                }
            }
            finally
            {
                UiFonts.Configure(null);
                DialogTheme.Configure(wasFluent);
                Thread.CurrentThread.CurrentUICulture = before;
            }
        });
    }

    private static void HasTheLook(Window window, string name, bool isFluent)
    {
        var plain = (Style)Application.Current.FindResource(DialogTheme.ButtonKey);
        List<Button> Buttons() => [.. PluginWorld.Descendants(window).OfType<Button>().Where(button => button.IsVisible && button.Style is { } style && style == window.TryFindResource(DialogTheme.ButtonKey))];
        var buttons = Buttons();
        Assert.True(buttons.Count >= 2, $"{name} has {buttons.Count}");
        if (!isFluent || SystemParameters.HighContrast)
        {
            Assert.All(buttons, button => Assert.Same(plain, button.Style));
            return;
        }

        Assert.All(buttons, button => Assert.NotNull(button.Style.BasedOn));
        var accent = window.TryFindResource("AccentButtonBackground");
        Assert.NotNull(accent);
        Assert.All(buttons, button => Assert.Equal(button.IsDefault, button.Background == accent));
        Assert.Single(buttons, button => button.IsDefault);

        // Nothing is larger, smaller or elsewhere than with the plain style.
        Rect[] Places() => [.. buttons.Select(button => button.TransformToAncestor(window).TransformBounds(new Rect(button.RenderSize)))];
        var (size, places) = (window.RenderSize, Places());
        window.Resources.Remove(DialogTheme.ButtonKey);
        window.UpdateLayout();
        Assert.All(buttons, button => Assert.Same(plain, button.Style));
        Assert.Equal(size, window.RenderSize);
        Assert.Equal(places, Places());
    }

    internal static IEnumerable<(string Name, Func<Window> Make)> Dialogs() =>
    [
        ("Settings", () => new SettingsWindow { DataContext = new SettingsViewModel(new LauncherSettings()) }),
        ("Properties", () => new ItemPropertiesWindow { DataContext = new ItemPropertiesViewModel(new ShortcutItem { Name = "Tool", Location = @"C:\Tools\tool.exe" }, isNew: false, new NoIcons()) }),
        ("Approval", () => new CommandApprovalWindow("Backup", new CommandTileSettings(@"C:\Tools\check.exe", null, null, 60, 30, CommandTileDisplay.Ring, 60, 85, CommandTileClick.Open, @"C:\Work"))),
        ("Question", () => new ChoiceWindow(Strings.App_Name, Strings.Plugins_StillApproved, [Strings.Data_RestartNow, Strings.Data_Later], defaultButton: 0, cancelButton: 1)),
    ];
}
