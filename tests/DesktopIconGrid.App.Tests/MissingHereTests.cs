using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopIconGrid.Core;
using DesktopIconGrid.Core.Launching;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;
using DesktopIconGrid.SpecialIcons;
using DesktopIconGrid.ViewModels;
using DesktopIconGrid.Views;

namespace DesktopIconGrid.App.Tests;

/// <summary>0.17.1 plan 43 WP2: a shortcut or folder stack missing on this PC is drawn grey, and when the bar looks.</summary>
[Collection(WpfWindowsCollection.Name)]
public sealed class MissingHereTests(WpfThread wpf) : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("dig-missing-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static readonly DateTimeOffset Start = new(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var deeper in Descendants(child))
            {
                yield return deeper;
            }
        }
    }

    /// <summary>How strongly <paramref name="element"/> is drawn: its opacity times its ancestors' up to the tile's button.</summary>
    private static double DrawnOpacity(DependencyObject element)
    {
        var opacity = 1.0;
        for (var node = element; node is not null and not Button; node = VisualTreeHelper.GetParent(node))
        {
            if (node is UIElement ui)
            {
                opacity *= ui.Opacity;
            }
        }

        return opacity;
    }

    /// <summary>A picture <paramref name="width"/> pixels wide, one high, of the given BGRA pixels repeated.</summary>
    private static BitmapSource Picture(int width, params byte[][] pixels)
    {
        var bytes = Enumerable.Range(0, width).SelectMany(i => pixels[i % pixels.Length]).ToArray();
        var bitmap = BitmapSource.Create(width, 1, 96, 96, PixelFormats.Bgra32, null, bytes, width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private static byte[] Rendered(ImageSource image, int width)
    {
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawImage(image, new Rect(0, 0, width, 1));
        }

        var target = new RenderTargetBitmap(width, 1, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        var pixels = new byte[width * 4];
        target.CopyPixels(pixels, width * 4, 0);
        return pixels;
    }

    [Fact]
    public void The_grey_picture_keeps_what_was_see_through_see_through()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        wpf.Invoke(() =>
        {
            // Clear, opaque red, half-clear green (BGRA).
            var original = Picture(3, [0, 0, 0, 0], [0, 0, 255, 255], [0, 255, 0, 128]);

            var grey = MissingLook.Grey(original);

            Assert.True(grey.IsFrozen); // made on the icon worker, drawn on the bar's thread
            var pixels = Rendered(grey, 3);
            Assert.Equal(0, pixels[3]); // still clear
            Assert.Equal(255, pixels[7]); // still opaque
            Assert.True(pixels[4] == pixels[5] && pixels[5] == pixels[6], $"red became {pixels[6]},{pixels[5]},{pixels[4]}");
            Assert.InRange(pixels[6], 1, 254); // a grey, neither black nor the red's full channel
            Assert.InRange(pixels[11], 120, 136); // half clear still
            Assert.True(pixels[8] == pixels[9] && pixels[9] == pixels[10], $"green became {pixels[10]},{pixels[9]},{pixels[8]}");

            var drawing = new DrawingImage(new GeometryDrawing(Brushes.Red, null, new RectangleGeometry(new Rect(0, 0, 4, 4))));
            Assert.Same(drawing, MissingLook.Grey(drawing)); // only a bitmap's pixels turn grey
        });
    }

    [Fact]
    public void A_missing_tile_draws_its_picture_grey_at_half_and_its_name_at_06_with_the_badge_at_full_strength()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var model = new LauncherModel();
        model.Settings.ShowLabels = true;
        model.Add(new ShortcutItem { Name = "Gone", Location = @"C:\Gone\gone.exe" });
        model.Add(new ShortcutItem { Name = "Here", Location = @"C:\Here\here.exe" });
        TestBar? bar = null;
        Window? window = null;
        ItemViewModel? gone = null;
        try
        {
            wpf.Invoke(() =>
            {
                bar = new TestBar(_directory, model, isMissing: shortcut => shortcut.Name == "Gone");
                window = new Window { Width = 400, Height = 200, Content = new IconGridControl { DataContext = bar.ViewModel.RootItems } };
                ThemeManager.Apply(ThemeCatalog.Classic, window.Resources);
                window.Show();
                gone = bar.ViewModel.RootItems.Items[0];
            });
            Wait(() => gone!.IsMissing); // the tile's own check as it loads its picture
            wpf.Invoke(() =>
            {
                gone!.BeginImageRequest(); // the test's picture, not the one the bar's lookup (none) brings
                gone.SetImage(Picture(16, [0, 0, 255, 255], [0, 0, 0, 0]));
            });
            Wait(() => gone!.GreyImage is not null);
            wpf.Invoke(() =>
            {
                window!.UpdateLayout();
                Assert.NotNull(gone!.GreyImage);
                Assert.Same(gone.GreyImage, gone.DrawnImage);
                var tile = Descendants(window).OfType<Button>().First(button => button.DataContext == gone);
                var picture = Descendants(tile).OfType<Image>().Single(image => image.Name == "TilePicture");
                Assert.Same(gone.GreyImage, picture.Source);
                Assert.Equal(ThemeManager.MissingPictureOpacity, DrawnOpacity(picture), 3);
                var badge = Descendants(tile).OfType<Border>().Single(border => Equals(border.ToolTip, Strings.Grid_Missing));
                Assert.True(badge.IsVisible);
                Assert.Equal(1.0, DrawnOpacity(badge), 3);
                var name = Descendants(tile).OfType<TextBlock>().First(text => text.Text == "Gone" && text.IsVisible);
                Assert.Equal(ThemeManager.MissingCaptionOpacity, DrawnOpacity(name), 3);

                // The one beside it is drawn as before.
                var here = Descendants(window).OfType<Button>().First(button => button.DataContext == bar!.ViewModel.RootItems.Items[1]);
                Assert.Equal(1.0, DrawnOpacity(Descendants(here).OfType<Image>().Single(image => image.Name == "TilePicture")), 3);
                Assert.Equal(1.0, DrawnOpacity(Descendants(here).OfType<TextBlock>().First(text => text.Text == "Here")), 3);

                // Type to find still wins: a tile that does not match fades whole, its badge with it.
                gone.IsSearchDimmed = true;
                window.UpdateLayout();
                Assert.Equal(0.3, DrawnOpacity(badge), 3);
                Assert.Equal(0.3 * ThemeManager.MissingPictureOpacity, DrawnOpacity(picture), 3);
                gone.IsSearchDimmed = false;

                // Found again: the own picture, at full strength, and the badge gone.
                gone.IsMissing = false;
                window.UpdateLayout();
                Assert.NotSame(gone.GreyImage, picture.Source);
                Assert.Equal(1.0, DrawnOpacity(picture), 3);
                Assert.False(badge.IsVisible);
            });
        }
        finally
        {
            wpf.Invoke(() =>
            {
                window?.Close();
                bar?.Dispose();
            });
        }
    }

    [Fact]
    public void A_missing_text_icon_is_drawn_in_the_hint_brush_and_High_Contrast_fades_no_text()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        wpf.Invoke(() =>
        {
            var host = new Border();
            ThemeManager.Apply(ThemeCatalog.Classic, host.Resources);
            var tile = new TextIconTile { Icon = new TextIcon("AB") { Background = "#2D4A6E" }, TileSize = 32 };
            host.Child = tile;
            host.Measure(new Size(64, 64));
            host.Arrange(new Rect(0, 0, 64, 64));
            var own = ((SolidColorBrush)tile.TileBorder.Background).Color;

            tile.Muted = true;
            Assert.Same(host.Resources[ThemeManager.MissingTextKey], tile.TextElement.Foreground);
            Assert.Same(host.Resources[ThemeManager.MissingTileKey], tile.TileBorder.Background);
            Assert.NotEqual(own, ((SolidColorBrush)tile.TileBorder.Background).Color);
            Assert.Equal(ThemeManager.MissingPictureOpacity, tile.Opacity, 3);

            tile.Muted = false;
            Assert.Equal(own, ((SolidColorBrush)tile.TileBorder.Background).Color);
            Assert.Equal(1.0, tile.Opacity, 3);

            var highContrast = new ResourceDictionary();
            ThemeManager.Apply(ThemeManager.HighContrast(), highContrast);
            Assert.Equal(1.0, (double)highContrast[ThemeManager.MissingCaptionOpacityKey]);
            Assert.Equal(1.0, (double)highContrast[ThemeManager.MissingTextOpacityKey]);
            Assert.Equal(SystemColors.GrayTextColor, ((SolidColorBrush)highContrast[ThemeManager.MissingCaptionKey]).Color);
            Assert.Equal(SystemColors.GrayTextColor, ((SolidColorBrush)highContrast[ThemeManager.MissingTextKey]).Color);
        });
    }

    [Fact]
    public void A_layout_that_arrives_marks_a_missing_shortcut_without_a_click_and_a_recheck_clears_it()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var present = new HashSet<string>(StringComparer.Ordinal) { "Here" };
        TestBar? bar = null;
        try
        {
            wpf.Invoke(() =>
            {
                var model = new LauncherModel();
                model.Add(new ShortcutItem { Name = "Here", Location = @"C:\Here\here.exe" });
                bar = new TestBar(_directory, model, isMissing: shortcut => !present.Contains(shortcut.Name));
                var layout = bar.ViewModel.ExportLayout();
                layout.Items.Add(new ShortcutItem { Name = "Gone", Location = @"C:\Gone\gone.exe" });
                layout.Items.Add(new DesktopIconGrid.Core.Models.GroupItem { Name = "Tools", Items = [new ShortcutItem { Name = "Inside", Location = @"C:\Gone\inside.exe" }] });
                bar.ViewModel.ReplaceLayout(layout); // as a sync load, a restore or a start-up load brings it
            });
            Wait(() => bar!.ViewModel.RootItems.Items.Any(item => item.Name == "Gone" && item.IsMissing));
            wpf.Invoke(() =>
            {
                var items = bar!.ViewModel.RootItems.Items;
                Assert.False(items.Single(item => item.Name == "Here").IsMissing);
                Assert.Empty(bar.Dialogs.RepairRequests); // nothing was clicked
            });

            // The drive came back: a re-check (a drive change Windows reports) clears the mark.
            present.Add("Gone");
            wpf.Invoke(() => bar!.ViewModel.RecheckMissing());
            Wait(() => !bar!.ViewModel.RootItems.Items.Single(item => item.Name == "Gone").IsMissing);
        }
        finally
        {
            wpf.Invoke(() => bar?.Dispose());
        }
    }

    [Fact]
    public void The_bars_use_looks_again_at_most_once_a_minute()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var checks = 0;
        TestBar? bar = null;
        try
        {
            wpf.Invoke(() =>
            {
                var model = new LauncherModel();
                model.Add(new ShortcutItem { Name = "A", Location = @"C:\a.exe" });
                bar = new TestBar(_directory, model, isMissing: _ =>
                {
                    Interlocked.Increment(ref checks);
                    return false;
                });
            });
            Wait(() => Volatile.Read(ref checks) >= 1); // the tile's own check as it loads
            var now = Start;
            wpf.Invoke(() =>
            {
                bar!.ViewModel.Now = () => now;
                Assert.True(bar.ViewModel.RecheckMissingOnUse());
            });
            Wait(() => bar!.ViewModel.MissingRechecked.IsCompleted);
            var afterFirst = Volatile.Read(ref checks);

            now = Start.AddSeconds(59);
            wpf.Invoke(() => Assert.False(bar!.ViewModel.RecheckMissingOnUse())); // activated again within the minute
            now = Start.AddSeconds(60);
            wpf.Invoke(() => Assert.True(bar!.ViewModel.RecheckMissingOnUse()));
            Wait(() => bar!.ViewModel.MissingRechecked.IsCompleted);
            Assert.Equal(afterFirst + 1, Volatile.Read(ref checks));

            // A drive change checks at once, and the bar's next use waits its minute from there.
            now = Start.AddSeconds(100);
            wpf.Invoke(() => bar!.ViewModel.RecheckMissing());
            now = Start.AddSeconds(130);
            wpf.Invoke(() => Assert.False(bar!.ViewModel.RecheckMissingOnUse()));
        }
        finally
        {
            wpf.Invoke(() => bar?.Dispose());
        }
    }

    [Fact]
    public void A_folder_stack_whose_folder_is_not_here_says_so_on_a_click_and_offers_no_Repair()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        wpf.Invoke(() =>
        {
            var model = new LauncherModel();
            model.Add(new ShortcutItem { Name = "Projects", Location = @"D:\Projects", OpenAsStack = true });
            model.Add(new ShortcutItem { Name = "Tool", Location = @"C:\Gone\tool.exe" });
            var launcher = new RecordingLauncher();
            using var bar = new TestBar(_directory, model, launcher, isMissing: _ => true);
            var stack = bar.ViewModel.RootItems.Items[0];
            var tool = bar.ViewModel.RootItems.Items[1];
            stack.IsMissing = true;
            tool.IsMissing = true;

            Assert.True(stack.IsStack);
            Assert.False(stack.CanRepair);
            Assert.False(stack.RepairCommand.CanExecute(null));
            Assert.True(tool.CanRepair);
            Assert.True(tool.RepairCommand.CanExecute(null));
            Assert.Contains(Strings.Grid_Missing, stack.HelpText); // what a screen reader is told
            Assert.DoesNotContain(Strings.Item_MissingHere, stack.ToolTipText); // a stack's click does not look for it (review 54)
            Assert.Contains(Strings.Item_MissingHere, tool.ToolTipText);

            bar.ViewModel.Activate(stack, null, ActivationModifiers.None);
            Assert.Empty(bar.Dialogs.RepairRequests);
            Assert.Empty(launcher.Launches);
            var notice = Assert.Single(bar.Dialogs.Shown);
            Assert.Equal(("Projects", string.Format(Strings.Stack_MissingHere, @"D:\Projects")), (notice.Title, notice.Message));

            bar.ViewModel.Activate(tool, null, ActivationModifiers.None);
            Assert.Equal(["Tool"], bar.Dialogs.RepairRequests);
        });
    }

    private bool Holds(Func<bool> condition)
    {
        var holds = false;
        wpf.Invoke(() => holds = condition());
        return holds;
    }

    /// <summary>Lets the bar's thread run until <paramref name="condition"/> holds there, for at most ten seconds.</summary>
    private void Wait(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!Holds(condition))
        {
            Assert.True(DateTime.UtcNow < until, "The bar did not get there within ten seconds");
            wpf.Settle();
            Thread.Sleep(20);
        }
    }
}
