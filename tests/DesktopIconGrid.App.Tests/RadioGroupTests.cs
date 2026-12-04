using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Sync;
using DesktopIconGrid.Services;
using DesktopIconGrid.ViewModels;
using DesktopIconGrid.Views;

namespace DesktopIconGrid.App.Tests;

/// <summary>
/// 0.17.0 WP5: a dialog's round buttons show its model's choice at every opening. WPF keeps one list of radio buttons per
/// GroupName for the whole UI thread and tells two windows apart only by their visual root, null for a closed window and
/// for one not shown yet; every dialog here gets its data before it is shown, so an earlier one, closed but not collected,
/// shared its groups. <see cref="RadioGroups"/> gives each window its own.
/// </summary>
[Collection(WpfWindowsCollection.Name)]
public sealed class RadioGroupTests(WpfThread wpf) : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("dig-radio-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>Two choices of one model, bound two-way as the dialogs' are (這台電腦 and 可攜 have this shape).</summary>
    private sealed class Choice : INotifyPropertyChanged
    {
        private bool _first = true;

        public event PropertyChangedEventHandler? PropertyChanged;

        public bool First
        {
            get => _first;
            set
            {
                if (_first != value)
                {
                    _first = value;
                    Changed();
                    Changed(nameof(Second));
                }
            }
        }

        public bool Second
        {
            get => !_first;
            set => First = !value;
        }

        private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>A window with the two buttons in different parents, as 可攜's are, given its data before it is shown.</summary>
    private static (Window Window, RadioButton First) Dialog(Choice choice, bool ownGroups)
    {
        var first = new RadioButton { GroupName = "Shared", Content = "first" };
        first.SetBinding(ToggleButton.IsCheckedProperty, new Binding(nameof(Choice.First)) { Mode = BindingMode.TwoWay });
        var second = new RadioButton { GroupName = "Shared", Content = "second" };
        second.SetBinding(ToggleButton.IsCheckedProperty, new Binding(nameof(Choice.Second)) { Mode = BindingMode.TwoWay });
        var row = new DockPanel();
        row.Children.Add(second);
        var panel = new StackPanel();
        panel.Children.Add(first);
        panel.Children.Add(row);
        var window = new Window { Content = panel, Width = 200, Height = 120, ShowActivated = false, ShowInTaskbar = false };
        if (ownGroups)
        {
            RadioGroups.OwnBy(window);
        }

        window.DataContext = choice;
        return (window, first);
    }

    private static void Settle(Window window)
    {
        window.UpdateLayout();
        var frame = new DispatcherFrame();
        window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }

    [Fact]
    public void The_cause_a_closed_window_and_one_not_shown_yet_share_a_named_group()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // What the owner saw, with plain windows: the second window's button or a model goes wrong when the first is
        // closed and still alive. With a group of each window's own, nothing does.
        wpf.Invoke(() =>
        {
            foreach (var ownGroups in new[] { false, true })
            {
                var earlier = new Choice();
                var (first, _) = Dialog(earlier, ownGroups);
                first.Show();
                Settle(first);
                first.Close(); // closed, not collected

                var later = new Choice();
                var (second, laterFirst) = Dialog(later, ownGroups);
                var wrong = laterFirst.IsChecked != true || !later.First || !earlier.First;
                Assert.Equal(!ownGroups, wrong);
                GC.KeepAlive(first);
                GC.KeepAlive(second);
            }
        });
    }

    /// <summary>The buttons of a group in a window, in their order, with what each shows.</summary>
    private static List<bool?> Checked(DependencyObject root, Func<RadioButton, bool> inGroup) =>
        Descendants<RadioButton>(root).Where(inGroup).Select(button => button.IsChecked).ToList();

    private static IEnumerable<T> Descendants<T>(DependencyObject root)
        where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T match)
            {
                yield return match;
            }

            foreach (var below in Descendants<T>(child))
            {
                yield return below;
            }
        }
    }

    private static bool Group(RadioButton button, string name) => button.GroupName.StartsWith(name + "#", StringComparison.Ordinal);

    /// <summary>Opens a dialog three times in one run, each kept alive after it closes, checking each opening.</summary>
    private void ThreeOpenings<TModel>(Func<TModel> model, Func<TModel, Window> window, Action<Window, TModel, string> check)
    {
        wpf.Invoke(() =>
        {
            var kept = new List<(Window Window, TModel Model)>();
            for (var opening = 1; opening <= 3; opening++)
            {
                var data = model();
                var dialog = window(data);
                var what = $"opening {opening}";
                check(dialog, data, what + ", before it is shown");
                dialog.Show();
                Settle(dialog);
                check(dialog, data, what);
                dialog.Close();
                kept.Add((dialog, data));
            }

            foreach (var (dialog, data) in kept)
            {
                check(dialog, data, "afterwards"); // no later opening changed an earlier one's model or buttons
            }

            GC.KeepAlive(kept);
        });
    }

    private DataFolders Folders(bool hasMarker)
    {
        string Folder(string name)
        {
            var path = Path.Combine(_root, name);
            Directory.CreateDirectory(path);
            return path;
        }

        return new DataFolders(Folder("program"), Folder("local"), hasMarker ? Folder("program") : Folder("local"), hasMarker, hasMarker ? "." : string.Empty, hasMarker);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Portable_shows_this_PC_or_portable_at_every_opening(bool hasMarker)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        ThreeOpenings(
            () =>
            {
                var viewModel = new SettingsViewModel(new LauncherSettings());
                viewModel.UseDataFolders(Folders(hasMarker));
                return viewModel;
            },
            viewModel => new SettingsWindow { DataContext = viewModel },
            (window, viewModel, what) =>
            {
                Assert.Equal([!hasMarker, hasMarker], Checked(window, button => Group(button, "DataLocation")));
                Assert.Equal(hasMarker, viewModel.DataIsPortable);
                Assert.False(viewModel.DataLocationChanged, what); // Save would plan no move
            });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_click_or_a_double_click_shows_at_every_opening(bool doubleClick)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        ThreeOpenings(
            () => new SettingsViewModel(new LauncherSettings { DoubleClickToLaunch = doubleClick }),
            viewModel => new SettingsWindow { DataContext = viewModel },
            (window, viewModel, what) =>
            {
                Assert.Equal([!doubleClick, doubleClick], Checked(window, button => Group(button, "Launch")));
                Assert.Equal(doubleClick, viewModel.DoubleClickToLaunch);
            });
    }

    [Theory]
    [InlineData(SyncWindowStates.Google)]
    [InlineData(SyncWindowStates.Folder)]
    public void The_place_of_the_copies_shows_at_every_opening(string state)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var folder = Path.Combine(_root, "sync");
        Directory.CreateDirectory(folder);
        ThreeOpenings(
            () => SyncWindowStates.Make(state, folder).ViewModel,
            viewModel => new SyncWindow { DataContext = viewModel },
            (window, viewModel, what) =>
            {
                var google = state == SyncWindowStates.Google;
                Assert.Equal([google, !google], Checked(window, button => Group(button, "Storage")));
                Assert.Equal(google, viewModel.UsesGoogle);
            });
    }

    private static TextLookDefaults ValueDefaults => new(42, FontWeights.Bold, new FontFamily("Segoe UI"));

    private static TextLookDefaults NameDefaults => new(11, FontWeights.Normal, new FontFamily("Segoe UI"));

    [Fact]
    public void A_widgets_part_and_the_place_over_a_picture_show_at_every_opening()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        ThreeOpenings(
            () => new WidgetLookParts(
                TextIconViewModel.ForWidget("Clock", "14:05", null, ValueDefaults),
                TextIconViewModel.ForWidgetName("Clock", null, NameDefaults),
                isClock: true),
            parts => new TextIconWindow { DataContext = parts.Value, Parts = parts },
            (window, parts, what) =>
            {
                Assert.Equal([true, false], Checked(window, button => Group(button, "WidgetPart")));
                Assert.True(parts.IsValuePart, what);
            });

        ThreeOpenings(
            () => new TextIconViewModel(new TextIcon("2") { OverImage = true, Place = TextIcon.PlaceBottomRight }, "Notes", picture: null, canOverImage: true),
            viewModel => new TextIconWindow { DataContext = viewModel },
            (window, viewModel, what) =>
            {
                Assert.Equal([false, false, false, false, true], Checked(window, button => Group(button, "Place")));
                Assert.True(viewModel.IsPlaceBottomRight, what);
            });
    }

    [Fact]
    public void Repairs_scope_shows_at_every_opening()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var missing = new ShortcutItem { Name = "WinSCP", Location = @"U:\E\WinSCP\WinSCP.exe" };
        ThreeOpenings(
            () => new RepairViewModel(missing, _ => new DesktopIconGrid.Core.Launching.RepairSearch([], StoppedEarly: false), canBeOnlyThisPc: true),
            viewModel => new RepairWindow { DataContext = viewModel },
            (window, viewModel, what) =>
            {
                Assert.Equal([true, false], Checked(window, button => Group(button, "Scope")));
                Assert.True(viewModel.OnlyThisPc, what);
            });
    }

    [Fact]
    public void Each_window_has_groups_of_its_own()
    {
        wpf.Invoke(() =>
        {
            var one = new SettingsWindow { DataContext = new SettingsViewModel(new LauncherSettings()) };
            var two = new SettingsWindow { DataContext = new SettingsViewModel(new LauncherSettings()) };
            try
            {
                var names = Descendants<RadioButton>(one).Select(button => button.GroupName).Distinct().ToList();
                Assert.Equal(2, names.Count); // Launch and DataLocation
                Assert.All(names, name => Assert.Contains('#', name));
                Assert.Empty(names.Intersect(Descendants<RadioButton>(two).Select(button => button.GroupName)));
            }
            finally
            {
                one.Close();
                two.Close();
            }
        });
    }
}
