using DesktopIconGrid.Core.SpecialIcons;
using DesktopIconGrid.Core.Health;
using System.IO;
using System.Reflection;
using System.Windows.Input;
using DesktopIconGrid.Core;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Imports;
using DesktopIconGrid.Core.Drives;
using DesktopIconGrid.Core.Launching;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.SpecialItems;
using DesktopIconGrid.Core.Storage;
using DesktopIconGrid.Core.Sync;
using DesktopIconGrid.Infrastructure;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;
using DesktopIconGrid.SpecialIcons;

namespace DesktopIconGrid.ViewModels;

/// <summary>Root view model: owns the model, persists every change and exposes bar-wide commands.</summary>
public sealed partial class LauncherViewModel : ObservableObject, ISyncHost
{
    public const int LabelHeight = 16;
    private const int PopupMaxColumns = 8;
    private const int PopupMaxRows = 6;
    private static readonly TimeSpan LaunchDebounce = TimeSpan.FromMilliseconds(400);

    private readonly Dictionary<Guid, ItemViewModel> _viewModels = [];
    private readonly TaskScheduler _uiScheduler;

    /// <summary>Where work for the view models goes back to: the UI thread's scheduler (the items' grey pictures).</summary>
    internal TaskScheduler UiScheduler => _uiScheduler;
    private readonly LayoutStorage _storage;
    private readonly IDialogService _dialogs;
    private readonly ILaunchService _launcher;
    private readonly Action<Action> _defer;

    private ItemViewModel? _openGroup;
    private bool _isGroupPopupOpen;
    private Guid _lastLaunchedId;
    private DateTime _lastLaunchedAt;
    private readonly IWindowSwitcher? _windows;

    /// <summary>
    /// Whether a shortcut's target on a fixed or RAM drive is missing on this PC (<see cref="LocationProbe"/>; tests give
    /// their own answer). Slow storage and letters without a drive go by <see cref="_storageOf"/> and <see cref="_roots"/>.
    /// </summary>
    private readonly Func<ShortcutItem, bool> _isMissing;

    /// <summary>The drive table, without I/O (0.20.0 plan 45 WP4; tests give their own).</summary>
    private readonly Func<string, StorageKind> _storageOf;

    /// <summary>The looks at slow storage's roots, off the UI thread with 2 s each (plan 45 WP4).</summary>
    private readonly RootLooks _roots;
    private readonly WorkspacePositions _workspacePositions;
    private string _searchText = string.Empty;
    private ItemViewModel? _launching;
    private int _launchFeedbackVersion;
    private List<ItemViewModel> _searchResults = [];
    private int _searchIndex;
    private PendingRemoval? _pendingRemoval;
    private int _removalVersion;

    public LauncherViewModel(
        LauncherModel model,
        LayoutStorage storage,
        IIconProvider icons,
        IDialogService dialogs,
        ILaunchService launcher,
        ProcessTracker tracker,
        SpecialIconRegistry specialIcons,
        Action<Action>? defer = null,
        IWindowSwitcher? windows = null,
        Func<ShortcutItem, bool>? isMissing = null,
        CommandTrust? trust = null,
        WorkspacePositions? workspacePositions = null,
        Func<string, StorageKind>? storageOf = null,
        RootLooks? roots = null)
    {
        _workspacePositions = workspacePositions ?? new WorkspacePositions(null);
        Trust = trust ?? new CommandTrust(null);
        // 文字外觀… in a widget's own window shows what this bar's tile shows (0.15.0 WP7b).
        TextLookWindows.Tiles = id => ItemViewModelOf(id) is { } shown ? WidgetTile(shown) : null;
        TextLookWindows.NameDefaults = () => NameLookDefaults; // and its name's part, the bar's name (0.16.0 WP4)
        _isMissing = isMissing ?? (shortcut => LocationProbe.IsMissing(shortcut, IconWorker.IsOnSlowStorage));
        _storageOf = storageOf ?? StorageOf;
        _roots = roots ?? new RootLooks();
        Model = model;
        Keys = WindowKeyMap.From(model.Settings);
        _storage = storage;
        Icons = icons;
        _dialogs = dialogs;
        _launcher = launcher;
        Tracker = tracker;
        SpecialIcons = specialIcons;
        _defer = defer ?? (action => action());
        _windows = windows;
        _uiScheduler = SynchronizationContext.Current is null ? TaskScheduler.Default : TaskScheduler.FromCurrentSynchronizationContext();
        _roots.Changed += (_, root) => RootAnsweredLate(root);
        tracker.RunningChanged += (_, id) =>
        {
            if (_viewModels.TryGetValue(id, out var viewModel))
            {
                viewModel.NotifyRunningChanged();
            }
        };

        SpecialItemSections = SpecialItemCatalog.GetAvailableSections();
        RootItems = new ItemListViewModel(this, null);
        StartLiveItemsInGroups();

        NewShortcutCommand = new RelayCommand(() => NewShortcut(RootItems, int.MaxValue));
        NewGroupCommand = new RelayCommand(() => NewGroup(RootItems, int.MaxValue));
        OpenSettingsCommand = new RelayCommand(() => OpenSettings());
        LaunchMultiLaunchCommand = new RelayCommand(() => _ = LaunchMultiLaunchGroupAsync());
        OpenLayoutFolderCommand = new RelayCommand(OpenLayoutFolder);
        RestoreLayoutCommand = new RelayCommand(RestoreLayout);
        AboutCommand = new RelayCommand(ShowAbout);
        ExitCommand = new RelayCommand(() => ExitRequested?.Invoke(this, EventArgs.Empty));
        CloseGroupPopupCommand = new RelayCommand(() => IsGroupPopupOpen = false);
        OpenSyncCommand = new RelayCommand(() => _dialogs.ShowSync());
        OpenNameTableCommand = new RelayCommand(() => _dialogs.ShowNameTable(this));
        OpenLogViewerCommand = new RelayCommand(() => _dialogs.ShowAppLog());
        UndoRemoveCommand = new RelayCommand(UndoRemove);
        AcceptReceiveOfferCommand = new RelayCommand(AcceptReceiveOffer);
        DismissReceiveOfferCommand = new RelayCommand(WithdrawReceiveOffer);
    }

    public LauncherModel Model { get; private set; }

    /// <summary>This PC's approvals of command tiles and health checks that came with the bar (local, never synced).</summary>
    internal CommandTrust Trust { get; }

    /// <summary>
    /// After Properties was saved: approves the shortcut's health check when there was none before (it was typed here) or
    /// the one before was approved here (the command tile's rule, T2). A check that came with the bar stays paused after
    /// any edit in Properties, even of its interval (review 22 A1): its text is not one this user typed, and only
    /// <see cref="ApproveHealthCheck"/> shows all of it.
    /// </summary>
    /// <param name="hadCheckBefore">
    /// The shortcut had check text before the dialog, readable or not: repairing an arrived check that did not read is
    /// not typing one (review 23), so only a shortcut without any check text counts as "typed here".
    /// </param>
    private void ApproveSavedHealthCheck(string? hashBefore, bool hadCheckBefore, ShortcutItem saved)
    {
        if (HealthCheck.HashOf(saved) is { } hash && ((hashBefore is null && !hadCheckBefore) || (hashBefore is not null && Trust.IsApproved(hashBefore))))
        {
            Trust.Approve(hash);
        }
    }

    /// <summary>Approve health check…: shows the whole check and how often, and approves it on this PC on Yes.</summary>
    public void ApproveHealthCheck(ItemViewModel item)
    {
        if (item.Model is not ShortcutItem shortcut || HealthCheck.Parse(shortcut.HealthCheck, out _) is not { } check)
        {
            return;
        }

        var hash = check.Hash(shortcut.HealthInterval);
        if (Trust.IsApproved(hash))
        {
            return;
        }

        var details = string.Join(
            Environment.NewLine,
            $"{Strings.Props_HealthCheck} {check}",
            $"{Strings.Health_Contacts} {check.ContactedHost}",
            $"{Strings.Props_HealthEvery} {HealthCheck.NormalizeInterval(shortcut.HealthInterval).ToString(System.Globalization.CultureInfo.CurrentCulture)}");
        if (_dialogs.ConfirmApproval(Strings.Health_ApproveTitle, string.Format(Strings.Health_ApproveIntro, shortcut.Name), details, Strings.Health_ApproveButton))
        {
            AppLog.Default.Info("Health", $"The health check of \"{shortcut.Name}\" ({check.Shown}) approved on this PC");
            Trust.Approve(hash); // the light starts (CommandTrust.Changed), and any other with the same check
        }
    }

    /// <summary>
    /// Items inside groups that work on their own (a command tile, a shortcut with a health light) start with the bar,
    /// not when their group is first opened (review 21 H2): a light with notifications in a closed group would otherwise
    /// never notify. Their view models are the ones the group's list uses once it opens.
    /// </summary>
    private void StartLiveItemsInGroups()
    {
        foreach (var group in Model.Items.OfType<GroupItem>())
        {
            foreach (var item in group.Items.Where(item => item is SpecialIconItem or ShortcutItem { HealthCheck: not null }))
            {
                GetOrCreateViewModel(item);
            }
        }
    }

    public IIconProvider Icons { get; }

    public ProcessTracker Tracker { get; }

    public SpecialIconRegistry SpecialIcons { get; }

    /// <summary>Opens the window 插件 (0.21.0 plan 56): at the plugin with this id, or as it is. The host gives it.</summary>
    public Action<string?>? ShowPlugins { get; set; }

    public ItemListViewModel RootItems { get; }

    public IReadOnlyList<SpecialItemSection> SpecialItemSections { get; }

    /// <summary>Where the bar is saved now: beside the layout file while that one has to be left alone (<see cref="LayoutStorage.SavedTo"/>).</summary>
    public string LayoutFilePath => _storage.SavedTo;

    // ----- settings-derived appearance ----------------------------------------------------------

    public int IconSize => Model.Settings.IconSize;

    private double _iconScale = 1.0;

    /// <summary>
    /// The display scale icons are asked of their sources at (0.15.0 WP8): the highest of the monitors', which the app and
    /// the bar keep up to date, so the bar and its twin draw them from at least as many pixels as they cover anywhere. A
    /// change that asks for another size loads the icons again.
    /// </summary>
    public double IconScale
    {
        get => _iconScale;
        set
        {
            var scale = value > 0 ? value : 1.0;
            if (Math.Abs(scale - _iconScale) < 0.001)
            {
                return;
            }

            var before = IconSourceSize;
            _iconScale = scale;
            OnPropertyChanged(nameof(IconScale));
            if (IconSourceSize != before)
            {
                AppLog.Default.Debug("Icons", $"Icons asked at {IconSourceSize} px now (scale {scale:0.##})");
                ReloadImages();
            }
        }
    }

    /// <summary>The pixels an icon is asked of its source in: the first usual size at or above the icon size at <see cref="IconScale"/>.</summary>
    public int IconSourceSize => Core.Icons.IconPixels.SourceSize(IconSize, _iconScale);

    /// <summary>Loads every item's icon again, at the size now asked.</summary>
    private void ReloadImages()
    {
        foreach (var viewModel in _viewModels.Values)
        {
            _defer(viewModel.LoadImage);
        }
    }

    /// <summary>
    /// Whether a number tile draws its caption under the number: from 40 px icons on, and only while labels are off.
    /// Below 40 px the caption is a few pixels high and unreadable (review 27 T1); with labels on, the label under the
    /// tile already names it, and a caption inside it said it twice ("CPU" over "CPU", 0.12.0 release check V4). Then
    /// the number takes the whole height, and the tooltip names the tile.
    /// </summary>
    public bool ShowsNumberCaptions => IconSize >= 40 && !ShowLabels;

    /// <summary>Whether a plugin's tile draws its caption: by the size alone, as it is no name of the tile's (0.21.0 plan 56).</summary>
    public bool ShowsFaceCaptions => IconSize >= 40;

    public int CellPadding => Model.Settings.CellPadding;

    public bool ShowLabels => Model.Settings.ShowLabels;

    public bool DoubleClickToLaunch => Model.Settings.DoubleClickToLaunch;

    /// <summary>Bar opacity in percent.</summary>
    public int Opacity => Model.Settings.Opacity;

    public bool CloseToTray => Model.Settings.CloseToTray;

    public string CloseButtonToolTip => CloseToTray ? Strings.Main_CloseToTrayToolTip : Strings.Common_Exit;

    /// <summary>Set by the host to flush pending background work (e.g. a debounced sync upload) before exiting.</summary>
    public Func<Task>? FlushBeforeExit { get; set; }

    /// <summary>
    /// A cell's width. With names shown it takes the text size as the name's line does (review 33 R3), never less than at
    /// 100 %, so a name that fits at 100 % fits at 150 %; the icon keeps its size, centred.
    /// </summary>
    public double CellWidth => ShowLabels
        ? Math.Ceiling((IconSize + 2 * CellPadding + 24) * Math.Max(1, Model.Settings.TextFactor))
        : IconSize + 2 * CellPadding;

    public double CellHeight => IconSize + 2 * CellPadding + (ShowLabels ? NameHeight + 2 : 0);

    /// <summary>The size of the names under the icons and of separators' captions: 11 at 100 %, by the text size (0.13.0 WP4).</summary>
    public double NameFontSize => 11 * Model.Settings.TextFactor;

    /// <summary>
    /// A row line's caption without a look of its own (0.15.0 WP7b): the names' size, semi-bold (shown as not bold), in the
    /// bar's font.
    /// </summary>
    public TextLookDefaults CaptionDefaults => new(NameFontSize, System.Windows.FontWeights.SemiBold, UiFonts.BarFontFamily(), IconSize);

    /// <summary>
    /// A widget's name without a look of its own (0.16.0 WP4): the bar's name size and weight, in the bar's font; what the
    /// name part of 文字外觀… starts from and leaves unwritten when it is kept.
    /// </summary>
    public TextLookDefaults NameLookDefaults => new(NameFontSize, System.Windows.FontWeights.Normal, UiFonts.BarFontFamily(), IconSize);

    /// <summary>The height of the line of a name under an icon: 16 at 100 %, by the text size; icons keep theirs.</summary>
    public double NameHeight => Math.Ceiling(LabelHeight * Model.Settings.TextFactor);

    /// <summary>The size of the line an empty bar shows: 12 at 100 %, by the text size.</summary>
    public double EmptyHintFontSize => 12 * Model.Settings.TextFactor;

    public bool AlwaysOnTop
    {
        get => Model.Settings.AlwaysOnTop;
        set
        {
            if (Model.Settings.AlwaysOnTop == value)
            {
                return;
            }

            Model.Settings.AlwaysOnTop = value;
            OnPropertyChanged();
            Save();
        }
    }

    /// <summary>
    /// Nothing on the grid moves by dragging while this is on (0.15.0 WP1): no drag starts from an item in the bar, a
    /// group or the window at the pointer, and no drop moves one of the bar's items (<see cref="Views.IconGridControl"/>).
    /// The bar keeps its size too: it cannot be resized by hand (0.16.1 WP1, <see cref="Views.BarResizing"/>). Turning
    /// it off takes back the notice that it is on. Saved and synced with the settings.
    /// </summary>
    public bool LockGrid
    {
        get => Model.Settings.LockGrid;
        set
        {
            if (Model.Settings.LockGrid == value)
            {
                return;
            }

            Model.Settings.LockGrid = value;
            OnPropertyChanged();
            if (!value && string.Equals(BarMessage, Strings.Main_GridLocked, StringComparison.Ordinal))
            {
                SetBarMessage(null);
            }

            AppLog.Default.Info("Layout", value ? "Grid locked: nothing on it moves by dragging, and the bar keeps its size" : "Grid unlocked");
            Save();
        }
    }

    /// <summary>
    /// The bar keeps off the taskbar and out of Alt+Tab (0.17.0 WP1; set in Settings, synced): the window follows it at
    /// once, from a save and from a sync.
    /// </summary>
    public bool HideFromTaskbar => Model.Settings.HideFromTaskbar;

    /// <summary>The colours the bar is currently drawn with: with a background picture shown, its text chosen for the picture (0.15.0 WP5).</summary>
    public ThemePalette Palette => ThemeCatalog.Resolve(Model.Settings, pictureShown: ShownPicture is not null);

    /// <summary>Whether this PC has a stored picture's file; tests stand in for the data folder.</summary>
    internal Func<BackgroundImage, bool> PictureAvailable { get; set; } =
        image => File.Exists(Path.Combine(AppPaths.BackgroundsDirectory, image.File));

    /// <summary>
    /// The custom theme's background picture to draw (0.15.0 WP5): chosen, with the custom theme, on a PC that has its file,
    /// and not under High Contrast; else none, and the colour alone shows.
    /// </summary>
    public BackgroundImage? ShownPicture =>
        string.Equals(Model.Settings.Theme, ThemeCatalog.CustomId, StringComparison.OrdinalIgnoreCase)
        && Model.Settings.BackgroundImage is { } image
        && !System.Windows.SystemParameters.HighContrast
        && PictureAvailable(image)
            ? image
            : null;

    public bool HasMultiLaunchMembers => Model.MultiLaunchMembers().Any();

    public WindowPlacement? WindowPlacement => Model.Window;

    // ----- group popup --------------------------------------------------------------------------

    public ItemViewModel? OpenGroup
    {
        get => _openGroup;
        private set
        {
            if (SetProperty(ref _openGroup, value))
            {
                OnPropertyChanged(nameof(PopupWidth));
                OnPropertyChanged(nameof(PopupMaxHeight));
            }
        }
    }

    public bool IsGroupPopupOpen
    {
        get => _isGroupPopupOpen;
        set
        {
            if (SetProperty(ref _isGroupPopupOpen, value) && !value)
            {
                OpenGroup = null;
            }
        }
    }

    /// <summary>Room for the group's entries side by side, up to <c>PopupMaxColumns</c>; a separator counts as a cell (a line or caption leaves some to spare).</summary>
    public double PopupWidth => Math.Clamp((OpenGroup?.Model as GroupItem)?.Items.Count ?? 1, 1, PopupMaxColumns) * CellWidth + 8;

    public double PopupMaxHeight => PopupMaxRows * CellHeight + 8;

    // ----- commands -----------------------------------------------------------------------------

    public ICommand NewShortcutCommand { get; }

    public ICommand NewGroupCommand { get; }

    public ICommand OpenSettingsCommand { get; }

    public ICommand LaunchMultiLaunchCommand { get; }

    public ICommand OpenLayoutFolderCommand { get; }

    public ICommand RestoreLayoutCommand { get; }

    public ICommand AboutCommand { get; }

    public ICommand ExitCommand { get; }

    public ICommand CloseGroupPopupCommand { get; }

    public ICommand OpenSyncCommand { get; }

    public ICommand OpenNameTableCommand { get; }

    public ICommand OpenLogViewerCommand { get; }

    /// <summary>Raised when a group icon is clicked; the view positions the popup at the anchor element.</summary>
    public event EventHandler<GroupActivatedEventArgs>? GroupActivated;

    public event EventHandler? ExitRequested;

    public event EventHandler? SettingsChanged;

    /// <summary>Raised after this PC's own settings (<see cref="Local"/>) changed.</summary>
    public event EventHandler? LocalChanged;

    /// <summary>Raised after settings or items changed and were written to disk (window moves do not count).</summary>
    public event EventHandler? LayoutChanged;

    // ----- view-model plumbing ------------------------------------------------------------------

    /// <summary>
    /// Resolves an item's icon on the shared icon worker (shell calls can block on slow or missing drives) and applies
    /// it on the UI thread. A lookup that a newer request for the same item has superseded is dropped, so an edit
    /// followed by an icon-size change cannot end with the stale image.
    /// </summary>
    public void LoadImageAsync(ItemViewModel viewModel)
    {
        if (viewModel.Model is ShortcutItem shortcut)
        {
            CheckMissing(viewModel, shortcut);
        }

        var request = viewModel.BeginImageRequest();
        if (!viewModel.NeedsImage)
        {
            viewModel.SetImage(null);
            return;
        }

        if (viewModel.Model is SpecialIconItem special && !viewModel.Model.HasCustomIcon)
        {
            viewModel.SetImage(viewModel.SpecialHandler.GetIcon(special));
            return;
        }

        var model = viewModel.Model;
        var size = IconSourceSize;
        var slow = IconWorker.IsOnSlowStorage(model.IconPath) || IconWorker.IsOnSlowStorage((model as ShortcutItem)?.EffectiveLocation);
        IconWorker.Shared.RunAsync(() => Icons.GetItemIcon(model, size), IconWorker.LookupTimeout, model.Name, slow)
            .ContinueWith(
                task =>
                {
                    if (viewModel.IsCurrentImageRequest(request))
                    {
                        viewModel.SetImage(task.IsCompletedSuccessfully ? task.Result : null);
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.None,
                _uiScheduler);
    }

    /// <summary>
    /// Whether <see cref="ShortcutItem.StartIn"/> is just the folder of the program (as a Windows shortcut sets it), the
    /// shared one or this PC's own: then it says nothing the program's own folder does not, and moves with it.
    /// </summary>
    private static bool StartsInProgramFolder(ShortcutItem shortcut)
    {
        if (string.IsNullOrWhiteSpace(shortcut.StartIn))
        {
            return false;
        }

        var startIn = Environment.ExpandEnvironmentVariables(shortcut.StartIn.Trim().Trim('"')).TrimEnd('\\', '/');
        return new[] { shortcut.Location, shortcut.EffectiveLocation }
            .Select(location => Path.GetDirectoryName(Environment.ExpandEnvironmentVariables(location?.Trim().Trim('"') ?? string.Empty)))
            .Any(folder => !string.IsNullOrEmpty(folder) && string.Equals(folder.TrimEnd('\\', '/'), startIn, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>What the bar already knows of an item's target (<see cref="ItemViewModel.IsMissing"/>), when it shows the item.</summary>
    internal bool? KnownMissing(Guid id) => _viewModels.TryGetValue(id, out var viewModel) ? viewModel.IsMissing : null;

    /// <summary>The bar's own missing check (see <see cref="CheckMissing"/>), on the icon worker, for a shortcut it may not show yet.</summary>
    internal Task<bool> IsMissingAsync(ShortcutItem shortcut) =>
        IconWorker.Shared.RunAsync(() => MissingNow(shortcut).IsMissing)
            .ContinueWith(task => task.IsCompletedSuccessfully && task.Result, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);

    /// <summary>
    /// The drive table's word for <paramref name="path"/>, from GetDriveType without any I/O: a fixed or RAM drive (or no
    /// letter) is local, a letter with no drive behind it is none, anything else (network, removable, optical) is slow.
    /// </summary>
    internal static StorageKind StorageOf(string path) => IconWorker.DriveTypeOf(path) switch
    {
        null or DriveType.Fixed or DriveType.Ram => StorageKind.Local,
        DriveType.NoRootDirectory => StorageKind.NoDrive,
        _ => StorageKind.Slow,
    };

    /// <summary>
    /// What can be said of a shortcut's target now without waiting on slow storage (0.20.0 plan 45 WP4): a path on a
    /// fixed or RAM drive is looked at as before (quick), a letter without a drive is said at once (and what its root's
    /// looks found is forgotten, so a drive put back is looked at at once), and on slow storage what the root's last look
    /// found, none until one ended. No I/O but the local look.
    /// </summary>
    private MissingState MissingNow(ShortcutItem shortcut)
    {
        var (kind, path, root) = LocationProbe.Classify(shortcut, _storageOf);
        switch (kind)
        {
            case StorageKind.Local:
                return _isMissing(shortcut) ? MissingState.Gone : MissingState.None;
            case StorageKind.NoDrive:
                _roots.Forget(root!);
                return MissingState.NoDrive(root!);
            case StorageKind.Slow:
                return _roots.StateOf(root!, path!);
            default:
                return MissingState.None;
        }
    }

    /// <summary>
    /// Checks whether the shortcut's target is on this PC: a local path on the icon worker (<see cref="LocationProbe"/>);
    /// on slow storage what its root's looks found, and a look soon when this path was not asked about yet (plan 45 WP4).
    /// </summary>
    private void CheckMissing(ItemViewModel viewModel, ShortcutItem shortcut)
    {
        var (kind, path, root) = LocationProbe.Classify(shortcut, _storageOf);
        if (kind == StorageKind.Slow)
        {
            viewModel.Missing = _roots.StateOf(root!, path!);
            if (!_roots.Knows(root!, path!))
            {
                LookSlowSoon();
            }

            return;
        }

        var check = viewModel.BeginMissingCheck();
        viewModel.MissingChecked = IconWorker.Shared.RunAsync(() => MissingNow(shortcut))
            .ContinueWith(
                task => viewModel.AnswerMissing(check, task.IsCompletedSuccessfully ? task.Result : MissingState.None),
                CancellationToken.None,
                TaskContinuationOptions.None,
                _uiScheduler);
    }

    private readonly MissingRecheck _missingRecheck = new();

    /// <summary>Done when the last re-check of the shown tiles has set their marks (tests wait for it).</summary>
    internal Task MissingRechecked { get; private set; } = Task.CompletedTask;

    /// <summary>Done when the last look at slow storage's roots has set the marks of the tiles under them (tests).</summary>
    internal Task SlowLooked { get; private set; } = Task.CompletedTask;

    /// <summary>Done when the look a click on a tile on slow storage asked for has done what it does (tests).</summary>
    internal Task ClickLooked { get; private set; } = Task.CompletedTask;

    /// <summary>Done when the tiles under a root whose look answered after its time have their marks again (tests).</summary>
    internal Task LateLooked { get; private set; } = Task.CompletedTask;

    /// <summary>How long new tiles on slow storage are gathered before their roots are looked at, all in one look.</summary>
    internal static TimeSpan SlowLookGather { get; set; } = TimeSpan.FromMilliseconds(250);

    /// <summary>How long after the network's addresses changed the roots are looked at again (plan 45 WP4).</summary>
    internal static TimeSpan AfterAddressChange { get; set; } = TimeSpan.FromSeconds(5);

    private bool _slowLookQueued;
    private int _addressChange;

    /// <summary>
    /// The bar came into use (activated, or out of auto-hide): its shown shortcuts and folder stacks are checked again
    /// on the icon worker, at most once a minute (<see cref="MissingRecheck"/>), so a drive or a program that came or
    /// went since shows without a click (0.17.1 plan 43 WP2). False when the minute has not passed.
    /// </summary>
    public bool RecheckMissingOnUse()
    {
        if (!_missingRecheck.TryStart(Now()))
        {
            return false;
        }

        RecheckMissing();
        return true;
    }

    /// <summary>
    /// Every shown shortcut and folder stack is checked again now: after a drive change Windows reports, or when a layout
    /// arrived. The bar's next use then waits its minute from here. Those on slow storage are left to their roots' looks,
    /// each root at most once a minute (plan 45 WP4).
    /// </summary>
    public void RecheckMissing()
    {
        _missingRecheck.Checked(Now());
        var shown = _viewModels.Values
            .Where(viewModel => viewModel.Model is ShortcutItem shortcut && LocationProbe.Classify(shortcut, _storageOf).Kind != StorageKind.Slow)
            .Select(viewModel => (ViewModel: viewModel, Shortcut: (ShortcutItem)viewModel.Model, Check: viewModel.BeginMissingCheck()))
            .ToList();
        LookSlow(force: false);
        if (shown.Count == 0)
        {
            MissingRechecked = SlowLooked;
            return;
        }

        AppLog.Default.Debug("Icons", $"Checking {shown.Count} shortcut(s) for targets missing on this PC");
        var local = IconWorker.Shared.RunAsync(() => shown.Select(entry => MissingNow(entry.Shortcut)).ToList())
            .ContinueWith(
                task =>
                {
                    if (!task.IsCompletedSuccessfully)
                    {
                        return;
                    }

                    for (var i = 0; i < shown.Count; i++)
                    {
                        // A tile replaced or edited meanwhile has had its own check.
                        if (IsStillShown(shown[i].ViewModel, shown[i].Shortcut))
                        {
                            shown[i].ViewModel.AnswerMissing(shown[i].Check, task.Result[i]);
                        }
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.None,
                _uiScheduler);
        MissingRechecked = Task.WhenAll(local, SlowLooked);
    }

    /// <summary>The network's addresses changed: the roots are looked at again 5 s after the last change (plan 45 WP4).</summary>
    public void AddressesChanged()
    {
        var change = ++_addressChange;
        Task.Delay(AfterAddressChange).ContinueWith(
            _ =>
            {
                if (change != _addressChange)
                {
                    return; // a later change waits its own 5 s
                }

                _roots.MakeDue();
                LookSlow(force: false);
            },
            CancellationToken.None,
            TaskContinuationOptions.None,
            _uiScheduler);
    }

    /// <summary>
    /// A look of <paramref name="root"/> that ran out of its time answered at last that the root is there (review 67 B1):
    /// the shown tiles under it take what it found, on the bar's thread, without a new look. Raised on the look's thread.
    /// </summary>
    private void RootAnsweredLate(string root)
    {
        LateLooked = Task.Factory.StartNew(
            () =>
            {
                foreach (var viewModel in _viewModels.Values.ToList())
                {
                    if (viewModel.Model is ShortcutItem shortcut
                        && LocationProbe.Classify(shortcut, _storageOf) is { Kind: StorageKind.Slow, Root: { } under, Path: { } path }
                        && string.Equals(under, root, StringComparison.OrdinalIgnoreCase))
                    {
                        viewModel.Missing = _roots.StateOf(under, path);
                    }
                }
            },
            CancellationToken.None,
            TaskCreationOptions.None,
            _uiScheduler);
    }

    private bool IsStillShown(ItemViewModel viewModel, ShortcutItem shortcut) =>
        _viewModels.TryGetValue(viewModel.Id, out var current) && ReferenceEquals(current, viewModel) && ReferenceEquals(current.Model, shortcut);

    /// <summary>New tiles on slow storage: their roots looked at in a moment, together (one look a root).</summary>
    private void LookSlowSoon()
    {
        if (_slowLookQueued)
        {
            return;
        }

        _slowLookQueued = true;
        Task.Delay(SlowLookGather).ContinueWith(
            _ =>
            {
                _slowLookQueued = false;
                LookSlow(force: false);
            },
            CancellationToken.None,
            TaskContinuationOptions.None,
            _uiScheduler);
    }

    /// <summary>
    /// The shown shortcuts and folder stacks on slow storage: their roots looked at by <see cref="RootLooks"/>' rules (a
    /// thread of their own, 2 s each, one at a time, at most once a minute), then their marks set from what was found.
    /// </summary>
    private void LookSlow(bool force)
    {
        var slow = _viewModels.Values
            .Select(viewModel => (ViewModel: viewModel, Shortcut: viewModel.Model as ShortcutItem))
            .Where(entry => entry.Shortcut is not null)
            .Select(entry => (entry.ViewModel, Shortcut: entry.Shortcut!, Where: LocationProbe.Classify(entry.Shortcut!, _storageOf)))
            .Where(entry => entry.Where.Kind == StorageKind.Slow)
            .Select(entry => (entry.ViewModel, entry.Shortcut, Root: entry.Where.Root!, Path: entry.Where.Path!))
            .ToList();
        if (slow.Count == 0)
        {
            SlowLooked = Task.CompletedTask;
            return;
        }

        SlowLooked = _roots.LookAsync(slow.Select(entry => (entry.Root, entry.Path)), force)
            .ContinueWith(
                _ =>
                {
                    foreach (var entry in slow.Where(entry => IsStillShown(entry.ViewModel, entry.Shortcut)))
                    {
                        entry.ViewModel.Missing = _roots.StateOf(entry.Root, entry.Path);
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.None,
                _uiScheduler);
    }

    /// <summary>
    /// A click on a grey tile on slow storage (review 64's answer to plan 45 Q1): its root is looked at on the look's own
    /// thread with its 2 s, never here; the click goes on when the root answered and the target is there, and otherwise
    /// does what a grey tile's click does (<see cref="MissingClicked"/>). No use is counted until something starts.
    /// </summary>
    private void LookThenActivate(ItemViewModel item, ShortcutItem shortcut, string root, string path, object? anchor, ActivationModifiers modifiers)
    {
        ClickLooked = _roots.LookAsync([(root, path)], force: true)
            .ContinueWith(
                _ =>
                {
                    if (!IsStillShown(item, shortcut))
                    {
                        return; // edited or removed meanwhile
                    }

                    item.Missing = _roots.StateOf(root, path);
                    if (item.IsMissing)
                    {
                        MissingClicked(item, shortcut, modifiers);
                        return;
                    }

                    _lastLaunchedId = Guid.Empty; // the same click going on, not a second one
                    ActivateAndReport(item, anchor, modifiers);
                },
                CancellationToken.None,
                TaskContinuationOptions.None,
                _uiScheduler);
    }

    /// <summary>
    /// What a click on a tile that is still grey does: a drive or a root that is not there says so (no Repair…: the path
    /// is not wrong, plan 45 WP4); a folder stack says its folder is not here; any other shortcut opens Repair….
    /// </summary>
    private void MissingClicked(ItemViewModel item, ShortcutItem shortcut, ActivationModifiers modifiers)
    {
        switch (item.Missing.Kind)
        {
            case MissingKind.NoDrive when DriveOf(shortcut) is { } mapping:
                _offeredDrive = (item.Id, modifiers);
                _dialogs.Show(new Notice(item.Name, string.Format(Strings.Drives_Offer, mapping.Drive), NoticeKind.Information, NoticeTarget.ConnectDrive, item.Id.ToString()));
                break;
            case MissingKind.NoDrive:
                _dialogs.Notify(item.Name, string.Format(Strings.Missing_NoDrive, item.Missing.Shown));
                break;
            case MissingKind.NoReach:
                _dialogs.Notify(item.Name, string.Format(Strings.Missing_NoReach, item.Missing.Shown));
                break;
            default:
                if (item.IsStack)
                {
                    // A folder stack has nothing to repair: its folder is simply not on this PC (0.17.1 plan 43 WP2).
                    _dialogs.Notify(item.Name, string.Format(Strings.Stack_MissingHere, shortcut.EffectiveLocation));
                }
                else
                {
                    RepairItem(item);
                }

                break;
        }
    }

    /// <summary>This PC's drive list's entry for a letter, and how its drive is made (0.20.0 plan 52 WP4); the app gives them.</summary>
    internal Func<char, DriveMapping?>? MappedDrive { get; set; }

    internal Func<DriveMapping, Task<DriveResult>>? ConnectDrive { get; set; }

    private (Guid Id, ActivationModifiers Modifiers) _offeredDrive;

    /// <summary>The list's entry for the letter the shortcut is on, while that letter has no drive.</summary>
    private DriveMapping? DriveOf(ShortcutItem shortcut) =>
        LocationProbe.Classify(shortcut, _storageOf) is { Kind: StorageKind.NoDrive, Root: { Length: > 0 } root } ? MappedDrive?.Invoke(root[0]) : null;

    /// <summary>
    /// The click on the notice a grey tile gave for its unconnected drive (plan 52 WP4): the drive is made, then the tile
    /// starts as its own click would have, with the keys held then. When the drive fails, a notice says why and leads to
    /// the drive window. A tile removed or edited meanwhile does nothing it would not do now.
    /// </summary>
    internal async Task ConnectDriveThenStartAsync(string? id)
    {
        if (!Guid.TryParse(id, out var key) || !_viewModels.TryGetValue(key, out var item) || item.Model is not ShortcutItem shortcut)
        {
            return;
        }

        if (DriveOf(shortcut) is { } mapping && ConnectDrive is { } connect)
        {
            var result = await connect(mapping);
            if (!result.Ok)
            {
                _dialogs.Show(DriveService.FailedNotice(mapping, result));
                return;
            }

            _roots.Forget(mapping.Drive + "\\");
            if (!IsStillShown(item, shortcut))
            {
                return;
            }
        }

        _lastLaunchedId = Guid.Empty; // the same click going on, not a second one
        ActivateAndReport(item, null, _offeredDrive.Id == key ? _offeredDrive.Modifiers : ActivationModifiers.None);
    }

    /// <summary>
    /// Resolves the icons of the Add Windows item menu on the icon worker ahead of time, one at a time after the
    /// bar's own icons, so opening the menu for the first time does not wait for twenty shell lookups.
    /// </summary>
    public async Task WarmCatalogIconsAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(5));
        foreach (var definition in SpecialItemSections.SelectMany(s => s.Items))
        {
            var source = definition.IconPath ?? definition.Location;
            try
            {
                await IconWorker.Shared.RunAsync(() => Icons.GetIcon(source, 16), IconWorker.LookupTimeout, source);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                AppLog.Default.Debug("Icons", $"Catalog icon for {source} could not be resolved ahead of time: {ex.Message}");
            }
        }
    }

    /// <summary>A notification (a health light that changed), as the app shows them.</summary>
    internal void Notify(string title, string message) => _dialogs.Notify(title, message);

    /// <summary>A notice from a caller that knows its kind and where a click on it leads (0.12.0 WP1).</summary>
    internal void Show(Notice notice) => _dialogs.Show(notice);

    public ItemViewModel GetOrCreateViewModel(LauncherItem item)
    {
        if (!_viewModels.TryGetValue(item.Id, out var viewModel))
        {
            viewModel = new ItemViewModel(this, item) { IsSearchDimmed = IsSearching }; // a group opened while searching
            _viewModels[item.Id] = viewModel;
            if (item is not SeparatorItem)
            {
                _defer(viewModel.LoadImage);
            }

            if (item is ShortcutItem shortcut)
            {
                Tracker.Watch(shortcut);
            }
        }

        return viewModel;
    }

    internal void NotifyListChanged(ItemListViewModel list)
    {
        if (list.Group is not null && _viewModels.TryGetValue(list.Group.Id, out var groupViewModel))
        {
            groupViewModel.RefreshFromModel();
            if (OpenGroup == groupViewModel)
            {
                OnPropertyChanged(nameof(PopupWidth));
            }
        }
    }

    // ----- type to find -------------------------------------------------------------------------

    /// <summary>
    /// What the user typed into the bar's search box. Shortcuts and special icons anywhere (inside groups too) that
    /// match stay lit, as do the groups that hold them; everything else fades (see <see cref="ItemSearch"/>).
    /// </summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                UpdateSearch();
            }
        }
    }

    public bool IsSearching => _searchText.Trim().Length > 0;

    /// <summary>The matches, best first.</summary>
    public IReadOnlyList<ItemViewModel> SearchResults => _searchResults;

    /// <summary>The match Enter opens (the first one until the arrows move it).</summary>
    public ItemViewModel? SelectedSearchResult => _searchIndex < _searchResults.Count ? _searchResults[_searchIndex] : null;

    /// <summary>Raised after a shortcut or special icon was opened (or its program brought forward), from a click, a key or a search.</summary>
    public event EventHandler<ItemViewModel>? ItemActivated;

    public void MoveSearchSelection(int delta)
    {
        if (_searchResults.Count == 0)
        {
            return;
        }

        _searchIndex = ((_searchIndex + delta) % _searchResults.Count + _searchResults.Count) % _searchResults.Count;
        ApplySearchStates();
    }

    /// <summary>Opens the selected match and ends the search. False when nothing matches.</summary>
    public bool LaunchSearchSelection(ActivationModifiers modifiers = ActivationModifiers.None)
    {
        if (SelectedSearchResult is not { } selected)
        {
            return false;
        }

        SearchText = string.Empty;
        Activate(selected, anchor: null, modifiers);
        return true;
    }

    public void ClearSearch() => SearchText = string.Empty;

    private void UpdateSearch()
    {
        var candidates = new List<SearchCandidate>();
        foreach (var item in Model.Items)
        {
            foreach (var entry in item is GroupItem group ? group.Items : [item])
            {
                if (entry is ShortcutItem or SpecialIconItem)
                {
                    candidates.Add(CandidateOf(entry));
                }
            }
        }

        _searchResults = ItemSearch.Rank(_searchText, candidates)
            .Select(id => Model.Find(id))
            .OfType<LauncherItem>()
            .Select(GetOrCreateViewModel)
            .ToList();
        _searchIndex = 0;
        ApplySearchStates();
        OnPropertyChanged(nameof(IsSearching));
        OnPropertyChanged(nameof(SearchResults));
    }

    private SearchCandidate CandidateOf(LauncherItem item)
    {
        if (item is SpecialIconItem special)
        {
            var handler = SpecialIcons.Resolve(special.Kind);
            return new SearchCandidate(item.Id, item.Name, handler.OriginalName(special) ?? handler.DisplayName); // a Computer icon: its PC's name
        }

        var location = (item as ShortcutItem)?.EffectiveLocation ?? string.Empty;
        var trimmed = location.Trim().TrimEnd('\\', '/');
        var cut = trimmed.LastIndexOfAny(['\\', '/']);
        var fileName = Path.GetFileNameWithoutExtension(cut >= 0 ? trimmed[(cut + 1)..] : trimmed);
        return new SearchCandidate(item.Id, item.Name, ShortcutItem.SuggestName(location), fileName);
    }

    /// <summary>
    /// Lights the matches and the groups that hold them, fades the rest, and frames the selected match together with
    /// its group, so the frame can be seen while the group is closed.
    /// </summary>
    private void ApplySearchStates()
    {
        var searching = IsSearching;
        var selected = SelectedSearchResult;
        var lit = new HashSet<Guid>(_searchResults.Select(r => r.Id));
        var framed = new HashSet<Guid>();
        if (selected is not null)
        {
            framed.Add(selected.Id);
        }

        foreach (var group in Model.Items.OfType<GroupItem>())
        {
            if (group.Items.Any(child => lit.Contains(child.Id)))
            {
                lit.Add(group.Id);
            }

            if (selected is not null && group.Items.Any(child => child.Id == selected.Id))
            {
                framed.Add(group.Id);
            }
        }

        foreach (var viewModel in _viewModels.Values)
        {
            viewModel.IsSearchDimmed = searching && !lit.Contains(viewModel.Id);
            viewModel.IsSearchSelected = searching && framed.Contains(viewModel.Id);
        }

        OnPropertyChanged(nameof(SelectedSearchResult));
    }

    // ----- actions ------------------------------------------------------------------------------

    public void Activate(ItemViewModel item, object? anchor) => Activate(item, anchor, ActivationModifiers.None);

    public void Activate(ItemViewModel item, object? anchor, ActivationModifiers modifiers) => ActivateAndReport(item, anchor, modifiers);

    /// <summary>
    /// <see cref="Activate"/>, and whether something was started (or brought forward): voice launch says "Starting X"
    /// only then (review 27), not before an approval window that may be cancelled.
    /// </summary>
    public LaunchOutcome ActivateAndReport(ItemViewModel item, object? anchor, ActivationModifiers modifiers)
    {
        if (item.IsSeparator)
        {
            return LaunchOutcome.Cancelled; // a divider or caption does nothing when clicked
        }

        if (item.IsGroup)
        {
            ToggleGroupPopup(item, anchor);
            return LaunchOutcome.Cancelled;
        }

        var now = DateTime.UtcNow;
        if (item.Id == _lastLaunchedId && now - _lastLaunchedAt < LaunchDebounce && !(item.IsSpecial && item.SpecialHandler.TakesEveryClick))
        {
            return LaunchOutcome.Cancelled; // a natural double-click in single-click mode
        }

        _lastLaunchedId = item.Id;
        _lastLaunchedAt = now;

        if (item.Model is UnknownItem unknown)
        {
            _dialogs.Notify(item.Name, unknown.IsUnreadable ? Strings.Launch_UnreadableItem : Strings.Launch_NewerVersionOpen);
            return LaunchOutcome.Cancelled;
        }

        if (item.Model is SpecialIconItem special)
        {
            var specialResult = item.SpecialHandler.Activate(special, modifiers);
            if (specialResult.Outcome == LaunchOutcome.Failed)
            {
                _dialogs.Notify(item.Name, specialResult.ErrorMessage ?? Strings.Common_UnknownError);
            }

            IsGroupPopupOpen = false;
            ItemActivated?.Invoke(this, item);
            return specialResult.Outcome;
        }

        if (item.Model is not ShortcutItem shortcutToLaunch)
        {
            return LaunchOutcome.Cancelled;
        }

        if (item.IsMissing)
        {
            var (kind, path, root) = LocationProbe.Classify(shortcutToLaunch, _storageOf);
            if (kind == StorageKind.Slow)
            {
                LookThenActivate(item, shortcutToLaunch, root!, path!, anchor, modifiers); // never a look here, on the UI thread
                return LaunchOutcome.Cancelled;
            }

            // Checked again now (a fixed local drive: quick; a letter without a drive: no I/O): it may have come back since.
            item.Missing = MissingNow(shortcutToLaunch);
            if (item.IsMissing)
            {
                MissingClicked(item, shortcutToLaunch, modifiers);
                return LaunchOutcome.Cancelled;
            }
        }

        // A folder that opens as a stack; Shift or a middle click opens it in Explorer as before.
        if (shortcutToLaunch.OpenAsStack
            && modifiers == ActivationModifiers.None
            && Environment.ExpandEnvironmentVariables(shortcutToLaunch.EffectiveLocation.Trim().Trim('"')) is var stackFolder
            && (IconWorker.IsOnSlowStorage(stackFolder) || Directory.Exists(stackFolder))) // a share is not asked here, on the UI thread: the stack says so when it cannot be read
        {
            // A file dropped onto a program inside the stack goes the way a drop onto a shortcut of the bar goes
            // (DropArguments: the same quoting and the same refusals), for a shortcut made of that program's path.
            _dialogs.ShowFolderStack(
                item.Name,
                stackFolder,
                shortcutToLaunch.StackNewestFirst,
                (program, files) => _launcher.LaunchWith(ShortcutItem.FromPath(program), files)); // a program in the stack is no item of the bar: not counted
            CountUse(shortcutToLaunch, LaunchOutcome.Started);
            IsGroupPopupOpen = false;
            ItemActivated?.Invoke(this, item);
            return LaunchOutcome.Started;
        }

        // The taskbar's keys: Shift or a middle click starts another instance, Ctrl+Shift starts one as administrator.
        var asAdministrator = modifiers.HasFlag(ActivationModifiers.Control) && modifiers.HasFlag(ActivationModifiers.Shift);
        var newInstance = asAdministrator || modifiers.HasFlag(ActivationModifiers.Shift) || modifiers.HasFlag(ActivationModifiers.NewInstance);
        var switched = !newInstance && _windows is not null && LaunchPlanner.SwitchesWhenRunning(shortcutToLaunch)
            ? string.IsNullOrWhiteSpace(shortcutToLaunch.Parameters)
                ? _windows.TrySwitch(Tracker.ProcessIdsOf(shortcutToLaunch.Id), Tracker.PackageFamilyOf(shortcutToLaunch.Id))
                : _windows.TrySwitch(Tracker.LaunchedProcessIdsOf(shortcutToLaunch.Id)) // with parameters: only the copies it started
            : SwitchKind.Launch;
        if (switched != SwitchKind.Launch)
        {
            // Brought forward is a use; a click that minimised the program in front is none (0.12.2, review 29 N2).
            var outcome = switched == SwitchKind.Minimize ? LaunchOutcome.Minimized : LaunchOutcome.Started;
            CountUse(shortcutToLaunch, outcome);
            IsGroupPopupOpen = false;
            ItemActivated?.Invoke(this, item);
            return outcome;
        }

        var result = _launcher.Launch(shortcutToLaunch, asAdministrator);
        CountUse(shortcutToLaunch, result.Outcome);
        if (result.Outcome == LaunchOutcome.Failed)
        {
            _dialogs.Notify(string.Format(Strings.Launch_CantOpen, item.Name), $"{result.ErrorMessage}\n{item.Location}");
            return LaunchOutcome.Failed;
        }

        if (result.Outcome == LaunchOutcome.Started)
        {
            StartLaunchFeedback(item);
        }

        IsGroupPopupOpen = false;
        ItemActivated?.Invoke(this, item);
        return result.Outcome;
    }

    // ----- launch feedback ----------------------------------------------------------------------

    /// <summary>How long an icon pulses after a launch at most; shortened by tests.</summary>
    internal static TimeSpan LaunchFeedbackDuration { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Completes when the current pulse has run out (at once when there is none); tests await it.</summary>
    internal Task LaunchFeedbackExpiry { get; private set; } = Task.CompletedTask;

    /// <summary>The icon that is pulsing: the one started, or the group it sits in (the popup closes on a launch).</summary>
    internal ItemViewModel? LaunchingItem => _launching;

    /// <summary>
    /// Makes the started item's icon pulse while the program comes up. It stops when the bar loses the foreground
    /// (<see cref="EndLaunchFeedback"/>, called by the window) or after <see cref="LaunchFeedbackDuration"/>.
    /// </summary>
    private void StartLaunchFeedback(ItemViewModel item)
    {
        EndLaunchFeedback();
        Model.Find(item.Id, out var parent);
        var shown = parent is null ? item : GetOrCreateViewModel(parent);
        _launching = shown;
        shown.IsLaunching = true;
        var version = _launchFeedbackVersion;
        LaunchFeedbackExpiry = EndLaunchFeedbackLaterAsync(version);
    }

    /// <summary>Stops the pulse of the last launch, if any.</summary>
    public void EndLaunchFeedback()
    {
        _launchFeedbackVersion++;
        if (_launching is { } item)
        {
            _launching = null;
            item.IsLaunching = false;
        }
    }

    private async Task EndLaunchFeedbackLaterAsync(int version)
    {
        await Task.Delay(LaunchFeedbackDuration);
        if (version == _launchFeedbackVersion)
        {
            EndLaunchFeedback();
        }
    }

    // ----- separators and colour tags ---------------------------------------------------------

    /// <summary>Adds a separator of <paramref name="kind"/> at <paramref name="index"/>; a label asks for its text first.</summary>
    public void AddSeparator(ItemListViewModel list, int index, string kind)
    {
        var separator = new SeparatorItem { Kind = kind };
        if (separator.EffectiveKind == SeparatorItem.Label)
        {
            var generation = LayoutGeneration;
            var text = _dialogs.AskText(Strings.Separator_LabelTitle, Strings.Separator_LabelPrompt, null)?.Trim();
            if (string.IsNullOrEmpty(text) || ReplacedSince(generation, text))
            {
                return;
            }

            separator.Name = text;
        }

        Model.Insert(separator, list.Group, index);
        list.Sync();
        Save();
    }

    public void AddSeparatorAfter(ItemViewModel item, string kind)
    {
        var list = ListContaining(item, out var index);
        AddSeparator(list, index + 1, kind);
    }

    /// <summary>
    /// Turns a separator into another kind. Choosing a label asks for its text, offering the current one when it is a
    /// label already; a row line's caption goes with it without a question (0.14.0). A label turned into a row line
    /// keeps its text as the row line's caption. A line's, gap's or row-start line's name means nothing (it may be
    /// "Group" from a 0.6.0 PC), so it is neither offered nor kept.
    /// </summary>
    public void SetSeparatorKind(ItemViewModel item, string kind)
    {
        if (item.Model is not SeparatorItem separator)
        {
            return;
        }

        var draft = (SeparatorItem)separator.Clone();
        draft.Kind = kind;
        var text = SeparatorItem.HasText(separator.EffectiveKind) ? separator.Name?.Trim() ?? string.Empty : string.Empty;
        if (draft.EffectiveKind == SeparatorItem.Label)
        {
            if (separator.EffectiveKind == SeparatorItem.Label || text.Length == 0)
            {
                var generation = LayoutGeneration;
                text = _dialogs.AskText(Strings.Separator_LabelTitle, Strings.Separator_LabelPrompt, separator.EffectiveKind == SeparatorItem.Label ? text : null)?.Trim() ?? string.Empty;
                if (text.Length == 0 || ReplacedSince(generation, separator.Name))
                {
                    return;
                }
            }

            draft.Name = text;
        }
        else if (draft.EffectiveKind == separator.EffectiveKind)
        {
            return;
        }
        else
        {
            draft.Name = draft.EffectiveKind == SeparatorItem.RowLine ? text : string.Empty; // a caption's text stays only with a row line
        }

        Model.Update(draft);
        item.RefreshFromModel();
        Save();
    }

    /// <summary>
    /// A row line's caption (0.14.0) and its look (0.15.0 WP7b), in the text icon window's Caption mode in place of the plain
    /// question: an empty text takes the caption away, and its look with it; Cancel changes nothing.
    /// </summary>
    public void EditSeparatorText(ItemViewModel item)
    {
        if (item.Model is not SeparatorItem { EffectiveKind: SeparatorItem.RowLine } separator)
        {
            return;
        }

        var generation = LayoutGeneration;
        if (_dialogs.EditCaption(separator.Name, separator.CaptionLook, CaptionDefaults) is not { } answer || ReplacedSince(generation, separator.Name))
        {
            return;
        }

        var text = answer.Text?.Trim() ?? string.Empty;
        var look = text.Length == 0 ? null : answer.Look?.Normalized();
        if (text == (separator.Name?.Trim() ?? string.Empty) && Equals(look, separator.CaptionLook))
        {
            return;
        }

        var draft = (SeparatorItem)separator.Clone();
        draft.Name = text;
        draft.CaptionLook = look;
        Model.Update(draft);
        item.RefreshFromModel();
        Save();
    }

    /// <summary>
    /// 文字外觀… of a widget (0.15.0 WP7b): its value's look in the text icon window's Widget mode, with what its tile shows
    /// now, and since 0.16.0 (WP4) its name's in the window's second part; both saved on OK and drawn at once, without making
    /// the widget anew (a command tile does not run again). A name typed there (0.20.1 plan 54) is the item's from then on, as
    /// after a rename. Cancel, or OK without a change, changes nothing.
    /// </summary>
    public void EditTextLook(ItemViewModel item)
    {
        if (item.Model is not SpecialIconItem special || !item.CanEditTextLook)
        {
            return;
        }

        var (sample, defaults) = WidgetTile(item) ?? (special.Name, TextLookWindows.FallbackDefaults());
        var request = new WidgetLookRequest(
            special.Name, sample, special.TextLook, defaults, special.NameLook, NameLookDefaults,
            string.Equals(special.Kind, SpecialIconKinds.Clock, StringComparison.OrdinalIgnoreCase),
            string.Equals(special.Kind, SpecialIconKinds.PcName, StringComparison.OrdinalIgnoreCase) ? Strings.TextLook_PcName : null);
        var generation = LayoutGeneration;
        if (_dialogs.EditTextLook(request) is not { } answer || ReplacedSince(generation, special.Name))
        {
            return;
        }

        var look = answer.Look?.Normalized();
        var nameLook = answer.NameLook?.Normalized();
        var renamed = answer.Name is { } name && RenameItem(special.Id, name, save: false);
        if (!renamed && Equals(look, special.TextLook) && Equals(nameLook, special.NameLook))
        {
            return;
        }

        var draft = (SpecialIconItem)special.Clone(); // with the new name
        draft.TextLook = look;
        draft.NameLook = nameLook;
        Model.Update(draft);
        item.RefreshFromModel();
        item.ApplyTextLook();
        Save();
    }

    /// <summary>What a widget's tile shows now and how its text is drawn without a look (0.15.0 WP7b); none without a gauge.</summary>
    internal (string Sample, TextLookDefaults Defaults)? WidgetTile(ItemViewModel item) =>
        item.Gauge is { } gauge ? (gauge.Label, gauge.LookDefaults(UiFonts.BarFontFamily(), IconSize)) : null;

    /// <summary>The view model of the item with <paramref name="id"/> on the bar or in a group whose popup was shown; none else.</summary>
    internal ItemViewModel? ItemViewModelOf(Guid id)
    {
        var lists = new Stack<ItemListViewModel>();
        lists.Push(RootItems);
        while (lists.Count > 0)
        {
            foreach (var item in lists.Pop().Items)
            {
                if (item.Model.Id == id)
                {
                    return item;
                }

                if (item.CreatedChildren is { } children)
                {
                    lists.Push(children);
                }
            }
        }

        return null;
    }

    /// <summary>Gives the item a colour tag (<see cref="ColorTags"/>), or takes it away with <see langword="null"/>.</summary>
    public void SetColorTag(ItemViewModel item, string? tag)
    {
        var normalized = ColorTags.Normalize(tag);
        if (item.IsUnknown || string.Equals(item.Model.ColorTag, normalized, StringComparison.Ordinal))
        {
            return; // an item from a newer version is written back as it was read, so a tag would not be kept
        }

        var draft = item.Model.Clone();
        draft.ColorTag = normalized;
        Model.Update(draft);
        item.RefreshFromModel();
        Save();
    }

    /// <summary>Opens files dropped onto a shortcut with that shortcut's program, or hands them to a special icon.</summary>
    public void OpenWith(ItemViewModel target, IReadOnlyList<string> paths)
    {
        if (target.Model is SpecialIconItem special)
        {
            _ = DropOnSpecialAsync(target, special, paths);
            return;
        }

        if (target.Model is not ShortcutItem shortcut || !DropArguments.SupportsOpenWith(shortcut))
        {
            return;
        }

        var result = _launcher.LaunchWith(shortcut, paths);
        CountUse(shortcut, result.Outcome); // once, however many files it starts the program for
        if (result.Outcome == LaunchOutcome.Failed)
        {
            _dialogs.Notify(string.Format(Strings.Launch_CantOpenWith, target.Name), $"{result.ErrorMessage}\n{shortcut.EffectiveLocation}");
            return;
        }

        IsGroupPopupOpen = false;
    }

    /// <summary>Ctrl+V on a focused special icon that takes a paste (a bucket). False when the icon does not.</summary>
    public bool PasteOnto(ItemViewModel target)
    {
        if (target.Model is not SpecialIconItem special || !target.SpecialHandler.AcceptsPaste(special))
        {
            return false;
        }

        _ = PasteOnSpecialAsync(target, special);
        return true;
    }

    private async Task PasteOnSpecialAsync(ItemViewModel target, SpecialIconItem special)
    {
        var result = await target.SpecialHandler.PasteAsync(special);
        if (result.Outcome == LaunchOutcome.Failed)
        {
            _dialogs.Notify(target.Name, result.ErrorMessage ?? Strings.Common_UnknownError);
        }
    }

    /// <summary>A text dropped on a special icon that takes one (a plugin's tile).</summary>
    public void DropText(ItemViewModel target, string text)
    {
        if (target.Model is SpecialIconItem special && target.SpecialHandler.DropText(special, text) is { Outcome: LaunchOutcome.Failed } result)
        {
            _dialogs.Notify(target.Name, result.ErrorMessage ?? Strings.Common_UnknownError);
        }
    }

    private async Task DropOnSpecialAsync(ItemViewModel target, SpecialIconItem special, IReadOnlyList<string> paths)
    {
        var result = await target.SpecialHandler.DropFilesAsync(special, paths);
        if (result.Outcome == LaunchOutcome.Failed)
        {
            _dialogs.Notify(target.Name, result.ErrorMessage ?? Strings.Common_UnknownError);
        }
    }

    public void ToggleGroupPopup(ItemViewModel group, object? anchor)
    {
        if (IsGroupPopupOpen && OpenGroup == group)
        {
            IsGroupPopupOpen = false;
            return;
        }

        OpenGroup = group;
        GroupActivated?.Invoke(this, new GroupActivatedEventArgs(group, anchor));
        IsGroupPopupOpen = true;
    }

    public void NewShortcut(ItemListViewModel list, int index)
    {
        var draft = new ShortcutItem();
        var generation = LayoutGeneration;
        if (!_dialogs.ShowItemProperties(draft, isNew: true, IconSize) || ReplacedSince(generation, draft.Name))
        {
            return;
        }

        ApproveSavedHealthCheck(null, hadCheckBefore: false, draft); // typed here

        Model.Insert(draft, list.Group, index);
        list.Sync();
        Save();
    }

    public void NewShortcutAfter(ItemViewModel item)
    {
        var list = ListContaining(item, out var index);
        NewShortcut(list, index + 1);
    }

    public void NewGroup(ItemListViewModel list, int index)
    {
        if (!list.IsRoot)
        {
            list = RootItems;
            index = int.MaxValue;
        }

        var draft = new GroupItem { Name = Strings.Common_Group };
        var generation = LayoutGeneration;
        if (!_dialogs.ShowItemProperties(draft, isNew: true, IconSize) || ReplacedSince(generation, draft.Name))
        {
            return;
        }

        Model.Insert(draft, null, index);
        list.Sync();
        Save();
    }

    public void NewGroupAfter(ItemViewModel item)
    {
        var list = ListContaining(item, out var index);
        NewGroup(list, index + 1);
    }

    public void AddSpecialItem(SpecialItemDefinition definition, ItemListViewModel list, int index)
    {
        Model.Insert(definition.CreateShortcut(), list.Group, index);
        list.Sync();
        Save();
    }

    public void AddSpecialItemAfter(SpecialItemDefinition definition, ItemViewModel item)
    {
        var list = ListContaining(item, out var index);
        AddSpecialItem(definition, list, index + 1);
    }

    /// <summary>Creates a special icon of the handler's kind after its properties dialog was confirmed.</summary>
    public void AddSpecialIcon(ISpecialIconHandler handler, ItemListViewModel list, int index)
    {
        var item = handler.CreateItem();
        var generation = LayoutGeneration;
        if (!handler.ShowProperties(item, isNew: true) || ReplacedSince(generation, item.Name))
        {
            handler.StoreEdit(item, null);
            return;
        }

        handler.StoreEdit(item, () =>
        {
            Model.Insert(item, list.Group, index);
            list.Sync();
            Save();
        });
    }

    public void AddSpecialIconAfter(ISpecialIconHandler handler, ItemViewModel item)
    {
        var list = ListContaining(item, out var index);
        AddSpecialIcon(handler, list, index + 1);
    }

    /// <summary>Add apps…: the installed apps the user ticks become shortcuts at <paramref name="index"/>.</summary>
    public void AddApp(ItemListViewModel list, int index)
    {
        var generation = LayoutGeneration;
        var apps = _dialogs.ShowAddApp(LocationsOnBar());
        if (apps.Count > 0 && ReplacedSince(generation, null))
        {
            return;
        }

        AddApps(apps, list, index);
    }

    public void AddAppAfter(ItemViewModel item)
    {
        var list = ListContaining(item, out var index);
        AddApp(list, index + 1);
    }

    /// <summary>
    /// Import…: the shortcuts and sessions the user ticks become shortcuts at <paramref name="index"/>, or, on the bar
    /// itself and when asked, one group per source.
    /// </summary>
    public void Import(ItemListViewModel list, int index)
    {
        var generation = LayoutGeneration;
        if (_dialogs.ShowImport(Model.AllShortcuts().ToList(), canGroup: list.IsRoot) is not { Chosen.Count: > 0 } request || ReplacedSince(generation, null))
        {
            return;
        }

        var items = ImportPlan.Build(request.Chosen, request.GroupPerSource && list.IsRoot, ImportViewModel.SourceName, DataLocation.ForStorage);
        foreach (var item in items)
        {
            Model.Insert(item, list.Group, index);
            index = index == int.MaxValue ? index : index + 1;
        }

        list.Sync();
        Save();
        AppLog.Default.Info("Layout", $"Imported {request.Chosen.Count} shortcut(s) into \"{list.Group?.Name ?? "the bar"}\"{(request.GroupPerSource && list.IsRoot ? $", in {items.Count} group(s)" : string.Empty)}");
    }

    public void ImportAfter(ItemViewModel item)
    {
        var list = ListContaining(item, out var index);
        Import(list, index + 1);
    }

    /// <summary>One shortcut per app, named as the Start menu names it, inserted in order.</summary>
    internal void AddApps(IReadOnlyList<InstalledApp> apps, ItemListViewModel list, int index)
    {
        if (apps.Count == 0)
        {
            return;
        }

        foreach (var app in apps)
        {
            Model.Insert(new ShortcutItem { Name = app.Name, Location = DataLocation.ForStorage(app.Location) }, list.Group, index);
            index = index == int.MaxValue ? index : index + 1;
        }

        list.Sync();
        Save();
        AppLog.Default.Info("Layout", $"Added {apps.Count} installed app(s) into \"{list.Group?.Name ?? "the bar"}\"");
    }

    /// <summary>Every shortcut's location on this PC, expanded, for marking what is already on the bar.</summary>
    private HashSet<string> LocationsOnBar() =>
        new(Model.AllShortcuts().Select(s => Environment.ExpandEnvironmentVariables(s.EffectiveLocation.Trim())), StringComparer.OrdinalIgnoreCase);

    /// <summary>Creates one shortcut per dropped path, inserting them in order at <paramref name="index"/>.</summary>
    public void AddPaths(IEnumerable<string> paths, ItemListViewModel list, int index)
    {
        var added = false;
        foreach (var path in paths.Where(p => !string.IsNullOrWhiteSpace(p)))
        {
            Model.Insert(ShortcutItem.FromPath(path), list.Group, index);
            index = index == int.MaxValue ? index : index + 1;
            added = true;
        }

        if (added)
        {
            list.Sync();
            Save();
            AppLog.Default.Info("Layout", $"Added dropped item(s) as shortcuts into \"{list.Group?.Name ?? "the bar"}\"");
        }
    }

    public void AddLink(string url, ItemListViewModel list, int index) => AddPaths([url], list, index);

    /// <summary>
    /// <c>--add</c> (Explorer's <em>Send to</em>): shortcuts to <paramref name="paths"/> at the end of the bar, or of the
    /// group <paramref name="groupName"/> on the bar (any case), which is made when there is none.
    /// </summary>
    public void AddPathsFromCommandLine(IReadOnlyList<string> paths, string? groupName)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count == 0)
        {
            return;
        }

        var list = RootItems;
        if (!string.IsNullOrWhiteSpace(groupName))
        {
            var group = Model.Items.OfType<GroupItem>().FirstOrDefault(g => string.Equals(g.Name, groupName.Trim(), StringComparison.OrdinalIgnoreCase));
            if (group is null)
            {
                group = new GroupItem { Name = groupName.Trim() };
                Model.Insert(group, null, int.MaxValue);
                RootItems.Sync();
            }

            list = ListFor(group);
        }

        AddPaths(paths, list, int.MaxValue);
    }

    /// <summary><c>--launch</c>: starts the first shortcut called <paramref name="name"/> (any case) as a click does; false when there is none.</summary>
    public bool LaunchByName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var shortcut = Model.AllShortcuts().FirstOrDefault(s => string.Equals(s.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
        if (shortcut is null)
        {
            _dialogs.Notify(Strings.Commands_Title, string.Format(Strings.Commands_NoShortcut, name.Trim()));
            return false;
        }

        Activate(GetOrCreateViewModel(shortcut), anchor: null);
        return true;
    }

    /// <summary>Starts the shortcut with this id as a click does, for a plugin that may (plan 56); false when there is none.</summary>
    public bool LaunchById(Guid id)
    {
        if (Model.Find(id) is not ShortcutItem shortcut)
        {
            return false;
        }

        Activate(GetOrCreateViewModel(shortcut), anchor: null);
        return true;
    }

    /// <summary>Reorders within a list or moves between the root and a group. Returns false when the move is not allowed.</summary>
    public bool MoveItem(Guid id, ItemListViewModel targetList, int insertBeforeIndex)
    {
        var item = Model.Find(id, out var sourceParent);
        if (item is null || (item is GroupItem && !targetList.IsRoot))
        {
            return false;
        }

        Model.Move(id, targetList.Group, insertBeforeIndex);
        ListFor(sourceParent).Sync();
        if (!ReferenceEquals(sourceParent, targetList.Group))
        {
            targetList.Sync();
        }

        Save();
        return true;
    }

    public bool MoveIntoGroup(Guid id, ItemViewModel group)
    {
        var item = Model.Find(id, out var sourceParent);
        if (item is null || item is GroupItem || group.Model is not GroupItem groupModel || id == group.Id)
        {
            return false;
        }

        Model.MoveIntoGroup(id, groupModel);
        ListFor(sourceParent).Sync();
        group.Children?.Sync();
        Save();
        return true;
    }

    public void EditItem(ItemViewModel item)
    {
        if (item.Model is UnknownItem unknown)
        {
            _dialogs.Notify(item.Name, unknown.IsUnreadable ? Strings.Launch_UnreadableItem : Strings.Launch_NewerVersionEdit);
            return;
        }

        if (item.Model is SeparatorItem)
        {
            if (item.IsLabelSeparator)
            {
                SetSeparatorKind(item, SeparatorItem.Label); // edits the caption
            }
            else if (item.IsRowLineSeparator)
            {
                EditSeparatorText(item); // a row line's caption, as a label's (0.14.0)
            }

            return;
        }

        var draft = item.Model.Clone();
        var healthBefore = item.Model is ShortcutItem shortcutBefore ? HealthCheck.HashOf(shortcutBefore) : null;
        var hadCheckBefore = item.Model is ShortcutItem { HealthCheck: { } textBefore } && !string.IsNullOrWhiteSpace(textBefore);
        var generation = LayoutGeneration;
        var saved = draft is SpecialIconItem specialDraft
            ? item.SpecialHandler.ShowProperties(specialDraft, isNew: false)
            : _dialogs.ShowItemProperties(draft, isNew: false, IconSize);
        var isApplied = saved && !ReplacedSince(generation, item.Name);
        if (draft is SpecialIconItem special)
        {
            item.SpecialHandler.StoreEdit(special, isApplied ? Store : null);
        }
        else if (isApplied)
        {
            Store();
        }

        void Store()
        {
            if (draft is ShortcutItem savedShortcut)
            {
                ApproveSavedHealthCheck(healthBefore, hadCheckBefore, savedShortcut);
            }

            Model.Update(draft);
            item.RefreshFromModel();
            if (item.IsSpecial)
            {
                item.RebuildGauge();
            }

            item.LoadImage();
            if (item.Model is ShortcutItem edited)
            {
                Tracker.Watch(edited);
            }

            OnPropertyChanged(nameof(HasMultiLaunchMembers));
            Save();
        }
    }

    /// <summary>
    /// The Repair dialog for a shortcut: the chosen path becomes this PC's own location (other PCs that share the bar
    /// keep theirs) or, if the user says so, the location on every PC.
    /// </summary>
    public void RepairItem(ItemViewModel item)
    {
        var generation = LayoutGeneration;
        if (item.Model is not ShortcutItem shortcut || _dialogs.ShowRepair(shortcut) is not { } repair || ReplacedSince(generation, shortcut.Name))
        {
            return;
        }

        var draft = (ShortcutItem)shortcut.Clone();
        var path = DataLocation.ForStorage(repair.Path); // %APPDRIVE% on a portable copy's own drive
        if (StartsInProgramFolder(shortcut))
        {
            draft.StartIn = null; // it followed the old program: now every PC starts the program in its own folder
        }

        if (repair.OnlyThisPc && ThisDevice.Id is { } device)
        {
            draft.SetLocationFor(device, path);
        }
        else
        {
            draft.Location = path;
            if (ThisDevice.Id is { } here)
            {
                draft.SetLocationFor(here, null);
            }
        }

        Model.Update(draft);
        AppLog.Default.Info("Layout", $"Repaired \"{shortcut.Name}\": {repair.Path}{(repair.OnlyThisPc ? " (this PC only)" : string.Empty)}");
        item.RefreshFromModel();
        item.LoadImage();
        Tracker.Watch(shortcut);
        Save();
    }

    /// <summary>Opens the live log of the shortcut's latest captured run.</summary>
    public void ShowLog(ItemViewModel item)
    {
        if (!item.IsShortcut)
        {
            return;
        }

        _dialogs.ShowLog(new LogViewerViewModel(item.Name, Tracker.LatestLog(item.Id), Tracker.LogDirectory));
    }

    // ----- remove with undo -------------------------------------------------------------------

    /// <summary>How long the Undo offer stays after a removal; shortened by tests.</summary>
    internal static TimeSpan UndoWindow { get; set; } = TimeSpan.FromSeconds(10);

    private sealed record PendingRemoval(LauncherItem Item, Guid? ParentId, int Index);

    /// <summary>True while the last removal can still be undone (the banner under the icons is showing).</summary>
    public bool CanUndoRemove => _pendingRemoval is not null;

    public string UndoText => _pendingRemoval is null ? string.Empty : string.Format(Strings.Launch_Removed, DisplayNameOf(_pendingRemoval.Item));

    /// <summary>What an item is called in messages: its name, or for a line or gap what it is.</summary>
    private static string DisplayNameOf(LauncherItem item) => item switch
    {
        SeparatorItem { EffectiveKind: SeparatorItem.Line } => Strings.Separator_LineName,
        SeparatorItem { EffectiveKind: SeparatorItem.Gap } => Strings.Separator_GapName,
        _ => item.Name,
    };

    public ICommand UndoRemoveCommand { get; }

    /// <summary>The bar window's keys, as the settings give them (<see cref="WindowKeyMap"/>).</summary>
    public WindowKeyMap Keys { get; private set; }

    /// <summary>What the menus show next to each action, by action name (<c>KeyText[NewShortcut]</c>).</summary>
    public IReadOnlyDictionary<string, string> KeyText => Keys.Texts;

    /// <summary>Reads the window's keys again after the settings changed.</summary>
    private void RefreshKeys()
    {
        Keys = WindowKeyMap.From(Model.Settings);
        OnPropertyChanged(nameof(Keys));
        OnPropertyChanged(nameof(KeyText));
    }

    /// <summary>Completes when the current Undo offer has expired (at once when there is none); tests await it.</summary>
    internal Task UndoExpiry { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Removes a shortcut or special icon at once and offers Undo for <see cref="UndoWindow"/>. Removing a group
    /// takes everything in it with it, so that still asks first and cannot be undone.
    /// </summary>
    public void RemoveItem(ItemViewModel item)
    {
        if (item.IsGroup)
        {
            var message = item.ChildCount == 0
                ? string.Format(Strings.Launch_RemoveGroupQuestion, item.Name)
                : string.Format(Strings.Launch_RemoveGroupWithItems, item.Name, item.ChildCount);
            if (!_dialogs.Confirm(Strings.Launch_RemoveGroupTitle, message))
            {
                return;
            }
        }

        var removed = Model.Find(item.Id, out var parent);
        if (removed is null)
        {
            return;
        }

        var index = 0;
        foreach (var candidate in Model.ItemsOf(parent))
        {
            if (candidate.Id == item.Id)
            {
                break;
            }

            index++;
        }

        if (!Model.Remove(item.Id))
        {
            return;
        }

        AppLog.Default.Info("Layout", $"Removed \"{item.Name}\"");

        if (item.Model is GroupItem group)
        {
            foreach (var child in group.Items)
            {
                if (_viewModels.Remove(child.Id, out var childViewModel))
                {
                    childViewModel.Detach();
                }

                Tracker.Unwatch(child.Id);
            }

            if (OpenGroup == item)
            {
                IsGroupPopupOpen = false;
            }
        }

        item.Detach();
        _viewModels.Remove(item.Id);
        Tracker.Unwatch(item.Id);
        ListFor(parent).Sync();
        OnPropertyChanged(nameof(HasMultiLaunchMembers));
        Save();

        if (!item.IsGroup)
        {
            OfferUndo(new PendingRemoval(removed, parent?.Id, index));
        }
    }

    private void OfferUndo(PendingRemoval removal)
    {
        _pendingRemoval = removal;
        var version = ++_removalVersion;
        NotifyUndoChanged();
        UndoExpiry = ExpireUndoAsync(version);
    }

    private async Task ExpireUndoAsync(int version)
    {
        await Task.Delay(UndoWindow);
        if (version == _removalVersion && _pendingRemoval is not null)
        {
            _pendingRemoval = null;
            NotifyUndoChanged();
        }
    }

    /// <summary>Puts the last removed item back where it was; at the end of the root when its group has gone since.</summary>
    public void UndoRemove()
    {
        if (_pendingRemoval is not { } removal)
        {
            return;
        }

        _pendingRemoval = null;
        _removalVersion++;
        NotifyUndoChanged();
        if (Model.Contains(removal.Item.Id))
        {
            return;
        }

        var parent = removal.ParentId is { } parentId ? Model.FindGroup(parentId) : null;
        var index = removal.ParentId is not null && parent is null ? int.MaxValue : removal.Index;
        Model.Insert(removal.Item, parent, index);
        AppLog.Default.Info("Layout", $"Restored \"{removal.Item.Name}\"");
        ListFor(parent).Sync();
        OnPropertyChanged(nameof(HasMultiLaunchMembers));
        Save();
    }

    private void NotifyUndoChanged()
    {
        OnPropertyChanged(nameof(CanUndoRemove));
        OnPropertyChanged(nameof(UndoText));
    }

    // ----- the notice row --------------------------------------------------------------------------

    /// <summary>How long a line stays in the notice row; shortened by tests.</summary>
    internal static TimeSpan BarMessageWindow { get; set; } = TimeSpan.FromSeconds(10);

    private int _barMessageVersion;
    private bool _toldGridLocked;

    /// <summary>
    /// A line the notice row under the icons shows for <see cref="BarMessageWindow"/>, without a button (0.15.0 WP1: the
    /// grid is locked); <see langword="null"/> when there is none. The window at the pointer shows it under its icons.
    /// </summary>
    public string? BarMessage { get; private set; }

    public bool HasBarMessage => BarMessage is not null;

    /// <summary>Completes when the current line of the notice row has gone (at once when there is none); tests await it.</summary>
    internal Task BarMessageExpiry { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// A drag that did not start because the grid is locked (<see cref="LockGrid"/>): the first in a run says so in the
    /// notice row, with the way to unlock it; later ones in the same run are silent.
    /// </summary>
    internal void RefuseMove()
    {
        if (_toldGridLocked)
        {
            return;
        }

        _toldGridLocked = true;
        AppLog.Default.Info("Layout", "A drag on the locked grid did not start; the notice row says how to unlock it");
        SetBarMessage(Strings.Main_GridLocked);
    }

    private void SetBarMessage(string? text)
    {
        BarMessage = text;
        var version = ++_barMessageVersion;
        OnPropertyChanged(nameof(BarMessage));
        OnPropertyChanged(nameof(HasBarMessage));
        BarMessageExpiry = text is null ? Task.CompletedTask : ExpireBarMessageAsync(version);
    }

    private async Task ExpireBarMessageAsync(int version)
    {
        await Task.Delay(BarMessageWindow);
        if (version == _barMessageVersion && BarMessage is not null)
        {
            SetBarMessage(null);
        }
    }

    // ----- the offer to receive (0.20.0 plan 51 WP1) -----------------------------------------------------------------

    /// <summary>
    /// How long the offer stays without a click: as long as no second one would come from that PC (ten minutes); shortened
    /// by tests.
    /// </summary>
    internal static TimeSpan ReceiveOfferWindow { get; set; } = Core.Sync.Direct.RefusedNotices.Every;

    private Func<bool>? _acceptOffer;
    private int _receiveOfferVersion;

    /// <summary>
    /// The line of the row that offers to turn receiving on, after another PC's file was refused because this PC does not
    /// take files now (plan 51 WP1); <see langword="null"/> when there is none. A click on the row turns receiving on.
    /// </summary>
    public string? ReceiveOffer { get; private set; }

    public bool HasReceiveOffer => ReceiveOffer is not null;

    public ICommand AcceptReceiveOfferCommand { get; }

    public ICommand DismissReceiveOfferCommand { get; }

    /// <summary>Completes when the current offer has gone by itself (at once when there is none); tests await it.</summary>
    internal Task ReceiveOfferExpiry { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Offers to turn receiving on for <paramref name="sender"/>'s refused file; <paramref name="turnOn"/> is the inbox's
    /// own way, which says whether it could. A second offer while one is shown takes its place, with its sender's name.
    /// </summary>
    internal void OfferReceiving(string sender, Func<bool> turnOn)
    {
        ArgumentNullException.ThrowIfNull(turnOn);
        _acceptOffer = turnOn;
        SetReceiveOffer(string.Format(Strings.Receive_Offer, sender));
    }

    /// <summary>The row's click: receiving on, and the notice row says so for its 10 s.</summary>
    internal void AcceptReceiveOffer()
    {
        var turnOn = _acceptOffer;
        WithdrawReceiveOffer();
        if (turnOn?.Invoke() == true)
        {
            SetBarMessage(Strings.Receive_NowOn);
        }
    }

    /// <summary>Takes the offer away: its ✕, or receiving turned on some other way meanwhile.</summary>
    internal void WithdrawReceiveOffer()
    {
        _acceptOffer = null;
        SetReceiveOffer(null);
    }

    private void SetReceiveOffer(string? text)
    {
        ReceiveOffer = text;
        var version = ++_receiveOfferVersion;
        OnPropertyChanged(nameof(ReceiveOffer));
        OnPropertyChanged(nameof(HasReceiveOffer));
        ReceiveOfferExpiry = text is null ? Task.CompletedTask : ExpireReceiveOfferAsync(version);
    }

    private async Task ExpireReceiveOfferAsync(int version)
    {
        await Task.Delay(ReceiveOfferWindow);
        if (version == _receiveOfferVersion && ReceiveOffer is not null)
        {
            WithdrawReceiveOffer();
        }
    }

    public void ToggleMultiLaunch(ItemViewModel item)
    {
        if (item.Model is not ShortcutItem shortcut)
        {
            return;
        }

        shortcut.MultiLaunch = !shortcut.MultiLaunch;
        item.RefreshFromModel();
        OnPropertyChanged(nameof(HasMultiLaunchMembers));
        Save();
    }

    public void RevealItem(ItemViewModel item)
    {
        if (item.Location is null)
        {
            return;
        }

        var result = ShellHelper.RevealInExplorer(item.Location);
        if (result.Outcome == LaunchOutcome.Failed)
        {
            _dialogs.Notify(Strings.Launch_CantOpenLocation, $"{result.ErrorMessage}\n{item.Location}");
        }
    }

    public Task LaunchMultiLaunchGroupAsync() => StartWorkspaceAsync(Workspaces.MultiLaunch);

    // ----- workspaces (0.10.0) -------------------------------------------------------------------

    /// <summary>
    /// How long a started member may take to show its window before its position is given up. A window with neither a
    /// title bar nor a sizing border (a splash screen, as a rule) is taken only when this is over.
    /// </summary>
    internal TimeSpan WorkspaceWindowWait { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>Pause between starting two members, and between looks for a window.</summary>
    internal TimeSpan WorkspaceStep { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>The bar's workspaces: the Multi Launch group when it has members, then the named ones.</summary>
    public IReadOnlyList<string> WorkspaceNames => Workspaces.Names(Model.AllShortcuts());

    /// <summary>The name a workspace is shown under (the built-in one in the UI's language).</summary>
    public static string WorkspaceLabel(string workspace) =>
        Workspaces.Same(workspace, Workspaces.MultiLaunch) ? Strings.Workspace_MultiLaunch : workspace;

    /// <summary>
    /// Starts the members of <paramref name="workspace"/> that do not show a window (a short pause between them), then
    /// puts every member's window where <see cref="CaptureWorkspace"/> last found it on this PC: at once for one that runs
    /// already, as soon as a window of its own shows for one just started (one that was not there before, see
    /// <see cref="WorkspaceWindows"/>), and once more two seconds later for programs that restore their own position late.
    /// </summary>
    public async Task StartWorkspaceAsync(string workspace)
    {
        var name = WorkspaceNames.FirstOrDefault(existing => Workspaces.Same(existing, workspace));
        var members = name is null ? [] : Workspaces.Members(Model.AllShortcuts(), name);
        if (name is null || members.Count == 0)
        {
            if (Workspaces.Same(workspace, Workspaces.MultiLaunch))
            {
                _dialogs.Notify(Strings.Launch_MultiEmptyTitle, Strings.Launch_MultiEmpty);
            }
            else
            {
                _dialogs.Notify(Strings.Commands_Title, string.Format(Strings.Workspace_None, workspace));
            }

            return;
        }

        if (!_startingWorkspaces.Add(name))
        {
            return; // already being started (two clicks, or the name twice on a command line)
        }

        try
        {
            await StartWorkspaceMembersAsync(name, members).ConfigureAwait(true);
        }
        finally
        {
            _startingWorkspaces.Remove(name);
        }
    }

    private async Task StartWorkspaceMembersAsync(string name, IReadOnlyList<ShortcutItem> members)
    {
        IsGroupPopupOpen = false;
        AppLog.Default.Info("Workspaces", $"Starting \"{name}\" ({members.Count} member(s))");
        var withAppIds = members.Any(member => Tracker.PackageFamilyOf(member.Id) is not null);
        // Which window is whose (review 24 W3): one window per member, and the windows that were there before anything
        // was started, so a member started now does not take another one's window.
        var windows = _windows is null ? null : new WorkspaceWindows(_windows.Windows(withAppIds));
        var running = windows?.TakeRunning(members.Select(WorkspaceMemberOf).ToList(), anyOfTheProgram: false) ?? new HashSet<Guid>();
        var failures = new List<string>();
        var started = new List<ShortcutItem>();
        foreach (var member in members)
        {
            if (running.Contains(member.Id))
            {
                continue; // it shows a window: only moved
            }

            var result = _launcher.Launch(member);
            CountUse(member, result.Outcome);
            if (result.Outcome == LaunchOutcome.Failed)
            {
                failures.Add($"{member.Name}: {result.ErrorMessage}");
            }
            else if (result.Outcome == LaunchOutcome.Started)
            {
                started.Add(member); // a failed or cancelled start shows no window to wait for
            }

            await Task.Delay(WorkspaceStep).ConfigureAwait(true);
        }

        if (failures.Count > 0)
        {
            _dialogs.Notify(Strings.Launch_SomeFailed, string.Join("\n", failures));
        }

        if (_windows is null || windows is null)
        {
            return;
        }

        var placed = new Dictionary<Guid, WorkspacePlacement>();
        var failed = new List<string>();
        SavedWindow? Position(ShortcutItem member) => _workspacePositions.Get(name, member.Id);
        void Place(ShortcutItem member, IntPtr window, SavedWindow target)
        {
            if (_windows.Place(window, target))
            {
                placed[member.Id] = new WorkspacePlacement(window, target, DateTime.UtcNow);
            }
            else if (!failed.Contains(member.Name))
            {
                failed.Add(member.Name);
            }
        }

        foreach (var member in members)
        {
            if (running.Contains(member.Id) && Position(member) is { } target && windows.WindowOf(member.Id) is { } window)
            {
                Place(member, window, target);
            }
        }

        // The members just started: each takes a window that was not there before, as soon as one shows. Every started
        // member is looked at in every round (review 27 W3): one whose window closed (a splash screen that made way for
        // the main window) takes the next one and is placed again. Members without a remembered position take theirs too,
        // so that a later member of the same program cannot take it, but the wait is only for the ones that have one.
        // Each placed window is placed once more 2 s after its own placement, for programs that restore their own
        // position late (W2), unless the user has minimised it or changed whether it is maximised meanwhile.
        var latePause = TimeSpan.FromMilliseconds(Math.Min(2000, WorkspaceStep.TotalMilliseconds * 7));
        var waited = System.Diagnostics.Stopwatch.StartNew();
        List<ShortcutItem> waiting;
        while (true)
        {
            var waitIsOver = waited.Elapsed >= WorkspaceWindowWait;
            windows.Look(_windows.Windows(withAppIds));
            windows.TakeNew(started.Select(WorkspaceMemberOf).ToList(), waitIsOver);
            foreach (var member in started)
            {
                if (Position(member) is { } target && windows.WindowOf(member.Id) is { } window
                    && (!placed.TryGetValue(member.Id, out var earlier) || earlier.Window != window))
                {
                    Place(member, window, target);
                }
            }

            var now = DateTime.UtcNow;
            foreach (var (id, placement) in placed.Where(entry => !entry.Value.LateDone && now - entry.Value.At >= latePause).ToList())
            {
                placed[id] = placement with { LateDone = true };
                if (windows.WindowOf(id) == placement.Window
                    && windows.Current(placement.Window) is { IsMinimized: false }
                    && _windows.Capture(placement.Window) is { } where && where.Maximized == placement.Target.Maximized)
                {
                    _windows.Place(placement.Window, placement.Target);
                }
            }

            waiting = started.Where(member => Position(member) is not null && !placed.ContainsKey(member.Id)).ToList();
            if ((waiting.Count == 0 || waitIsOver) && placed.Values.All(placement => placement.LateDone))
            {
                break;
            }

            await Task.Delay(WorkspaceStep).ConfigureAwait(true);
        }

        if (waiting.Select(member => member.Name).Concat(failed).Distinct().ToList() is { Count: > 0 } missed)
        {
            AppLog.Default.Warning("Workspaces", $"No window to place for: {string.Join(", ", missed)}"); // also the ones Windows refused to move
        }
    }

    /// <summary>Where the bar put a member's window, when, and whether the late pass has been.</summary>
    private sealed record WorkspacePlacement(IntPtr Window, SavedWindow Target, DateTime At, bool LateDone = false);

    /// <summary>
    /// What a workspace needs to find the member's window: the processes the bar started for it, its program's processes,
    /// its Store app, and whether it has parameters (then only what the bar started for it shows that it runs, review 24
    /// R3: two members on one program both start).
    /// </summary>
    private WorkspaceMember WorkspaceMemberOf(ShortcutItem member) =>
        new(
            member.Id,
            Tracker.LaunchedProcessIdsOf(member.Id),
            Tracker.ProcessIdsOf(member.Id),
            Tracker.PackageFamilyOf(member.Id),
            HasParameters: !string.IsNullOrWhiteSpace(member.Parameters));

    private readonly HashSet<string> _startingWorkspaces = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Remembers where each running member's window is now, for this PC; how many were found.</summary>
    public int CaptureWorkspace(string workspace)
    {
        var found = new Dictionary<Guid, SavedWindow>();
        var members = Workspaces.Members(Model.AllShortcuts(), workspace);
        if (_windows is not null)
        {
            // One window per member, its own processes' first (review 24 W3); a member with parameters that the bar did
            // not start falls back to a window of its program that no other member has.
            var windows = new WorkspaceWindows(_windows.Windows(members.Any(member => Tracker.PackageFamilyOf(member.Id) is not null)));
            windows.TakeRunning(members.Select(WorkspaceMemberOf).ToList(), anyOfTheProgram: true);
            foreach (var member in members)
            {
                if (windows.WindowOf(member.Id) is { } handle && _windows.Capture(handle) is { } window)
                {
                    found[member.Id] = window;
                }
            }
        }

        // A member that is closed right now keeps the place it had (review 24 W7); one that left the workspace does not.
        var saved = found.Count == 0 || _workspacePositions.Set(workspace, found, keep: members.Select(member => member.Id).ToList());
        if (found.Count > 0 && saved)
        {
            _dialogs.Inform(WorkspaceLabel(workspace), string.Format(Strings.Workspace_Captured, found.Count));
        }
        else
        {
            _dialogs.Notify(WorkspaceLabel(workspace), found.Count == 0 ? Strings.Workspace_NothingCaptured : Strings.Workspace_NotSaved);
        }
        return found.Count;
    }

    public bool IsInWorkspace(ItemViewModel item, string workspace) =>
        item.Model is ShortcutItem shortcut && Workspaces.IsMember(shortcut, workspace);

    /// <summary>Puts the shortcut into the workspace or takes it out.</summary>
    public void ToggleWorkspace(ItemViewModel item, string workspace)
    {
        if (item.Model is not ShortcutItem shortcut)
        {
            return;
        }

        Workspaces.SetMember(shortcut, workspace, !Workspaces.IsMember(shortcut, workspace));
        item.RefreshFromModel();
        OnPropertyChanged(nameof(HasMultiLaunchMembers));
        Save();
    }

    /// <summary>Asks for a name and puts the shortcut into that (new or existing) workspace.</summary>
    public void AddToNewWorkspace(ItemViewModel item)
    {
        var generation = LayoutGeneration;
        if (item.Model is not ShortcutItem shortcut || _dialogs.AskText(Strings.Workspace_NewTitle, Strings.Workspace_NewPrompt, null) is not { } typed
            || ReplacedSince(generation, shortcut.Name))
        {
            return;
        }

        if (Workspaces.Normalize(typed) is not { } name)
        {
            _dialogs.Notify(Strings.Workspace_NewTitle, Strings.Workspace_BadName);
            return;
        }

        name = WorkspaceNames.FirstOrDefault(existing => Workspaces.Same(existing, name)) ?? name;
        if (!Workspaces.IsMember(shortcut, name))
        {
            ToggleWorkspace(item, name);
        }
    }

    /// <summary>
    /// Moves each time <see cref="ReplaceLayout"/> puts another bar in place (a copy loaded, a restore, an import), so a
    /// window that waited over the bar can tell that what it was handed is no longer the bar's (0.19.0 plan 46 WP1).
    /// </summary>
    public int LayoutGeneration { get; private set; }

    /// <summary>
    /// Whether the bar was replaced since <paramref name="generation"/>, while a window waited over it (plan 46 WP1, W1.4):
    /// then the window's change is not applied, since it was made on items or settings the bar no longer has, and a notice
    /// says so. Writing it would bring the old item's content back over the loaded one of the same id.
    /// </summary>
    private bool ReplacedSince(int generation, string? name)
    {
        if (LayoutGeneration == generation)
        {
            return false;
        }

        AppLog.Default.Info("Layout", $"The change made in a window for \"{name}\" was not applied: the bar was replaced while the window was open");
        _dialogs.Notify(string.IsNullOrWhiteSpace(name) ? Strings.App_Name : name, Strings.Bar_ReplacedNotSaved);
        return true;
    }

    /// <param name="start">Where it opens: This PC's name tile opens it on the name (0.19.0 plan 48).</param>
    public void OpenSettings(SettingsStart start = SettingsStart.Default)
    {
        var opened = LayoutGeneration;
        var handed = Model.Settings.Clone();
        var edited = _dialogs.ShowSettings(handed.Clone(), Local.Clone(), this, start); // this bar's names table, from the Voice tab (plan 41 WP6)
        if (edited is null)
        {
            return;
        }

        if (edited.ImportThisPc)
        {
            BringThisPcBar(); // the bar is replaced: nothing else of the dialog is kept (0.13.0 WP1)
            return;
        }

        edited.Local.TakePluginsFrom(Local); // the window 插件 can be open over the dialog, and keeps its own there
        ApplyLocalSettings(edited.Local); // first: ApplySettings' SettingsChanged registers the hotkeys from it
        if (LayoutGeneration == opened)
        {
            ApplySettings(edited.Settings);
        }
        else
        {
            // The bar was replaced while the window was open (a copy loaded from the Sync window over it, a restore…): only
            // what the window changed goes onto the bar there now, against what the window last showed (plan 46 WP1).
            var merged = Model.Settings.Clone();
            var changed = merged.ApplyChanges(edited.Original ?? handed, edited.Settings);
            AppLog.Default.Info("Settings", $"Settings: the bar was replaced while the window was open; only {changed.Count} changed settings are applied{(changed.Count == 0 ? string.Empty : $" ({string.Join(", ", changed)})")}");
            ApplySettings(merged, save: changed.Count > 0); // nothing changed: nothing saved, so nothing is uploaded (W1.3)
        }

        if (edited.ThisPc is { } thisPc)
        {
            ApplyThisPc?.Invoke(thisPc); // this PC's name and receiving, kept in sync.json (0.14.0 WP5, A3)
        }

        if (edited.Move is { } move)
        {
            MoveDataAsync(move).ContinueWith(
                task => AppLog.Default.Error("App", "The data could not be moved", task.Exception?.GetBaseException()),
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted,
                TaskScheduler.Default);
        }
    }

    /// <summary>Saves what Settings' Send to PC tab changed in <c>sync.json</c> (0.14.0 WP5, A3); set by the host.</summary>
    public Action<ThisPcChoice>? ApplyThisPc { get; set; }

    /// <summary>
    /// The bar's Send to PC icons follow a PC renamed on its own Settings tab (0.14.0 A3): the name kept with each icon, and
    /// its caption while it is the one made from that name. A layout change like any other, saved and synced once; every
    /// PC that sees the same name writes the same icon (<see cref="SendToNames.Follow"/>).
    /// </summary>
    public void FollowDeviceNames(IReadOnlyList<InboxDevice> listed)
    {
        ArgumentNullException.ThrowIfNull(listed);
        var changed = Model.SpecialIconsOf(SpecialIconKinds.SendToDevice).Where(icon => SendToNames.Follow(icon, listed, Strings.SendTo_NameFor)).ToList();
        if (changed.Count == 0)
        {
            return;
        }

        foreach (var icon in changed)
        {
            if (_viewModels.TryGetValue(icon.Id, out var viewModel))
            {
                viewModel.RefreshFromModel();
            }
        }

        AppLog.Default.Info("Inbox", $"{changed.Count} Send to PC icon(s) follow a PC renamed on its own Settings tab");
        Save();
    }

    /// <summary>
    /// The bar's Computer icons follow the Neighbors cards (0.18.0 plan 42 WP3): what each keeps of its PC (name, addresses,
    /// time) takes what the card says, its caption too while it is still the PC's old name (review 57 Q2), and every
    /// Computer icon is drawn and described again, faded or not. A caption that changed is a layout change like any other,
    /// saved and synced once, as a Send to PC icon's (every PC that sees the same card writes the same icon). The rest goes
    /// with the bar's next save: it is only what the icon shows when the card cannot be read, so it alone writes and syncs
    /// nothing.
    /// </summary>
    /// <summary>
    /// The Computer and Send to PC icons are drawn and told again: a PC came online or went, its card came or went, or
    /// files to one moved on (0.19.0; the Send to PC icons since 0.20.0, plan 45 WP2).
    /// </summary>
    public void RefreshPcIcons()
    {
        foreach (var icon in Model.SpecialIconsOf(SpecialIconKinds.Computer).Concat(Model.SpecialIconsOf(SpecialIconKinds.SendToDevice)))
        {
            if (_viewModels.TryGetValue(icon.Id, out var viewModel))
            {
                viewModel.RefreshFromModel();
            }
        }
    }

    /// <summary>The Drive mapping icons' dot and tooltip follow the drives (0.20.0 plan 52 WP3).</summary>
    public void RefreshDriveIcons()
    {
        foreach (var icon in Model.SpecialIconsOf(SpecialIconKinds.Drives))
        {
            if (_viewModels.TryGetValue(icon.Id, out var viewModel))
            {
                viewModel.RefreshFromModel();
            }
        }
    }

    /// <summary>
    /// A drive of the list was made or removed (its root, <c>Y:\</c>): what was found of it is forgotten, and the shown tiles
    /// are checked again at once, so those on it are grey, or not, without waiting (0.20.0 plan 52 WP1).
    /// </summary>
    public void DriveChanged(string root)
    {
        _roots.Forget(root);
        RecheckMissing();
    }

    public void FollowNeighbors(IReadOnlyList<NeighborCard> cards)
    {
        ArgumentNullException.ThrowIfNull(cards);
        var renamed = 0;
        foreach (var icon in Model.SpecialIconsOf(SpecialIconKinds.Computer).ToList())
        {
            if (ComputerIcons.IdOf(icon) is { } id && cards.FirstOrDefault(card => string.Equals(card.Id, id, StringComparison.OrdinalIgnoreCase)) is { } card)
            {
                var caption = icon.Name;
                ComputerIcons.Follow(icon, card);
                renamed += string.Equals(caption, icon.Name, StringComparison.Ordinal) ? 0 : 1;
            }

            if (_viewModels.TryGetValue(icon.Id, out var viewModel))
            {
                viewModel.RefreshFromModel();
            }
        }

        if (renamed > 0)
        {
            AppLog.Default.Info("Neighbors", $"{renamed} Computer icon(s) follow a PC renamed on its own Settings tab");
            Save();
        }
    }

    /// <summary>A Computer icon for the PC <paramref name="id"/> is on the bar or in one of its groups.</summary>
    public bool HasComputerIcon(string id) =>
        Model.SpecialIconsOf(SpecialIconKinds.Computer).Any(icon => string.Equals(ComputerIcons.IdOf(icon), id, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The Neighbors map's <em>Add to the bar as a Computer icon</em> (WP3): at the end of the bar, saved and synced at once,
    /// whatever Settings' Save or Cancel does then. False when the PC already has one.
    /// </summary>
    public bool AddComputerIcon(NeighborCard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (HasComputerIcon(card.Id))
        {
            return false;
        }

        Model.Add(ComputerIcons.Make(card));
        RootItems.Sync();
        Save();
        AppLog.Default.Info("Neighbors", $"A Computer icon was added for {card.Id[..8]}");
        return true;
    }

    /// <summary>Whether a Send to PC icon of the bar has a PC to send to, whose name it may follow.</summary>
    public bool HasSendTargets() =>
        Model.SpecialIconsOf(SpecialIconKinds.SendToDevice).Any(icon => icon.GetSetting(SendToNames.DeviceIdKey) is not null);

    // ----- this PC's own settings (review 27 B4) -------------------------------------------------------

    private LocalSettingsStore? _localStore;

    /// <summary>
    /// The settings of this PC that never travel with the bar: the voice hotkey, language and microphone (<see cref="LocalSettings"/>).
    /// Nothing that arrives (sync, restore, import) changes them.
    /// </summary>
    public LocalSettings Local { get; private set; } = new();

    /// <summary>Reads this PC's settings from <paramref name="store"/>, where saves go too; App calls it once at start.</summary>
    /// <summary>
    /// How often each shortcut was used on this PC (0.12.0 WP4). In memory until the host gives the log of
    /// <c>usage.json</c> (<see cref="UseUsage"/>); the names table reads it when it opens.
    /// </summary>
    public UsageLog Usage { get; private set; } = new(null);

    /// <summary>Counts uses into <paramref name="usage"/> from now on.</summary>
    public void UseUsage(UsageLog usage) => Usage = usage ?? throw new ArgumentNullException(nameof(usage));

    /// <summary>
    /// Counts a use when <see cref="UsageRules.IsCounted"/> says so: a shortcut started or brought forward, by a click, a
    /// key, a drop, <c>--launch</c>, voice, a workspace or Multi Launch, or its folder stack opened.
    /// </summary>
    private void CountUse(LauncherItem item, LaunchOutcome outcome)
    {
        if (UsageRules.IsCounted(item, outcome))
        {
            Usage.Count(item.Id);
        }
    }

    /// <summary>The ids of the shortcuts on the bar, groups included: the counts the usage file keeps whatever their age.</summary>
    public IReadOnlySet<Guid> ShortcutIds() => Model.AllShortcuts().Select(shortcut => shortcut.Id).ToHashSet();

    public void UseLocalSettings(LocalSettingsStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _localStore = store;
        Local = store.Load();
    }

    /// <summary>
    /// Keeps <paramref name="local"/> as this PC's settings and saves them when they changed. When they cannot be kept past
    /// this run (no file, or no machine key: <see cref="LocalSettingsStore"/>), the user is told, once per change.
    /// </summary>
    private Task _localSaves = Task.CompletedTask;

    /// <summary>Waits for what <see cref="ApplyLocalSettings"/> is still writing: before the next write, and at the end.</summary>
    public void FinishLocalSaves() => _localSaves.Wait(TimeSpan.FromSeconds(5));

    /// <param name="isSavedLater">The file is written on another thread, in turn, and <see cref="FinishLocalSaves"/> waits for it.</param>
    public void ApplyLocalSettings(LocalSettings local, bool isSavedLater = false)
    {
        ArgumentNullException.ThrowIfNull(local);
        local.Normalize();
        var changed = !local.IsSameAs(Local);
        Local = local;
        if (changed && isSavedLater && _localStore is { } store)
        {
            var (copy, dispatcher) = (local.Clone(), System.Windows.Threading.Dispatcher.CurrentDispatcher);
            _localSaves = _localSaves.ContinueWith(
                _ =>
                {
                    if (!store.Save(copy))
                    {
                        dispatcher.BeginInvoke(() => _dialogs.Notify(Strings.Settings_Title, Strings.Settings_LocalNotSaved));
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
        }
        else if (changed)
        {
            FinishLocalSaves();
            if (_localStore?.Save(local) == false)
            {
                _dialogs.Notify(Strings.Settings_Title, Strings.Settings_LocalNotSaved);
            }
        }

        if (changed)
        {
            LocalChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <param name="save">False when nothing of the bar changed: the hotkeys and the look are applied, nothing is written.</param>
    public void ApplySettings(LauncherSettings settings, bool save = true)
    {
        var previousIconSize = IconSize;
        Model.ApplySettings(settings);
        RefreshKeys();
        NotifyAppearanceChanged();
        AppLog.Default.Info("Settings", $"Settings applied: theme {Model.Settings.Theme}, icons {IconSize} px, padding {CellPadding}, labels {(ShowLabels ? "on" : "off")}, {(DoubleClickToLaunch ? "double" : "single")} click, opacity {Opacity}%, hotkey {Model.Settings.ToggleHotkey ?? "none"}");

        if (IconSize != previousIconSize)
        {
            ReloadImages();
        }

        if (save)
        {
            Save();
        }

        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void UpdateWindowPlacement(WindowPlacement placement)
    {
        Model.Window = placement;
        Save(contentChanged: false);
    }

    /// <summary>The free bar's size, the same on every PC (0.19.0 plan 46 WP2); none until it is set.</summary>
    public BarSize? BarSize => Model.Settings.BarSize;

    /// <summary>
    /// The size the free bar has now, or none while it is docked, maximised or not yet placed: what the first save of
    /// 0.19.0 writes as <see cref="BarSize"/> when there is none (plan 46 WP2). The bar's window sets it.
    /// </summary>
    public Func<BarSize?>? PresentBarSize { get; set; }

    /// <summary>
    /// The owner's resize of the free bar ended at <paramref name="width"/> × <paramref name="height"/> units (plan 46
    /// WP2): stored for every PC and uploaded once; a size already stored (a move) changes nothing.
    /// </summary>
    public bool NoteBarSize(double width, double height)
    {
        if (Core.Models.BarSize.AfterResize(Model.Settings.BarSize, width, height) is not { } size)
        {
            return false;
        }

        Model.Settings.BarSize = size;
        AppLog.Default.Info("Layout", $"Bar size {size.Width} × {size.Height} saved for every PC");
        Save();
        return true;
    }

    public void SaveNow(bool contentChanged = false) => Save(contentChanged);

    /// <summary>Changes an item's caption. Returns false when nothing changed.</summary>
    public bool RenameItem(Guid id, string name, bool save = true)
    {
        if (!Model.Rename(id, name))
        {
            return false;
        }

        if (_viewModels.TryGetValue(id, out var viewModel))
        {
            viewModel.RefreshFromModel();
        }

        if (save)
        {
            Save();
        }

        return true;
    }

    /// <summary>
    /// Gives an item its other phrases for voice launch (<see cref="LauncherItem.AlsoSay"/>), tidied; false when the item
    /// is gone or nothing changes. Not saved: the names table saves once for all its rows.
    /// </summary>
    public bool SetAlsoSay(Guid id, string? alsoSay)
    {
        var phrases = Core.Voice.VoiceVocabulary.NormalizeAlsoSay(alsoSay);
        if (Model.Find(id) is not { } item || string.Equals(item.AlsoSay, phrases, StringComparison.Ordinal))
        {
            return false;
        }

        var before = Core.Voice.VoiceVocabulary.SplitAlsoSay(item.AlsoSay).Select(Core.Voice.VoiceVocabulary.Fold).ToHashSet(StringComparer.Ordinal);
        item.AlsoSay = phrases;
        item.ModifiedAt = DateTimeOffset.UtcNow;

        // Saving here approves what was typed here, as for a command tile (review 27 B3b): a phrase that was not there
        // before. One that was there keeps its approval, or the lack of one: it may have arrived with a synced bar.
        foreach (var phrase in Core.Voice.VoiceVocabulary.SplitAlsoSay(phrases).Where(phrase => !before.Contains(Core.Voice.VoiceVocabulary.Fold(phrase))))
        {
            Trust.Approve(Core.Voice.VoiceVocabulary.ApprovalHash(id, phrase));
        }

        return true;
    }

    /// <summary>A copy of the current settings, items and window placement.</summary>
    public LauncherLayout ExportLayout() => Model.ToLayout();

    /// <summary>Raised when the background picture's file came from the sync place: the bar draws it (0.15.0 WP5b).</summary>
    public event EventHandler? PictureChanged;

    /// <summary>The background picture's file came from the sync place (0.15.0 WP5b): drawn now if the bar still names it.</summary>
    public void PictureArrived(string storedName)
    {
        if (!string.Equals(Model.Settings.BackgroundImage?.File, storedName, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        AppLog.Default.Info("Theme", $"Background picture {storedName} is here: the bar draws it");
        OnPropertyChanged(nameof(ShownPicture));
        OnPropertyChanged(nameof(Palette));
        PictureChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Replaces the settings and items with those of <paramref name="layout"/> (for example a copy downloaded
    /// from Google Drive), keeping this device's window placement.
    /// </summary>
    public void ReplaceLayout(LauncherLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var model = LauncherModel.FromLayout(layout);
        model.Window = Model.Window;
        AppLog.Default.Info("Layout", $"Replaced the layout with a loaded copy ({model.Items.Count} top-level items)");

        IsGroupPopupOpen = false;
        Model = model;
        LayoutGeneration++;
        foreach (var viewModel in _viewModels.Values)
        {
            viewModel.Detach();
        }

        _viewModels.Clear();
        Tracker.UnwatchAll();

        RootItems.Sync();
        StartLiveItemsInGroups();
        RefreshKeys();
        NotifyAppearanceChanged();
        Save(contentChanged: false);
        // Every tile of the arrived bar is new and checks its target as it loads its picture (LoadImageAsync); the bar's
        // next use waits its minute from here (0.17.1 plan 43 WP2).
        _missingRecheck.Checked(Now());
        LayoutReplaced?.Invoke(this, EventArgs.Empty); // the free bar takes the loaded size (plan 46 WP2), before the minimum is made sure of
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The bar was replaced by a loaded copy (<see cref="ReplaceLayout"/>): a sync, the question at start, a restore.</summary>
    public event EventHandler? LayoutReplaced;

    /// <summary>
    /// Restore an earlier layout…: the bar as it was at a kept save (<see cref="LayoutHistory"/>). The bar as it is now
    /// is kept first, so the restore can be undone the same way; this PC's window placement stays, and the restored bar
    /// counts as a change (an automatic upload follows).
    /// </summary>
    public void RestoreLayout()
    {
        if (_dialogs.ShowLayoutHistory(_storage.History.List) is not { } entry)
        {
            return;
        }

        if (LayoutHistory.Read(entry.FilePath) is not { } layout)
        {
            _dialogs.Notify(Strings.History_Title, Strings.History_Unreadable);
            return;
        }

        _storage.History.Record(LayoutFilePath, force: true);
        ReplaceLayout(layout);
        AppLog.Default.Info("Layout", $"Restored the layout kept at {entry.SavedAt:u}");
        LayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OpenLayoutFolder()
    {
        var result = Directory.Exists(_storage.Directory)
            ? ShellHelper.RevealInExplorer(LayoutFilePath)
            : LaunchResult.Failure(Strings.Launch_LayoutNotCreated);
        if (result.Outcome == LaunchOutcome.Failed)
        {
            _dialogs.Notify(Strings.Launch_LayoutFileTitle, $"{result.ErrorMessage}\n{LayoutFilePath}");
        }
    }

    private void ShowAbout()
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "dev";
        var text = string.Format(Strings.About_Text, version, LayoutFilePath);
        if (_dialogs.Choose(Strings.About_Title, text, [Strings.Common_OK, Strings.About_Notices], 0, 0) == 1)
        {
            ShowNotices();
        }
    }

    /// <summary>The licences of the packages the program ships, next to the program (copied there by the build).</summary>
    public const string NoticesFileName = "THIRD-PARTY-NOTICES.md";

    /// <summary>The licences of the packages the program ships (0.19.0 plan 44 WP1), from the file next to the program.</summary>
    private void ShowNotices()
    {
        var path = Path.Combine(AppContext.BaseDirectory, NoticesFileName);
        var result = File.Exists(path) ? ShellHelper.OpenInNotepad(path) : LaunchResult.Failure(string.Format(Strings.About_NoticesMissing, path));
        if (result.Outcome == LaunchOutcome.Failed)
        {
            _dialogs.Notify(Strings.About_Notices, result.ErrorMessage ?? path);
        }
    }

    private ItemListViewModel ListContaining(ItemViewModel item, out int index)
    {
        Model.Find(item.Id, out var parent);
        var list = ListFor(parent);
        index = list.Items.IndexOf(item);
        if (index < 0)
        {
            index = list.Items.Count - 1;
        }

        return list;
    }

    private ItemListViewModel ListFor(GroupItem? parent) =>
        parent is null ? RootItems : GetOrCreateViewModel(parent).Children!;

    private void NotifyAppearanceChanged()
    {
        OnPropertyChanged(nameof(IconSize));
        OnPropertyChanged(nameof(ShowsNumberCaptions));
        OnPropertyChanged(nameof(ShowsFaceCaptions));
        OnPropertyChanged(nameof(CellPadding));
        OnPropertyChanged(nameof(ShowLabels));
        OnPropertyChanged(nameof(DoubleClickToLaunch));
        OnPropertyChanged(nameof(CellWidth));
        OnPropertyChanged(nameof(CellHeight));
        OnPropertyChanged(nameof(NameFontSize));
        OnPropertyChanged(nameof(NameHeight));
        OnPropertyChanged(nameof(EmptyHintFontSize));
        OnPropertyChanged(nameof(AlwaysOnTop));
        OnPropertyChanged(nameof(LockGrid));
        OnPropertyChanged(nameof(HideFromTaskbar));
        OnPropertyChanged(nameof(Opacity));
        OnPropertyChanged(nameof(Palette));
        OnPropertyChanged(nameof(PopupWidth));
        OnPropertyChanged(nameof(PopupMaxHeight));
        OnPropertyChanged(nameof(HasMultiLaunchMembers));
    }

    private bool _isSaved = true;

    /// <summary>The layout file has the bar as it is, it is not held for the user's answer, and no removal can be undone any more.</summary>
    internal bool IsLayoutSettled => _isSaved && !_storage.IsUnconfirmed && !CanUndoRemove;

    private void Save(bool contentChanged = true)
    {
        if (Model.Settings.BarSize is null && PresentBarSize?.Invoke() is { } present)
        {
            // The first save of 0.19.0 on a free bar (plan 46 WP2): its size now is every PC's from here.
            Model.Settings.BarSize = present;
            AppLog.Default.Info("Layout", $"Bar size {present.Width} × {present.Height} taken from the bar as it is, for every PC");
        }

        try
        {
            _storage.Save(Model.ToLayout());
            _isSaved = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _isSaved = false;
            _dialogs.Notify(Strings.Launch_SaveFailed, $"{ex.Message}\n{LayoutFilePath}");
        }

        if (contentChanged)
        {
            LayoutChanged?.Invoke(this, EventArgs.Empty);
        }
    }

}

public sealed class GroupActivatedEventArgs(ItemViewModel group, object? anchor) : EventArgs
{
    public ItemViewModel Group { get; } = group;

    /// <summary>The element that was clicked, used to place the popup.</summary>
    public object? Anchor { get; } = anchor;
}
