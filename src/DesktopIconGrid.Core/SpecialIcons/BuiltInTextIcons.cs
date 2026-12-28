using DesktopIconGrid.Core.Models;

namespace DesktopIconGrid.Core.SpecialIcons;

/// <summary>
/// The pictures of special icons that have no drawing of their own (0.12.0, the review session's design A3): one-colour
/// symbols that fit the tile, like the rest of the bar, in place of the colour emoji of 0.10.0 and 0.11.0. An icon
/// that still has exactly the emoji an older version gave it is drawn with the symbol and is not rewritten in the
/// layout (<see cref="IsOlderDefault"/>); a text icon chosen in any other way is left alone.
/// </summary>
public static class BuiltInTextIcons
{
    /// <summary>Send to PC: the paper plane (Send, E724).</summary>
    public static TextIcon SendToDevice { get; } = SymbolCatalog.Icon(SymbolCatalog.Find("")!);

    /// <summary>Voice: the microphone (E720).</summary>
    public static TextIcon Voice { get; } = SymbolCatalog.Icon(SymbolCatalog.Find("")!);

    /// <summary>Computer: the PC (E977), as on the Neighbors map (0.18.0 plan 42 WP3).</summary>
    public static TextIcon Computer { get; } = SymbolCatalog.Icon(SymbolCatalog.Find("\uE977")!);

    /// <summary>
    /// This PC's name (0.19.0 plan 48): the PC (E977), stored in a new icon only for a version before 0.19.0, which does not
    /// know the kind and draws an icon's own text icon in place of the placeholder; this version draws the name instead
    /// (<see cref="IsStandIn"/>).
    /// </summary>
    public static TextIcon PcName { get; } = SymbolCatalog.Icon(SymbolCatalog.Find("\uE977")!);

    /// <summary>Drive mapping: MapDrive (E8CE, 0.20.0 plan 52), drawn as a symbol though the picker's table does not have it.</summary>
    public static TextIcon Drives { get; } = new("\uE8CE", SymbolCatalog.FontFamily, SymbolCatalog.FontSize, Fit: true);

    /// <summary>What 0.10.0 and 0.11.0 stored for a new Send to PC icon: the outbox emoji at 22.</summary>
    private static readonly TextIcon OlderSendToDevice = new("\U0001F4E4", "Segoe UI Emoji", 22);

    /// <summary>What 0.11.0 stored for a new Voice icon: the microphone emoji at 22.</summary>
    private static readonly TextIcon OlderVoice = new("\U0001F3A4", "Segoe UI Emoji", 22);

    /// <summary>The picture special icons of <paramref name="kind"/> have when they have no text icon, if any.</summary>
    public static TextIcon? For(string? kind) => kind switch
    {
        SpecialIconKinds.SendToDevice => SendToDevice,
        SpecialIconKinds.Voice => Voice,
        SpecialIconKinds.Computer => Computer,
        SpecialIconKinds.Drives => Drives,
        _ => null,
    };

    /// <summary>
    /// Whether <paramref name="icon"/> is the picture a new icon of <paramref name="kind"/> carries only for older versions
    /// (<see cref="PcName"/>), which this version does not draw: the tile shows what the kind draws instead. A text icon
    /// chosen in any other way is drawn as any other.
    /// </summary>
    public static bool IsStandIn(string? kind, TextIcon? icon) =>
        icon is { ExtensionData: null } && string.Equals(kind, SpecialIconKinds.PcName, StringComparison.OrdinalIgnoreCase) && icon == PcName;

    /// <summary>
    /// Whether <paramref name="icon"/> is exactly what an older version stored for a new icon of <paramref name="kind"/>
    /// (that text, that font, size 22, not bold, no colour): it is drawn as <see cref="For"/> instead.
    /// </summary>
    public static bool IsOlderDefault(string? kind, TextIcon? icon) => icon is { ExtensionData: null } && kind switch
    {
        SpecialIconKinds.SendToDevice => icon == OlderSendToDevice,
        SpecialIconKinds.Voice => icon == OlderVoice,
        _ => false,
    };
}
