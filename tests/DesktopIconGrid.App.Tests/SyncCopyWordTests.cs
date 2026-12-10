using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Views;
using Xunit.Abstractions;

namespace DesktopIconGrid.App.Tests;

/// <summary>
/// 0.19.0 plan 50: in Chinese a sync copy is a 設定備份 / 设置备份 (two characters longer than 副本). The fit itself is
/// asserted by <c>DialogFitTests</c> (every place, every expander open, 100 % and 150 %); this one writes, for the review
/// notes, how many lines each of the Sync window's texts with the word takes, and keeps the two headings on one line.
/// </summary>
[Collection(WpfWindowsCollection.Name)]
public sealed class SyncCopyWordTests(WpfThread wpf, ITestOutputHelper output)
{
    [Theory]
    [InlineData("zh-Hant", "設定備份", 1.0)]
    [InlineData("zh-Hant", "設定備份", 1.5)]
    [InlineData("zh-Hans", "设置备份", 1.0)]
    [InlineData("zh-Hans", "设置备份", 1.5)]
    public void The_Sync_windows_lines_with_the_word_are_measured_and_its_headings_stay_on_one_line(string language, string word, double scale)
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
            var folder = System.IO.Directory.CreateTempSubdirectory("dig-copy-word-").FullName;
            try
            {
                Assert.DoesNotContain("副本", Strings.Sync_Copies + Strings.Sync_Storage + Strings.Sync_NoCopies + Strings.Sync_NotLinked);
                foreach (var state in SyncWindowStates.All)
                {
                    var dialog = SyncWindowStates.Make(state, folder);
                    var window = new SyncWindow { DataContext = dialog.ViewModel };
                    try
                    {
                        window.Show();
                        SyncWindowStates.Settle(window);
                        foreach (var expander in Visuals(window).OfType<Expander>().Where(expander => expander.IsVisible).ToList())
                        {
                            expander.IsExpanded = true;
                        }

                        SyncWindowStates.Settle(window);
                        var root = (FrameworkElement)window.Content;
                        foreach (var text in Visuals(window).OfType<TextBlock>().Where(block => block.IsVisible && block.Text.Contains(word, StringComparison.Ordinal)))
                        {
                            var lines = Lines(text);
                            var right = text.TranslatePoint(new Point(text.ActualWidth, 0), root).X;
                            output.WriteLine($"{language} {scale:P0} [{state}] {lines} line(s), {text.ActualWidth:0} of {root.ActualWidth:0} wide, ends at {right:0}: {text.Text.ReplaceLineEndings(" ")}");
                            if (text.Text == Strings.Sync_Copies || text.Text == Strings.Sync_Storage)
                            {
                                Assert.True(lines == 1, $"{language} at {scale:P0}, {state}: the heading \"{text.Text}\" takes {lines} lines");
                            }
                        }
                    }
                    finally
                    {
                        window.Close();
                    }
                }
            }
            finally
            {
                Services.UiFonts.Configure(null);
                Thread.CurrentThread.CurrentUICulture = before;
                System.IO.Directory.Delete(folder, recursive: true);
            }
        });
    }

    /// <summary>The lines <paramref name="text"/> takes: its height over the height of one line of the same font.</summary>
    private static int Lines(TextBlock text)
    {
        var one = new TextBlock
        {
            Text = text.Text.Length > 0 ? text.Text[..1] : "X",
            FontFamily = text.FontFamily,
            FontSize = text.FontSize,
            FontWeight = text.FontWeight,
            FontStyle = text.FontStyle,
            LineHeight = text.LineHeight,
            LineStackingStrategy = text.LineStackingStrategy,
        };
        one.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var height = text.ActualHeight - text.Padding.Top - text.Padding.Bottom;
        return one.DesiredSize.Height <= 0 ? 0 : Math.Max(1, (int)Math.Round(height / one.DesiredSize.Height));
    }

    private static IEnumerable<DependencyObject> Visuals(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var deeper in Visuals(child))
            {
                yield return deeper;
            }
        }
    }
}
