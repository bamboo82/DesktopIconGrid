using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DesktopIconGrid.Core;
using DesktopIconGrid.Core.Launching;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.SpecialIcons;
using DesktopIconGrid.Core.Storage;
using DesktopIconGrid.Core.Sync;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;
using DesktopIconGrid.SpecialIcons;
using DesktopIconGrid.ViewModels;
using DesktopIconGrid.Views;

namespace DesktopIconGrid.App.Tests;

/// <summary>
/// 0.19.0 plan 48: This PC's name as a tile. It draws the name of the PC it is on (never synced with the item), follows a
/// rename at once, and a click or Enter opens Settings on 傳送到電腦/同步 with the name selected.
/// </summary>
[Collection(WpfWindowsCollection.Name)]
public sealed class PcNameTileTests(WpfThread wpf) : IDisposable
{
    private const string Id = "0123456789abcdef0123456789abcdef";
    private const string OtherId = "fedcba9876543210fedcba9876543210";

    private readonly string _directory = Directory.CreateTempSubdirectory("dig-pc-name-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void The_tile_draws_this_PCs_name_in_the_theme_colour_and_follows_a_rename_at_once()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var facts = new ThisPcFacts("PC-1", Id);
        var handler = new PcNameHandler(() => facts, () => { }, _ => { });
        var model = new LauncherModel();
        model.Add(handler.CreateItem());
        TestBar? bar = null;
        Window? window = null;
        try
        {
            wpf.Invoke(() =>
            {
                bar = new TestBar(_directory, model, handlers: [handler]);
                window = new Window { Width = 300, Height = 160, Content = new IconGridControl { DataContext = bar.ViewModel.RootItems } };
                window.Show();
            });
            wpf.Settle();
            wpf.Invoke(() =>
            {
                window!.UpdateLayout();
                var item = bar!.ViewModel.RootItems.Items[0];
                Assert.Equal(Strings.Add_PcNameCaption, item.Name);
                Assert.True(item.ShowsGauge); // the stand-in glyph for older versions is not drawn here
                Assert.Null(item.DrawnTextIcon);
                Assert.False(item.HasTextIcon);
                Assert.Equal((true, false), (item.Gauge!.IsName, item.Gauge.IsNumber));

                var (first, second) = Lines(window);
                Assert.Equal("PC-1", first.Text);
                Assert.False(second.IsVisible);
                Assert.Equal((PcNameFit.StartSize, FontWeights.SemiBold), (first.FontSize, first.FontWeight)); // fits at 34
                Assert.Same(Application.Current.FindResource("Theme.Foreground"), first.Foreground);
                Assert.Contains(string.Format(Strings.PcName_Id, "01234567"), item.ToolTipText);

                // A rename reaches the tile and its tooltip at once.
                facts = facts with { Name = "Study" };
                handler.Refresh();
                window.UpdateLayout();
                Assert.Equal("Study", Lines(window).First.Text);
                Assert.Contains("Study", item.ToolTipText);

                // Windows' own name breaks after its hyphen, each line within the tile less 6 each side.
                facts = facts with { Name = "DESKTOP-7H3K2QF" };
                handler.Refresh();
                window.UpdateLayout();
                (first, second) = Lines(window);
                Assert.Equal(("DESKTOP-", "7H3K2QF"), (first.Text, second.Text));
                Assert.True(second.IsVisible);
                Assert.True(first.FontSize >= PcNameFit.SmallestOneLine);
                var box = Ancestor<Viewbox>(first);
                Assert.Equal("NameFit", box.Name);
                Assert.True(box.ActualWidth <= PcNameFit.Room() + 0.5, $"the name is {box.ActualWidth} wide");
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
    public void One_item_on_two_PCs_shows_each_PCs_own_name_and_id_and_the_item_carries_neither()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        wpf.Invoke(() =>
        {
            var here = new PcNameHandler(() => new ThisPcFacts("PC-1", Id), () => { }, _ => { });
            var there = new PcNameHandler(() => new ThisPcFacts("Laptop", OtherId), () => { }, _ => { });
            var item = here.CreateItem();
            var json = JsonSerializer.Serialize<LauncherItem>(item, LayoutStorage.JsonOptions);
            Assert.DoesNotContain("PC-1", json, StringComparison.Ordinal);
            Assert.DoesNotContain(Id[..8], json, StringComparison.Ordinal);
            var synced = (SpecialIconItem)JsonSerializer.Deserialize<LauncherItem>(json, LayoutStorage.JsonOptions)!;
            Assert.Equal((SpecialIconKinds.PcName, BuiltInTextIcons.PcName), (synced.Kind, synced.TextIcon));

            var a = here.CreateState(item)!;
            var b = there.CreateState(synced)!;
            try
            {
                Assert.Equal(("PC-1", "Laptop"), (a.Label, b.Label));
                Assert.Equal(("PC-1", "Laptop"), (a.NameFirst, b.NameFirst));
                Assert.Contains(string.Format(Strings.PcName_Id, "01234567"), a.Detail);
                Assert.Contains(string.Format(Strings.PcName_Id, "fedcba98"), b.Detail);
                Assert.NotEqual(a.Detail, b.Detail);
            }
            finally
            {
                a.Detach();
                b.Detach();
            }
        });
    }

    [Fact]
    public void The_tooltip_says_the_name_the_id_the_cards_addresses_and_how_many_are_online()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var facts = new ThisPcFacts("Study\u200B\u0007", Id); // what cannot be printed is left out, as everywhere the name is shown
        Assert.Equal(["Study", string.Format(Strings.PcName_Id, "01234567")], PcNameHandler.Lines(facts));
        Assert.Equal(
            ["Study", string.Format(Strings.PcName_Id, "01234567"), "192.168.1.20", "fd00::20", string.Format(Strings.PcName_Online, 2)],
            PcNameHandler.Lines(facts with { Addresses = ["192.168.1.20", "fd00::20"], Online = 2 }));
        Assert.Equal(
            ["Study", string.Format(Strings.PcName_Id, "01234567"), Strings.Neighbors_NoAddress],
            PcNameHandler.Lines(facts with { Addresses = [] }));
        Assert.Equal("01234567", PcNameHandler.Shown(new ThisPcFacts("  ", Id))); // no name: the id's start, as the inbox says
    }

    [Fact]
    public void A_click_and_Enter_open_Settings_on_the_name_and_Copy_name_copies_it()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        wpf.Invoke(() =>
        {
            TestBar? bar = null;
            string? copied = null;
            var handler = new PcNameHandler(() => new ThisPcFacts("Study", Id), () => bar!.ViewModel.OpenSettings(SettingsStart.PcName), text => copied = text);
            var model = new LauncherModel();
            model.Add(handler.CreateItem());
            using (bar = new TestBar(_directory, model, handlers: [handler]))
            {
                var item = bar.ViewModel.RootItems.Items[0];
                bar.ViewModel.Activate(item, null); // what a click and Enter on the tile do
                Assert.Equal([SettingsStart.PcName], bar.Dialogs.SettingsStarts);
                bar.ViewModel.Activate(item, null, ActivationModifiers.None); // at once again: a double-click, which opens it once
                Assert.Equal([SettingsStart.PcName], bar.Dialogs.SettingsStarts);
                Assert.Empty(bar.Dialogs.Notices);

                var action = Assert.Single(handler.GetActions((SpecialIconItem)item.Model));
                Assert.Equal(Strings.PcName_Copy, action.Header);
                action.Execute();
                Assert.Equal("Study", copied);
            }
        });
    }

    [Fact]
    public void Settings_opened_from_the_tile_is_on_the_Send_to_PC_tab_with_the_name_focused_and_selected()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        wpf.Invoke(() =>
        {
            var viewModel = new SettingsViewModel(new LauncherSettings());
            viewModel.UseThisPc(new ThisPcSettings("Study", false, null, @"C:\Users\somebody\Downloads", @"C:\Users\somebody\AppData\Local\DesktopIconGrid", null, SyncSetup.None));
            var window = new SettingsWindow { DataContext = viewModel, Start = SettingsStart.PcName };
            try
            {
                window.Show();
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Assert.Same(window.SendToPage, window.Body);
                Assert.Same(window.PcNameBox, FocusManager.GetFocusedElement(window));
                Assert.Equal("Study", window.PcNameBox.Text);
                Assert.Equal((0, 5), (window.PcNameBox.SelectionStart, window.PcNameBox.SelectionLength));
            }
            finally
            {
                window.Close();
            }

            var plain = new SettingsWindow { DataContext = new SettingsViewModel(new LauncherSettings()) };
            try
            {
                plain.Show();
                plain.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Assert.Same(plain.PageList[0], plain.Body); // anywhere else Settings opens as before
            }
            finally
            {
                plain.Close();
            }
        });
    }

    [Fact]
    public void Text_look_offers_the_part_PC_name_from_34_semi_bold_and_a_size_set_there_is_where_the_fitting_starts()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        wpf.Invoke(() =>
        {
            var handler = new PcNameHandler(() => new ThisPcFacts("PC-1", Id), () => { }, _ => { });
            var model = new LauncherModel();
            model.Add(handler.CreateItem());
            using var bar = new TestBar(_directory, model, handlers: [handler]);
            var item = bar.ViewModel.RootItems.Items[0];
            Assert.True(item.CanEditTextLook);

            bar.Dialogs.LookAnswer = new LookAnswer(new TextLook { Size = 20, Color = "#FFEE00" });
            bar.ViewModel.EditTextLook(item);
            Assert.Equal(Strings.TextLook_PcName, bar.Dialogs.OfferedValuePart);
            Assert.False(bar.Dialogs.OfferedNameLook!.Value.IsClock);
            var offered = bar.Dialogs.OfferedLook!.Value;
            Assert.Equal(("PC-1", PcNameFit.StartSize, FontWeights.SemiBold), (offered.Sample, offered.Defaults.Size, offered.Defaults.Weight));
            Assert.Equal(20, item.Gauge!.NameSize); // "PC-1" fits at 20: the look's size, not 34

            bar.Dialogs.LookAnswer = new LookAnswer(new TextLook { Size = 200 });
            bar.ViewModel.EditTextLook(item);
            Assert.InRange(item.Gauge.NameSize, PcNameFit.SmallestOneLine, 199); // still made smaller to fit
        });
    }

    private static (TextBlock First, TextBlock Second) Lines(DependencyObject root)
    {
        var blocks = Descendants(root).OfType<TextBlock>().ToList();
        return (blocks.Single(block => block.Name == "NameFirstLine"), blocks.Single(block => block.Name == "NameSecondLine"));
    }

    private static T Ancestor<T>(DependencyObject start)
        where T : DependencyObject
    {
        for (var node = VisualTreeHelper.GetParent(start); node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is T found)
            {
                return found;
            }
        }

        throw new InvalidOperationException($"No {typeof(T).Name} above {start}");
    }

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
}
