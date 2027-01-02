using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using DesktopIconGrid.Core.Commands;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;
using DesktopIconGrid.SpecialIcons;
using DesktopIconGrid.ViewModels;
using Microsoft.Win32;

namespace DesktopIconGrid.Views;

/// <summary>The launcher bar: a borderless window with a move grip, the icon grid, close/options buttons and the group popup.</summary>
public partial class MainWindow : Window
{
    private readonly LauncherViewModel _viewModel;
    private GlobalHotkey? _hotkey;
    private GlobalHotkey? _pointerHotkey;
    private GlobalHotkey? _voiceHotkey;
    private GlobalHotkey? _holdHotkey;
    private HotkeySet? _hotkeys;
    private PointerWindow? _pointerWindow;
    private TrayIcon? _tray;
    private TrayMenuHost? _trayMenu;
    private bool _exiting;
    private bool _sessionEnded;
    private bool _closing;

    /// <summary>The bar's background: a backdrop, see-through or solid (0.14.0 WP3; shared with the window at the pointer since 0.15.0).</summary>
    private readonly BarPicture _picture;
    private readonly BarSurface _surface;

    /// <summary>Whether the bar can be resized by hand: not while its grid is locked or it is docked with auto-hide (0.16.1 WP1).</summary>
    private readonly BarResizing _resizing;

    /// <summary>The icon area as the bar last had it shown and expanded (0.15.0 WP3): the window at the pointer has its size.</summary>
    private Size? _iconArea;

    public MainWindow(LauncherViewModel viewModel)
    {
        _viewModel = viewModel;
        DataContext = viewModel;
        InitializeComponent();
        TextSharpness.Apply(this); // whole-pixel text; the background decides the smoothing (BarSurface) (0.15.0 WP9)
        _surface = new BarSurface(this, BarResizing.ResizeBorder, "Bar");
        _picture = new BarPicture(BarLayout, PictureLayer);
        IconsColumn.SizeChanged += (_, _) => NoteIconArea();
        UiFonts.ApplyBar(this); // the bar's font, Chinese in Taipei Sans TC Light where this PC has it (0.12.0 WP5, 0.14.0 WP2)

        viewModel.GroupActivated += OnGroupActivated;
        viewModel.ItemActivated += (_, _) => CloseSearch();
        // The bar in use again: missing targets looked at again, at most once a minute (0.17.1 plan 43 WP2).
        Activated += (_, _) => _viewModel.RecheckMissingOnUse();
        // Shares and network drives looked at again 5 s after the network's addresses changed (0.20.0 plan 45 WP4).
        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += OnAddressChanged;
        viewModel.ExitRequested += (_, _) => ExitApplication();
        viewModel.RestartRequested += (_, _) =>
        {
            App.RestartOnExit = true; // a new data folder takes effect, or this PC's bar is brought in (0.13.0 WP1)
            ExitApplication();
        };
        viewModel.PictureChanged += (_, _) => ApplyAppearance(); // the picture's file came through sync (0.15.0 WP5b)
        // The free bar's size is every PC's (0.19.0 plan 46 WP2): taken from a loaded copy, and when the bar is free again.
        viewModel.LayoutReplaced += (_, _) => ApplyBarSize();
        viewModel.PresentBarSize = () => _placed && IsFree && !IsArranged ? BarSize.Of(CurrentSize().Width, CurrentSize().Height) : null;
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Normal)
            {
                ApplyBarSize(); // back from maximised (or minimised): the size every PC has
            }
        };
        viewModel.SettingsChanged += (_, _) =>
        {
            EnsureMinimumSize();
            ApplyHotkeys(reportErrors: true);
            ApplyAppearance();
            ApplyDocking();
        };
        Deactivated += OnDeactivated;
        SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
        MainGrid.MouseLeftButtonDown += GridBackground_MouseLeftButtonDown;
        BarFrame.MouseLeftButtonDown += BarFrame_MouseLeftButtonDown;
        InitializeDocking();
        _resizing = new BarResizing(this, _surface, viewModel, () => IsAutoHide, () => IsDocked);
        _resizing.Apply(); // a bar that starts locked has no sizing frame from the first
        ApplyTaskbarPresence(); // made with its taskbar button, or without (0.17.0 WP1)
        viewModel.PropertyChanged += (_, e) =>
        {
            if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(LauncherViewModel.HideFromTaskbar))
            {
                ApplyTaskbarPresence(); // from a save in Settings or a sync, at once
            }
        };
    }

    /// <summary>Whether the bar can be resized by hand just now (0.16.1 WP1); tests read it.</summary>
    internal bool CanResizeByHand => _resizing.CanResizeNow;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyPlacement();
        ApplyBarSize(); // where it is stays this PC's; its size is every PC's (plan 46 WP2)
        _placed = true;

        ApplyTaskbarPresence(); // the tool-window style, now that there is a window to have it
        if (HwndSource.FromHwnd(new WindowInteropHelper(this).Handle) is { } source)
        {
            source.AddHook(BarWndProc);
            _hotkey = new GlobalHotkey(source);
            _hotkey.Pressed += (_, _) => ToggleVisibility();
            _pointerHotkey = new GlobalHotkey(source, GlobalHotkey.PointerIds);
            _pointerHotkey.Pressed += (_, _) => TogglePointerWindow();
            _voiceHotkey = new GlobalHotkey(source, GlobalHotkey.VoiceIds);
            _voiceHotkey.Pressed += (_, _) => ListenWhileVoiceHotkeyIsHeld();
            _holdHotkey = new GlobalHotkey(source, GlobalHotkey.HoldIds);
            _holdHotkey.Pressed += (_, _) => ShowAtPointerWhileHeld();
            _hotkeys = new HotkeySet(
                (_hotkey, "Show/hide hotkey", string.Empty),
                (_pointerHotkey, "Show-at-pointer hotkey", Strings.Settings_PointerHotkeySame),
                (_holdHotkey, "Show-at-pointer-while-held hotkey", Strings.Settings_HoldHotkeySame),
                (_voiceHotkey, "Voice hotkey", Strings.Settings_VoiceHotkeySame));
            ApplyHotkeys(reportErrors: true);
        }

        // Made ahead, while nothing waits for it: a new window's bindings come alive only once the dispatcher has run,
        // and the pointer window is measured from them the moment its hotkey shows it.
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => EnsurePointerWindow());

        ApplyAppearance();
        ApplyDocking();
        CreateTrayIcon();
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, SendToEntry.RefreshIcon); // an older entry gets the new icon (0.14.0 WP7)
    }

    /// <summary>The frames of <c>tray.ico</c>, built in (0.14.0 WP7); <see langword="null"/> when it cannot be read.</summary>
    internal static IconFrames? TrayFrames()
    {
        try
        {
            using var stream = Application.GetResourceStream(new Uri("pack://application:,,,/DesktopIconGrid;component/Resources/tray.ico"))?.Stream;
            return stream is null ? null : IconFrames.Read(stream);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            AppLog.Default.Warning("App", $"The tray icon's picture could not be read: {ex.Message}");
            return null;
        }
    }

    private void CreateTrayIcon()
    {
        var frames = TrayFrames();
        if (frames is null && TryFindResource("AppIconImage") is not ImageSource)
        {
            return;
        }

        try
        {
            _tray = frames is not null ? new TrayIcon(frames, Strings.App_Name) : new TrayIcon((ImageSource)FindResource("AppIconImage"), Strings.App_Name);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return;
        }

        _tray.Clicked += (_, _) => ToggleVisibility();
        _tray.MenuRequested += (_, _) => (_trayMenu ??= new TrayMenuHost()).Open(BuildTrayMenu());
        var notices = new NoticeActions(
            () => _viewModel.OpenLogViewerCommand.Execute(null),
            () => _viewModel.OpenSyncCommand.Execute(null),
            () => _viewModel.OpenSettingsCommand.Execute(null),
            ShowBar,
            path => ShellHelper.SelectInExplorer(path),
            folder => ShellHelper.OpenFolder(folder))
        {
            OpenDrives = letter => OpenDrives?.Invoke(letter),
            ConnectDrive = id => _ = _viewModel.ConnectDriveThenStartAsync(id),
            OpenPluginLog = id => OpenPluginLog?.Invoke(id),
            OpenPlugins = file => OpenPlugins?.Invoke(file),
        };
        _tray.BalloonClicked += (_, notice) => notices.Act(notice); // where the notice leads (0.12.0 WP1)
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        AppLog.Default.Debug("App", "Tray icon created");
        TrayReady?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Opens the drive mapping window, on a letter's entry when one is given (0.20.0 plan 52 WP3); the app gives it.</summary>
    public Action<string?>? OpenDrives { get; set; }

    /// <summary>Opens the log at a plugin's lines (0.21.0 plan 56); the app gives it.</summary>
    public Action<string?>? OpenPluginLog { get; set; }

    /// <summary>Opens the window 插件 at a package (0.21.0 plan 56); the app gives it.</summary>
    public Action<string?>? OpenPlugins { get; set; }

    /// <summary>A second after Windows last reported a drive that came or went.</summary>
    public event EventHandler? DrivesSettled;

    /// <summary>Raised once the tray icon exists, so notices can go there instead of message boxes.</summary>
    public event EventHandler? TrayReady;

    /// <summary>Shows a notice's balloon from the tray icon; false when there is none.</summary>
    public bool TryNotify(Notice notice)
    {
        if (_tray is null)
        {
            return false;
        }

        _tray.Notify(notice);
        return true;
    }

    /// <summary>The display settings changed (scale, monitors): the tray icon is re-rendered for the system DPI.</summary>
    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        _tray?.Refresh();
        _viewModel.IconScale = ScreenGeometry.HighestScale(); // a monitor came, went or changed its scale (0.15.0 WP8)
    });

    /// <summary>The bar on a monitor with another scale, or its scale changed: icons asked at the highest scale (0.15.0 WP8).</summary>
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        _viewModel.IconScale = ScreenGeometry.HighestScale(newDpi.DpiScaleX);
    }

    private IEnumerable<TrayMenuEntry> BuildTrayMenu()
    {
        var shown = IsVisible && WindowState != WindowState.Minimized;
        yield return new TrayMenuEntry(shown ? Strings.Menu_HideBar : Strings.Menu_ShowBar, shown ? HideBar : ShowBar);
        yield return new TrayMenuEntry(Strings.Menu_ResetBarPosition, ResetPosition);
        yield return TrayMenuEntry.Separator;
        yield return new TrayMenuEntry(Strings.Menu_NewShortcut, () => RunOnBar(() => _viewModel.NewShortcutCommand.Execute(null)));
        yield return new TrayMenuEntry(Strings.Menu_NewGroup, () => RunOnBar(() => _viewModel.NewGroupCommand.Execute(null)));
        yield return new TrayMenuEntry(Strings.Menu_EditNames, () => RunOnBar(() => _viewModel.OpenNameTableCommand.Execute(null)));
        yield return new TrayMenuEntry(Strings.Menu_LaunchMultiLaunch, () => _viewModel.LaunchMultiLaunchCommand.Execute(null), IsEnabled: _viewModel.HasMultiLaunchMembers);
        foreach (var workspace in _viewModel.WorkspaceNames)
        {
            var name = workspace;
            if (!Core.Launching.Workspaces.Same(name, Core.Launching.Workspaces.MultiLaunch))
            {
                yield return new TrayMenuEntry(string.Format(Strings.Workspace_Start, name), () => _ = _viewModel.StartWorkspaceAsync(name));
            }

            yield return new TrayMenuEntry(string.Format(Strings.Workspace_Capture, LauncherViewModel.WorkspaceLabel(name)), () => _viewModel.CaptureWorkspace(name));
        }

        yield return new TrayMenuEntry(Strings.Menu_AlwaysOnTop, () => _viewModel.AlwaysOnTop = !_viewModel.AlwaysOnTop, IsChecked: _viewModel.AlwaysOnTop);
        yield return new TrayMenuEntry(Strings.Menu_SendTo, ToggleSendTo, IsChecked: SendToEntry.Exists);
        if (Inbox is { CanReceive: true } inbox)
        {
            yield return new TrayMenuEntry(Strings.Menu_ReceiveFiles, () => inbox.ReceiveSetting = !inbox.ReceiveSetting, IsChecked: inbox.ReceiveSetting);
        }
        yield return TrayMenuEntry.Separator;
        yield return new TrayMenuEntry(Strings.Menu_Settings, () => RunOnBar(() => _viewModel.OpenSettingsCommand.Execute(null)));
        yield return new TrayMenuEntry(Strings.Menu_Sync, () => RunOnBar(() => _viewModel.OpenSyncCommand.Execute(null)));
        if (_viewModel.ShowPlugins is { } showPlugins)
        {
            foreach (var entry in SpecialIcons.PluginMenu.Entries(_viewModel.SpecialIcons, kind => RunOnBar(() => _viewModel.AddSpecialIcon(kind, _viewModel.RootItems, int.MaxValue)), showPlugins).Where(entry => !entry.IsSeparator))
            {
                yield return entry;
            }
        }

        yield return new TrayMenuEntry(Strings.Menu_LogViewer, () => _viewModel.OpenLogViewerCommand.Execute(null));
        yield return new TrayMenuEntry(Strings.Menu_RestoreLayout, () => RunOnBar(() => _viewModel.RestoreLayoutCommand.Execute(null)));
        yield return new TrayMenuEntry(Strings.Menu_OpenLayoutLocation, () => _viewModel.OpenLayoutFolderCommand.Execute(null));
        yield return new TrayMenuEntry(Strings.Menu_About, () => _viewModel.AboutCommand.Execute(null));
        yield return TrayMenuEntry.Separator;
        yield return new TrayMenuEntry(Strings.Common_Exit, ExitApplication);
    }

    /// <summary>Brings the bar to the front before running an action that opens a dialog owned by it.</summary>
    private void RunOnBar(Action action)
    {
        if (!IsVisible)
        {
            ToggleVisibility();
        }

        Dispatcher.BeginInvoke(action);
    }

    /// <summary>Moves the bar to the middle of the primary screen's work area (for when it got lost on a disconnected monitor).</summary>
    public void ResetPosition()
    {
        AppLog.Default.Info("App", "Bar position reset to the primary screen");
        Show();
        WindowState = WindowState.Normal;
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width);
        Height = Math.Min(Height, area.Height);
        Left = area.Left + Math.Max(0, (area.Width - Width) / 2);
        Top = area.Top + Math.Max(0, (area.Height - Height) / 2);
        Activate();
    }

    /// <summary>
    /// Windows is signing out or shutting down (<see cref="Application.SessionEnding"/>): what waits is written now,
    /// bounded as at Exit, shown or in the tray. With Close to tray, closing hid the bar and returned before that, so the
    /// counts of the last seconds, a write that waited and a pending upload were lost (0.12.1, review 28 U1). The window
    /// then closes as at Exit, not into the tray.
    /// </summary>
    internal void EndSession()
    {
        if (_closing || _sessionEnded)
        {
            return;
        }

        _sessionEnded = true;
        _exiting = true;
        SavePlacement();
        _viewModel.FinishLocalSaves();
        WaitForPendingWork();
    }

    public void ExitApplication()
    {
        if (_closing)
        {
            return; // already on the way out (a pending upload is being flushed)
        }

        _exiting = true;
        Close();
    }

    /// <summary>
    /// Theme brushes, the Windows 11 backdrop and the background's transparency: the backdrop decides whether the bar's
    /// background is a tint over it, and without one a background that is not opaque lets the desktop show through
    /// (<see cref="WindowTransparency"/>). Either way only the background takes the transparency; icons, names and
    /// everything else on the bar are drawn solid (0.14.0 WP3; before, without a backdrop, the whole window faded). Runs
    /// once the window has a handle, and again on every settings change and when Windows High Contrast is switched.
    /// </summary>
    private void ApplyAppearance()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero || HwndSource.FromHwnd(handle) is not { } source)
        {
            return; // before SourceInitialized; it calls again
        }

        var settings = _viewModel.Model.Settings;
        var palette = ThemeManager.EffectivePalette(_viewModel.Palette);
        var shown = _viewModel.ShownPicture;
        var picture = BackgroundPictures.Load(AppPaths.BackgroundsDirectory, shown);
        _surface.Apply(source, settings.BarBackdrop, palette, _viewModel.Opacity, _viewModel.IconSize, picture: picture is not null);
        ThemeManager.Apply(palette, translucentBar: _surface.BackdropActive || _surface.SeeThrough, tintOpacity: _viewModel.Opacity / 100.0);
        _picture.Show(picture, shown, _viewModel.Opacity / 100.0); // over the colour, fading with it (0.15.0 WP5)
        DialogTheme.Configure(settings.FluentDialogs);
        if (GroupPopup.IsOpen && GroupPopup.Child is { } child && PresentationSource.FromVisual(child) is HwndSource popupSource)
        {
            ApplyPopupBackground(popupSource);
        }
    }

    /// <summary>
    /// The window's resource the names, captions, the empty bar's line, a group's heading, text and symbol icons in the
    /// theme's text colour without a tile colour (review 38 T2), the separators' lines, the grip, the glyphs of ✕ and ▸, and
    /// what Enter opens beside the type-to-find box (review 39 T3) take as their effect.
    /// </summary>
    internal const string TextEdgeKey = "Theme.TextEdge";

    /// <summary>The same edge for a gauge's text in the theme's colour, drawn in a box of 100 units scaled to the icon (review 38 T2).</summary>
    internal const string GaugeTextEdgeKey = "Theme.GaugeTextEdge";

    /// <summary>The edge of a gauge's value in <see cref="GaugeState.NeutralColor"/>, the clock's time among them (review 38 T2).</summary>
    internal const string GaugeNeutralEdgeKey = "Theme.GaugeNeutralEdge";

    /// <summary>
    /// The edge of light text in a colour of its own (0.15.0 WP7b: a caption's or a widget's chosen colour), near-black;
    /// <see cref="DarkTextEdgeKey"/> is white, for dark text. The see-through edge stays on over a chosen colour, in the
    /// tone that stands out from that colour rather than from the theme's.
    /// </summary>
    internal const string LightTextEdgeKey = "Theme.LightTextEdge";

    internal const string DarkTextEdgeKey = "Theme.DarkTextEdge";

    /// <summary>The same two edges in a gauge's box of 100 units (0.15.0 WP7b).</summary>
    internal const string GaugeLightTextEdgeKey = "Theme.GaugeLightTextEdge";

    internal const string GaugeDarkTextEdgeKey = "Theme.GaugeDarkTextEdge";

    /// <summary>
    /// The edge of text and symbol icons in the theme's colour, the Voice and Send to PC glyphs among them: the names' edge,
    /// stronger over a background picture (review 41 U2), where the names keep theirs.
    /// </summary>
    internal const string GlyphEdgeKey = "Theme.GlyphEdge";

    /// <summary>
    /// The edges of a gauge's value in its level colour, green, orange or red, which read on the theme's background without
    /// one: set only while a background picture is drawn (review 41 U2), for a light colour (near-black) and a dark one
    /// (white), as the colour's own tone stands out.
    /// </summary>
    internal const string GaugeLevelLightEdgeKey = "Theme.GaugeLevelLightEdge";

    internal const string GaugeLevelDarkEdgeKey = "Theme.GaugeLevelDarkEdge";

    /// <summary>The blur of the edge, in the bar's units.</summary>
    internal const double TextEdgeBlur = 3;

    /// <summary>How much wider the strong edge over a picture is than the see-through one (review 41 U2).</summary>
    internal const double StrongEdgeScale = 2;

    /// <summary>
    /// While a background is see-through, the names under the icons, the captions of labels and row lines, the empty
    /// bar's line and a group's heading get a thin soft edge in the tone that stands out from their colour (near-black
    /// under light text, white under dark), so they can be read over a light or a dark desktop alike (review 37 T1); so do
    /// the glyphs and text of icons drawn in the theme's colour straight on the background (review 38 T2), and the grip,
    /// ✕ and ▸; and the separators' lines, drawn in the theme's faint line colour that leaned on the solid background, are
    /// drawn in the text colour then (review 39 T3). Before 0.14.0 the theme's colour was always behind them. At 100 %,
    /// with a backdrop and under High Contrast nothing of this is set. They are resources of the window
    /// (<see cref="BarSurface"/> puts them there), so the group's popup has the bar's; one frozen effect of each is shared.
    /// <para>
    /// Puts the edges and the lines' colour in <paramref name="resources"/> for text of <paramref name="foreground"/>, or
    /// takes them out with <see langword="null"/>, which leaves the theme's own. A gauge is drawn in a box of 100 units that
    /// its icon scales, and an effect is scaled with what it is drawn in, so the gauge's edges are as much wider in the box
    /// as the box is smaller than 100: on the bar they look as the names' do.
    /// </para>
    /// </summary>
    internal static void SetSeeThroughLook(ResourceDictionary resources, string? foreground, double iconSize, bool picture = false)
    {
        if (foreground is null)
        {
            resources.Remove(TextEdgeKey);
            resources.Remove(GlyphEdgeKey);
            resources.Remove(GaugeTextEdgeKey);
            resources.Remove(GaugeNeutralEdgeKey);
            resources.Remove(GaugeLevelLightEdgeKey);
            resources.Remove(GaugeLevelDarkEdgeKey);
            resources.Remove(LightTextEdgeKey);
            resources.Remove(DarkTextEdgeKey);
            resources.Remove(GaugeLightTextEdgeKey);
            resources.Remove(GaugeDarkTextEdgeKey);
            resources.Remove(ThemeManager.LineStrokeKey);
            return;
        }

        // Over a picture a widget's text and an icon's glyph lie on any part of it, a white disc or a green field: their
        // edge is then at full strength and twice as wide (review 41 U2); the names, captions and lines keep theirs.
        var box = 100 / Math.Max(iconSize, 1);
        System.Windows.Media.Effects.DropShadowEffect Edge(string colour, double scale) => picture ? StrongEdgeFor(colour, scale) : TextEdgeFor(colour, scale);
        var textEdge = TextEdgeFor(foreground);
        resources[TextEdgeKey] = textEdge;
        resources[GlyphEdgeKey] = picture ? StrongEdgeFor(foreground) : textEdge;
        resources[GaugeTextEdgeKey] = Edge(foreground, box);
        resources[GaugeNeutralEdgeKey] = Edge(GaugeState.NeutralColor, box);
        if (picture)
        {
            resources[GaugeLevelLightEdgeKey] = StrongEdgeFor("#FFFFFF", box);
            resources[GaugeLevelDarkEdgeKey] = StrongEdgeFor("#000000", box);
        }
        else
        {
            resources.Remove(GaugeLevelLightEdgeKey); // green, orange and red read on the theme's background without one
            resources.Remove(GaugeLevelDarkEdgeKey);
        }

        resources[LightTextEdgeKey] = TextEdgeFor("#FFFFFF");
        resources[DarkTextEdgeKey] = TextEdgeFor("#000000");
        resources[GaugeLightTextEdgeKey] = Edge("#FFFFFF", box);
        resources[GaugeDarkTextEdgeKey] = Edge("#000000", box);
        resources[ThemeManager.LineStrokeKey] = ThemeManager.ToBrush(foreground); // at full strength
    }

    /// <summary>
    /// The edge for text of <paramref name="foreground"/>: a shadow under the letters, no offset, a blur of 3, times
    /// <paramref name="scale"/> for text drawn in a box its icon scales down.
    /// </summary>
    /// <summary>
    /// The strong edge over a background picture (review 41 U2): the see-through edge's tone, chosen against the text's own
    /// colour, at full strength and <see cref="StrongEdgeScale"/> times as wide.
    /// </summary>
    internal static System.Windows.Media.Effects.DropShadowEffect StrongEdgeFor(string foreground, double scale = 1)
    {
        var edge = new System.Windows.Media.Effects.DropShadowEffect
        {
            Color = ThemeManager.ToColor(ThemeCatalog.Luminance(foreground) > 0.5 ? TextOverPicture.DarkOutline : "#FFFFFF"),
            ShadowDepth = 0,
            BlurRadius = TextEdgeBlur * StrongEdgeScale * scale,
            Opacity = 1,
            RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance,
        };
        edge.Freeze();
        return edge;
    }

    internal static System.Windows.Media.Effects.DropShadowEffect TextEdgeFor(string foreground, double scale = 1)
    {
        var edge = new System.Windows.Media.Effects.DropShadowEffect
        {
            Color = ThemeManager.ToColor(ThemeCatalog.Luminance(foreground) > 0.5 ? TextOverPicture.DarkOutline : "#FFFFFF"),
            ShadowDepth = 0,
            BlurRadius = TextEdgeBlur * scale,
            Opacity = 0.95,
            RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance,
        };
        edge.Freeze();
        return edge;
    }

    private void OnSystemParametersChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or nameof(SystemParameters.HighContrast))
        {
            Dispatcher.BeginInvoke(ApplyAppearance);
        }
    }

    /// <summary>The popup has its own window: it follows the bar, with an Acrylic backdrop, see-through, or the solid colour.</summary>
    private void GroupPopup_Opened(object? sender, EventArgs e)
    {
        if (GroupPopup.Child is { } child && PresentationSource.FromVisual(child) is HwndSource popupSource)
        {
            ApplyPopupBackground(popupSource);
        }
    }

    /// <summary>
    /// The group popup's background as the bar's: a tint over Acrylic when the bar has a backdrop, see-through at the
    /// bar's transparency when the bar is (its icons solid, as on the bar), otherwise the solid colour.
    /// </summary>
    private void ApplyPopupBackground(HwndSource popupSource)
    {
        var palette = ThemeManager.EffectivePalette(_viewModel.Palette);
        var translucent = false;
        if (_surface.BackdropActive)
        {
            translucent = WindowBackdrop.ApplyToPopup(popupSource.Handle, darkMode: ThemeCatalog.Luminance(palette.Background) <= 0.6);
            if (translucent && popupSource.CompositionTarget is { } target)
            {
                target.BackgroundColor = Colors.Transparent;
            }
        }
        else
        {
            translucent = WindowTransparency.Set(popupSource, _surface.SeeThrough);
        }

        if (GroupPopup.Child is { } child)
        {
            TextOptions.SetTextRenderingMode(child, TextSharpness.RenderingFor(translucent && !_surface.BackdropActive, _surface.BackdropActive));
        }

        ThemeManager.SetPopupBackground(palette, translucent, _viewModel.Opacity / 100.0);
    }

    protected override void OnClosed(EventArgs e)
    {
        SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged -= OnAddressChanged;
        DisposeDocking();
        _hotkeys = null;
        _hotkey?.Dispose();
        _hotkey = null;
        _pointerHotkey?.Dispose();
        _pointerHotkey = null;
        _voiceHotkey?.Dispose();
        _voiceHotkey = null;
        _holdTimer?.Stop();
        _holdHotkey?.Dispose();
        _holdHotkey = null;
        _voice?.Cancel(); // the app is closing: a listening stops, and nothing it brings is started (review 27)
        _voiceWindow?.CloseForGood();
        _voiceWindow = null;
        _pointerWindow?.CloseForGood();
        _pointerWindow = null;
        _tray?.Dispose();
        _tray = null;
        _trayMenu?.Close();
        _trayMenu = null;
        base.OnClosed(e);
    }

    /// <summary>
    /// Puts the bar on the taskbar and in Alt+Tab, or keeps it off both as every version before 0.17.0 did, as
    /// <see cref="LauncherViewModel.HideFromTaskbar"/> says (0.17.0 WP1). Off the taskbar the window is a tool window, so
    /// Alt+Tab leaves it out too. Before the window exists only <see cref="Window.ShowInTaskbar"/> is set, and the window is
    /// made with it. On a shown window the tool-window style changes first and then ShowInTaskbar, which WPF applies by
    /// hiding the window and showing it again without activating it: the taskbar reads a window's styles only when it is
    /// shown, so the button comes or goes at once, with no more than that flash. A hidden bar takes it when it is shown.
    /// </summary>
    private void ApplyTaskbarPresence()
    {
        var off = _viewModel.HideFromTaskbar;
        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero)
        {
            var style = NativeMethods.GetExStyle(handle);
            var wanted = off ? style | NativeMethods.WS_EX_TOOLWINDOW : style & ~NativeMethods.WS_EX_TOOLWINDOW;
            if (wanted != style)
            {
                NativeMethods.SetExStyle(handle, wanted);
            }
        }

        if (ShowInTaskbar == off)
        {
            ShowInTaskbar = !off;
            AppLog.Default.Info("App", off ? "Bar kept off the taskbar and out of Alt+Tab" : "Bar on the taskbar and in Alt+Tab");
        }
    }

    /// <summary>
    /// A docked bar is not minimised (0.17.0 WP1): it keeps its edge. SC_MINIMIZE, from its taskbar button, Win+Down or
    /// its system menu, is ignored while it is docked; the button then only brings the bar forward.
    /// </summary>
    internal static bool IgnoresMinimize(int message, IntPtr wParam, bool docked) =>
        docked && message == NativeMethods.WM_SYSCOMMAND && (wParam.ToInt64() & 0xFFF0) == NativeMethods.SC_MINIMIZE;

    private IntPtr BarWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (IgnoresMinimize(msg, wParam, IsDocked))
        {
            handled = true;
            AppLog.Default.Debug("App", "Docked bar not minimised");
        }

        if (IsDriveChange(msg, wParam))
        {
            DrivesChanged();
        }

        if (msg == WmEnterSizeMove)
        {
            StartSizeMove();
        }
        else if (msg == WmExitSizeMove)
        {
            EndSizeMove();
        }

        return IntPtr.Zero;
    }

    private const int WmEnterSizeMove = 0x0231;
    private const int WmExitSizeMove = 0x0232;

    /// <summary>The bar is placed and sized at start: before that its size is XAML's, which is nobody's (plan 46 WP2).</summary>
    private bool _placed;

    /// <summary>The bar's size when a move or resize by hand began.</summary>
    private Size? _sizeAtMoveStart;

    /// <summary>Windows had arranged the bar when a move or resize by hand began (review 64 Y1).</summary>
    private bool _arrangedAtMoveStart;

    /// <summary>Every PC's size came while Windows had the bar arranged: it is applied once the bar is not (Y1).</summary>
    private bool _barSizeWaits;

    /// <summary>Whether user32 has IsWindowArranged (Windows 10 1903 and later); null until it was tried.</summary>
    private static bool? _hasIsWindowArranged;

    /// <summary>Stands for Windows' answer in tests, which have no window handle.</summary>
    internal bool? ArrangedForTests { get; set; }

    /// <summary>
    /// Windows arranged the bar: snapped to a half or a quarter, or into a snap layout (review 64 Y1). Such a bar is still
    /// <see cref="WindowState.Normal"/>, but its size is Windows', not the owner's: it is not stored for every PC, and
    /// every PC's is not applied to it. Without IsWindowArranged (before Windows 10 1903) a bar is never arranged.
    /// </summary>
    private bool IsArranged
    {
        get
        {
            if (ArrangedForTests is { } arranged)
            {
                return arranged;
            }

            var handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero || _hasIsWindowArranged == false)
            {
                return false;
            }

            try
            {
                var answer = NativeMethods.IsWindowArranged(handle);
                _hasIsWindowArranged = true;
                return answer;
            }
            catch (EntryPointNotFoundException)
            {
                _hasIsWindowArranged = false;
                return false;
            }
        }
    }

    /// <summary>Not docked and neither maximised nor minimised: the bar has the size every PC has (plan 46 WP2).</summary>
    private bool IsFree => !IsDocked && WindowState == WindowState.Normal;

    /// <summary>The bar's size now, in WPF units: as shown, else as set (a window not shown yet).</summary>
    private Size CurrentSize() => new(ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height);

    /// <summary>A move or resize by hand begins (WM_ENTERSIZEMOVE: the frame, Alt+Space's Size or Move).</summary>
    internal void StartSizeMove()
    {
        _sizeAtMoveStart = CurrentSize();
        _arrangedAtMoveStart = IsArranged;
    }

    /// <summary>
    /// A move or resize by hand ended (WM_EXITSIZEMOVE): a free bar whose size changed stores it for every PC, which
    /// uploads once (0.19.0 plan 46 WP2); a move changes nothing, nor does a docked bar's new thickness. A bar Windows
    /// arranged (a snap, which may end in this loop) stores nothing; one that leaves the arrangement here (dragged out of
    /// a snap, which gives back the size from before it) takes every PC's size instead (review 64 Y1).
    /// </summary>
    internal void EndSizeMove()
    {
        if (_sizeAtMoveStart is not { } before)
        {
            return;
        }

        _sizeAtMoveStart = null;
        var after = CurrentSize();
        var changed = Math.Abs(after.Width - before.Width) >= 0.5 || Math.Abs(after.Height - before.Height) >= 0.5;
        if (!IsFree)
        {
            return;
        }

        if (IsArranged)
        {
            if (changed)
            {
                AppLog.Default.Debug("Layout", $"Bar size {after.Width:0} × {after.Height:0} not stored: Windows arranged the bar (a snap)");
            }

            return;
        }

        if (_arrangedAtMoveStart || _barSizeWaits)
        {
            _barSizeWaits = false;
            ApplyBarSize(); // out of the arrangement: every PC's size, not the one Windows gave back
            return;
        }

        if (changed)
        {
            _viewModel.NoteBarSize(after.Width, after.Height);
        }
    }

    /// <summary>The work area the bar is fitted to while it has no window handle (tests); else the monitor's it is on.</summary>
    internal BarBounds? WorkAreaForTests { get; set; }

    /// <summary>
    /// The free bar takes the size every PC has (0.19.0 plan 46 WP2): its top-left corner stays, it is no larger than the
    /// work area of the monitor it is on and is pulled inside it, all in that monitor's pixels; the setting is not changed
    /// by that. A docked, maximised or minimised bar keeps its size and takes this one when it is free again.
    /// </summary>
    private void ApplyBarSize()
    {
        if (_viewModel.BarSize is not { } size || !IsFree)
        {
            return;
        }

        if (IsArranged)
        {
            _barSizeWaits = true; // Windows' size stands while it is arranged (review 64 Y1)
            AppLog.Default.Debug("Layout", $"Bar size {size.Width} × {size.Height} waits: Windows arranged the bar (a snap)");
            return;
        }

        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
        {
            var work = WorkAreaForTests ?? new BarBounds(SystemParameters.WorkArea.Left, SystemParameters.WorkArea.Top, SystemParameters.WorkArea.Width, SystemParameters.WorkArea.Height);
            var placed = size.PlaceAt(double.IsFinite(Left) ? Left : 0, double.IsFinite(Top) ? Top : 0, work);
            (Left, Top, Width, Height) = (placed.Left, placed.Top, placed.Width, placed.Height);
            return;
        }

        if (!NativeMethods.GetWindowRect(handle, out var rect)
            || ScreenGeometry.AreaAt((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2) is not { Scale: > 0 } area)
        {
            return;
        }

        var inPixels = new BarSize((int)Math.Round(size.Width * area.Scale), (int)Math.Round(size.Height * area.Scale))
            .PlaceAt(rect.Left, rect.Top, new BarBounds(area.WorkArea.Left, area.WorkArea.Top, area.WorkArea.Width, area.WorkArea.Height));
        var target = new PixelRect((int)inPixels.Left, (int)inPixels.Top, (int)inPixels.Width, (int)inPixels.Height);
        if (target == new PixelRect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top))
        {
            return;
        }

        ScreenGeometry.MoveToPixels(this, target);
        AppLog.Default.Info("Layout", $"Bar sized to {size.Width} × {size.Height} (every PC's), {target.Width}×{target.Height} px here"); // review 64 Y2: why it changed after a load
    }

    /// <summary>Raised on a thread of the system's: the bar's view model is told on its own thread.</summary>
    private void OnAddressChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(_viewModel.AddressesChanged);

    private const int WmDeviceChange = 0x0219;
    private const int DbtDeviceArrival = 0x8000;
    private const int DbtDeviceRemoveComplete = 0x8004;

    /// <summary>A device Windows reports as arrived or removed (a stick, a drive, a mapped volume): drives may have come or gone.</summary>
    internal static bool IsDriveChange(int msg, IntPtr wParam) =>
        msg == WmDeviceChange && wParam.ToInt64() is DbtDeviceArrival or DbtDeviceRemoveComplete;

    private DispatcherTimer? _drivesChangedTimer;

    /// <summary>
    /// After a drive change Windows reports, the shown shortcuts are checked again (0.17.1 plan 43 WP2): once, a second
    /// after the last of the messages, which come several at a time for one stick.
    /// </summary>
    private void DrivesChanged()
    {
        if (_drivesChangedTimer is null)
        {
            _drivesChangedTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
            _drivesChangedTimer.Tick += (_, _) =>
            {
                _drivesChangedTimer.Stop();
                AppLog.Default.Debug("Icons", "Drives changed: shortcuts checked again");
                _viewModel.RecheckMissing();
                DrivesSettled?.Invoke(this, EventArgs.Empty);
            };
        }

        _drivesChangedTimer.Stop();
        _drivesChangedTimer.Start();
    }

    /// <summary>
    /// Carries out the command line of a start (this one's, or another start's, handed over by <see cref="CommandPipe"/>),
    /// in order; consecutive <c>--add</c> paths for one group become one addition.
    /// </summary>
    public void Run(IReadOnlyList<BarCommand> commands)
    {
        ArgumentNullException.ThrowIfNull(commands);
        // Under a dialog (Restore an earlier layout, the question before a sync load, the messages of a first start) the
        // bar may be about to be replaced, and what was added now would go with it: the commands wait until it closes.
        if (_waitingCommands.Count > 0 || IsUnderDialog())
        {
            Wait(commands);
            return;
        }

        RunNow(commands);
    }

    /// <summary>
    /// Takes another start's commands (<see cref="CommandPipe"/> asks on the UI thread): they run right after the answer,
    /// or wait for a dialog to close. False, which that start is told, when they would make more than
    /// <see cref="BarCommands.MaxWaitingCommands"/> wait (review 27 C4).
    /// </summary>
    public bool Take(IReadOnlyList<BarCommand> commands)
    {
        ArgumentNullException.ThrowIfNull(commands);
        if (_waitingCommands.Count > 0 || IsUnderDialog())
        {
            return Wait(commands);
        }

        Dispatcher.BeginInvoke(() => Run(commands)); // after the sender has its answer
        return true;
    }

    private readonly Queue<(IReadOnlyList<BarCommand> Commands, DateTime Arrived)> _waitingCommands = new();
    private DispatcherTimer? _waitingCommandsTimer;

    /// <summary>Keeps commands until no dialog is open; false when there is no room for them.</summary>
    private bool Wait(IReadOnlyList<BarCommand> commands)
    {
        var waiting = _waitingCommands.Sum(entry => entry.Commands.Count);
        if (waiting + commands.Count > BarCommands.MaxWaitingCommands)
        {
            AppLog.Default.Warning("Commands", $"{commands.Count} command(s) refused: {waiting} already wait for a dialog to close");
            return false;
        }

        if (_waitingCommands.Count == 0)
        {
            AppLog.Default.Info("Commands", "A dialog is open: the commands wait until it is closed");
        }

        _waitingCommands.Enqueue((commands, DateTime.UtcNow));
        _waitingCommandsTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (_, _) => RunWaitingCommands(), Dispatcher);
        return true;
    }

    /// <summary>A modal window of this program is open (WPF's or a message box, which disables this window).</summary>
    private bool IsUnderDialog() =>
        ComponentDispatcher.IsThreadModal
        || (new WindowInteropHelper(this).Handle is var handle && handle != IntPtr.Zero && !IsWindowEnabled(handle));

    /// <summary>
    /// Once no dialog is open: what waited, less starts that waited too long and all but the last show or hide
    /// (<see cref="BarCommands.AfterWaiting"/>). A command that opens a dialog of its own holds the rest until it closes.
    /// </summary>
    private void RunWaitingCommands()
    {
        if (IsUnderDialog())
        {
            return;
        }

        _waitingCommandsTimer?.Stop();
        _waitingCommandsTimer = null;
        var waited = _waitingCommands.ToList();
        _waitingCommands.Clear();
        var due = BarCommands.AfterWaiting(waited, DateTime.UtcNow, out var dropped);
        if (dropped > 0)
        {
            AppLog.Default.Info("Commands", $"{dropped} start(s) waited more than {BarCommands.WaitingStartsExpireAfter.TotalSeconds:0} s for a dialog and were dropped");
        }

        RunNow(due);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowEnabled(IntPtr window);

    private void RunNow(IReadOnlyList<BarCommand> commands)
    {
        for (var i = 0; i < commands.Count; i++)
        {
            var command = commands[i];
            switch (command.Kind)
            {
                case BarCommandKind.Add:
                    var paths = new List<string>();
                    while (i < commands.Count && commands[i].Kind == BarCommandKind.Add && commands[i].Group == command.Group)
                    {
                        paths.Add(commands[i++].Value!);
                    }

                    i--;
                    _viewModel.AddPathsFromCommandLine(paths, command.Group);
                    break;
                case BarCommandKind.Launch:
                    _viewModel.LaunchByName(command.Value!);
                    break;
                case BarCommandKind.Workspace:
                    _ = _viewModel.StartWorkspaceAsync(command.Value!);
                    break;
                case BarCommandKind.Show:
                    ShowFromOtherInstance();
                    break;
                case BarCommandKind.Hide:
                    HideBar();
                    break;
                case BarCommandKind.Toggle:
                    ToggleVisibility();
                    break;
                case BarCommandKind.Voice:
                    ListenForVoice();
                    break;
            }
        }
    }

    /// <summary>Called when a second copy of the app was started: make the bar visible and bring it forward.</summary>
    public void ShowFromOtherInstance()
    {
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        // A request from another process carries no foreground rights of its own; the second copy called
        // AllowSetForegroundWindow for us, and BringToFront has the fallback for when Windows still refuses.
        BringToFront();
    }

    /// <summary>
    /// The hotkey and a click on the tray icon: hides the bar when it is in front; otherwise shows it, expands an
    /// auto-hidden strip and brings it to the front. A bar that is visible but covered by other windows comes
    /// forward instead of disappearing, so the first press always does something visible.
    /// </summary>
    public void ToggleVisibility()
    {
        if (IsVisible && WindowState != WindowState.Minimized)
        {
            if (IsAutoHide && _collapsed)
            {
                Expand();
                BringToFront();
                AppLog.Default.Debug("App", "Bar expanded");
                return;
            }

            if (!Topmost && !IsInFront())
            {
                BringToFront();
                AppLog.Default.Debug("App", "Bar brought to the front");
                return;
            }

            HideBar();
            return;
        }

        ShowBar();
    }

    /// <summary>Hides the bar and its popup; the tray icon and the hotkey bring it back.</summary>
    public void HideBar()
    {
        _viewModel.IsGroupPopupOpen = false;
        CloseSearch();
        Hide();
        AppLog.Default.Debug("App", "Bar hidden");
    }

    /// <summary>Shows the bar, expands an auto-hidden strip and brings it to the front.</summary>
    public void ShowBar()
    {
        Show();
        AppLog.Default.Debug("App", "Bar shown");
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        if (IsAutoHide)
        {
            Expand();
        }

        BringToFront();
    }

    /// <summary>True when the bar, or a popup or dialog it owns, is the foreground window.</summary>
    private bool IsInFront()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        var foreground = NativeMethods.GetForegroundWindow();
        return foreground == handle || NativeMethods.GetAncestor(foreground, NativeMethods.GA_ROOTOWNER) == handle;
    }

    /// <summary>
    /// Brings the bar to the front. A hotkey or a tray click gives this process the right to take the foreground;
    /// when Windows refuses anyway (a request relayed from another process, for example) a flip of Topmost puts
    /// the bar above the current window. SetCurrentValue keeps the Always-on-top binding intact.
    /// </summary>
    private void BringToFront()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero || !NativeMethods.SetForegroundWindow(handle))
        {
            var wasTopmost = Topmost;
            SetCurrentValue(TopmostProperty, true);
            SetCurrentValue(TopmostProperty, wasTopmost);
        }

        Activate();
    }

    /// <summary>
    /// Registers the show/hide and Show-at-pointer hotkeys from the settings, together (see <see cref="HotkeySet"/>:
    /// swapping the two in one save works, and a refusal is shown once).
    /// </summary>
    private void ApplyHotkeys(bool reportErrors)
    {
        if (_hotkeys is null)
        {
            return;
        }

        var settings = _viewModel.Model.Settings;
        // In the order of HotkeySet: show/hide, show at pointer, held at pointer (0.15.0 WP2), voice (this PC's, review 27 B4).
        var refusals = _hotkeys.Apply([settings.ToggleHotkey, settings.ShowAtPointerHotkey, settings.HoldAtPointerHotkey, _viewModel.Local.VoiceHotkey]);
        var toggleError = refusals[0];
        var pointerError = refusals[1];
        var holdError = refusals[2];
        var voiceError = refusals[3];
        if (!reportErrors)
        {
            return;
        }

        if (!string.IsNullOrEmpty(toggleError))
        {
            MessageBox.Show(this, toggleError, Strings.Main_HotkeyTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        if (!string.IsNullOrEmpty(pointerError))
        {
            MessageBox.Show(this, pointerError, Strings.Main_PointerHotkeyTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        if (!string.IsNullOrEmpty(holdError))
        {
            MessageBox.Show(this, holdError, Strings.Main_HoldHotkeyTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        if (!string.IsNullOrEmpty(voiceError))
        {
            MessageBox.Show(this, voiceError, Strings.Main_VoiceHotkeyTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ----- voice launch ------------------------------------------------------------------------------

    private VoiceWindow? _voiceWindow;
    private VoiceLaunch? _voice;

    /// <summary>The recogniser; the app gives the real one, a test another.</summary>
    internal IVoiceEar VoiceEar { get; set; } = new VoiceEar();

    /// <summary>The recogniser language voice launch would use now, for the Voice icon's tooltip.</summary>
    public string? VoiceLanguageInUse => Voice().Language;

    /// <summary>The voice hotkey, a click on the Voice icon, <c>--voice</c>: listens for one spoken name (<see cref="VoiceLaunch"/>).</summary>
    public void ListenForVoice() => _ = Voice().ListenAsync();

    /// <summary>A hotkey let go sooner than this was tapped, not held: listening then goes on until a name was said.</summary>
    private static readonly TimeSpan VoiceTap = TimeSpan.FromMilliseconds(400);

    private DispatcherTimer? _voiceHoldTimer;

    /// <summary>
    /// The voice hotkey is push to talk: listening starts when it goes down and ends when it is let go (a moment
    /// later, so the end of the word is still heard). Windows reports a hotkey going down but not coming up, so its
    /// key is looked at 20 times a second while listening. A short tap is a plain trigger instead, for those who
    /// would rather not hold a key while speaking.
    /// </summary>
    private void ListenWhileVoiceHotkeyIsHeld()
    {
        var pressed = DateTime.UtcNow; // before anything else runs, so a short hold is not taken for a tap (review 27 V1)
        var voice = Voice();
        if (voice.IsListening)
        {
            voice.Cancel(); // a second press stops a tapped listening, without a word
            return;
        }

        ListenForVoice();
        if (_hotkeys?.Held[VoiceHotkeyIndex] is not { } gesture)
        {
            return;
        }

        var key = KeyInterop.VirtualKeyFromKey(gesture.Key);
        _voiceHoldTimer?.Stop();
        _voiceHoldTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Input, (sender, _) =>
        {
            var timer = (DispatcherTimer)sender!;
            if (!voice.IsListening && DateTime.UtcNow - pressed > TimeSpan.FromSeconds(1))
            {
                timer.Stop(); // it ended by itself (the first second covers the recogniser's start)
                return;
            }

            if ((GetAsyncKeyState(key) & 0x8000) != 0)
            {
                return; // still held
            }

            timer.Stop();
            if (DateTime.UtcNow - pressed >= VoiceTap)
            {
                voice.Release();
            }
        }, Dispatcher);
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    private VoiceLaunch Voice() =>
        _voice ??= new VoiceLaunch(_viewModel, VoiceEar, _voiceWindow ??= new VoiceWindow(), ShowFromOtherInstance, HideBar);

    // ----- type to find ------------------------------------------------------------------------------

    /// <summary>
    /// While the bar has the focus, the first key that types a character opens the search box at its bottom and
    /// moves the focus there; the key itself is left alone, so its character (or the IME's composition) lands in
    /// the box. Ctrl+F opens the box as well.
    /// </summary>
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled)
        {
            return;
        }

        if (SearchBox.IsKeyboardFocusWithin || Keyboard.FocusedElement is TextBoxBase)
        {
            // In a text box the keys are the box's, but for the three that open something and that no text box uses:
            // with Ctrl or Alt held, and not one of the editing keys (review 21: Ctrl+N, Ctrl+G and Ctrl+, stopped working
            // while the search box had the focus).
            var pressed = e.Key == Key.System ? e.SystemKey : e.Key;
            var held = HotkeyGesture.HeldModifiers();
            if (WindowKeyMap.LeavesTextBoxAlone(pressed, held))
            {
                switch (_viewModel.Keys.ActionFor(pressed, held))
                {
                    case WindowKeyAction.NewShortcut:
                        e.Handled = true;
                        _viewModel.NewShortcutCommand.Execute(null);
                        break;
                    case WindowKeyAction.NewGroup:
                        e.Handled = true;
                        _viewModel.NewGroupCommand.Execute(null);
                        break;
                    case WindowKeyAction.OpenSettings:
                        e.Handled = true;
                        _viewModel.OpenSettingsCommand.Execute(null);
                        break;
                }
            }

            return;
        }

        // The settings' keys (WindowKeyMap); removing and Properties belong to the focused icon (IconGridControl).
        switch (_viewModel.Keys.ActionFor(e.Key == Key.System ? e.SystemKey : e.Key, HotkeyGesture.HeldModifiers()))
        {
            case WindowKeyAction.Find:
                OpenSearch();
                e.Handled = true;
                return;
            case WindowKeyAction.NewShortcut:
                e.Handled = true;
                _viewModel.NewShortcutCommand.Execute(null);
                return;
            case WindowKeyAction.NewGroup:
                e.Handled = true;
                _viewModel.NewGroupCommand.Execute(null);
                return;
            case WindowKeyAction.OpenSettings:
                e.Handled = true;
                _viewModel.OpenSettingsCommand.Execute(null);
                return;
            case WindowKeyAction.UndoRemove:
                e.Handled = true;
                _viewModel.UndoRemoveCommand.Execute(null);
                return;
        }

        if (TypeToFind.IsTextKey(e.Key, Keyboard.Modifiers))
        {
            OpenSearch();
        }
    }

    private void OpenSearch()
    {
        SearchPanel.Visibility = Visibility.Visible;
        SearchPanel.UpdateLayout();
        SearchBox.Focus();
    }

    /// <summary>Ends the bar's search: the box goes, the icons light up again, and the keys go back to the icons.</summary>
    private void CloseSearch()
    {
        if (SearchPanel.Visibility != Visibility.Visible)
        {
            return;
        }

        var hadFocus = SearchBox.IsKeyboardFocusWithin;
        _viewModel.ClearSearch();
        SearchPanel.Visibility = Visibility.Collapsed;
        if (hadFocus && IsActive)
        {
            Focus();
        }
    }

    /// <summary>Arrows move the frame, Enter opens the framed match, Esc clears the text and then closes the box.</summary>
    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (_viewModel.IsSearching)
            {
                _viewModel.ClearSearch();
            }
            else
            {
                CloseSearch();
            }

            return;
        }

        e.Handled = TypeToFind.HandleSearchBoxKey(_viewModel, e.Key);
    }

    /// <summary>An empty box closes when the focus leaves it; one with text stays, so a click on a lit icon still works.</summary>
    private void SearchBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!_viewModel.IsSearching && !SearchPanel.IsKeyboardFocusWithin)
        {
            CloseSearch();
        }
    }

    /// <summary>The Show-at-pointer hotkey: the icons in a small window under the mouse, or away again on a second press.</summary>
    private void TogglePointerWindow()
    {
        if (EnsurePointerWindow() is not { } window)
        {
            return;
        }

        if (window.IsVisible)
        {
            window.Dismiss();
            return;
        }

        ShowPointerWindow(window);
    }

    /// <summary>
    /// Shows the window at the pointer: in its tap form with the search box, or <paramref name="held"/>, while the key held
    /// to show the bar is down, in its hold form without it (0.16.0 WP1).
    /// </summary>
    private void ShowPointerWindow(PointerWindow window, bool held = false)
    {
        _viewModel.IsGroupPopupOpen = false;
        CloseSearch();
        window.ShowAtPointer(held);
    }

    // ----- held at the pointer (0.15.0 WP2) ----------------------------------------------------------

    /// <summary>Where each hotkey is in <see cref="HotkeySet"/>.</summary>
    private const int HoldHotkeyIndex = 2;

    private const int VoiceHotkeyIndex = 3;

    private HoldToShow? _hold;
    private DispatcherTimer? _holdTimer;

    /// <summary>
    /// The key held to show the bar at the pointer was pressed: the window at the pointer opens, and while the hold lasts
    /// its keys are looked at 20 times a second, as the voice key's are (no keyboard hook); the first of them to come up
    /// hides it (<see cref="HoldToShow"/>). While it is held a click there is a plain click (<see cref="IconGridControl.HeldHotkeyModifiers"/>).
    /// </summary>
    private void ShowAtPointerWhileHeld()
    {
        if (EnsurePointerWindow() is not { } window || _hotkeys?.Held[HoldHotkeyIndex] is not { } gesture)
        {
            return;
        }

        _hold ??= new HoldToShow(new PointerHoldWindow(this, window), () => _hotkeys?.Held[HoldHotkeyIndex] is { } held && AllKeysDown(held));
        IconGridControl.HeldHotkeyModifiers = () =>
            _hold is { IsHolding: true } && window.IsVisible && _hotkeys?.Held[HoldHotkeyIndex] is { } held ? held.Modifiers : ModifierKeys.None;
        if (!_hold.Pressed())
        {
            return;
        }

        _holdTimer ??= new DispatcherTimer(HoldToShow.Interval, DispatcherPriority.Input, (_, _) =>
        {
            if (_hold?.Tick() != true)
            {
                _holdTimer?.Stop();
            }
        }, Dispatcher);
        _holdTimer.Start();
        AppLog.Default.Debug("Hotkey", $"Held at the pointer: {gesture}");
    }

    /// <summary>Whether the main key of <paramref name="gesture"/> and each of its modifiers are down now.</summary>
    private static bool AllKeysDown(HotkeyGesture gesture)
    {
        static bool Down(int virtualKey) => (GetAsyncKeyState(virtualKey) & 0x8000) != 0;
        return Down(KeyInterop.VirtualKeyFromKey(gesture.Key))
            && (!gesture.Modifiers.HasFlag(ModifierKeys.Control) || Down(0x11))
            && (!gesture.Modifiers.HasFlag(ModifierKeys.Alt) || Down(0x12))
            && (!gesture.Modifiers.HasFlag(ModifierKeys.Shift) || Down(0x10))
            && (!gesture.Modifiers.HasFlag(ModifierKeys.Windows) || Down(0x5B) || Down(0x5C));
    }

    /// <summary>
    /// The window at the pointer, as the hold sees it: shown in its hold form, without the search box (0.16.0 WP1), and busy
    /// while one of its menus is open or a drag from it runs.
    /// </summary>
    private sealed class PointerHoldWindow(MainWindow bar, PointerWindow window) : IHoldWindow
    {
        public bool IsOpen => window.IsVisible;

        public bool IsBusy => window.IsMenuOpen || DragState.IsDragging;

        public void Show() => bar.ShowPointerWindow(window, held: true);

        public void Hide() => window.Dismiss();
    }

    /// <summary>
    /// Notes the icon area while the bar is shown and expanded (0.15.0 WP3): not in the tray, not minimised, not its
    /// auto-hide strip. It is the column the icons have, less the grid's margins, so a removal banner or the type-to-find
    /// box under the icons, there for a moment, does not count.
    /// </summary>
    private void NoteIconArea()
    {
        if (!IsVisible || _collapsed || WindowState == WindowState.Minimized || IconsColumn.ActualWidth <= 0 || IconsColumn.ActualHeight <= 0)
        {
            return;
        }

        _iconArea = new Size(
            Math.Max(0, IconsColumn.ActualWidth - MainGrid.Margin.Left - MainGrid.Margin.Right),
            Math.Max(0, IconsColumn.ActualHeight - MainGrid.Margin.Top - MainGrid.Margin.Bottom));
    }

    /// <summary>
    /// The bar's icon area in WPF units, as it is when the bar is shown and expanded (0.15.0 WP3): the window at the
    /// pointer has this size. Until the bar has been shown in this run (it started in the tray), the size its saved
    /// place gives, less what is around the icons; on a first run the room for six icons in two rows.
    /// </summary>
    internal Size BarIconArea()
    {
        if (_iconArea is { } shown)
        {
            return shown;
        }

        var aroundWidth = BarFrame.BorderThickness.Left + BarFrame.BorderThickness.Right + BarLayout.ColumnDefinitions[0].Width.Value
            + BarLayout.ColumnDefinitions[2].Width.Value + MainGrid.Margin.Left + MainGrid.Margin.Right;
        var aroundHeight = BarFrame.BorderThickness.Top + BarFrame.BorderThickness.Bottom + MainGrid.Margin.Top + MainGrid.Margin.Bottom;
        return _viewModel.WindowPlacement is { IsUsable: true } placement
            ? new Size(Math.Max(_viewModel.CellWidth, placement.Width - aroundWidth), Math.Max(_viewModel.CellHeight, placement.Height - aroundHeight))
            : new Size(6 * _viewModel.CellWidth, 2 * _viewModel.CellHeight);
    }

    /// <summary>
    /// The background picture's area in WPF units (0.15.0 WP6): the inside of the bar's frame as it is shown and expanded,
    /// its icon area and the grip's and buttons' columns, whose proportions 調整位置… shows.
    /// </summary>
    internal Size PictureAreaSize()
    {
        var area = BarIconArea();
        return new Size(
            area.Width + BarLayout.ColumnDefinitions[0].Width.Value + BarLayout.ColumnDefinitions[2].Width.Value + MainGrid.Margin.Left + MainGrid.Margin.Right,
            area.Height + MainGrid.Margin.Top + MainGrid.Margin.Bottom);
    }

    /// <summary>The Show-at-pointer window, made the first time it is needed; none once the bar is closing.</summary>
    private PointerWindow? EnsurePointerWindow()
    {
        if (_pointerWindow is null && !_closing)
        {
            _pointerWindow = new PointerWindow(_viewModel) { BarIconArea = BarIconArea };
            _pointerWindow.Closed += (sender, _) =>
            {
                if (ReferenceEquals(sender, _pointerWindow))
                {
                    _pointerWindow = null; // closed after all (the app is quitting): the next press makes a new one
                }
            };
        }

        return _pointerWindow;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel)
        {
            return;
        }

        if (_closing)
        {
            e.Cancel = true; // a second Exit while the pending upload is being flushed below
            return;
        }

        if (!_exiting && _viewModel.CloseToTray && _tray is not null)
        {
            e.Cancel = true;
            _viewModel.IsGroupPopupOpen = false;
            SavePlacement();
            Hide();
            return;
        }

        _closing = true;
        IsEnabled = false; // the message loop keeps running in WaitForPendingWork; no more clicks on the bar
        SavePlacement();
        WaitForPendingWork();
    }

    /// <summary>Lets a pending sync upload finish (bounded) while still pumping messages, so "tidy up, then quit" reaches Drive.</summary>
    private void WaitForPendingWork()
    {
        if (_viewModel.FlushBeforeExit is not { } flush)
        {
            return;
        }

        Task task;
        try
        {
            task = flush();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            return;
        }

        if (task.IsCompleted)
        {
            return;
        }

        var frame = new DispatcherFrame();
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        var guard = new DispatcherTimer(TimeSpan.FromSeconds(6), DispatcherPriority.Normal, (_, _) => frame.Continue = false, Dispatcher);
        Dispatcher.PushFrame(frame);
        guard.Stop();
    }

    private void SavePlacement()
    {
        if (DockedPlacementToSave() is { } free)
        {
            _viewModel.UpdateWindowPlacement(free);
            return;
        }

        var placement = CurrentPlacement();
        if (placement.IsUsable)
        {
            _viewModel.UpdateWindowPlacement(placement);
        }
    }

    /// <summary>
    /// The bar's place now, in WPF units and (for a normal window with a handle) in device pixels relative to the
    /// monitor it is on, named by that monitor's device name.
    /// </summary>
    private WindowPlacement CurrentPlacement()
    {
        var bounds = WindowState == WindowState.Normal
            ? new Rect(Left, Top, ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height)
            : RestoreBounds;
        var placement = new WindowPlacement { Left = bounds.Left, Top = bounds.Top, Width = bounds.Width, Height = bounds.Height };

        var handle = new WindowInteropHelper(this).Handle;
        if (WindowState == WindowState.Normal
            && handle != IntPtr.Zero
            && ScreenGeometry.MonitorOfWindow(handle) is { } monitor
            && NativeMethods.GetWindowRect(handle, out var rect))
        {
            placement.Monitor = monitor.DeviceName;
            placement.PixelLeft = rect.Left - monitor.Left;
            placement.PixelTop = rect.Top - monitor.Top;
            placement.PixelWidth = rect.Right - rect.Left;
            placement.PixelHeight = rect.Bottom - rect.Top;
        }

        return placement;
    }

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseDown(e);
        if (!_viewModel.IsGroupPopupOpen || e.OriginalSource is not DependencyObject source)
        {
            return;
        }

        if (IsInsidePopup(source))
        {
            return;
        }

        // Clicking the open group's own icon toggles it through Activate; everything else closes the popup.
        if (FindAncestor<Button>(source)?.DataContext is ItemViewModel { IsGroup: true } clicked
            && ReferenceEquals(clicked, _viewModel.OpenGroup))
        {
            return;
        }

        _viewModel.IsGroupPopupOpen = false;
    }

    private void ApplyPlacement()
    {
        var placement = _viewModel.WindowPlacement;
        if (placement is { IsUsable: true })
        {
            // Saved with its monitor: go straight back there in device pixels, whatever the scales involved.
            var handle = new WindowInteropHelper(this).Handle;
            if (handle != IntPtr.Zero && placement.ResolvePixels(ScreenGeometry.Monitors()) is { } pixels)
            {
                ScreenGeometry.MoveToPixels(this, pixels);
                AppLog.Default.Debug("App", $"Bar restored to {placement.Monitor} at {pixels.Left},{pixels.Top} ({pixels.Width}×{pixels.Height} px)");
                return;
            }

            // Older file, or the monitor is gone: the WPF-unit values, if they land on a screen.
            if (IntersectsAScreen(placement))
            {
                Left = placement.Left;
                Top = placement.Top;
                Width = placement.Width;
                Height = placement.Height;
                return;
            }
        }

        // First run: room for six icons in two rows, centred in the work area.
        Width = Math.Max(MinWidth, 36 + 6 * _viewModel.CellWidth);
        Height = Math.Max(MinHeight, 8 + 2 * _viewModel.CellHeight);
        var area = SystemParameters.WorkArea;
        Left = area.Left + Math.Max(0, (area.Width - Width) / 2);
        Top = area.Top + Math.Max(0, (area.Height - Height) / 2);
    }

    /// <summary>
    /// Checked against the real monitors, not the virtual screen's bounding box (an L-shaped layout has a dead
    /// corner), and at every plausible display scale, so a mixed-DPI layout never moves a visible bar by mistake.
    /// </summary>
    private static bool IntersectsAScreen(WindowPlacement placement) =>
        ScreenGeometry.IsVisibleAtAnyScale(
            new Rect(placement.Left, placement.Top, placement.Width, placement.Height),
            ScreenGeometry.MonitorsInPixels(),
            ScreenGeometry.PrimaryScale());

    private void EnsureMinimumSize()
    {
        var neededWidth = 36 + _viewModel.CellWidth;
        var neededHeight = 8 + _viewModel.CellHeight;
        var size = CurrentSize(); // as set while the window is not shown yet (plan 46 WP2)
        if (size.Width < neededWidth)
        {
            Width = neededWidth;
        }

        if (size.Height < neededHeight)
        {
            Height = neededHeight;
        }
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        _viewModel.EndLaunchFeedback(); // the program that was started has come up (or something else took over)
        OpenToolTips.CloseFor(this); // a tooltip of the bar does not stay in front of the dialog that took the focus (review 41 U3)
        if (!DragState.IsDragging)
        {
            _viewModel.IsGroupPopupOpen = false;
            CloseSearch();
        }
    }

    private void OnGroupActivated(object? sender, GroupActivatedEventArgs e)
    {
        GroupPopup.PlacementTarget = e.Anchor as UIElement ?? MainGrid;
        GroupPopup.Placement = PlacementMode.Bottom;
    }

    private void Grip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            _viewModel.AlwaysOnTop = !_viewModel.AlwaysOnTop;
            e.Handled = true;
            return;
        }

        _viewModel.IsGroupPopupOpen = false;
        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // The button was released before the move could start; nothing to do.
        }
    }

    /// <summary>Pressing on empty grid background moves the bar, like the grip does.</summary>
    private void GridBackground_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source
            || FindAncestor<ButtonBase>(source) is not null
            || FindAncestor<ScrollBar>(source) is not null)
        {
            return;
        }

        MoveByPress();
    }

    /// <summary>
    /// Pressing on the bar's bare background (its frame line and the margins around the grid, the grip and the buttons)
    /// moves it as the grid's empty part does (0.16.1 WP1): while the bar cannot be resized by hand its edges have no
    /// resize border, and a press at them lands here or on what is there.
    /// </summary>
    private void BarFrame_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, BarFrame))
        {
            MoveByPress();
        }
    }

    private void MoveByPress()
    {
        _viewModel.IsGroupPopupOpen = false;
        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // Button released before the move started.
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.CloseToTray && _tray is not null)
        {
            Close(); // cancelled in OnClosing and turned into Hide()
        }
        else
        {
            ExitApplication();
        }
    }

    private void Options_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button)
        {
            return;
        }

        SendToMenuItem.IsChecked = SendToEntry.Exists;
        ReceiveFilesMenuItem.IsChecked = Inbox?.ReceiveSetting == true;
        ReceiveFilesMenuItem.IsEnabled = Inbox?.CanReceive == true;
        ReceiveFilesMenuItem.ToolTip = Inbox is { CanReceive: true } inbox ? string.Format(Strings.Menu_ReceiveFilesToolTip, inbox.ChosenFolder) : Strings.SendTo_NeedsFolder;
        ToolTipService.SetShowOnDisabled(ReceiveFilesMenuItem, true);
        PopulateWorkspaceEntries(menu);
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Top;
        menu.IsOpen = true;
    }

    /// <summary>The options menu's workspace entries (start, and remember window positions), under "Launch Multi Launch group".</summary>
    private void PopulateWorkspaceEntries(ContextMenu menu)
    {
        foreach (var stale in menu.Items.OfType<MenuItem>().Where(entry => Equals(entry.Tag, "workspace")).ToList())
        {
            menu.Items.Remove(stale);
        }

        var index = menu.Items.IndexOf(MultiLaunchMenuItem) + 1;
        foreach (var workspace in _viewModel.WorkspaceNames)
        {
            var name = workspace;
            if (!Core.Launching.Workspaces.Same(name, Core.Launching.Workspaces.MultiLaunch))
            {
                var start = new MenuItem { Header = string.Format(Strings.Workspace_Start, name).Replace("_", "__", StringComparison.Ordinal), Tag = "workspace" };
                start.Click += (_, _) => _ = _viewModel.StartWorkspaceAsync(name);
                menu.Items.Insert(index++, start);
            }

            var capture = new MenuItem { Header = string.Format(Strings.Workspace_Capture, LauncherViewModel.WorkspaceLabel(name)).Replace("_", "__", StringComparison.Ordinal), Tag = "workspace" };
            capture.Click += (_, _) => _viewModel.CaptureWorkspace(name);
            menu.Items.Insert(index++, capture);
        }
    }

    /// <summary>Receiving files from the other PCs of the sync folder; set by the app once the service exists.</summary>
    public InboxService? Inbox { get; init; }

    private void ReceiveFiles_Click(object sender, RoutedEventArgs e)
    {
        if (Inbox is { CanReceive: true } inbox)
        {
            inbox.ReceiveSetting = !inbox.ReceiveSetting;
        }

        ReceiveFilesMenuItem.IsChecked = Inbox?.ReceiveSetting == true;
    }

    private void SendTo_Click(object sender, RoutedEventArgs e) => ToggleSendTo();

    /// <summary>Adds the bar to Explorer's <em>Send to</em> menu, or takes it out again.</summary>
    private void ToggleSendTo()
    {
        // A portable copy leaves nothing on the PC it visits (as with the Run entry): the entry would stay in that
        // user's Send to menu, pointing at a drive that is gone. Taking an old one out is always possible.
        if (!SendToEntry.Exists && DesktopIconGrid.Core.Storage.DataLocation.IsPortableCopy)
        {
            MessageBox.Show(this, Strings.Commands_SendToPortable, Strings.App_Name, MessageBoxButton.OK, MessageBoxImage.Information);
            SendToMenuItem.IsChecked = false;
            return;
        }

        try
        {
            SendToEntry.Set(!SendToEntry.Exists);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // IOException, UnauthorizedAccessException, COMException, and whatever else an HRESULT maps to
            // (ArgumentException, InvalidCastException, NotImplementedException…).
            AppLog.Default.Warning("Commands", $"The Send To entry could not be changed: {ex.Message}");
            MessageBox.Show(this, string.Format(Strings.Commands_SendToFailed, ex.Message), Strings.App_Name, MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        SendToMenuItem.IsChecked = SendToEntry.Exists;
    }

    private bool IsInsidePopup(DependencyObject source)
    {
        var child = GroupPopup.Child;
        return child is not null && (ReferenceEquals(child, source) || IsAncestor(child, source));
    }

    private static DependencyObject? ParentOf(DependencyObject element) =>
        element is Visual or Visual3D ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);

    private static bool IsAncestor(DependencyObject ancestor, DependencyObject element)
    {
        for (var current = ParentOf(element); current is not null; current = ParentOf(current))
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }
        }

        return false;
    }

    private static T? FindAncestor<T>(DependencyObject element)
        where T : DependencyObject
    {
        for (var current = element; current is not null; current = ParentOf(current))
        {
            if (current is T match)
            {
                return match;
            }
        }

        return null;
    }
}
