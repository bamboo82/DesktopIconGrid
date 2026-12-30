using System.Globalization;
using DesktopIconGrid.Core.Launching;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.SpecialIcons;
using DesktopIconGrid.Core.Sync;
using DesktopIconGrid.Resources;

namespace DesktopIconGrid.SpecialIcons;

/// <summary>What This PC's name tile says now (0.19.0 plan 48), read when it is drawn again.</summary>
/// <param name="Name">This PC's name as Settings has it (<see cref="SyncSettings.DeviceName"/>).</param>
/// <param name="Id">This PC's device id.</param>
/// <param name="Addresses">Its addresses as its own card lists them; <see langword="null"/> while it shares no card.</param>
/// <param name="Online">How many PCs are online over the direct connection; <see langword="null"/> while that is off.</param>
public sealed record ThisPcFacts(string Name, string Id, IReadOnlyList<string>? Addresses = null, int? Online = null);

/// <summary>
/// This PC's name as a tile (0.19.0 plan 48): a widget like the clock, with no settings of its own. Every PC draws its own
/// name, never synced with the item, and follows a rename at once (<see cref="Refresh"/>). A click or Enter opens Settings on
/// the tab where the name is changed, with the name selected; its menu has 文字外觀… and Copy name.
/// </summary>
public sealed class PcNameHandler(Func<ThisPcFacts> facts, Action openSettings, Action<string> copy) : ISpecialIconHandler
{
    private readonly List<GaugeState> _states = []; // the tiles drawn now, the bar's and the pointer window's; dispatcher only

    public string Kind => SpecialIconKinds.PcName;

    public string DisplayName => Strings.Add_PcName;

    public string Description => Strings.PcName_Desc;

    /// <summary>The name takes a look of its own (P4): 文字外觀… with the part called 電腦名稱.</summary>
    public bool HasTextLook => true;

    /// <summary>
    /// Under the caption 這台電腦; with the PC glyph, which a version before 0.19.0 draws (it does not know the kind) and this
    /// one does not (<see cref="BuiltInTextIcons.IsStandIn"/>).
    /// </summary>
    public SpecialIconItem CreateItem() => new() { Name = Strings.Add_PcNameCaption, Kind = Kind, TextIcon = BuiltInTextIcons.PcName };

    public GaugeState? CreateState(SpecialIconItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var state = new GaugeState(item.Name, GaugeStyle.Number, warningAt: 101, criticalAt: 101, string.Empty) { IsName = true, CaptionIsName = true };
        Draw(state, facts());
        _states.Add(state);
        state.Detached += (_, _) => _states.Remove(state);
        return state;
    }

    /// <summary>Every tile says the name, the id and the rest again: a rename, a card read, a PC online or not, the bar's font.</summary>
    public void Refresh()
    {
        var now = facts();
        foreach (var state in _states.ToList())
        {
            Draw(state, now);
            state.Refit();
        }
    }

    /// <summary>The name in the tile, and the tooltip's lines under the caption.</summary>
    internal static void Draw(GaugeState state, ThisPcFacts facts)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(facts);
        state.LabelText = Shown(facts);
        state.Update(null, string.Join("\n", Lines(facts)));
    }

    /// <summary>The name as every other place shows this PC (the one name rule of 0.14.0): printable, never empty.</summary>
    internal static string Shown(ThisPcFacts facts) =>
        FolderInbox.ShownName(facts.Name, facts.Id.Length >= 8 ? facts.Id : facts.Id.PadRight(8, '?'));

    /// <summary>P6: the name; the start of the id; the addresses its card lists (none without a card); how many are online.</summary>
    internal static IReadOnlyList<string> Lines(ThisPcFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var lines = new List<string>
        {
            Shown(facts),
            string.Format(CultureInfo.CurrentCulture, Strings.PcName_Id, facts.Id[..Math.Min(8, facts.Id.Length)]),
        };
        if (facts.Addresses is { } addresses)
        {
            lines.AddRange(addresses.Count > 0 ? addresses : [Strings.Neighbors_NoAddress]);
        }

        if (facts.Online is { } online)
        {
            lines.Add(string.Format(CultureInfo.CurrentCulture, Strings.PcName_Online, online));
        }

        return lines;
    }

    /// <summary>P7: Settings on 傳送到電腦/同步, with the name box focused and its text selected.</summary>
    public LaunchResult Activate(SpecialIconItem item, ActivationModifiers modifiers)
    {
        openSettings();
        return LaunchResult.Started;
    }

    /// <summary>Nothing to set: a new one is added as it is; Properties on one does nothing, as for the Voice icon.</summary>
    public bool ShowProperties(SpecialIconItem item, bool isNew) => isNew;

    /// <summary>Copy name, above Remove where a special icon's own entries are.</summary>
    public IReadOnlyList<SpecialIconAction> GetActions(SpecialIconItem item) =>
        [new SpecialIconAction(Strings.PcName_Copy, () => copy(Shown(facts())))];
}
