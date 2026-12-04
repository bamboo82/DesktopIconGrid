using System.IO;
using System.Windows;
using System.Windows.Controls;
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
/// GroupName for the whole UI thread and tells two windows apart only by their visual root: null for a closed window, for
/// one not shown yet, and for a button on a TabControl tab that is not open. A button checked with a null root unchecks
/// every other checked button of its name with a null root, in any window, and through a two-way binding that reaches the
/// earlier window's model, whose other choice then unchecks this one. <see cref="RadioGroups"/> gives each window groups of
/// its own. The program's dialogs do not meet this as they open (entry 178, corrected): their buttons get their values
/// inside Show, when the window is already their root, and Settings' pages are hidden, not taken out of the tree.
/// </summary>
[Collection(WpfWindowsCollection.Name)]
public sealed class RadioGroupTests(WpfThread wpf) : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("dig-radio-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>
    /// A window with two buttons of one name in different parents, as 可攜's are, not bound (a binding would answer back);
    /// with <paramref name="onClosedTab"/> they sit on the second tab while the first is open.
    /// </summary>
    private static (Window Window, RadioButton First) Plain(string group, bool ownGroups, bool onClosedTab)
    {
        var first = new RadioButton { GroupName = group, Content = "first" };
        var row = new DockPanel();
        row.Children.Add(new RadioButton { GroupName = group, Content = "second" });
        var panel = new StackPanel();
        panel.Children.Add(first);
        panel.Children.Add(row);
        object content = panel;
        if (onClosedTab)
        {
            var tabs = new TabControl();
            tabs.Items.Add(new TabItem { Header = "open", Content = new TextBlock { Text = "the open tab" } });
            tabs.Items.Add(new TabItem { Header = "closed", Content = panel });
            tabs.SelectedIndex = 0;
            content = tabs;
        }

        var window = new Window { Content = content, Width = 240, Height = 160, ShowActivated = false, ShowInTaskbar = false };
        if (ownGroups)
        {
            RadioGroups.OwnBy(window);
        }

        return (window, first);
    }

    /// <summary>
    /// Lets the window take its last change and the dispatcher run what waits: a binding made before its data context was
    /// set attaches only when the bind engine runs, at DataBind priority (WPF's <c>BindingExpression.AttachToContext</c>).
    /// </summary>
    private static void Settle(Window window)
    {
        window.UpdateLayout();
        var frame = new DispatcherFrame();
        window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_cause_a_check_takes_the_choice_of_a_closed_window_with_buttons_of_the_same_name(bool ownGroups)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        wpf.Invoke(() =>
        {
            // A window not shown yet, and a shown one whose buttons are on a tab that is not open: in neither have its
            // buttons a visual root, as in a closed window. A group's name per case keeps the cases apart.
            foreach (var (group, onClosedTab) in new[] { ("Cause-unshown", false), ("Cause-closed-tab", true) })
            {
                var (earlier, earlierFirst) = Plain(group, ownGroups, onClosedTab: false);
                earlier.Show();
                Settle(earlier);
                earlierFirst.IsChecked = true;
                earlier.Close(); // closed, not collected
                Assert.Null(PresentationSource.FromVisual(earlierFirst));

                var (later, laterFirst) = Plain(group, ownGroups, onClosedTab);
                if (onClosedTab)
                {
                    later.Show();
                    Settle(later);
                }

                Assert.Null(PresentationSource.FromVisual(laterFirst));
                laterFirst.IsChecked = true; // what a binding does when the window gets its data

                Assert.True(laterFirst.IsChecked, group);
                Assert.Equal(ownGroups, earlierFirst.IsChecked == true); // one name for both: the later check took it
                later.Close();
                GC.KeepAlive(earlier);
                GC.KeepAlive(later);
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

    /// <summary>
    /// Opens a dialog three times in one run, each kept alive after it closes, checking each opening. The first two get
    /// their bindings before they are shown, so every button is checked with no visual root (as on a TabControl tab not
    /// open); the third as the program's dialogs do, inside Show.
    /// </summary>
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
                if (opening < 3)
                {
                    Settle(dialog);
                    check(dialog, data, what + ", bound before it is shown");
                }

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

    /// <summary>Gives a window's round buttons their names from the XAML again, without its window's number: as before the fix.</summary>
    private static void PlainNames(Window window)
    {
        foreach (var button in Descendants<RadioButton>(window))
        {
            var mark = button.GroupName.IndexOf('#', StringComparison.Ordinal);
            if (mark > 0)
            {
                button.GroupName = button.GroupName[..mark];
            }
        }
    }

    /// <summary>
    /// What the owner's report is not (entry 178, corrected): Settings opened as the program opens it, with the groups'
    /// names from before the fix, keeps its choice at every opening, also while a closed window's model changes. Inside
    /// Show the window's source makes it the root of the tree and lays it out (every page, the hidden ones too) before the
    /// bind engine gives the buttons their values, so a closed window's buttons, which have no root, are never in their
    /// group.
    /// </summary>
    [Fact]
    public void Without_the_fix_Settings_opened_as_the_program_does_keeps_its_choice()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        wpf.Invoke(() =>
        {
            var kept = new List<(SettingsWindow Window, SettingsViewModel Model)>();
            for (var opening = 1; opening <= 3; opening++)
            {
                var viewModel = new SettingsViewModel(new LauncherSettings());
                viewModel.UseDataFolders(Folders(hasMarker: false));
                var window = new SettingsWindow();
                PlainNames(window);
                window.DataContext = viewModel; // as ShowSettings does, then Show as ShowDialog does
                window.Show();
                Settle(window);
                var what = $"opening {opening}";
                Assert.Equal([true, false], Checked(window, button => button.GroupName == "DataLocation"));
                Assert.Equal([true, false], Checked(window, button => button.GroupName == "Launch"));
                Assert.False(viewModel.DataLocationChanged, what);

                if (opening == 2)
                {
                    // The closed first window's model turns portable while this one is open: its buttons are checked with
                    // no root, which is not this window's.
                    var first = kept[0].Model;
                    first.DataIsPortable = true;
                    Settle(window);
                    Assert.Equal([true, false], Checked(window, button => button.GroupName == "DataLocation"));
                    Assert.False(viewModel.DataIsPortable, what);
                    first.DataIsPortable = false;
                    Settle(window);
                }

                window.Close();
                kept.Add((window, viewModel));
            }

            GC.KeepAlive(kept);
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
