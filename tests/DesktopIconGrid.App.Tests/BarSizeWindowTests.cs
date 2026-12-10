using System.IO;
using System.Windows;
using DesktopIconGrid.Core;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Storage;
using DesktopIconGrid.Views;

namespace DesktopIconGrid.App.Tests;

/// <summary>
/// 0.19.0 plan 46 WP2: the free bar's size is every PC's. The bar's window (never shown here: no handle, so it is placed in
/// WPF units on the work area the test gives it) takes it from a loaded copy, keeps it while maximised, and stores the
/// owner's resize once; a move stores nothing.
/// </summary>
[Collection(WpfWindowsCollection.Name)]
public sealed class BarSizeWindowTests(WpfThread wpf) : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("dig-barsize-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static LauncherModel One()
    {
        var model = new LauncherModel();
        model.Add(new ShortcutItem { Name = "Editor", Location = @"C:\Tools\editor.exe" });
        return model;
    }

    private static MainWindow Placed(TestBar bar, BarBounds workArea)
    {
        var window = new MainWindow(bar.ViewModel) { WorkAreaForTests = workArea }; // never shown: no handle, hotkeys or tray icon
        (window.Left, window.Top, window.Width, window.Height) = (100, 50, 400, 150);
        return window;
    }

    private LauncherSettings? Stored() =>
        new LayoutStorage(Path.Combine(_directory, "layout.json")).Load().Layout.Settings;

    [Fact]
    public void A_loaded_copys_size_resizes_the_free_bar_from_its_corner()
    {
        wpf.Invoke(() =>
        {
            using var bar = new TestBar(_directory, One());
            var window = Placed(bar, new BarBounds(0, 0, 1920, 1040));

            var layout = bar.ViewModel.ExportLayout();
            layout.Settings.BarSize = new BarSize(640, 220); // another PC's resize, come in through sync
            bar.ViewModel.ReplaceLayout(layout);

            Assert.Equal((100.0, 50.0, 640.0, 220.0), (window.Left, window.Top, window.Width, window.Height));
        });
    }

    [Fact]
    public void On_a_smaller_work_area_the_bar_is_fitted_and_the_setting_stays()
    {
        wpf.Invoke(() =>
        {
            using var bar = new TestBar(_directory, One());
            var window = Placed(bar, new BarBounds(0, 0, 500, 300));

            var layout = bar.ViewModel.ExportLayout();
            layout.Settings.BarSize = new BarSize(640, 220);
            bar.ViewModel.ReplaceLayout(layout);

            Assert.Equal((0.0, 50.0, 500.0, 220.0), (window.Left, window.Top, window.Width, window.Height)); // no wider than the area, pulled in
            Assert.Equal(new BarSize(640, 220), bar.ViewModel.BarSize); // every PC's size is not this PC's screen
            Assert.Equal(new BarSize(640, 220), Stored()?.BarSize);
        });
    }

    [Fact]
    public void A_maximised_bar_keeps_its_size()
    {
        wpf.Invoke(() =>
        {
            using var bar = new TestBar(_directory, One());
            var window = Placed(bar, new BarBounds(0, 0, 1920, 1040));
            window.WindowState = WindowState.Maximized;

            var layout = bar.ViewModel.ExportLayout();
            layout.Settings.BarSize = new BarSize(640, 220);
            bar.ViewModel.ReplaceLayout(layout);

            Assert.Equal((400.0, 150.0), (window.Width, window.Height));
            Assert.Equal(new BarSize(640, 220), bar.ViewModel.BarSize);
        });
    }

    [Fact]
    public void A_resize_by_hand_is_stored_and_uploaded_once_and_a_move_not_at_all()
    {
        wpf.Invoke(() =>
        {
            using var bar = new TestBar(_directory, One());
            var window = Placed(bar, new BarBounds(0, 0, 1920, 1040));
            var changes = 0;
            bar.ViewModel.LayoutChanged += (_, _) => changes++;

            window.StartSizeMove();
            window.Width = 700.4; // the frame dragged
            window.EndSizeMove();
            Assert.Equal(new BarSize(700, 150), bar.ViewModel.BarSize);
            Assert.Equal(new BarSize(700, 150), Stored()?.BarSize);
            Assert.Equal(1, changes);

            window.StartSizeMove();
            window.Left += 30; // moved only
            window.EndSizeMove();
            Assert.Equal(1, changes);

            window.EndSizeMove(); // an end without a start (a second message) does nothing
            Assert.Equal(1, changes);
            Assert.Equal(new BarSize(700, 150), bar.ViewModel.BarSize);
        });
    }

    [Fact]
    public void A_maximised_bar_resized_stores_nothing()
    {
        wpf.Invoke(() =>
        {
            using var bar = new TestBar(_directory, One());
            var window = Placed(bar, new BarBounds(0, 0, 1920, 1040));
            window.WindowState = WindowState.Maximized;
            var changes = 0;
            bar.ViewModel.LayoutChanged += (_, _) => changes++;

            window.StartSizeMove();
            window.Width = 900;
            window.EndSizeMove();

            Assert.Null(bar.ViewModel.BarSize);
            Assert.Equal(0, changes);
        });
    }

    [Fact]
    public void A_bar_Windows_arranged_stores_nothing_waits_for_every_PCs_size_and_takes_it_when_dragged_out()
    {
        // Review 64 Y1: a snap may end inside the size loop, and a snapped bar is still Normal.
        wpf.Invoke(() =>
        {
            using var bar = new TestBar(_directory, One());
            var window = Placed(bar, new BarBounds(0, 0, 1920, 1040));
            var changes = 0;
            bar.ViewModel.LayoutChanged += (_, _) => changes++;

            window.StartSizeMove();
            window.ArrangedForTests = true; // snapped to the left half at the end of the drag
            (window.Width, window.Height) = (960, 1040);
            window.EndSizeMove();
            Assert.Null(bar.ViewModel.BarSize);
            Assert.Equal(0, changes);

            var layout = bar.ViewModel.ExportLayout();
            layout.Settings.BarSize = new BarSize(640, 220); // another PC's resize comes in while it is snapped
            bar.ViewModel.ReplaceLayout(layout);
            Assert.Equal((960.0, 1040.0), (window.Width, window.Height)); // Windows' size stands

            window.StartSizeMove();
            window.ArrangedForTests = false; // dragged out of the snap: Windows gives back the size from before it
            (window.Width, window.Height) = (400, 150);
            window.EndSizeMove();
            Assert.Equal((640.0, 220.0), (window.Width, window.Height)); // every PC's, not the one given back
            Assert.Equal(new BarSize(640, 220), bar.ViewModel.BarSize);
            Assert.Equal(new BarSize(640, 220), Stored()?.BarSize);

            window.StartSizeMove();
            window.Width = 700; // and a resize by hand after that is stored again
            window.EndSizeMove();
            Assert.Equal(new BarSize(700, 220), bar.ViewModel.BarSize);
        });
    }

    [Fact]
    public void The_first_save_takes_the_free_bars_size_when_there_is_none_and_never_while_it_is_not_free()
    {
        wpf.Invoke(() =>
        {
            using var bar = new TestBar(_directory, One());
            var id = bar.Model.Items[0].Id;
            bar.ViewModel.PresentBarSize = () => null; // docked, maximised or not placed yet
            Assert.True(bar.ViewModel.RenameItem(id, "Editor 2"));
            Assert.Null(Stored()?.BarSize);

            bar.ViewModel.PresentBarSize = () => new BarSize(420, 160); // free
            Assert.True(bar.ViewModel.RenameItem(id, "Editor 3"));
            Assert.Equal(new BarSize(420, 160), bar.ViewModel.BarSize);
            Assert.Equal(new BarSize(420, 160), Stored()?.BarSize);

            bar.ViewModel.PresentBarSize = () => new BarSize(999, 999); // once set, only a resize by hand changes it
            Assert.True(bar.ViewModel.RenameItem(id, "Editor 4"));
            Assert.Equal(new BarSize(420, 160), Stored()?.BarSize);
        });
    }
}
