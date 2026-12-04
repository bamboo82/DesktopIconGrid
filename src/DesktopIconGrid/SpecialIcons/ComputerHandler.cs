using System.Globalization;
using System.Windows;
using DesktopIconGrid.Core.Launching;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.SpecialIcons;
using DesktopIconGrid.Core.Sync;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;
using DesktopIconGrid.ViewModels;
using DesktopIconGrid.Views;

namespace DesktopIconGrid.SpecialIcons;

/// <summary>What a Computer icon knows of its PC now: the card, and whether it is this PC or gone from Neighbors.</summary>
/// <param name="Card">The PC's card as read now, else as the icon last saw it; <see langword="null"/> for an icon without a PC.</param>
/// <param name="IsThisPc">The icon stands for the PC it is shown on.</param>
/// <param name="IsAway">The cards were read and the PC's is not among them: <em>not in Neighbors</em>.</param>
public sealed record ComputerView(NeighborCard? Card, bool IsThisPc, bool IsAway);

/// <summary>
/// The Computer icon (0.18.0 plan 42 WP3): one of the user's other PCs, added from the Neighbors map's menu only. Its
/// identity is the PC's device id; its caption is the PC's name, following a renamed PC until the user renames the icon
/// (review 57 Q2) in the names table, whose original name is the PC's name as last seen. Two states: known, and not in Neighbors (the glyph at 45 %, a line in
/// the tooltip). Nothing is sent to an address and nothing probes the network: whether the PC is on comes later (0.19.0).
/// </summary>
public sealed class ComputerHandler(INeighbors neighbors, Func<string?> thisPcId, Func<Window?> ownerProvider) : ISpecialIconHandler
{
    public string Kind => SpecialIconKinds.Computer;

    public string DisplayName => Strings.Special_Computer_Name;

    public string Description => Strings.Special_Computer_Desc;

    /// <summary>Not in the menus' list: an icon is made for a PC on the map (<see cref="ComputerIcons.Make"/>).</summary>
    public bool IsOffered => false;

    public SpecialIconItem CreateItem() => new() { Name = DisplayName, Kind = Kind, TextIcon = BuiltInTextIcons.Computer };

    /// <summary>An icon whose text icon was taken away is drawn with the PC glyph all the same.</summary>
    public TextIcon? DefaultTextIcon => BuiltInTextIcons.Computer;

    public GaugeState? CreateState(SpecialIconItem item) => null;

    /// <summary>The icon's PC as the cards say now.</summary>
    public ComputerView View(SpecialIconItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (ComputerIcons.IdOf(item) is not { } id)
        {
            return new ComputerView(null, false, false);
        }

        var isThisPc = string.Equals(id, thisPcId(), StringComparison.OrdinalIgnoreCase);
        var live = neighbors.Cards.FirstOrDefault(card => string.Equals(card.Id, id, StringComparison.OrdinalIgnoreCase));
        return new ComputerView(live ?? ComputerIcons.LastSeen(item), isThisPc, !isThisPc && live is null && neighbors.HasRead);
    }

    public bool IsFaded(SpecialIconItem item) => View(item).IsAway;

    public string? OriginalName(SpecialIconItem item) => View(item).Card?.Name;

    /// <summary>Under the name: <em>(this PC)</em> on its own PC, each address (or <em>No address</em>), when its card was updated, and whether it is gone from Neighbors.</summary>
    public string? GetToolTip(SpecialIconItem item) => string.Join(Environment.NewLine, Lines(View(item), DateTimeOffset.Now, TimeZoneInfo.Local));

    internal static IReadOnlyList<string> Lines(ComputerView view, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(view);
        var lines = new List<string>();
        if (view.IsThisPc)
        {
            lines.Add(Strings.Computer_ThisPc);
        }

        lines.AddRange(view.Card is { Addresses.Count: > 0 } card ? card.Addresses : [Strings.Neighbors_NoAddress]);
        if (view.Card?.Updated is { } updated)
        {
            lines.Add(string.Format(CultureInfo.CurrentCulture, Strings.Neighbors_Updated, NeighborMapViewModel.UpdatedWords(updated, now, zone)));
        }

        if (view.IsAway)
        {
            lines.Add(Strings.Computer_NotInNeighbors);
        }

        return lines;
    }

    /// <summary>A click (or what the voice starts): a small window with the name, the addresses to copy, and when the card was updated.</summary>
    public LaunchResult Activate(SpecialIconItem item, ActivationModifiers modifiers)
    {
        var window = new ComputerWindow(item.Name, View(item), DateTimeOffset.Now, TimeZoneInfo.Local);
        if (ownerProvider() is { IsLoaded: true } owner)
        {
            window.Owner = owner;
        }

        window.ShowDialog();
        return LaunchResult.Started;
    }

    /// <summary>Nothing to set: a new one is added as it is; Properties on one does nothing, as for the Voice icon.</summary>
    public bool ShowProperties(SpecialIconItem item, bool isNew) => isNew;

    /// <summary>Files dropped on it are taken, so they are not added to the bar, and refused with a notice: not sent to a Send to PC icon's PC.</summary>
    public bool AcceptsFileDrops(SpecialIconItem item) => true;

    public Task<LaunchResult> DropFilesAsync(SpecialIconItem item, IReadOnlyList<string> paths) =>
        Task.FromResult(LaunchResult.Failure(Strings.Computer_NoDrop));
}
