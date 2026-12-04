using System.Windows.Controls;
using System.Windows.Threading;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.ViewModels;
using DesktopIconGrid.Views;
using Xunit.Abstractions;

namespace DesktopIconGrid.App.Tests;

/// <summary>
/// 0.17.1 plan 43 WP1: the tab 傳送到電腦/同步 with the six others on one line. The fit itself is asserted by
/// <c>DialogFitTests</c>; this one writes the measured widths to the test output for the review notes.
/// </summary>
[Collection(WpfWindowsCollection.Name)]
public sealed class SettingsTabWidthsTests(WpfThread wpf, ITestOutputHelper output)
{
    [Theory]
    [InlineData("en-US", 1.0)]
    [InlineData("en-US", 1.5)]
    [InlineData("zh-Hant", 1.0)]
    [InlineData("zh-Hant", 1.5)]
    [InlineData("zh-Hans", 1.0)]
    [InlineData("zh-Hans", 1.5)]
    public void The_seven_tabs_widths_are_measured(string language, double scale)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        wpf.Invoke(() =>
        {
            var before = Thread.CurrentThread.CurrentUICulture;
            Thread.CurrentThread.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo(language);
            Services.UiFonts.Configure(null, null, scale);
            var window = new SettingsWindow { DataContext = new SettingsViewModel(new LauncherSettings()) };
            try
            {
                window.Show();
                for (var i = 0; i < 3; i++)
                {
                    window.UpdateLayout();
                    var frame = new DispatcherFrame();
                    window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => frame.Continue = false);
                    Dispatcher.PushFrame(frame);
                }

                var tabs = window.Tabs.Items.Cast<TabItem>().ToList();
                var last = tabs[^1];
                var used = last.TranslatePoint(new System.Windows.Point(last.ActualWidth, 0), window.Tabs).X;
                output.WriteLine($"{language} at {scale:P0}: the tabs end at {used:F1} of {window.Tabs.ActualWidth:F1} ({window.Tabs.ActualWidth - used:F1} free); "
                    + string.Join(", ", tabs.Select(tab => $"{tab.Header} {tab.ActualWidth:F1}")));
                Assert.True(used <= window.Tabs.ActualWidth + 0.5);
            }
            finally
            {
                window.Close();
                Services.UiFonts.Configure(null);
                Thread.CurrentThread.CurrentUICulture = before;
            }
        });
    }
}
