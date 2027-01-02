using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using DesktopIconGrid.Core.Launching;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.SpecialIcons;
using DesktopIconGrid.Infrastructure;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;
using DesktopIconGrid.SpecialIcons;

namespace DesktopIconGrid.ViewModels;

/// <summary>One icon on the bar or inside a group popup.</summary>
public sealed class ItemViewModel : ObservableObject
{
    private ImageSource? _image;
    private int _imageRequest;
    private bool _isDropTarget;
    private ItemListViewModel? _children;
    private GaugeState? _gauge;
    private bool _isSearchDimmed;
    private bool _isSearchSelected;
    private bool _isLaunching;
    private MissingState _missing;
    private ImageSource? _greyImage;
    private ImageSource? _greyOf;
    private HealthLight? _health;
    private string? _healthKey;

    public ItemViewModel(LauncherViewModel root, LauncherItem model)
    {
        Root = root;
        Model = model;

        ActivateCommand = new RelayCommand(() => Root.Activate(this, anchor: null));
        PropertiesCommand = new RelayCommand(() => Root.EditItem(this));
        RemoveCommand = new RelayCommand(() => Root.RemoveItem(this));
        ToggleMultiLaunchCommand = new RelayCommand(() => Root.ToggleMultiLaunch(this), () => IsShortcut);
        OpenLocationCommand = new RelayCommand(() => Root.RevealItem(this), () => IsShortcut);
        NewShortcutAfterCommand = new RelayCommand(() => Root.NewShortcutAfter(this));
        NewGroupAfterCommand = new RelayCommand(() => Root.NewGroupAfter(this), () => IsAtRoot);
        AddAppAfterCommand = new RelayCommand(() => Root.AddAppAfter(this));
        ImportAfterCommand = new RelayCommand(() => Root.ImportAfter(this));
        ShowLogCommand = new RelayCommand(() => Root.ShowLog(this), () => CapturesLog);
        RepairCommand = new RelayCommand(() => Root.RepairItem(this), () => IsShortcut && !IsStack);
        ApproveHealthCheckCommand = new RelayCommand(() => Root.ApproveHealthCheck(this), () => IsHealthPaused);
        RebuildGauge();
        RebuildHealth();
    }

    public LauncherViewModel Root { get; }

    /// <summary>The live core object; edits go through <see cref="LauncherViewModel"/>.</summary>
    public LauncherItem Model { get; }

    public Guid Id => Model.Id;

    public bool IsGroup => Model is GroupItem;

    public bool IsShortcut => Model is ShortcutItem;

    public bool IsSpecial => Model is SpecialIconItem;

    // ----- separators and colour tags ---------------------------------------------------------

    public bool IsSeparator => Model is SeparatorItem;

    /// <summary>The kind of separator this version draws (<see cref="SeparatorItem.EffectiveKind"/>); empty for other items.</summary>
    public string SeparatorKind => (Model as SeparatorItem)?.EffectiveKind ?? string.Empty;

    public bool IsLineSeparator => SeparatorKind == SeparatorItem.Line;

    public bool IsGapSeparator => SeparatorKind == SeparatorItem.Gap;

    public bool IsLabelSeparator => SeparatorKind == SeparatorItem.Label;

    /// <summary>A line that starts a new row, across the bar (0.14.0).</summary>
    public bool IsRowLineSeparator => SeparatorKind == SeparatorItem.RowLine;

    /// <summary>An upright line that is the first thing of a new row (0.14.0).</summary>
    public bool IsRowHeadSeparator => SeparatorKind == SeparatorItem.RowHead;

    /// <summary>A plain divider is drawn: a line, or a row-start line (the box's shape decides upright or flat).</summary>
    public bool ShowsDivider => IsLineSeparator || IsRowHeadSeparator;

    /// <summary>A row line with a caption: the text, then the line.</summary>
    public bool HasRowLineText => IsRowLineSeparator && !string.IsNullOrWhiteSpace(Name);

    /// <summary>A row line's caption look (0.15.0 WP7b), or <see langword="null"/> for the caption as before.</summary>
    public TextLook? CaptionLook => (Model as SeparatorItem)?.CaptionLook;

    /// <summary>A row line's caption drawn as before 0.15.0: the template's own text, untouched.</summary>
    public bool HasPlainRowLineText => HasRowLineText && CaptionLook is null;

    /// <summary>A row line's caption drawn with a look of its own (<see cref="Views.LookedText"/>).</summary>
    public bool HasLookedRowLineText => HasRowLineText && CaptionLook is not null;

    /// <summary>The widget draws text of its own whose look can be set: 文字外觀… is in its menu (0.15.0 WP7b).</summary>
    public bool CanEditTextLook => Model is SpecialIconItem && SpecialHandler.HasTextLook;

    /// <summary>
    /// A widget's name look (0.16.0 WP4), on the widgets whose 文字外觀… has it; <see langword="null"/> for the name as before.
    /// </summary>
    public TextLook? NameLook => CanEditTextLook ? (Model as SpecialIconItem)?.NameLook : null;

    /// <summary>The name under the tile is drawn with its look (<see cref="Views.LookedText"/>) instead of the plain line.</summary>
    public bool HasLookedName => NameLook is not null;

    /// <summary>
    /// How wide a name with <paramref name="look"/> may be before it is cut with an ellipsis (0.16.0 WP4): the name line's
    /// width in a cell <paramref name="cellWidth"/> wide (its margins of 2 off), and for a look larger than the bar's name
    /// (<paramref name="nameFontSize"/>) that width at the look's size, so the line is made smaller to fit the cell rather
    /// than drawn wider, and a name too long at the bar's size is still cut as before.
    /// </summary>
    public static double NameLookWidth(double cellWidth, double nameFontSize, TextLook? look) =>
        Math.Max(0, cellWidth - 4) * Math.Max(1, look?.Size is { } size && nameFontSize > 0 ? size / nameFontSize : 1);

    /// <summary>
    /// The look of the caption inside the tile of a widget with a name look (0.16.0 WP4, review 43 V1), field by field: its
    /// font and its colour where <paramref name="name"/> sets them, else the value's (<paramref name="value"/>), which reached
    /// that caption before 0.16.0, else the tile's own; its bold where the name look sets it, else the tile's own (the value's
    /// never reached it); over the tile's plate, the value look's. The name look's size, plate and up or down are the name
    /// line's only. So a name look that sets none of the three leaves the caption exactly as it was without one.
    /// </summary>
    internal static TextLook CaptionLookOf(TextLook name, TextLook? value)
    {
        ArgumentNullException.ThrowIfNull(name);
        return new TextLook
        {
            Font = name.Font ?? value?.Font,
            Color = name.Color ?? value?.Color,
            TileColor = value?.TileColor,
            Bold = name.Bold,
        };
    }

    /// <summary>How much room the item takes in the grid: a divider is thin, a caption as wide as its text, and a row line across the bar.</summary>
    public FlowSlot Slot => SeparatorKind switch
    {
        SeparatorItem.Line => FlowSlot.Narrow,
        SeparatorItem.RowHead => FlowSlot.RowHead,
        SeparatorItem.RowLine => FlowSlot.Row,
        SeparatorItem.Label => FlowSlot.Auto,
        _ => FlowSlot.Cell,
    };

    /// <summary>What a screen reader says for a separator: its caption, or what kind it is.</summary>
    public string SeparatorName => SeparatorKind switch
    {
        SeparatorItem.Line => Strings.Separator_LineName,
        SeparatorItem.Gap => Strings.Separator_GapName,
        SeparatorItem.RowHead => Strings.Separator_RowHeadName,
        SeparatorItem.RowLine => string.IsNullOrWhiteSpace(Name) ? Strings.Separator_RowLineName : Name,
        _ => Name,
    };

    /// <summary>A known colour tag is drawn as a corner on the icon.</summary>
    public bool HasColorTag => ColorTags.Find(Model.ColorTag) is not null;

    public Brush? ColorTagBrush => ColorTags.Find(Model.ColorTag) is { } tag ? ThemeManager.ToBrush(tag.Color) : null;

    /// <summary>The tag's name in the UI language; empty without a (known) tag.</summary>
    public string ColorTagName => ColorTagNames.Of(Model.ColorTag);

    /// <summary>
    /// The shortcut's target, or the folder stack's folder, is not on this PC: drawn grey with a "?" (0.17.1 plan 43
    /// WP2). Setting it true keeps a kind already known, else it is <see cref="MissingState.Gone"/>.
    /// </summary>
    public bool IsMissing
    {
        get => _missing.IsMissing;
        internal set => Missing = value ? _missing.IsMissing ? _missing : MissingState.Gone : MissingState.None;
    }

    /// <summary>
    /// Why the tile is grey (0.20.0 plan 45 WP4): the target is not there, its drive letter has no drive behind it, or
    /// its root (a network, removable or optical drive, or a share) did not answer; the tooltip says which.
    /// </summary>
    public MissingState Missing
    {
        get => _missing;
        internal set
        {
            TakesMissing(BeginMissingCheck()); // said now: newer than any check still under way
            ShowMissing(value);
        }
    }

    private void ShowMissing(MissingState value)
    {
        if (_missing == value)
        {
            return;
        }

        var was = _missing.IsMissing;
        _missing = value;
        OnPropertyChanged(nameof(Missing));
        OnPropertyChanged(nameof(ToolTipText));
        OnPropertyChanged(nameof(HelpText));
        if (was == value.IsMissing)
        {
            return;
        }

        OnPropertyChanged(nameof(IsMissing));
        OnPropertyChanged(nameof(CanRepair));
        if (value.IsMissing)
        {
            MakeGreyImage();
        }

        OnPropertyChanged(nameof(DrawnImage));
    }

    private readonly object _missingOrder = new();
    private int _missingAsked;
    private int _missingAnswered;

    /// <summary>
    /// A check of the target begins; its number goes with its answer to <see cref="AnswerMissing"/>, so that one which was
    /// slow does not put its older answer over a newer one's (0.20.1: a click that found the program back was undone by it).
    /// </summary>
    internal int BeginMissingCheck()
    {
        lock (_missingOrder)
        {
            return ++_missingAsked;
        }
    }

    /// <summary>What the check with this number found; dropped when one that began after it has answered.</summary>
    internal void AnswerMissing(int check, MissingState found)
    {
        if (TakesMissing(check))
        {
            ShowMissing(found);
        }
    }

    private bool TakesMissing(int check)
    {
        lock (_missingOrder)
        {
            if (check < _missingAnswered)
            {
                return false;
            }

            _missingAnswered = check;
            return true;
        }
    }

    /// <summary>Done when the tile's own last check has answered (tests wait for it).</summary>
    internal Task MissingChecked { get; set; } = Task.CompletedTask;

    /// <summary>The glyph is drawn faded: a Computer icon whose PC is not in Neighbors (0.18.0 plan 42 WP3).</summary>
    public bool IsFaded => Model is SpecialIconItem special && SpecialHandler.IsFaded(special);

    /// <summary>The online dot (0.19.0 plan 44 WP6): a Computer icon whose PC is online now.</summary>
    public bool IsOnline => Model is SpecialIconItem special && SpecialHandler.IsOnline(special);

    /// <summary>A folder shown as a stack: missing, it has nothing to repair; its click says the folder is not here.</summary>
    public bool IsStack => Model is ShortcutItem { OpenAsStack: true };

    /// <summary>Repair… is offered for a missing shortcut, not for a missing folder stack (0.17.1 plan 43 WP2).</summary>
    public bool CanRepair => IsMissing && !IsStack;

    /// <summary>
    /// The tooltip's line for a grey tile: a drive with nothing behind it, a root that did not answer (plan 45 WP4), or
    /// the target not found, for a stack without "click to look for it" since its click looks for nothing (review 54).
    /// </summary>
    internal string MissingLine => _missing.Kind switch
    {
        MissingKind.NoDrive => string.Format(Strings.Missing_NoDrive, _missing.Shown),
        MissingKind.NoReach => string.Format(Strings.Missing_NoReach, _missing.Shown),
        _ => IsStack ? Strings.Grid_Missing : Strings.Item_MissingHere,
    };

    /// <summary>Set for a few seconds after the item was started from the bar, while the program comes up: the icon pulses.</summary>
    public bool IsLaunching
    {
        get => _isLaunching;
        internal set => SetProperty(ref _isLaunching, value);
    }

    /// <summary>An item from a newer version: kept, shown as a placeholder, not openable or editable.</summary>
    public bool IsUnknown => Model is UnknownItem;

    /// <summary>The handler for a special icon; the placeholder handler for other kinds of item.</summary>
    public ISpecialIconHandler SpecialHandler => Root.SpecialIcons.Resolve((Model as SpecialIconItem)?.Kind);

    /// <summary>Live gauge of a monitor icon; <see langword="null"/> for other items.</summary>
    public GaugeState? Gauge => _gauge;

    /// <summary>What a plugin's tile draws beside its gauge (0.21.0 plan 56); <see langword="null"/> for every other item.</summary>
    public PluginTileLook? PluginLook => _gauge?.Plugin;

    /// <summary>As <see cref="ShowsGauge"/>: an icon the user chose takes the face's place.</summary>
    public bool ShowsPluginLook => PluginLook is not null && !Model.HasCustomIcon && DrawnTextIcon is null;

    public bool ShowsGauge => _gauge is { IsVisible: true } && !Model.HasCustomIcon && DrawnTextIcon is null;

    /// <summary>
    /// The text icon drawn: the item's own, else for a special icon its kind's picture (review 27 S5). A special icon
    /// that still has the emoji an older version gave it is drawn with today's picture; the layout keeps the emoji (0.12.0 A3).
    /// </summary>
    public TextIcon? DrawnTextIcon => Model switch
    {
        SpecialIconItem special when BuiltInTextIcons.IsStandIn(special.Kind, special.TextIcon) => null, // for older versions only (plan 48)
        SpecialIconItem special when special.TextIcon is null || BuiltInTextIcons.IsOlderDefault(special.Kind, special.TextIcon)
            => SpecialHandler.DefaultTextIcon ?? special.TextIcon,
        _ => Model.TextIcon,
    };

    public string Name => Model.Name;

    /// <summary>A search is under way and this item neither matches nor holds a match: drawn faded.</summary>
    public bool IsSearchDimmed
    {
        get => _isSearchDimmed;
        internal set => SetProperty(ref _isSearchDimmed, value);
    }

    /// <summary>The match Enter would open: drawn with a frame.</summary>
    public bool IsSearchSelected
    {
        get => _isSearchSelected;
        internal set => SetProperty(ref _isSearchSelected, value);
    }

    /// <summary>The shortcut's location on this PC.</summary>
    public string? Location => (Model as ShortcutItem)?.EffectiveLocation;

    public string? Parameters => (Model as ShortcutItem)?.Parameters;

    public bool IsMultiLaunch => Model is ShortcutItem { MultiLaunch: true };

    public string MultiLaunchMenuHeader => IsMultiLaunch ? Strings.Menu_RemoveFromMultiLaunch : Strings.Menu_AddToMultiLaunch;

    /// <summary>True while a program started from this shortcut (or its executable) is running.</summary>
    public bool IsRunning => IsShortcut && Root.Tracker.IsRunning(Id);

    public bool CapturesLog => Model is ShortcutItem { CaptureLog: true };

    /// <summary>The group's shortcuts and special icons (its separators are not counted).</summary>
    public int ChildCount => (Model as GroupItem)?.Items.Count(i => i is not SeparatorItem) ?? 0;

    // ----- text icons -----------------------------------------------------------------------------

    /// <summary>True when the icon is drawn as text; an explicit icon image takes precedence.</summary>
    /// <summary>
    /// A text icon is drawn: in place of the picture, or over it (0.14.0 WP6), which a picture of the user's own does not
    /// hide, since the text is meant to go on it.
    /// </summary>
    public bool HasTextIcon => DrawnTextIcon is { } icon && (!Model.HasCustomIcon || icon.OverImage);

    /// <summary>The text icon is drawn over the item's picture, which shows as it does without one (0.14.0 WP6).</summary>
    public bool TextIsOverImage => HasTextIcon && DrawnTextIcon!.OverImage;

    public bool ShowsImage => (!HasTextIcon || TextIsOverImage) && !ShowsGauge && !ShowsPluginLook;

    /// <summary>True when files dropped on this icon are handled by it: opened with a shortcut's program, or taken by a special icon.</summary>
    public bool AcceptsDroppedFiles => Model switch
    {
        ShortcutItem shortcut => DropArguments.SupportsOpenWith(shortcut),
        SpecialIconItem special => SpecialHandler.AcceptsFileDrops(special),
        _ => false,
    };

    /// <summary>A text dropped on the icon means something to it (a plugin's tile).</summary>
    public bool AcceptsDroppedText => Model is SpecialIconItem special && SpecialHandler.AcceptsTextDrops(special);

    /// <summary>True when the item sits in the root list (so a group may be created next to it).</summary>
    public bool IsAtRoot
    {
        get
        {
            Root.Model.Find(Id, out var parent);
            return parent is null;
        }
    }

    /// <summary>What a screen reader is told: the tooltip without a gauge's line of block characters.</summary>
    public string HelpText =>
        Model is SpecialIconItem && _gauge is { IsVisible: true, Summary.Length: > 0 } gauge ? $"{Name}\n{gauge.Summary}"
        : Model is SpecialIconItem special && SpecialHandler.SpokenText(special) is { } shown ? $"{Name}\n{shown}{ToolTipText[Name.Length..]}"
        : ToolTipText;

    public string ToolTipText
    {
        get
        {
            if (IsGroup)
            {
                return ChildCount == 1 ? string.Format(Strings.Item_OneItemToolTip, Name) : string.Format(Strings.Item_ItemsToolTip, Name, ChildCount);
            }

            if (Model is SpecialIconItem special)
            {
                var detail = _gauge is { IsVisible: true } && _gauge.Detail.Length > 0
                    ? _gauge.Detail
                    : SpecialHandler.GetToolTip(special) ?? SpecialHandler.Description;
                return $"{Name}\n{detail}";
            }

            if (Model is UnknownItem unknown)
            {
                return string.Format(unknown.IsUnreadable ? Strings.Item_UnreadableToolTip : Strings.Item_NewerVersionToolTip, Name).TrimStart('\n'); // it may have no name
            }

            var location = string.IsNullOrEmpty(Parameters) ? Location : $"{Location} {Parameters}";
            var multi = IsMultiLaunch ? "\n" + Strings.Item_MultiLaunchMember : string.Empty;
            var running = IsRunning ? "\n" + Strings.Grid_Running : string.Empty;
            var missing = IsMissing ? "\n" + MissingLine : string.Empty;
            var health = _health is null ? string.Empty : "\n" + _health.Text;
            return $"{Name}\n{location}{multi}{running}{missing}{health}";
        }
    }

    public ImageSource? Image
    {
        get => _image;
        private set
        {
            if (SetProperty(ref _image, value))
            {
                _greyImage = null;
                if (_missing.IsMissing)
                {
                    MakeGreyImage();
                }

                OnPropertyChanged(nameof(DrawnImage));
            }
        }
    }

    /// <summary>
    /// The picture the tile draws: the item's own, or while it is missing its grey copy (<see cref="MissingLook.Grey"/>)
    /// once the icon worker has made it, once per picture. Until then the own picture, which the tile fades as well.
    /// </summary>
    public ImageSource? DrawnImage => _missing.IsMissing && _greyImage is { } grey ? grey : _image;

    /// <summary>The grey copy of <see cref="Image"/> (tests).</summary>
    internal ImageSource? GreyImage => _greyImage;

    /// <summary>Done when the grey copy asked last is there (tests wait for it).</summary>
    internal Task GreyImageMade { get; private set; } = Task.CompletedTask;

    private void MakeGreyImage()
    {
        if (_image is not { } image || _greyImage is not null || ReferenceEquals(_greyOf, image))
        {
            return;
        }

        _greyOf = image;
        var scheduler = Root.UiScheduler;
        GreyImageMade = IconWorker.Shared.RunAsync(() => MissingLook.Grey(image))
            .ContinueWith(
                task =>
                {
                    if (ReferenceEquals(_image, image) && task.IsCompletedSuccessfully)
                    {
                        _greyImage = task.Result;
                        OnPropertyChanged(nameof(DrawnImage));
                    }
                    else if (ReferenceEquals(_greyOf, image))
                    {
                        _greyOf = null;
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.None,
                scheduler);
    }

    /// <summary>Set while something is being dragged over this group.</summary>
    public bool IsDropTarget
    {
        get => _isDropTarget;
        set => SetProperty(ref _isDropTarget, value);
    }

    /// <summary>The group's contents; <see langword="null"/> for shortcuts.</summary>
    public ItemListViewModel? Children =>
        Model is GroupItem group ? _children ??= new ItemListViewModel(Root, group) : null;

    /// <summary>The group's contents if they were made (its popup was shown), without making them.</summary>
    internal ItemListViewModel? CreatedChildren => _children;

    public ICommand ActivateCommand { get; }

    public ICommand PropertiesCommand { get; }

    /// <summary>Add apps… with the new shortcuts going right after this item.</summary>
    public ICommand AddAppAfterCommand { get; }

    public ICommand ImportAfterCommand { get; }

    /// <summary>Looks for a missing program on this PC and points the shortcut at it.</summary>
    public ICommand RepairCommand { get; }

    public ICommand RemoveCommand { get; }

    public ICommand ToggleMultiLaunchCommand { get; }

    public ICommand OpenLocationCommand { get; }

    public ICommand NewShortcutAfterCommand { get; }

    public ICommand NewGroupAfterCommand { get; }

    public ICommand ShowLogCommand { get; }

    /// <summary>Called by the root when the tracker reports a change for this item.</summary>
    public void NotifyRunningChanged()
    {
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(ToolTipText));
    }

    /// <summary>False when the icon is drawn as text or a gauge and no image is needed.</summary>
    public bool NeedsImage => (!HasTextIcon || TextIsOverImage) && !ShowsGauge && !ShowsPluginLook;

    public void LoadImage() => Root.LoadImageAsync(this);

    internal void SetImage(ImageSource? image) => Image = image;

    /// <summary>Starts a new icon lookup; the results of earlier lookups for this item are then ignored.</summary>
    internal int BeginImageRequest() => ++_imageRequest;

    internal bool IsCurrentImageRequest(int request) => request == _imageRequest;

    /// <summary>Creates (or recreates after editing) the live state of a special icon.</summary>
    public void RebuildGauge()
    {
        _gauge?.Detach();
        _gauge = Model is SpecialIconItem special ? SpecialHandler.CreateState(special) : null;
        if (_gauge is not null)
        {
            _gauge.PropertyChanged += (_, e) =>
            {
                OnPropertyChanged(nameof(ToolTipText));
                OnPropertyChanged(nameof(HelpText));
                if (e.PropertyName is null or "" or nameof(GaugeState.IsVisible))
                {
                    OnPropertyChanged(nameof(ShowsGauge));
                    OnPropertyChanged(nameof(ShowsImage));
                }
            };
        }

        ApplyTextLook();
        OnPropertyChanged(nameof(Gauge));
        OnPropertyChanged(nameof(PluginLook));
        OnPropertyChanged(nameof(ShowsPluginLook));
        OnPropertyChanged(nameof(ShowsGauge));
        OnPropertyChanged(nameof(ShowsImage));
    }

    /// <summary>
    /// Gives the gauge the item's text look (0.15.0 WP7b), or takes it away, without making the gauge anew: a command tile
    /// does not run again and a clock's timer goes on. Only a widget whose handler offers 文字外觀… draws it.
    /// </summary>
    public void ApplyTextLook()
    {
        if (_gauge is not null)
        {
            _gauge.Look = CanEditTextLook && (Model as SpecialIconItem)?.TextLook is { } look ? new GaugeLook(look, UiFonts.BarFontFamily()) : null;

            // The caption inside the tile takes what the name look sets of font, colour and bold, the rest as before (0.16.0 WP4,
            // review 43 V1).
            var value = (Model as SpecialIconItem)?.TextLook;
            _gauge.NameLook = NameLook is { } name ? new GaugeLook(CaptionLookOf(name, CanEditTextLook ? value : null), UiFonts.BarFontFamily()) : null;
        }

        // The name under the tile (0.16.0 WP4).
        OnPropertyChanged(nameof(NameLook));
        OnPropertyChanged(nameof(HasLookedName));
    }

    /// <summary>Stops live updates; called when the item leaves the bar.</summary>
    public void Detach()
    {
        _gauge?.Detach();
        _health?.Stop();
        _health = null;
        _healthKey = null;
    }

    /// <summary>Re-reads every derived property after the model was edited.</summary>
    public void RefreshFromModel()
    {
        RebuildHealth();
        if (_gauge is { CaptionIsName: true })
        {
            _gauge.Caption = Model.Name; // a renamed clock's, command tile's or PC name's, without making it anew (0.20.1 plan 54)
        }

        OnAllPropertiesChanged();
    }

    // ----- health light ---------------------------------------------------------------------

    /// <summary>The shortcut's health light, or <see langword="null"/> when it has no (valid) check.</summary>
    public HealthLight? Health => _health;

    public bool ShowsHealth => _health is not null;

    /// <summary>The shortcut's health check came with the bar and waits for an approval here.</summary>
    public bool IsHealthPaused => _health is { IsPaused: true };

    public ICommand ApproveHealthCheckCommand { get; }

    /// <summary>Starts, restarts or stops the health light when the shortcut's check changed (not on every refresh).</summary>
    private void RebuildHealth()
    {
        var shortcut = Model as ShortcutItem;
        var key = shortcut?.HealthCheck is { } text ? $"{text}|{shortcut.HealthInterval}|{shortcut.HealthNotify}|{shortcut.Name}" : null;
        if (key == _healthKey)
        {
            return;
        }

        _health?.Stop();
        _health = null;
        _healthKey = key;
        if (shortcut is not null && Core.Health.HealthCheck.Parse(shortcut.HealthCheck, out _) is { } check)
        {
            _health = new HealthLight(
                shortcut.Name,
                check,
                Core.Health.HealthCheck.NormalizeInterval(shortcut.HealthInterval),
                shortcut.HealthNotify,
                Root.Show,
                System.Windows.Threading.Dispatcher.CurrentDispatcher,
                Root.Trust);
            _health.PropertyChanged += (_, _) =>
            {
                OnPropertyChanged(nameof(ToolTipText));
                OnPropertyChanged(nameof(IsHealthPaused));
            };
            _health.Start();
        }

        OnPropertyChanged(nameof(Health));
        OnPropertyChanged(nameof(ShowsHealth));
        OnPropertyChanged(nameof(IsHealthPaused));
    }
}
