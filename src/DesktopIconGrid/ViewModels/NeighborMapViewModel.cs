using System.Collections.ObjectModel;
using System.Globalization;
using DesktopIconGrid.Core.Storage;
using DesktopIconGrid.Core.Sync;
using DesktopIconGrid.Infrastructure;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;

namespace DesktopIconGrid.ViewModels;

/// <summary>One neighbour's row on the map: its name, its first address and when its card was updated, and whether it is online.</summary>
public sealed class NeighborRow
{
    /// <param name="online">Whether the PC is online over the direct connection; <see langword="null"/> while that is off (0.19.0 WP6).</param>
    public NeighborRow(NeighborCard card, DateTimeOffset now, TimeZoneInfo zone, bool? online = null)
    {
        ArgumentNullException.ThrowIfNull(card);
        Card = card;
        Online = online;
        var updated = card.Updated is { } when ? string.Format(CultureInfo.CurrentCulture, Strings.Neighbors_Updated, NeighborMapViewModel.UpdatedWords(when, now, zone)) : null;
        var address = card.Addresses.Count > 0 ? card.Addresses[0] : Strings.Neighbors_NoAddress;
        Line2 = updated is null ? address : address + " · " + updated;
        var lines = card.Addresses.Count > 0 ? card.Addresses.ToList() : [Strings.Neighbors_NoAddress];
        if (card.Updated is { } at)
        {
            lines.Add(string.Format(CultureInfo.CurrentCulture, Strings.Neighbors_Updated, TimeZoneInfo.ConvertTime(at, zone).DateTime.ToString("F", CultureInfo.CurrentCulture)));
        }

        ToolTip = string.Join(Environment.NewLine, lines);
    }

    public NeighborCard Card { get; }

    public string Id => Card.Id;

    public string Name => Card.Name;

    /// <summary>The first address (or <em>No address</em>), then when the card was updated.</summary>
    public string Line2 { get; }

    /// <summary>Every address, one per line, and the full date and time.</summary>
    public string ToolTip { get; }

    /// <summary>The address <em>Copy address</em> copies, or none.</summary>
    public string? FirstAddress => Card.Addresses.Count > 0 ? Card.Addresses[0] : null;

    /// <summary>Online over the direct connection, offline, or <see langword="null"/> while it is off: then the row says neither.</summary>
    public bool? Online { get; }

    public bool ShowsState => Online is not null;

    public bool IsOnline => Online == true;

    /// <summary><em>Online</em> or <em>Offline</em> beside the dot at the row's right end; empty while the direct connection is off.</summary>
    public string State => Online switch
    {
        true => Strings.Neighbors_Online,
        false => Strings.Neighbors_Offline,
        null => string.Empty,
    };

    /// <summary>What a screen reader says for the row: its name, its second line, and the state when it is shown.</summary>
    public string SpokenName => Online is null ? Name + ", " + Line2 : Name + ", " + Line2 + ", " + State;

    public override string ToString() => Name;
}

/// <summary>
/// Settings ▸ Send to PC / Sync ▸ Neighbors (0.18.0 plan 42 WP2): this PC at the left and a row for each other PC whose
/// card is in the sync place, by name. It follows the cards while the dialog is open; nothing here writes a setting, and
/// a removal or a refresh acts at once, as the names table's Save does.
/// </summary>
public sealed class NeighborMapViewModel : ObservableObject, IDisposable
{
    private readonly INeighbors _source;
    private readonly Func<DateTimeOffset> _now;
    private readonly TimeZoneInfo _zone;
    private string _thisPcName = string.Empty;
    private string _thisPcAddress = string.Empty;
    private bool _hasPlace;
    private bool _isBusy;
    private NeighborRow? _selectedRow;

    public NeighborMapViewModel(INeighbors source, Func<DateTimeOffset>? now = null, TimeZoneInfo? zone = null)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _now = now ?? (() => DateTimeOffset.Now);
        _zone = zone ?? TimeZoneInfo.Local;
        _source.CardsChanged += OnCardsChanged;
        _source.OnlineChanged += OnCardsChanged; // the rows' dots and words (0.19.0 WP6)
        Reload();
    }

    public ObservableCollection<NeighborRow> Rows { get; } = [];

    public NeighborRow? SelectedRow
    {
        get => _selectedRow;
        set => SetProperty(ref _selectedRow, value);
    }

    public string ThisPcName
    {
        get => _thisPcName;
        private set => SetProperty(ref _thisPcName, value);
    }

    /// <summary>This PC's first address, or <em>No address</em>.</summary>
    public string ThisPcAddress
    {
        get => _thisPcAddress;
        private set => SetProperty(ref _thisPcAddress, value);
    }

    /// <summary>Sync is set up: the map shows; else one hint and the way to the Sync window.</summary>
    public bool HasPlace
    {
        get => _hasPlace;
        private set
        {
            if (SetProperty(ref _hasPlace, value))
            {
                OnPropertyChanged(nameof(NeedsSync));
                OnPropertyChanged(nameof(ShowsNone));
            }
        }
    }

    public bool NeedsSync => !HasPlace;

    /// <summary>No other PC has shown itself: the list's place says so.</summary>
    public bool ShowsNone => HasPlace && Rows.Count == 0;

    public bool HasRows => Rows.Count > 0;

    /// <summary>More rows than the view holds (4): this PC's card stands at the top instead of the list's middle.</summary>
    public bool Scrolls => Rows.Count > 4;

    /// <summary>A refresh runs: ↻ waits and the group shows it is busy.</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    /// <summary>"today 14:02", "yesterday", "3 days ago" up to 30, then the date: the names table's words for a last use.</summary>
    public static string UpdatedWords(DateTimeOffset updated, DateTimeOffset now, TimeZoneInfo zone)
    {
        var when = LastUse.Of(updated, now, zone);
        var words = when.Kind switch
        {
            LastUseKind.Today => Strings.Names_Today + " " + when.Local.ToString("t", CultureInfo.CurrentCulture),
            LastUseKind.Yesterday => Strings.Names_Yesterday,
            LastUseKind.DaysAgo => string.Format(CultureInfo.CurrentCulture, Strings.Names_DaysAgo, when.Days),
            _ => when.Local.ToString("d", CultureInfo.CurrentCulture),
        };
        return words.ToLower(CultureInfo.CurrentCulture); // inside a sentence ("updated today 14:02"); Chinese has no case
    }

    /// <summary>The map as the cards say now; this PC's card is made on a worker.</summary>
    public void Reload()
    {
        HasPlace = _source.HasPlace;
        var selected = SelectedRow?.Id;
        Rows.Clear();
        var now = _now();
        foreach (var card in _source.Cards.OrderBy(card => card.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(card => card.Id, StringComparer.Ordinal))
        {
            Rows.Add(new NeighborRow(card, now, _zone, _source.DirectIsOn ? _source.IsOnline(card.Id) : null));
        }

        SelectedRow = Rows.FirstOrDefault(row => string.Equals(row.Id, selected, StringComparison.OrdinalIgnoreCase)); // kept across a change of the cards
        OnPropertyChanged(nameof(ShowsNone));
        OnPropertyChanged(nameof(HasRows));
        OnPropertyChanged(nameof(Scrolls));
        _ = LoadThisPcAsync();
    }

    /// <summary>↻: reads the cards again and shows them.</summary>
    public async Task RefreshAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            await _source.RefreshAsync();
        }
        finally
        {
            IsBusy = false;
            Reload();
        }
    }

    /// <summary>Removes the PC from Neighbors (asked first by the window).</summary>
    public async Task<bool> RemoveAsync(NeighborRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var removed = await _source.RemoveAsync(row.Id);
        Reload();
        return removed;
    }

    /// <summary>Whether the bar has a Computer icon for a PC (WP3); set by the dialog service, none in tests that do not give it.</summary>
    public Func<string, bool>? HasIcon { get; set; }

    /// <summary>Adds a Computer icon for a PC to the bar at once (WP3); set by the dialog service.</summary>
    public Func<NeighborCard, bool>? AddIcon { get; set; }

    /// <summary>The row's PC can be added as a Computer icon: there is a bar to add it to, and it has none there yet.</summary>
    public bool CanAddIcon(NeighborRow row) => row is not null && AddIcon is not null && HasIcon?.Invoke(row.Id) != true;

    /// <summary><em>Add to the bar as a Computer icon</em>: at once, kept whatever Settings' Save or Cancel does.</summary>
    public bool AddIconFor(NeighborRow row) => row is not null && CanAddIcon(row) && AddIcon!(row.Card);

    public void Dispose()
    {
        _source.CardsChanged -= OnCardsChanged;
        _source.OnlineChanged -= OnCardsChanged;
    }

    private void OnCardsChanged(object? sender, EventArgs e) => Reload();

    private async Task LoadThisPcAsync()
    {
        try
        {
            var card = await _source.ThisPcAsync();
            ThisPcName = card.Name;
            ThisPcAddress = card.Addresses.Count > 0 ? card.Addresses[0] : Strings.Neighbors_NoAddress;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ThisPcAddress = Strings.Neighbors_NoAddress;
        }
    }
}
