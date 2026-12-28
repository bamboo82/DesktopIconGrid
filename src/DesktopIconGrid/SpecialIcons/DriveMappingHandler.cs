using DesktopIconGrid.Core.Launching;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.SpecialIcons;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;

namespace DesktopIconGrid.SpecialIcons;

/// <summary>
/// The Drive mapping icon (0.20.0 plan 52 WP3): a click opens the window of this PC's drive list. The icon holds no
/// settings, so one that came with a synced bar opens the list of the PC it is on.
/// </summary>
public sealed class DriveMappingHandler(DriveService drives, Action openWindow) : ISpecialIconHandler
{
    /// <summary>The mappings the tooltip names before "…".</summary>
    internal const int LinesInToolTip = 6;

    public string Kind => SpecialIconKinds.Drives;

    public string DisplayName => Strings.Special_Drives_Name;

    public string Description => Strings.Special_Drives_Desc;

    public SpecialIconItem CreateItem() => new() { Name = Strings.Special_Drives_Name, Kind = Kind, TextIcon = BuiltInTextIcons.Drives };

    public TextIcon? DefaultTextIcon => BuiltInTextIcons.Drives;

    public GaugeState? CreateState(SpecialIconItem item) => null;

    public string? GetToolTip(SpecialIconItem item)
    {
        var mappings = drives.List.Mappings;
        if (mappings.Count == 0)
        {
            return null; // the kind's description
        }

        var lines = mappings.Take(LinesInToolTip)
            .Select(mapping => $"{mapping.Drive} {(drives.IsConnected(mapping) ? Strings.Drives_Connected : Strings.Drives_NotConnected)}");
        return string.Join(Environment.NewLine, mappings.Count > LinesInToolTip ? lines.Append("…") : lines);
    }

    /// <summary>The dot at the tile's lower right: every drive of the list is there.</summary>
    public bool IsOnline(SpecialIconItem item) => drives.AllConnected;

    public LaunchResult Activate(SpecialIconItem item, ActivationModifiers modifiers)
    {
        openWindow();
        return LaunchResult.Started;
    }

    public bool ShowProperties(SpecialIconItem item, bool isNew) => isNew; // nothing to ask: a new one is simply added

    public IReadOnlyList<SpecialIconAction> GetActions(SpecialIconItem item) =>
    [
        new(Strings.Drives_ConnectAll, () => _ = drives.ConnectAllAsync(), drives.List.Mappings.Any(mapping => !drives.IsConnected(mapping))),
        new(Strings.Drives_DisconnectAll, () => _ = drives.DisconnectAllAsync(), drives.List.Mappings.Any(drives.IsConnected)),
        new(Strings.Drives_Open, openWindow),
    ];
}
