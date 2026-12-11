using System.Globalization;
using DesktopIconGrid.Core.Sync;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;
using DesktopIconGrid.ViewModels;

namespace DesktopIconGrid.App.Tests;

/// <summary>The other PCs' cards as a test gives them, for the Neighbors map (0.18.0 plan 42 WP2).</summary>
internal sealed class FakeNeighbors : INeighbors
{
    public event EventHandler? CardsChanged;

    public List<NeighborCard> List { get; } = [];

    public bool HasPlace { get; set; } = true;

    public bool HasRead { get; set; } = true;

    public NeighborCard ThisPc { get; set; } = new(Id('0'), "STUDY", ["192.168.1.20"], DateTimeOffset.UtcNow);

    public int Refreshes { get; private set; }

    public List<string> Removed { get; } = [];

    /// <summary>A refresh waits for this when set, so a test sees the map while it is busy.</summary>
    public TaskCompletionSource? Gate { get; set; }

    public IReadOnlyList<NeighborCard> Cards => List;

    public static string Id(char c) => new(c, 32);

    public static NeighborCard Card(char id, string name, DateTimeOffset? updated, params string[] addresses) => new(Id(id), name, addresses, updated);

    public Task<NeighborCard> ThisPcAsync() => Task.FromResult(ThisPc);

    public NeighborCard? InPlace { get; set; }

    public Task<NeighborCard?> CardInPlaceAsync(string id) => Task.FromResult(InPlace);

    public async Task RefreshAsync()
    {
        Refreshes++;
        if (Gate is { } gate)
        {
            await gate.Task;
        }
    }

    public Task<bool> RemoveAsync(string id)
    {
        Removed.Add(id);
        List.RemoveAll(card => card.Id == id);
        return Task.FromResult(true);
    }

    public void Raise() => CardsChanged?.Invoke(this, EventArgs.Empty);

    public event EventHandler? OnlineChanged;

    /// <summary>The PCs a test says are online.</summary>
    public HashSet<string> Online { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool IsOnline(string? id) => id is not null && Online.Contains(id);

    /// <summary>Whether a test has the direct connection on (WP6).</summary>
    public bool DirectIsOn { get; set; }

    public void RaiseOnline() => OnlineChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>0.18.0 plan 42 WP2: the Neighbors map's rows, words and states, without a window.</summary>
public sealed class NeighborMapTests
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("Map", TimeSpan.FromHours(8), "Map", "Map");

    private static readonly DateTimeOffset Now = new(2026, 12, 4, 15, 0, 0, TimeSpan.FromHours(8));

    private static NeighborMapViewModel Map(FakeNeighbors neighbors) => new(neighbors, () => Now, Zone);

    [Fact]
    public void A_row_says_online_or_offline_only_while_the_direct_connection_is_on_and_its_spoken_name_ends_with_the_word()
    {
        // 0.19.0 plan 44 WP6.
        var neighbors = new FakeNeighbors();
        neighbors.List.Add(FakeNeighbors.Card('a', "Desk", Now.AddHours(-2), "10.0.0.2"));
        neighbors.List.Add(FakeNeighbors.Card('b', "Laptop", null));
        using var map = Map(neighbors);
        Assert.All(map.Rows, row => Assert.False(row.ShowsState));
        Assert.Equal(map.Rows[0].Name + ", " + map.Rows[0].Line2, map.Rows[0].SpokenName); // as in 0.18.0

        neighbors.DirectIsOn = true;
        neighbors.Online.Add(FakeNeighbors.Id('a'));
        map.SelectedRow = map.Rows[1];
        neighbors.RaiseOnline();
        Assert.Equal([(true, true, Strings.Neighbors_Online), (true, false, Strings.Neighbors_Offline)], map.Rows.Select(row => (row.ShowsState, row.IsOnline, row.State)));
        Assert.EndsWith(", " + Strings.Neighbors_Online, map.Rows[0].SpokenName, StringComparison.Ordinal);
        Assert.Equal($"Laptop, {Strings.Neighbors_NoAddress}, {Strings.Neighbors_Offline}", map.Rows[1].SpokenName);
        Assert.Equal("Laptop", map.SelectedRow?.Name); // kept across the change

        neighbors.DirectIsOn = false;
        neighbors.RaiseOnline();
        Assert.All(map.Rows, row => Assert.Equal((false, string.Empty), (row.ShowsState, row.State)));
    }

    [Fact]
    public void Rows_are_by_name_ignoring_case_with_the_first_address_and_when_each_card_was_updated()
    {
        var neighbors = new FakeNeighbors();
        neighbors.List.Add(FakeNeighbors.Card('b', "laptop", Now.AddDays(-1), "10.0.0.7", "fd00::7"));
        neighbors.List.Add(FakeNeighbors.Card('a', "Desk", Now.AddHours(-2)));
        neighbors.List.Add(FakeNeighbors.Card('c', "Attic", null, "10.0.0.9"));

        using var map = Map(neighbors);

        Assert.Equal(["Attic", "Desk", "laptop"], map.Rows.Select(row => row.Name));
        Assert.Equal("10.0.0.9", map.Rows[0].Line2); // no time on the card: the address alone
        Assert.Equal(Strings.Neighbors_NoAddress + " · " + string.Format(CultureInfo.CurrentCulture, Strings.Neighbors_Updated, NeighborMapViewModel.UpdatedWords(Now.AddHours(-2), Now, Zone)), map.Rows[1].Line2);
        Assert.Equal("10.0.0.7 · " + string.Format(CultureInfo.CurrentCulture, Strings.Neighbors_Updated, Strings.Names_Yesterday.ToLower(CultureInfo.CurrentCulture)), map.Rows[2].Line2);
        Assert.Equal((null, "10.0.0.7"), (map.Rows[1].FirstAddress, map.Rows[2].FirstAddress));
        Assert.Equal(map.Rows[2].Name + ", " + map.Rows[2].Line2, map.Rows[2].SpokenName);

        var lines = map.Rows[2].ToolTip.Split(Environment.NewLine);
        Assert.Equal(["10.0.0.7", "fd00::7"], lines[..2]); // every address, one per line
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.Neighbors_Updated, Now.AddDays(-1).ToOffset(TimeSpan.FromHours(8)).DateTime.ToString("F", CultureInfo.CurrentCulture)), lines[2]);
        Assert.Equal(
            [Strings.Neighbors_NoAddress, string.Format(CultureInfo.CurrentCulture, Strings.Neighbors_Updated, new DateTime(2026, 12, 4, 13, 0, 0).ToString("F", CultureInfo.CurrentCulture))],
            map.Rows[1].ToolTip.Split(Environment.NewLine));

        Assert.Equal(("STUDY", "192.168.1.20"), (map.ThisPcName, map.ThisPcAddress)); // this PC is never a row
        Assert.Equal((true, false, true, false, false), (map.HasPlace, map.NeedsSync, map.HasRows, map.ShowsNone, map.Scrolls));
    }

    [Fact]
    public void A_row_whose_card_says_its_PC_does_not_receive_has_the_tag_and_says_it()
    {
        // 0.20.0 plan 51 WP3: only a card that says false; one from before 0.20.0 (no field) or one that says true has none.
        var neighbors = new FakeNeighbors { DirectIsOn = true };
        neighbors.List.Add(FakeNeighbors.Card('a', "Attic", null, "10.0.0.9") with { Receives = false });
        neighbors.List.Add(FakeNeighbors.Card('b', "Desk", null, "10.0.0.8"));
        neighbors.List.Add(FakeNeighbors.Card('c', "Laptop", null, "10.0.0.7") with { Receives = true });

        using var map = Map(neighbors);

        Assert.Equal([true, false, false], map.Rows.Select(row => row.NotReceiving));
        Assert.Equal($"Attic, 10.0.0.9, {Strings.Neighbors_NotReceivingTag}, {Strings.Neighbors_Offline}", map.Rows[0].SpokenName);
        Assert.Equal($"Desk, 10.0.0.8, {Strings.Neighbors_Offline}", map.Rows[1].SpokenName);

        neighbors.List[1] = neighbors.List[1] with { Receives = false }; // the book saw that PC's card change
        neighbors.Raise();
        Assert.Equal([true, true, false], map.Rows.Select(row => row.NotReceiving));
    }

    [Fact]
    public void Updated_words_are_today_with_the_time_yesterday_days_ago_up_to_30_then_the_date()
    {
        string Words(DateTimeOffset when) => NeighborMapViewModel.UpdatedWords(when, Now, Zone);
        var culture = CultureInfo.CurrentCulture;

        Assert.Equal((Strings.Names_Today + " " + new DateTime(2026, 12, 4, 9, 30, 0).ToString("t", culture)).ToLower(culture), Words(new DateTimeOffset(2026, 12, 4, 1, 30, 0, TimeSpan.Zero)));
        Assert.Equal(Strings.Names_Yesterday.ToLower(culture), Words(Now.AddDays(-1)));
        Assert.Equal(string.Format(culture, Strings.Names_DaysAgo, 30).ToLower(culture), Words(Now.AddDays(-30)));
        Assert.Equal(new DateTime(2026, 11, 3).ToString("d", culture), Words(Now.AddDays(-31)));
    }

    [Fact]
    public void Before_sync_the_map_asks_for_it_and_with_no_other_PC_it_says_so()
    {
        var neighbors = new FakeNeighbors { HasPlace = false };
        using var map = Map(neighbors);
        Assert.Equal((false, true, false, false), (map.HasPlace, map.NeedsSync, map.ShowsNone, map.HasRows));

        neighbors.HasPlace = true;
        neighbors.Raise();
        Assert.Equal((true, false, true, false), (map.HasPlace, map.NeedsSync, map.ShowsNone, map.HasRows));
    }

    [Fact]
    public void The_map_follows_the_cards_and_keeps_the_selected_PC_and_scrolls_past_four_rows()
    {
        var neighbors = new FakeNeighbors();
        neighbors.List.Add(FakeNeighbors.Card('a', "B", Now));
        neighbors.List.Add(FakeNeighbors.Card('b', "D", Now));
        using var map = Map(neighbors);
        map.SelectedRow = map.Rows[1];

        neighbors.List.Add(FakeNeighbors.Card('c', "A", Now));
        neighbors.List.Add(FakeNeighbors.Card('d', "C", Now));
        neighbors.Raise();
        Assert.Equal(["A", "B", "C", "D"], map.Rows.Select(row => row.Name));
        Assert.Equal(FakeNeighbors.Id('b'), map.SelectedRow?.Id);
        Assert.False(map.Scrolls);

        neighbors.List.Add(FakeNeighbors.Card('e', "E", Now));
        neighbors.Raise();
        Assert.True(map.Scrolls);

        map.Dispose();
        neighbors.List.Clear();
        neighbors.Raise();
        Assert.Equal(5, map.Rows.Count); // no longer listening
    }

    [Fact]
    public async Task Refresh_is_busy_until_the_cards_were_read_and_a_second_one_waits_for_it()
    {
        var neighbors = new FakeNeighbors { Gate = new TaskCompletionSource() };
        using var map = Map(neighbors);

        var first = map.RefreshAsync();
        Assert.True(map.IsBusy);
        await map.RefreshAsync(); // ↻ is greyed: nothing more
        Assert.Equal(1, neighbors.Refreshes);

        neighbors.List.Add(FakeNeighbors.Card('a', "Desk", Now));
        neighbors.Gate.SetResult();
        await first;
        Assert.False(map.IsBusy);
        Assert.Equal(["Desk"], map.Rows.Select(row => row.Name));
    }

    [Fact]
    public async Task Removing_a_PC_deletes_its_card_and_takes_its_row_away()
    {
        var neighbors = new FakeNeighbors();
        neighbors.List.Add(FakeNeighbors.Card('a', "Desk", Now, "10.0.0.2"));
        using var map = Map(neighbors);

        Assert.True(await map.RemoveAsync(map.Rows[0]));
        Assert.Equal([FakeNeighbors.Id('a')], neighbors.Removed);
        Assert.Empty(map.Rows);
        Assert.True(map.ShowsNone);
    }
}
