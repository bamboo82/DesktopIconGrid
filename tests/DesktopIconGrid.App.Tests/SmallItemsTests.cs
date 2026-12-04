using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Voice;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;
using DesktopIconGrid.ViewModels;
using DesktopIconGrid.Views;

namespace DesktopIconGrid.App.Tests;

/// <summary>0.17.1 (plan 42 WP4): the sync window's list of copies, the log window's rows, the voice window's choices.</summary>
[Collection(WpfWindowsCollection.Name)]
public sealed class SmallItemsTests(WpfThread wpf)
{
    [Theory]
    [InlineData("zh-Hant", 1.0, true)]
    [InlineData("zh-Hant", 1.5, true)]
    [InlineData("en-US", 1.0, true)]
    [InlineData("en-US", 1.5, true)]
    [InlineData("zh-Hans", 1.0, true)]
    [InlineData("zh-Hant", 1.0, false)]
    public void The_list_of_copies_shows_four_rows_and_no_horizontal_scroll_bar(string language, double scale, bool fluent)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        wpf.Invoke(() =>
        {
            var before = Thread.CurrentThread.CurrentUICulture;
            var wasFluent = DialogTheme.UseFluent;
            Thread.CurrentThread.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo(language);
            DialogTheme.Configure(fluent);
            UiFonts.Configure(null, null, scale);
            var folder = Directory.CreateTempSubdirectory("dig-sync-rows-").FullName;
            var viewModel = SyncWindowStates.Make(SyncWindowStates.Folder, folder).ViewModel;
            var window = new SyncWindow { DataContext = viewModel };
            try
            {
                window.Show();
                SyncWindowStates.Settle(window);
                var what = $"{language} at {scale:P0}, {(fluent ? "Windows 11" : "classic")} look";
                var heights = new List<double>();
                foreach (var count in new[] { 2, 6 })
                {
                    while (viewModel.Profiles.Count < count)
                    {
                        viewModel.NewProfileName = $"Copy {viewModel.Profiles.Count + 1}";
                        var save = viewModel.SaveAsAsync();
                        SyncWindowStates.Settle(window, () => save.IsCompleted && !viewModel.IsBusy);
                    }

                    SyncWindowStates.Settle(window);
                    var list = window.CopiesList;
                    var scroller = First<ScrollViewer>(list)!;
                    var rowsArea = (ScrollContentPresenter)scroller.Template.FindName("PART_ScrollContentPresenter", scroller);
                    Assert.NotEqual(Visibility.Visible, scroller.ComputedHorizontalScrollBarVisibility);
                    var columns = ((GridView)list.View).Columns;
                    Assert.True(columns.Sum(c => c.ActualWidth) <= rowsArea.ActualWidth + 0.5,
                        $"{what}, {count} copies: the columns take {columns.Sum(c => c.ActualWidth)} of {rowsArea.ActualWidth}");
                    Assert.True(columns[0].ActualWidth > columns[1].ActualWidth, $"{what}: 名稱 is {columns[0].ActualWidth} wide");

                    // Rows wholly in view: four of six, both of two; the list as high either way.
                    var whole = Enumerable.Range(0, list.Items.Count)
                        .Select(i => list.ItemContainerGenerator.ContainerFromIndex(i) as ListViewItem)
                        .Count(row => row is { IsVisible: true } && Inside(row, rowsArea));
                    Assert.Equal(Math.Min(count, SyncWindow.CopiesShown), whole);
                    if (count > SyncWindow.CopiesShown)
                    {
                        Assert.Equal(Visibility.Visible, scroller.ComputedVerticalScrollBarVisibility);
                        var fifth = (ListViewItem)list.ItemContainerGenerator.ContainerFromIndex(SyncWindow.CopiesShown);
                        Assert.False(Inside(fifth, rowsArea), $"{what}: a fifth row is wholly in view");
                    }

                    heights.Add(list.ActualHeight);
                }

                Assert.True(Math.Abs(heights[0] - heights[1]) < 1, $"{what}: the list is {heights[0]}, then {heights[1]} high");
            }
            finally
            {
                window.Close();
                UiFonts.Configure(null);
                DialogTheme.Configure(wasFluent);
                Thread.CurrentThread.CurrentUICulture = before;
                Directory.Delete(folder, recursive: true);
            }
        });
    }

    [Fact]
    public void The_log_windows_rows_are_the_looks_own_with_the_levels_colours()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        wpf.Invoke(() =>
        {
            var wasFluent = DialogTheme.UseFluent;
            DialogTheme.Configure(true);
            var log = new AppLog();
            log.Info("Sync", "Saved");
            log.Error("Sync", "Could not save");
            var window = new AppLogWindow { DataContext = new AppLogViewModel(log, Dispatcher.CurrentDispatcher) };
            try
            {
                window.Show();
                Settle(window);
                var look = Assert.IsType<Style>(window.Entries.TryFindResource(GridView.GridViewItemContainerStyleKey));
                var template = look.Setters.OfType<Setter>().Single(s => s.Property == Control.TemplateProperty).Value;
                var rows = Enumerable.Range(0, window.Entries.Items.Count)
                    .Select(i => Assert.IsType<ListViewItem>(window.Entries.ItemContainerGenerator.ContainerFromIndex(i)))
                    .ToList();
                Assert.Equal(2, rows.Count);
                Assert.All(rows, row => Assert.Same(template, row.Template));
                var error = rows.Single(row => ((LogEntryViewModel)row.DataContext).IsError);
                Assert.Same(window.FindResource(DialogTheme.ErrorBrushKey), error.Foreground);
                Assert.Equal(FontWeights.SemiBold, error.FontWeight);
                Assert.Equal("Could not save", error.ToolTip);
            }
            finally
            {
                window.Close();
                DialogTheme.Configure(wasFluent);
            }
        });
    }

    [Fact]
    public void A_screen_reader_reads_each_voice_choice_by_its_label_and_kind()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        wpf.Invoke(() =>
        {
            var window = new VoiceWindow();
            try
            {
                var choices = new[]
                {
                    new VoiceChoiceView(new VoiceChoice(new VoiceTarget(VoiceTargetKind.Item, "Calculator"), "calculator", false), "Calculator", "Shortcut"),
                    new VoiceChoiceView(new VoiceChoice(new VoiceTarget(VoiceTargetKind.Item, "Calendar"), "calendar", true), "Calendar", "Special icon"),
                };
                _ = window.ChooseAsync(choices);
                Settle(window);
                var rows = UIElementAutomationPeer.CreatePeerForElement(window.Choices).GetChildren();
                Assert.Equal(["Calculator", "Calendar"], rows.Select(row => row.GetName()));
                Assert.Equal(["Shortcut", "Special icon"], rows.Select(row => row.GetHelpText()));
                var buttons = Visuals(window.Choices).OfType<Button>().ToList();
                Assert.Equal(rows.Select(row => row.GetName()), buttons.Select(AutomationProperties.GetName));
            }
            finally
            {
                window.CloseForGood();
            }
        });
    }

    private static bool Inside(FrameworkElement row, FrameworkElement area)
    {
        var top = row.TranslatePoint(default, area).Y;
        return top >= -0.5 && top + row.ActualHeight <= area.ActualHeight + 0.5;
    }

    private static void Settle(Window window)
    {
        for (var i = 0; i < 3; i++)
        {
            window.UpdateLayout();
            var frame = new DispatcherFrame();
            window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
        }

        window.UpdateLayout();
    }

    private static T? First<T>(DependencyObject root)
        where T : DependencyObject => Visuals(root).OfType<T>().FirstOrDefault();

    private static IEnumerable<DependencyObject> Visuals(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var below in Visuals(child))
            {
                yield return below;
            }
        }
    }
}
