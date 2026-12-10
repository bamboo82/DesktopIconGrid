using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Sync;
using DesktopIconGrid.Core.Sync.Direct;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;
using DesktopIconGrid.ViewModels;
using DesktopIconGrid.Views;

namespace DesktopIconGrid.App.Tests;

/// <summary>
/// 0.20.0 plan 45 WP3: the Transfers window. It appears at once when a transfer begins (review 70 E4), without taking the
/// focus, at the lower right of the work area 12 units from its edges, and goes 3 s after the last row ended, so one
/// that ends within 100 ms is seen for its 3 s; a row says its way, its
/// name and how far, and its ✕ gives up that one alone; four rows in sight, then it scrolls; its own ✕ hides it while
/// the transfers go on; with the setting off nothing shows.
/// </summary>
[Collection(WpfWindowsCollection.Name)]
public sealed class TransfersTests(WpfThread wpf)
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private sealed class RecordingView : ITransfersView
    {
        public int Presented { get; private set; }

        public int Concealed { get; private set; }

        public IReadOnlyList<TransferRow> Last { get; private set; } = [];

        public void Present(IReadOnlyList<TransferRow> rows)
        {
            Presented++;
            Last = [.. rows];
        }

        public void Conceal() => Concealed++;

        public void CloseForGood()
        {
        }
    }

    /// <summary>Runs <paramref name="test"/> on the WPF thread with the clock at <c>T0 + seconds</c> as it sets it.</summary>
    private void WithClock(Action<Action<double>> test)
    {
        wpf.Invoke(() =>
        {
            var now = T0;
            var clock = Transfers.Clock;
            Transfers.Clock = () => now;
            try
            {
                test(seconds => now = T0.AddSeconds(seconds));
            }
            finally
            {
                Transfers.Clock = clock;
            }
        });
    }

    private static IEnumerable<T> Visuals<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found)
            {
                yield return found;
            }

            foreach (var below in Visuals<T>(child))
            {
                yield return below;
            }
        }
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    /// <summary>On the WPF thread: lets layout and what is queued run.</summary>
    private static void Settle(Window window)
    {
        window.UpdateLayout();
        var frame = new DispatcherFrame();
        window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
        window.UpdateLayout();
    }

    [Fact]
    public void The_window_appears_at_once_without_taking_the_focus_at_the_lower_right_and_goes_three_seconds_after_the_last_row()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        WithClock(at =>
        {
            TransfersWindow? window = null;
            var transfers = new Transfers(Dispatcher.CurrentDispatcher, t => window = new TransfersWindow(t));
            var focus = new Window { Width = 240, Height = 120, Title = "Working here", ShowActivated = true };
            try
            {
                focus.Show();
                focus.Activate();
                Settle(focus);
                var hadFocus = focus.IsActive;

                var key = transfers.BeginSending("laptop-id", "Laptop", "big.iso", false, 1, 1_000_000, () => { });
                Assert.NotNull(window); // at its start, 0 s (review 70 E4)
                at(2);
                transfers.Refresh();
                Assert.True(window!.IsVisible);
                Assert.True(window.Topmost);
                Assert.False(window.ShowInTaskbar);
                Assert.False(window.IsActive, "the Transfers window took the focus");
                if (hadFocus)
                {
                    Assert.True(focus.IsActive, "the window that had the focus lost it");
                }

                var handle = new WindowInteropHelper(window).Handle;
                Assert.NotEqual(handle, NativeMethods.GetForegroundWindow());
                Assert.NotEqual(0, NativeMethods.GetExStyle(handle) & NativeMethods.WS_EX_TOOLWINDOW); // not in Alt+Tab

                // At the lower right of the work area, 12 units from its edges.
                Settle(window);
                Assert.True(NativeMethods.GetWindowRect(handle, out var rect));
                var area = ScreenGeometry.AreaAt((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2)!.Value;
                var gap = TransfersWindow.Gap * area.Scale;
                Assert.InRange(area.WorkArea.Left + area.WorkArea.Width - rect.Right, gap - 1, gap + 1);
                Assert.InRange(area.WorkArea.Top + area.WorkArea.Height - rect.Bottom, gap - 1, gap + 1);
                Assert.InRange(window.ActualWidth, 359.5, 360.5);

                transfers.EndSending(key, FileSendOutcome.Sent);
                Assert.True(window.IsVisible);
                Assert.Equal(Strings.Transfers_Done, window.Shown.Single().Line.Split(" · ")[^1]);
                at(4.9);
                transfers.Refresh();
                Assert.True(window.IsVisible);
                at(5);
                transfers.Refresh();
                Assert.False(window.IsVisible); // 3 s after the last row ended
                Assert.False(transfers.IsPresented);

                // One that ends within 100 ms (a zip over the LAN, an empty folder) is seen for its 3 s, with how it ended.
                at(10);
                var quick = transfers.BeginSending("laptop-id", "Laptop", "a.zip", false, 1, 100, () => { });
                Assert.True(window.IsVisible);
                at(10.1);
                transfers.EndSending(quick, FileSendOutcome.Sent);
                Assert.True(window.IsVisible);
                Assert.Equal(Strings.Transfers_Done, window.Shown.Single().Line.Split(" · ")[^1]);
                Assert.False(window.IsActive, "the Transfers window took the focus");
                at(13.05);
                transfers.Refresh();
                Assert.True(window.IsVisible);
                at(13.1);
                transfers.Refresh();
                Assert.False(window.IsVisible);
            }
            finally
            {
                transfers.Dispose();
                focus.Close();
            }
        });
    }

    [Fact]
    public void Each_row_says_its_way_its_name_and_how_far_and_its_cross_gives_up_that_one_alone()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        WithClock(at =>
        {
            TransfersWindow? window = null;
            var transfers = new Transfers(Dispatcher.CurrentDispatcher, t => window = new TransfersWindow(t));
            var cancelledHere = new List<string>();
            var cancelledThere = new List<string>();
            var before = Thread.CurrentThread.CurrentUICulture;
            Thread.CurrentThread.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            try
            {
                var sending = transfers.BeginSending("laptop-id", "Laptop", "photo.jpg", false, 1, 1000, () => cancelledHere.Add("photo.jpg"));
                var transfer = new string('a', 32);
                transfers.Board.Take("desk-id", "Desk", new Arriving(transfer, "Trip", true, 340, 0, 1000, 0, ArrivingState.Running, 1), Clock(), cancelledThere.Add);
                at(2);
                transfers.Sending(sending, 420, 0);
                transfers.Board.Take("desk-id", "Desk", new Arriving(transfer, "Trip", true, 340, 12, 1000, 420, ArrivingState.Running, 2), Clock());
                transfers.Refresh();
                Settle(window!);

                var rows = window!.Shown;
                Assert.Equal(["photo.jpg", "Trip"], rows.Select(row => row.Name));
                Assert.Equal(["", ""], rows.Select(row => row.Glyph)); // ↑ sending, ↓ receiving
                Assert.Equal("To Laptop · 42 %", rows[0].Line.Split(" · ").Take(2).Aggregate((a, b) => a + " · " + b));
                Assert.StartsWith("From Desk · 12 / 340 · 42 %", rows[1].Line, StringComparison.Ordinal);

                var crosses = Visuals<Button>(window).Where(button => button.Tag is string).ToList();
                Assert.Equal(2, crosses.Count);
                Assert.All(crosses, cross => Assert.Equal(Strings.Transfers_Cancel, cross.ToolTip));
                Click(crosses.Single(cross => (string)cross.Tag == sending));
                Assert.Equal(["photo.jpg"], cancelledHere);
                Assert.Empty(cancelledThere);

                Click(crosses.Single(cross => (string)cross.Tag != sending));
                Assert.Equal([transfer], cancelledThere); // that transfer by its id, as CancelIncoming(transfer) takes it

                // An ended row has no ✕ and says how it ended.
                transfers.EndSending(sending, FileSendOutcome.Cancelled);
                Settle(window);
                Assert.Equal("To Laptop · Cancelled", window.Shown[0].Line);
                Assert.False(window.Shown[0].IsRunning);
                Assert.Single(Visuals<Button>(window), button => button.Tag is string && button.IsVisible);
            }
            finally
            {
                Thread.CurrentThread.CurrentUICulture = before;
                transfers.Dispose();
            }

            DateTimeOffset Clock() => Transfers.Clock();
        });
    }

    /// <summary>
    /// Review 68 C2: the line has a faint track across the row (the text colour at 0.2) with the accent over it as far as
    /// the row went; a row that failed or was cancelled shows the track alone, one done the accent across.
    /// </summary>
    [Fact]
    public void The_line_has_a_track_across_the_row_and_a_stopped_row_shows_the_track_alone()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        WithClock(at =>
        {
            TransfersWindow? window = null;
            var transfers = new Transfers(Dispatcher.CurrentDispatcher, t => window = new TransfersWindow(t));
            try
            {
                var running = transfers.BeginSending("laptop-id", "Laptop", "running.bin", false, 1, 1000, () => { });
                var failed = transfers.BeginSending("laptop-id", "Laptop", "failed.bin", false, 1, 1000, () => { });
                var cancelled = transfers.BeginSending("laptop-id", "Laptop", "cancelled.bin", false, 1, 1000, () => { });
                var done = transfers.BeginSending("laptop-id", "Laptop", "done.bin", false, 1, 1000, () => { });
                at(2);
                foreach (var key in new[] { running, failed, cancelled, done })
                {
                    transfers.Sending(key, 600, 0);
                }

                transfers.EndSending(failed, FileSendOutcome.Failed);
                transfers.EndSending(cancelled, FileSendOutcome.Cancelled);
                transfers.Sending(done, 1000, 1);
                transfers.EndSending(done, FileSendOutcome.Sent);
                transfers.Refresh();
                Settle(window!);

                Assert.Equal(["running.bin", "failed.bin", "cancelled.bin", "done.bin"], window!.Shown.Select(row => row.Name));
                var text = (Brush)window.FindResource(DialogColors.ForegroundKey);
                var accent = (Brush)window.FindResource(DialogColors.AccentKey);
                var lines = Enumerable.Range(0, 4).Select(i => LineOf(window.RowList.ItemContainerGenerator.ContainerFromIndex(i))).ToList();
                foreach (var (line, track, _) in lines)
                {
                    Assert.True(line.ActualWidth > 200, $"the line is {line.ActualWidth} wide");
                    Assert.Equal(2, line.ActualHeight, 3);
                    Assert.True(track.IsVisible);
                    Assert.Equal(line.ActualWidth, track.ActualWidth, tolerance: 1.0); // across the row, whatever the row did
                    Assert.Same(text, track.Fill);
                    Assert.Equal(0.2, track.Opacity, 3);
                }

                var (runningLine, _, runningPart) = lines[0];
                Assert.True(runningPart.IsVisible);
                Assert.Same(accent, runningPart.Fill);
                Assert.Equal(runningLine.ActualWidth * 0.6, runningPart.ActualWidth, tolerance: 1.0); // ±1: layout rounds to whole pixels
                Assert.False(lines[1].Done.IsVisible); // failed at 60 %: the track alone
                Assert.False(lines[2].Done.IsVisible); // cancelled at 60 %: the track alone
                Assert.True(lines[3].Done.IsVisible);
                Assert.Equal(lines[3].Line.ActualWidth, lines[3].Done.ActualWidth, tolerance: 1.0); // done: the accent across
            }
            finally
            {
                transfers.Dispose();
            }
        });

        static (FrameworkElement Line, System.Windows.Shapes.Rectangle Track, System.Windows.Shapes.Rectangle Done) LineOf(DependencyObject row)
        {
            var named = Visuals<FrameworkElement>(row).ToList();
            return (named.Single(element => element.Name == "ProgressLine"),
                (System.Windows.Shapes.Rectangle)named.Single(element => element.Name == "ProgressTrack"),
                (System.Windows.Shapes.Rectangle)named.Single(element => element.Name == "ProgressDone"));
        }
    }

    [Fact]
    public void The_window_reads_in_the_dialogs_colours_whatever_the_bars_theme()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // Review 70 E5: the owner's custom theme (a beige background under near-white text, made for the bar over its
        // picture) left the window almost unreadable. Text, glyph and second line at 4.5:1 or more, the progress part at 3:1.
        var owners = ThemeCatalog.CreateCustom("#E4DFD3") with { Foreground = "#FFFFFF" };
        WithClock(at =>
        {
            foreach (var palette in ThemeCatalog.Builtin.Append(owners))
            {
                TransfersWindow? window = null;
                var transfers = new Transfers(Dispatcher.CurrentDispatcher, t =>
                {
                    window = new TransfersWindow(t);
                    ThemeManager.Apply(palette, window.Resources); // the bar's theme, as near as can be: it changes nothing
                    return window;
                });
                try
                {
                    var key = transfers.BeginSending("laptop-id", "Laptop", "a.bin", false, 1, 1000, () => { });
                    transfers.Sending(key, 500, 0);
                    Settle(window!);
                    var what = $"under {palette.Name} ({palette.Background} / {palette.Foreground})";
                    var background = Solid(window!.Background);
                    Assert.Equal(DialogColors.Current().Background, background);
                    var named = Visuals<FrameworkElement>(window.RowList.ItemContainerGenerator.ContainerFromIndex(0)).ToList();
                    TextBlock Text(string name) => (TextBlock)named.Single(element => element.Name == name);
                    foreach (var (part, brush) in new (string, Brush)[]
                    {
                        ("the title", window.TitleText.Foreground),
                        ("the window's ✕", window.HideButton.Foreground),
                        ("the glyph", Text("RowGlyph").Foreground),
                        ("the name", Text("RowName").Foreground),
                        ("the second line", Text("RowLine").Foreground),
                    })
                    {
                        var contrast = DialogColors.Contrast(Solid(brush), background);
                        Assert.True(contrast >= DialogColors.TextContrast, $"{part} {what}: {contrast:0.00}:1");
                    }

                    Assert.Equal(1.0, Text("RowLine").Opacity); // the hint strength is in its colour, not an opacity
                    var done = (System.Windows.Shapes.Rectangle)named.Single(element => element.Name == "ProgressDone");
                    var part3 = DialogColors.Contrast(Solid(done.Fill), background);
                    Assert.True(part3 >= DialogColors.PartContrast, $"the progress part {what}: {part3:0.00}:1");
                    Assert.Equal(Solid((Brush)window.FindResource(DialogColors.BorderKey)), Solid(window.Frame.BorderBrush));
                }
                finally
                {
                    transfers.Dispose();
                }
            }
        });

        static Color Solid(Brush brush) => Assert.IsType<SolidColorBrush>(brush).Color;
    }

    [Fact]
    public void The_folder_stack_reads_in_the_dialogs_colours_too()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // Review 70 E5: the folder stack stood on the bar's colours as the Transfers window did; the same fix.
        var folder = Directory.CreateTempSubdirectory("dig-stack-").FullName;
        wpf.Invoke(() =>
        {
            var stack = new StackWindow("Downloads", folder, newestFirst: true, new NoIcons());
            var closed = false;
            stack.Closed += (_, _) => closed = true; // it closes itself when it loses the focus
            try
            {
                ThemeManager.Apply(ThemeCatalog.CreateCustom("#E4DFD3") with { Foreground = "#FFFFFF" }, stack.Resources);
                stack.Show();
                Settle(stack);
                var background = Assert.IsType<SolidColorBrush>(stack.Background).Color;
                Assert.Equal(DialogColors.Current().Background, background);
                foreach (var text in new[] { stack.Caption, stack.Empty, stack.More })
                {
                    var contrast = DialogColors.Contrast(Assert.IsType<SolidColorBrush>(text.Foreground).Color, background);
                    Assert.True(contrast >= DialogColors.TextContrast, $"{text.Name}: {contrast:0.00}:1");
                    Assert.Equal(1.0, text.Opacity);
                }
            }
            finally
            {
                if (!closed)
                {
                    stack.Close();
                }
            }
        });
        Directory.Delete(folder, recursive: true);
    }

    [Theory]
    [InlineData(false, true, false, "#FFFFFF", "#000000", "#0078D4", "#FFFFFF", "#005FB8", "#99EBFF")] // Windows 11, light
    [InlineData(false, true, true, "#FFFFFF", "#000000", "#0078D4", "#FFFFFF", "#005FB8", "#99EBFF")] // Windows 11, dark
    [InlineData(false, true, false, "#FFFFFF", "#000000", "#0078D4", "#FFFFFF", "#FFE45C", "#FFF3B0")] // a pale accent: the text colour
    [InlineData(false, true, true, "#FFFFFF", "#000000", "#0078D4", "#FFFFFF", "#005FB8", "#1A1A40")] // a dark accent on dark: the text colour
    [InlineData(false, false, false, "#FFFFFF", "#000000", "#0078D7", "#FFFFFF", "#005FB8", "#99EBFF")] // the classic look
    [InlineData(true, true, false, "#000000", "#FFFFFF", "#1AEBFF", "#000000", "#005FB8", "#99EBFF")] // High Contrast black
    [InlineData(true, true, false, "#FFFFFF", "#000000", "#37006E", "#FFFFFF", "#005FB8", "#99EBFF")] // High Contrast white
    [InlineData(true, false, false, "#202020", "#FFFF00", "#202020", "#FFFF00", "#005FB8", "#99EBFF")] // High Contrast, highlight = window
    public void The_dialogs_colours_are_readable_in_every_look(bool highContrast, bool fluent, bool dark, string window, string text, string highlight, string highlightText, string accentDark1, string accentLight2)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);
        var colours = DialogColors.For(highContrast, fluent, dark, new SystemPalette(C(window), C(text), C(highlight), C(highlightText), C(accentDark1), C(accentLight2)));
        Assert.True(DialogColors.Contrast(colours.Foreground, colours.Background) >= DialogColors.TextContrast);
        Assert.True(DialogColors.Contrast(colours.Hint, colours.Background) >= DialogColors.TextContrast);
        Assert.True(DialogColors.Contrast(colours.Accent, colours.Background) >= DialogColors.PartContrast);
        Assert.True(DialogColors.Contrast(colours.HoverForeground, colours.Hover) >= DialogColors.TextContrast);
        Assert.True(DialogColors.Contrast(colours.HoverForeground, colours.Pressed) >= DialogColors.TextContrast); // pressed is under the pointer
        Assert.True(DialogColors.Contrast(colours.Focus, colours.Background) >= DialogColors.PartContrast);
        if (highContrast)
        {
            Assert.Equal((C(window), C(text), C(text)), (colours.Background, colours.Foreground, colours.Hint)); // the system's own
        }
        else if (fluent)
        {
            Assert.Equal(dark, DialogColors.Contrast(colours.Background, Colors.Black) < DialogColors.Contrast(colours.Background, Colors.White));
        }
    }

    [Fact]
    public void Five_rows_show_four_in_sight_and_scroll()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        WithClock(at =>
        {
            TransfersWindow? window = null;
            var transfers = new Transfers(Dispatcher.CurrentDispatcher, t => window = new TransfersWindow(t));
            try
            {
                for (var i = 1; i <= 5; i++)
                {
                    transfers.BeginSending("laptop-id", "Laptop", $"file {i}.bin", false, 1, 1000, () => { });
                }

                at(2);
                transfers.Refresh();
                Settle(window!);
                var scroll = window!.RowsScroll;
                var first = (FrameworkElement)window.RowList.ItemContainerGenerator.ContainerFromIndex(0);
                Assert.Equal(first.ActualHeight * TransfersWindow.RowsInSight, scroll.MaxHeight, 1);
                Assert.True(scroll.ExtentHeight > scroll.ViewportHeight + 1, "five rows do not scroll");
                Assert.InRange(scroll.ViewportHeight, (first.ActualHeight * 4) - 1, (first.ActualHeight * 4) + 1);
            }
            finally
            {
                transfers.Dispose();
            }
        });
    }

    [Fact]
    public void Its_cross_hides_it_while_the_transfers_go_on_and_the_setting_off_shows_nothing()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        WithClock(at =>
        {
            TransfersWindow? window = null;
            var transfers = new Transfers(Dispatcher.CurrentDispatcher, t => window = new TransfersWindow(t));
            try
            {
                var a = transfers.BeginSending("laptop-id", "Laptop", "a.iso", false, 1, 1000, () => { });
                at(2);
                transfers.Refresh();
                Assert.True(window!.IsVisible);

                Click(window.HideButton);
                Assert.False(window.IsVisible);
                transfers.Sending(a, 500, 0);
                var b = transfers.BeginSending("laptop-id", "Laptop", "b.iso", false, 1, 1000, () => { }); // a batch's next file
                at(5);
                transfers.Refresh();
                Assert.False(window.IsVisible);
                Assert.Equal(500, transfers.Board.Rows[0].Bytes); // it went on

                // Alt+F4 hides it the same way; it is closed only with the program.
                transfers.EndSending(a, FileSendOutcome.Sent);
                transfers.EndSending(b, FileSendOutcome.Sent);
                at(9);
                transfers.Refresh();
                Assert.Empty(transfers.Board.Rows);
                transfers.BeginSending("laptop-id", "Laptop", "c.iso", false, 1, 1000, () => { });
                at(11);
                transfers.Refresh();
                Assert.True(window.IsVisible); // every row went: the next shows again
                window.Close();
                Assert.False(window.IsVisible);
                Assert.True(transfers.Board.IsDismissed);
            }
            finally
            {
                transfers.Dispose();
            }

            var view = new RecordingView();
            var off = new Transfers(Dispatcher.CurrentDispatcher, _ => view) { Show = false };
            try
            {
                at(20);
                var key = off.BeginSending("laptop-id", "Laptop", "d.iso", false, 1, 1000, () => { });
                at(25);
                off.Refresh();
                Assert.Equal(0, view.Presented);

                off.Show = true; // turned on again while one goes: it shows
                Assert.Equal(1, view.Presented);
                off.Show = false; // and off while it shows: it goes
                Assert.Equal(1, view.Concealed);
                off.EndSending(key, FileSendOutcome.Sent);
            }
            finally
            {
                off.Dispose();
            }
        });
    }

    [Theory]
    [InlineData("en-US", "To Laptop · 12 / 340 · 42 % · 5 MB/s · about 2 min left", "From Desk · Failed")]
    [InlineData("zh-Hant", "傳送到 Laptop · 12 / 340 · 42 % · 5 MB/秒 · 約剩 2 分鐘", "來自 Desk · 失敗")]
    [InlineData("zh-Hans", "发送到 Laptop · 12 / 340 · 42 % · 5 MB/秒 · 约剩 2 分钟", "来自 Desk · 失败")]
    public void A_rows_line_in_each_language_says_the_measured_rate_and_the_time_left_at_it(string language, string running, string failed)
    {
        var before = Thread.CurrentThread.CurrentUICulture;
        var beforeFormat = Thread.CurrentThread.CurrentCulture;
        Thread.CurrentThread.CurrentUICulture = CultureInfo.GetCultureInfo(language);
        Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
        try
        {
            var board = new TransferBoard();
            const long mb = 1024 * 1024;
            var row = board.Begin("f", TransferDirection.Sending, "Trip", "Laptop", true, 340, 1000 * mb, T0, null);
            board.Progress("f", 410 * mb, 10, T0.AddSeconds(80));
            board.Progress("f", 420 * mb, 12, T0.AddSeconds(82)); // 5 MB a second over the last two
            Assert.Equal(running, Transfers.LineOf(row));

            var arriving = new string('b', 32);
            board.Take("desk-id", "Desk", new Arriving(arriving, "x.bin", false, 1, 0, 10, 0, ArrivingState.Failed, 1), T0);
            Assert.Equal(failed, Transfers.LineOf(board.Rows.Single(r => r.Direction == TransferDirection.Receiving)));
        }
        finally
        {
            Thread.CurrentThread.CurrentUICulture = before;
            Thread.CurrentThread.CurrentCulture = beforeFormat;
        }
    }

    [Fact]
    public void The_setting_is_this_PCs_on_by_default_and_Settings_keeps_it()
    {
        Assert.True(new SyncSettings().ShowTransfers);
        var viewModel = new SettingsViewModel(new LauncherSettings());
        viewModel.UseThisPc(new ThisPcSettings("Study", false, null, @"C:\Users\Bo\Downloads", @"C:\Data", null, SyncSetup.Folder, ShowTransfers: false));
        Assert.False(viewModel.ShowTransfers);
        Assert.False(viewModel.ToThisPc()!.ShowTransfers);

        viewModel.ShowTransfers = true;
        Assert.True(viewModel.ToThisPc()!.ShowTransfers);
        Assert.True(new ThisPcChoice("Study", false, null).ShowTransfers); // what Save kept before it existed: on
    }

    [Theory]
    [InlineData(0.2, "5 s")]
    [InlineData(6, "10 s")]
    [InlineData(59, "60 s")]
    [InlineData(61, "2 min")]
    [InlineData(3540, "59 min")]
    [InlineData(3599, "1 h 0 min")]
    [InlineData(3600, "1 h 0 min")]
    [InlineData(3901, "1 h 6 min")]
    public void The_time_left_is_rounded_up(double seconds, string said)
    {
        var before = Thread.CurrentThread.CurrentUICulture;
        Thread.CurrentThread.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
        try
        {
            Assert.Equal(said, Transfers.Duration(TimeSpan.FromSeconds(seconds)));
        }
        finally
        {
            Thread.CurrentThread.CurrentUICulture = before;
        }
    }
}
