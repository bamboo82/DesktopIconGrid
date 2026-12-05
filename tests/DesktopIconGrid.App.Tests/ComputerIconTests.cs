using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DesktopIconGrid.Core;
using DesktopIconGrid.Core.Launching;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.SpecialIcons;
using DesktopIconGrid.Core.Sync;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;
using DesktopIconGrid.SpecialIcons;
using DesktopIconGrid.ViewModels;
using DesktopIconGrid.Views;

namespace DesktopIconGrid.App.Tests;

/// <summary>0.18.0 plan 42 WP3: the Computer icon, added from the Neighbors map, its two looks, and its following of a card.</summary>
[Collection(WpfWindowsCollection.Name)]
public sealed class ComputerIconTests(WpfThread wpf) : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("dig-computer-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static readonly string ThisPcId = FakeNeighbors.Id('0');

    private static readonly DateTimeOffset Seen = DateTimeOffset.UtcNow.AddHours(-1);

    private static ComputerHandler Handler(FakeNeighbors neighbors) => new(neighbors, () => ThisPcId, () => null);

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

    [Fact]
    public void The_map_adds_one_icon_per_PC_and_the_icon_follows_its_card_its_caption_staying_the_users()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var neighbors = new FakeNeighbors();
        var desk = FakeNeighbors.Card('a', "Desk", Seen, "10.0.0.2", "fd00::2");
        neighbors.List.Add(desk);
        wpf.Invoke(() =>
        {
            using var bar = new TestBar(_directory, new LauncherModel(), handlers: [Handler(neighbors)]);
            using var map = new NeighborMapViewModel(neighbors) { HasIcon = bar.ViewModel.HasComputerIcon, AddIcon = bar.ViewModel.AddComputerIcon };
            var row = Assert.Single(map.Rows);
            Assert.True(map.CanAddIcon(row));

            Assert.True(map.AddIconFor(row));
            Assert.False(map.CanAddIcon(row)); // greyed: the PC has its icon
            Assert.False(bar.ViewModel.AddComputerIcon(desk));
            var icon = Assert.IsType<SpecialIconItem>(Assert.Single(bar.Model.ItemsOf(null)));
            Assert.Equal((SpecialIconKinds.Computer, "Desk", desk.Id), (icon.Kind, icon.Name, ComputerIcons.IdOf(icon)));
            var tile = Assert.Single(bar.ViewModel.RootItems.Items);
            Assert.False(tile.IsFaded);
            Assert.Equal(BuiltInTextIcons.Computer, tile.DrawnTextIcon);
            var updated = string.Format(Strings.Neighbors_Updated, NeighborMapViewModel.UpdatedWords(Seen, DateTimeOffset.Now, TimeZoneInfo.Local));
            Assert.Equal(string.Join("\n", ["Desk", string.Join(Environment.NewLine, "10.0.0.2", "fd00::2", updated)]), tile.ToolTipText);

            // The user renames the icon; the PC is renamed and its addresses change: the icon keeps its caption and takes the rest.
            icon.Name = "My desk";
            var renamed = FakeNeighbors.Card('a', "Study", Seen.AddMinutes(30), "10.0.0.9");
            neighbors.List[0] = renamed;
            bar.ViewModel.FollowNeighbors(neighbors.Cards);
            Assert.Equal("My desk", icon.Name);
            Assert.True(renamed.SaysTheSameAs(ComputerIcons.LastSeen(icon)) && renamed.Updated == ComputerIcons.LastSeen(icon)!.Updated);
            Assert.Equal("Study", bar.ViewModel.SpecialIcons.Resolve(icon.Kind).OriginalName(icon)); // the names table's original name
            Assert.Contains("10.0.0.9", tile.ToolTipText, StringComparison.Ordinal);

            // Gone from Neighbors: faded, said so, and what it last saw is still shown.
            neighbors.List.Clear();
            bar.ViewModel.FollowNeighbors(neighbors.Cards);
            Assert.True(tile.IsFaded);
            Assert.EndsWith(Strings.Computer_NotInNeighbors, tile.ToolTipText, StringComparison.Ordinal);
            Assert.Contains("10.0.0.9", tile.ToolTipText, StringComparison.Ordinal);
            Assert.False(map.CanAddIcon(row)); // its icon is still there

            // Before the cards were first read, nothing is said to be gone.
            neighbors.HasRead = false;
            bar.ViewModel.FollowNeighbors(neighbors.Cards);
            Assert.False(tile.IsFaded);
        });
    }

    [Fact]
    public void A_Computer_icon_draws_its_glyph_at_full_strength_while_known_and_at_45_percent_when_not_in_Neighbors()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var neighbors = new FakeNeighbors();
        var desk = FakeNeighbors.Card('a', "Desk", Seen, "10.0.0.2");
        neighbors.List.Add(desk);
        var model = new LauncherModel();
        model.Settings.ShowLabels = true;
        model.Add(ComputerIcons.Make(desk));
        wpf.Invoke(() =>
        {
            using var bar = new TestBar(_directory, model, handlers: [Handler(neighbors)]);
            var window = new Window { Width = 400, Height = 200, Content = new IconGridControl { DataContext = bar.ViewModel.RootItems } };
            try
            {
                ThemeManager.Apply(ThemeCatalog.Classic, window.Resources);
                window.Show();
                window.UpdateLayout();
                var tile = Descendants(window).OfType<Button>().First(button => button.DataContext == bar.ViewModel.RootItems.Items[0]);
                var glyph = Descendants(tile).OfType<TextIconTile>().Single();
                Assert.True(glyph.IsVisible);
                Assert.Equal(1.0, DrawnOpacity(glyph), 3);
                var name = Descendants(tile).OfType<TextBlock>().First(text => text.Text == "Desk" && text.IsVisible);
                Assert.Equal(1.0, DrawnOpacity(name), 3);

                neighbors.List.Clear();
                bar.ViewModel.FollowNeighbors(neighbors.Cards);
                window.UpdateLayout();
                Assert.Equal(ThemeManager.FadedGlyphOpacity, DrawnOpacity(glyph), 3);
                Assert.Equal(0.45, ThemeManager.FadedGlyphOpacity);
                Assert.Equal(1.0, DrawnOpacity(name), 3); // the name stays as it is

                neighbors.List.Add(desk);
                bar.ViewModel.FollowNeighbors(neighbors.Cards);
                window.UpdateLayout();
                Assert.Equal(1.0, DrawnOpacity(glyph), 3);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task On_its_own_PC_it_says_this_PC_and_is_never_gone_and_dropped_files_are_refused()
    {
        var neighbors = new FakeNeighbors();
        var handler = Handler(neighbors);
        var own = ComputerIcons.Make(new NeighborCard(ThisPcId, "STUDY", [], null));

        var view = handler.View(own);
        Assert.Equal((true, false), (view.IsThisPc, view.IsAway));
        Assert.False(handler.IsFaded(own));
        Assert.Equal([Strings.Computer_ThisPc, Strings.Neighbors_NoAddress], ComputerHandler.Lines(view, DateTimeOffset.Now, TimeZoneInfo.Local));

        Assert.False(handler.IsOffered); // not in the menus' list: from the map only
        Assert.True(handler.ShowProperties(handler.CreateItem(), isNew: true));
        Assert.False(handler.ShowProperties(own, isNew: false));
        Assert.True(handler.AcceptsFileDrops(own));
        var dropped = await handler.DropFilesAsync(own, [@"C:\a.txt"]);
        Assert.Equal((LaunchOutcome.Failed, Strings.Computer_ProblemThisPc), (dropped.Outcome, dropped.ErrorMessage)); // 0.19.0 WP4: not sent to itself

        var broken = new SpecialIconItem { Kind = SpecialIconKinds.Computer, Name = "?" }; // a synced icon without a PC
        Assert.Equal(new ComputerView(null, false, false), handler.View(broken));
        Assert.Null(handler.OriginalName(broken));
    }

    [Fact]
    public void Its_window_shows_the_name_the_addresses_to_copy_and_when_the_card_was_updated()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        wpf.Invoke(() =>
        {
            var card = FakeNeighbors.Card('a', "Desk", Seen, "10.0.0.2", "fd00::2");
            var window = new ComputerWindow("My desk", new ComputerView(card, false, true), DateTimeOffset.Now, TimeZoneInfo.Local);
            try
            {
                window.Show();
                Assert.Equal(("My desk", "My desk"), (window.Title, window.NameLine.Text));
                Assert.Equal("10.0.0.2" + Environment.NewLine + "fd00::2", window.AddressBox.Text);
                Assert.True(window.AddressBox.IsReadOnly);
                Assert.True(window.CopyButton.IsEnabled);
                Assert.True(window.UpdatedLine.IsVisible && window.AwayLine.IsVisible);
            }
            finally
            {
                window.Close();
            }

            window = new ComputerWindow("STUDY", new ComputerView(new NeighborCard(ThisPcId, "STUDY", [], null), true, false), DateTimeOffset.Now, TimeZoneInfo.Local);
            try
            {
                window.Show();
                Assert.Equal("STUDY " + Strings.Computer_ThisPc, window.NameLine.Text);
                Assert.Equal(Strings.Neighbors_NoAddress, window.AddressBox.Text);
                Assert.False(window.CopyButton.IsEnabled);
                Assert.False(window.UpdatedLine.IsVisible || window.AwayLine.IsVisible);
            }
            finally
            {
                window.Close();
            }
        });
    }
}
