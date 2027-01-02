using System.Windows.Media;
using DesktopIconGrid.Core.Launching;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Plugins;
using DesktopIconGrid.Resources;

namespace DesktopIconGrid.SpecialIcons;

[Flags]
public enum ActivationModifiers
{
    None = 0,
    Control = 1,
    Shift = 2,
    Alt = 4,

    /// <summary>A middle click: start another instance, like the taskbar's middle click.</summary>
    NewInstance = 8,
}

/// <summary>An extra context-menu entry a special icon offers.</summary>
public sealed record SpecialIconAction(string Header, Action Execute, bool IsEnabled = true, bool IsChecked = false);

/// <summary>Behaviour of one special icon kind. Handlers are registered in <see cref="SpecialIconRegistry"/>.</summary>
public interface ISpecialIconHandler
{
    string Kind { get; }

    /// <summary>Menu caption, e.g. "CPU usage".</summary>
    string DisplayName { get; }

    string Description { get; }

    /// <summary>A new item with sensible defaults (shown in the properties dialog before it is added).</summary>
    SpecialIconItem CreateItem();

    /// <summary>Live state the icon template binds to, or <see langword="null"/> when the kind has none.</summary>
    GaugeState? CreateState(SpecialIconItem item);

    /// <summary>The default icon image; <see langword="null"/> shows the placeholder (or the gauge when one is visible).</summary>
    ImageSource? GetIcon(SpecialIconItem item) => null;

    /// <summary>
    /// The glyph drawn for an icon of this kind that has neither its own picture nor its own text icon, such as one made
    /// before the kind had a glyph (review 27 S5); <see langword="null"/> for the placeholder. Nothing is written into
    /// the layout for it.
    /// </summary>
    TextIcon? DefaultTextIcon => null;

    /// <summary>Extra tooltip line shown when no gauge detail is visible.</summary>
    string? GetToolTip(SpecialIconItem item) => null;

    /// <summary>
    /// The kind is in the menus' list of special icons. The Computer icon is not: it is added only from the Neighbors map,
    /// for a PC there (0.18.0 plan 42 WP3).
    /// </summary>
    bool IsOffered => true;

    /// <summary>The icon's glyph is drawn faded (45 %): a Computer icon whose PC is not in Neighbors any more.</summary>
    bool IsFaded(SpecialIconItem item) => false;

    /// <summary>A dot at the tile's lower right: a Computer icon whose PC is online over the direct connection (0.19.0 WP6).</summary>
    bool IsOnline(SpecialIconItem item) => false;

    /// <summary>The names table's original name and the search's other name; <see langword="null"/> for the kind's name.</summary>
    string? OriginalName(SpecialIconItem item) => null;

    /// <summary>
    /// The icon draws text of its own on its tile, whose look (font, size, bold, colour, plate, up or down) can be set:
    /// 文字外觀… in its menu and in its own window (0.15.0 WP7b, <see cref="SpecialIconItem.TextLook"/>). The clock, the
    /// monitors and the command tile; the icons that draw a glyph or a picture do not.
    /// </summary>
    bool HasTextLook => false;

    /// <summary>Single click / Enter, with the modifier keys held at the time.</summary>
    LaunchResult Activate(SpecialIconItem item, ActivationModifiers modifiers);

    /// <summary>Shows the kind-specific properties dialog, editing <paramref name="item"/> in place. True when saved.</summary>
    bool ShowProperties(SpecialIconItem item, bool isNew);

    bool AcceptsFileDrops(SpecialIconItem item) => false;

    Task<LaunchResult> DropFilesAsync(SpecialIconItem item, IReadOnlyList<string> paths) =>
        Task.FromResult(LaunchResult.Failure(Strings.Special_NoFiles));

    /// <summary>A text dropped on the icon means something to it: a plugin's tile, which may be told any (0.21.0 plan 56).</summary>
    bool AcceptsTextDrops(SpecialIconItem item) => false;

    LaunchResult DropText(SpecialIconItem item, string text) => LaunchResult.Failure(Strings.Special_NoFiles);

    /// <summary>
    /// Each click counts, also one right after another, which is otherwise a double click made by habit and starts nothing twice.
    /// </summary>
    bool TakesEveryClick => false;

    /// <summary>Its menu lines are somebody else's and stand in a submenu of this name, first in the menu; <see langword="null"/> for the bar's own.</summary>
    string? ActionsMenuName(SpecialIconItem item) => null;

    /// <summary>What kind of icon this one is, in words.</summary>
    string KindNameOf(SpecialIconItem item) => DisplayName;

    /// <summary>What a screen reader is told before the tooltip: what the icon shows, where that is not in the tooltip.</summary>
    string? SpokenText(SpecialIconItem item) => null;

    /// <summary>
    /// After <see cref="ShowProperties"/> said yes: puts the edit on the bar with <paramref name="store"/>, and with it what the handler keeps
    /// beside the layout. <see langword="null"/>: the edit is thrown away, as the bar was replaced meanwhile, and nothing of it is kept.
    /// </summary>
    void StoreEdit(SpecialIconItem item, Action? store) => store?.Invoke();

    /// <summary>True when Ctrl+V on the focused icon means something (a bucket uploads what the clipboard holds).</summary>
    bool AcceptsPaste(SpecialIconItem item) => false;

    Task<LaunchResult> PasteAsync(SpecialIconItem item) =>
        Task.FromResult(LaunchResult.Failure(Strings.Special_NoFiles));

    /// <summary>The mouse wheel turned over the icon (<paramref name="notches"/>: up is positive). True when the icon used it.</summary>
    bool Wheel(SpecialIconItem item, int notches) => false;

    IReadOnlyList<SpecialIconAction> GetActions(SpecialIconItem item) => [];

    /// <summary>True when pressing and holding the icon (rather than clicking) means something.</summary>
    bool SupportsPressAndHold(SpecialIconItem item) => false;

    /// <summary>The button has been held down long enough to count as a hold. Returns false when nothing started (then the release is an ordinary click).</summary>
    bool HoldStarted(SpecialIconItem item) => false;

    /// <summary>The button was released after <see cref="HoldStarted"/>.</summary>
    void HoldEnded(SpecialIconItem item)
    {
    }
}

/// <summary>
/// Looks up handlers by kind; unknown kinds get a placeholder handler. The built-in kinds stand from the start to the end; plugins' come and
/// go while the bar runs (0.21.0 plan 56).
/// </summary>
public sealed class SpecialIconRegistry
{
    private readonly Dictionary<string, ISpecialIconHandler> _handlers;

    public SpecialIconRegistry(IEnumerable<ISpecialIconHandler> handlers)
    {
        Handlers = handlers.ToList();
        _handlers = Handlers.ToDictionary(h => h.Kind, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The built-in handlers in menu order.</summary>
    public IReadOnlyList<ISpecialIconHandler> Handlers { get; }

    /// <summary>
    /// The one handler of every plugin's tile, of a kind that is here or not: a tile shows by itself how its plugin stands, so none is made
    /// anew when a plugin comes or goes.
    /// </summary>
    public ISpecialIconHandler? ForPlugins { get; init; }

    /// <summary>The plugins' kinds of which a tile can be added now; a menu asks when it opens.</summary>
    public IReadOnlyList<ISpecialIconHandler> PluginKinds { get; set; } = [];

    /// <summary>The plugins that wait for their approval, for the same menu.</summary>
    public IReadOnlyList<Core.Plugins.PluginManifest> PluginsWaiting { get; set; } = [];

    public ISpecialIconHandler Resolve(string? kind) =>
        kind is null ? UnknownSpecialIconHandler.Instance
        : _handlers.TryGetValue(kind.Trim(), out var handler) ? handler
        : ForPlugins is not null && PluginTile.Parse(kind) is not null ? ForPlugins
        : UnknownSpecialIconHandler.Instance;
}

/// <summary>Stands in for kinds this version does not know (for example a layout written by a newer version).</summary>
public sealed class UnknownSpecialIconHandler : ISpecialIconHandler
{
    public static readonly UnknownSpecialIconHandler Instance = new();

    public string Kind => string.Empty;

    public string DisplayName => Strings.Special_UnknownName;

    public string Description => Strings.Special_UnknownDesc;

    public SpecialIconItem CreateItem() => new() { Name = DisplayName };

    public GaugeState? CreateState(SpecialIconItem item) => null;

    public LaunchResult Activate(SpecialIconItem item, ActivationModifiers modifiers) => LaunchResult.Failure(Description);

    public bool ShowProperties(SpecialIconItem item, bool isNew) => false;
}
