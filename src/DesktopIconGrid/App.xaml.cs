using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using DesktopIconGrid.Core.Commands;
using DesktopIconGrid.Core.Drives;
using DesktopIconGrid.Core.Launching;
using DesktopIconGrid.Core.SpecialIcons;
using DesktopIconGrid.Core;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Fonts;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Plugins;
using DesktopIconGrid.Core.Storage;
using DesktopIconGrid.Core.Sync;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;
using DesktopIconGrid.SpecialIcons;
using DesktopIconGrid.ViewModels;
using DesktopIconGrid.Views;
using Microsoft.Win32;

namespace DesktopIconGrid;

public partial class App : Application
{
    private const string InstanceMutexName = @"Local\DesktopIconGrid.SingleInstance";
    private const string ShowEventName = @"Local\DesktopIconGrid.Show";

    private static readonly HttpClient Http = CreateHttpClient();

    private Mutex? _instanceMutex;
    private EventWaitHandle? _showEvent;
    private CommandPipe? _commandPipe;
    private InboxService? _inbox;
    private NeighborService? _neighbors;
    private DirectService? _direct;
    private Transfers? _transfers;
    private RegisteredWaitHandle? _showWait;
    private ProcessTracker? _tracker;
    private SystemMonitor? _monitor;
    private SyncCoordinator? _sync;
    private PluginHosts? _plugins;
    private PluginExchange? _pluginExchange;
    private WindowSwitcher? _windows;
    private Func<bool>? _fluentDialogsSetting;

    /// <summary>The app-wide HTTP client (Google APIs, icon downloads). Per-request timeouts are applied by the callers.</summary>
    public static HttpClient SharedHttp => Http;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Views.TextSharpness.RegisterMenusAndTooltips(); // whole-pixel text in every menu and tooltip (0.15.0 WP9)
        Views.OpenToolTips.Register(); // so that the bar can close its tooltip when a dialog takes the focus (review 41 U3)
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            AppLog.Default.Error("App", "Unhandled exception (process is terminating)", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            AppLog.Default.Error("App", "Unobserved task exception", args.Exception);
            args.SetObserved();
        };

        try
        {
            var args = e.Args;
            var (commands, error) = BarCommands.Parse(args);
            if (error is not null)
            {
                // The parser's texts are in the language in force when it ran, so read once more in the bar's own.
                ApplySavedLanguage();
                Tell(string.Format(Strings.Commands_Invalid, BarCommands.Parse(args).Error ?? error));
                Shutdown(2);
                return;
            }

            Start(startHidden: args.Any(a => string.Equals(a, StartupRegistration.HiddenArgument, StringComparison.OrdinalIgnoreCase)), commands);
        }
        catch (Exception ex)
        {
            AppLog.Default.Error("App", "Startup failed", ex);
            MessageBox.Show(
                string.Format(Strings.App_StartFailed, ex.Message, Path.Combine(AppPaths.LogsDirectory, "app.log")),
                Strings.App_Name,
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    /// <summary>
    /// A start that ends without a bar says why: on the error stream (for a script that reads it), and in a message box
    /// only when someone can see one. A caller without a desktop (a service, a scheduled task that runs whether the user
    /// is logged on or not) would wait for ever on a box nobody can close; its exit code tells it (2 or 3).
    /// </summary>
    private static void Tell(string message)
    {
        try
        {
            Console.Error.WriteLine(message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            // No error stream: the box or the exit code says it.
        }

        if (Environment.UserInteractive)
        {
            MessageBox.Show(message, Strings.App_Name, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>
    /// The language chosen in Settings, for a message shown before the bar's settings are loaded (a start that only hands
    /// over commands never loads them). Read from the layout file as it is; anything wrong leaves Windows' language. A file
    /// over 8 MB is not read: it is no layout this app wrote, and the start must not stall on it.
    /// </summary>
    private static void ApplySavedLanguage(string? layoutFile = null)
    {
        try
        {
            var file = new FileInfo(layoutFile ?? LayoutStorage.GetDefaultFilePath());
            if (!file.Exists || file.Length > MaxLanguageReadBytes)
            {
                return;
            }

            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(file.FullName));
            if (document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                && document.RootElement.TryGetProperty("settings", out var settings)
                && settings.ValueKind == System.Text.Json.JsonValueKind.Object
                && settings.TryGetProperty("language", out var language)
                && language.ValueKind == System.Text.Json.JsonValueKind.String
                && AppLanguage.CultureFor(language.GetString()) is { } culture)
            {
                System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = culture;
                System.Globalization.CultureInfo.CurrentUICulture = culture;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            // No layout yet, or it cannot be read: Windows' display language. GetString throws InvalidOperationException for
            // a lone surrogate ("language": "\ud800"), review 27.
        }
    }

    private const long MaxLanguageReadBytes = 8L * 1024 * 1024;

    /// <param name="startHidden">From <c>--hidden</c> (the Run entry written by "start hidden"): create the bar but leave it in the tray.</param>
    /// <param name="commands">The command line's (<see cref="BarCommands"/>): carried out here once the bar is up, or handed to the bar that runs already.</param>
    private void Start(bool startHidden, IReadOnlyList<BarCommand> commands)
    {
        // Claim the instance before touching app.log, so a second copy neither shares the file nor rotates it.
        if (!ClaimSingleInstance(signalShow: commands.Count == 0))
        {
            var handedOver = commands.Count == 0 ? CommandPipe.SendResult.Sent : HandOver(commands);
            if (handedOver != CommandPipe.SendResult.Sent)
            {
                ApplySavedLanguage();
                Tell(handedOver switch
                {
                    CommandPipe.SendResult.Refused => Strings.Commands_Refused,
                    CommandPipe.SendResult.Busy => Strings.Commands_Busy,
                    _ => Strings.Commands_NotAnswered,
                });
            }

            // 3: the commands did not reach the bar, so a script can tell (2 is a command line that cannot be read).
            Shutdown(handedOver == CommandPipe.SendResult.Sent ? 0 : 3);
            return;
        }

        DataLocation.PublishProgramDrive();
        AppLog.Default.AttachFile(Path.Combine(AppPaths.LogsDirectory, "app.log"));
        AppLog.Default.Info("App", $"Desktop Icon Grid {Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)} starting");
        Elevation.NoteAtStart(AppLog.Default, Elevation.IsElevated); // what cannot work when run as administrator (0.17.0 WP2)
        if (DataLocation.IsPortable)
        {
            AppLog.Default.Info("App", $"Portable mode ({DataLocation.PortableMarker} found): data in {DataLocation.Directory}, %{DataLocation.AppDriveVariable}% = {Environment.GetEnvironmentVariable(DataLocation.AppDriveVariable)}");
        }
        else if (DataLocation.PortableFolderIsUnusable)
        {
            AppLog.Default.Warning("App", $"{DataLocation.PortableMarker} names \"{DataLocation.NamedFolder}\", which cannot be used; data in {DataLocation.Directory}");
        }

        if (DataLocation.KeptInProgramFolder)
        {
            AppLog.Default.Warning("App", $"{DataLocation.PortableMarker} names \"{DataLocation.NamedFolder}\", which has no bar, while the program's folder has one; data stays in {DataLocation.Directory}");
        }

        // The sync service sets ThisDevice.Id, which the load needs: a portable copy's repair of 0.8.0's paths gives this
        // PC its own location, and does nothing without the id (review 18 D1). An import of this PC's bar needs it too:
        // only this PC's own locations are written with %APPDRIVE% (review 33 R6).
        var syncService = CreateSyncService();
        BringThisPcBar();
        var storage = new LayoutStorage(LayoutStorage.GetDefaultFilePath());
        LoadResult? Load(Func<LoadResult> how) => AskBeforeTheBar(() => BusyWindow.Wait(Strings.App_Name, Strings.App_LayoutReading, how));
        var load = Load(storage.Load);
        while (load is { IsBusy: true })
        {
            AppLog.Default.Warning("App", $"{(load.IsOutOfReach ? "Out of reach" : "Another program holds")}: {load.BusyFile}: {load.Error}");
            var question = HeldStart.Busy(load);
            var answer = AskBeforeTheBar(() => ChoiceWindow.Ask(null, Strings.App_Name, question,
                [Strings.App_LayoutBusyAgain, Strings.App_LayoutBusyWithout, Strings.App_LayoutBusyClose], defaultButton: 0, cancelButton: 2));
            if (answer == 2)
            {
                AppLog.Default.Info("App", "Ended without a bar: a layout file could not be got at");
                Shutdown(1);
                return;
            }

            load = Load(answer == 1 ? storage.LoadAnyway : storage.Load); // without it: the file is left alone (review 85 L1)
        }

        if (load is null || Dispatcher.HasShutdownStarted)
        {
            return; // Windows is ending the session: no bar now, and what the load did stands as after any end (review 86 S13)
        }

        var model = LauncherModel.FromLayout(load.Layout);
        UiLanguage.Apply(model.Settings.Language);
        var isUnconfirmed = load.IsUnconfirmed;
        if (!isUnconfirmed)
        {
            BackgroundPictures.Prune(AppPaths.BackgroundsDirectory, model.Settings.BackgroundImage?.File); // pictures no setting names (0.15.0 WP5)
        }

        void ConfirmBar()
        {
            if (isUnconfirmed)
            {
                isUnconfirmed = false;
                storage.Confirm();
                _sync?.BarConfirmed();
                AppLog.Default.Info("App", "The bar was confirmed after a layout file that could not be read");
            }
        }

        AppLog.Default.Info("App", load.IsFirstRun
            ? "No layout file yet; starting with an empty bar"
            : $"Layout loaded: {model.Items.Count} top-level items, {model.TotalShortcutCount} shortcuts{(model.RepairCount > 0 ? $", {model.RepairCount} repaired" : string.Empty)}{(load.RecoveredFromBackup ? " (recovered from layout.json.bak)" : string.Empty)}");
        if (load.Error is not null)
        {
            AppLog.Default.Error("App", $"Layout file could not be read: {load.Error}");
        }

        if (load.SavedBeside is { } beside)
        {
            AppLog.Default.Warning("App", $"The bar is saved in {beside}; left as they are: {load.LeftAsTheyAre?.ReplaceLineEndings(", ")}");
        }

        if (isUnconfirmed)
        {
            AppLog.Default.Warning("App", $"The bar is held until it is confirmed: from {load.Shown?.ToString() ?? "no file"}; also in the history: {string.Join(", ", load.AlsoKept)}; put aside: {load.UnreadableKeptAt?.ReplaceLineEndings(", ")}");
        }

        foreach (var item in model.Items.Concat(model.Items.OfType<GroupItem>().SelectMany(group => group.Items)).OfType<UnknownItem>().Where(item => item.IsUnreadable))
        {
            AppLog.Default.Warning("App", $"The item \"{item.Name}\" ({item.Id}) could not be read from the layout file; it is kept there as it is, with a placeholder on the bar");
        }

        if (load.NewerVersion is { } newer)
        {
            AppLog.Default.Warning("App", $"The layout was written by a newer version (format {newer}); unknown items are kept as placeholders");
        }

        var icons = new ShellIconProvider();
        var dialogs = new DialogService(icons);
        _tracker = new ProcessTracker(Dispatcher, AppPaths.LogsDirectory);
        _monitor = new SystemMonitor(Dispatcher);
        Func<Window?> owner = () => Current?.MainWindow;
        var cacheDirectory = AppPaths.DriveCacheDirectory;
        var trust = new CommandTrust(Path.Combine(AppPaths.DataDirectory, CommandTrust.FileName)); // command tiles and health checks
        _inbox = new InboxService(syncService, dialogs.Show, Dispatcher);
        _neighbors = new NeighborService(syncService, Dispatcher); // 0.18.0 plan 42: each PC's card in the sync place
        _direct = new DirectService(syncService, _neighbors, Dispatcher); // 0.19.0 plan 44: the direct connection, off unless turned on
        _neighbors.UseDirect(_direct);
        _direct.Inbox = _inbox; // files that come directly are taken by the inbox's own rules (WP4)
        dialogs.Direct = _direct; // the Neighbors map's 檢查連線 and 立即重試 (0.19.0 plan 47)
        _inbox.NameOfPc = id => _neighbors.Cards.FirstOrDefault(card => string.Equals(card.Id, id, StringComparison.OrdinalIgnoreCase))?.Name;
        var pcSends = new PcSends(_direct.Files, _inbox, dialogs, Dispatcher); // a Computer icon's files (WP4), a Send to PC icon's while online (0.20.0 plan 45 WP2)

        // 0.20.0 plan 45 WP3: the small window of what goes or comes directly, both ways; this PC's setting.
        _transfers = new Transfers(Dispatcher)
        {
            Show = syncService.Settings.ShowTransfers,
            NameOfPc = id => FolderInbox.ShownName(_inbox.NameOfPc?.Invoke(id), id),
        };
        pcSends.Shown = _transfers;
        _direct.FilesMade += (_, files) => _transfers.Watch(files);
        dialogs.SyncClosed = () =>
        {
            _neighbors.Nudge();
            _direct.Nudge(); // the sync place may be another now
        };
        dialogs.Neighbors = _neighbors; // Settings' map (WP2)

        // This PC's name tile (0.19.0 plan 48): this PC's own name and id, its card's addresses while it shares one, how many
        // PCs are online while the direct connection works; a click opens Settings on the name once the bar is made.
        LauncherViewModel? bar = null;
        IReadOnlyList<string> pcAddresses = [];
        var pcNames = new PcNameHandler(
            () => new ThisPcFacts(
                syncService.Settings.DeviceName,
                syncService.Settings.DeviceId,
                syncService.Settings.ShareNeighbors ? pcAddresses : null,
                _neighbors.DirectIsOn ? _neighbors.Cards.Count(card => _neighbors.IsOnline(card.Id)) : null),
            () => bar?.OpenSettings(SettingsStart.PcName),
            name =>
            {
                try
                {
                    Clipboard.SetText(name);
                }
                catch (System.Runtime.InteropServices.ExternalException)
                {
                    // another program holds the clipboard: nothing is copied, as anywhere else in the program
                }
            });
        async void RefreshPcNames()
        {
            pcNames.Refresh(); // the name at once
            try
            {
                pcAddresses = (await _neighbors.ThisPcAsync()).Addresses; // the addresses on a worker, then the tooltip again
                pcNames.Refresh();
            }
            catch (Exception ex) when (ex is System.Net.NetworkInformation.NetworkInformationException or InvalidOperationException)
            {
                AppLog.Default.Debug("Neighbors", $"This PC's addresses could not be read for its name tile: {ex.Message}");
            }
        }

        // 0.20.0 plan 52: this PC's drive letters for folders and shares, its own list and its own memory of accounts.
        var drives = new DriveService(
            new DriveMappings(Path.Combine(AppPaths.DataDirectory, DriveMappings.FileName)),
            new DriveDesk(new WindowsDriveMaker()),
            new ProtectedAccountMemory(Path.Combine(AppPaths.DataDirectory, ProtectedAccountMemory.FileName), new DpapiSecretProtector(DpapiSecretProtector.Accounts)),
            dialogs.Show,
            Dispatcher);
        drives.Load();
        drives.ForAdministrators = new AdminDrives(drives, new AdminHelper(AppPaths.DataDirectory), Dispatcher); // plan 53: off until the user's word and Windows' question

        // 0.21.0 plan 56: every plugin's tile, which follows its plugin by itself.
        var pluginTiles = new PluginTileHandler(owner, Dispatcher) 
        {
            ShowLog = dialogs.ShowPluginLog,
            ShowPlugins = id => bar?.ShowPlugins?.Invoke(id),
            AskApproval = dialogs.ConfirmApproval,
            Notify = dialogs.Inform,
        };
        var specialIcons = new SpecialIconRegistry([
            new CpuUsageHandler(_monitor, owner),
            new DiskUsageHandler(_monitor, owner),
            new MemoryUsageHandler(_monitor, owner),
            new BatteryHandler(_monitor, owner),
            new NetworkHandler(_monitor, owner),
            new MicrophoneMuteHandler(_monitor, owner),
            new VolumeHandler(_monitor, owner),
            new DriveBucketHandler(syncService, dialogs, owner, icons, cacheDirectory, Dispatcher),
            new SoundReplayerHandler(owner, AppPaths.SoundsDirectory, Dispatcher),
            new SendToDeviceHandler(_inbox, dialogs, owner, Path.Combine(cacheDirectory, "pasted"), trust, _neighbors, () => syncService.Settings.DeviceId, pcSends), // direct while online (0.20.0 plan 45 WP2)
            new ClockTileHandler(dialogs.Show, owner, Dispatcher), // a timer's phases are notices that show the bar
            pcNames, // after the clock in the menu (0.19.0 plan 48)
            new CommandTileHandler(trust, owner, Dispatcher),
            new DriveMappingHandler(drives, () => dialogs.ShowDrives(drives)), // 0.20.0 plan 52
            new VoiceHandler(() => (MainWindow as MainWindow)?.ListenForVoice(), () => (MainWindow as MainWindow)?.VoiceLanguageInUse),
            new ComputerHandler(_neighbors, () => syncService.Settings.DeviceId, owner, pcSends, dialogs.ShowConnectionLog), // added from the Neighbors map only (0.18.0 plan 42 WP3)
        ])
        {
            ForPlugins = pluginTiles,
        };
        var launcher = new LaunchService(_tracker, dialogs);
        _windows = new WindowSwitcher();
        var viewModel = new LauncherViewModel(
            model,
            storage,
            icons,
            dialogs,
            launcher,
            _tracker,
            specialIcons,
            action => Dispatcher.BeginInvoke(DispatcherPriority.Background, action),
            _windows,
            trust: trust,
            workspacePositions: new WorkspacePositions(Path.Combine(AppPaths.DataDirectory, WorkspacePositions.FileName)));
        viewModel.IconScale = ScreenGeometry.HighestScale(); // before the first icons load, which wait for the dispatcher (0.15.0 WP8)
        bar = viewModel;

        // This PC's name tile follows a rename at once (Settings or the Sync window save the name), the cards (its own
        // addresses), the PCs online, and the bar's font (0.19.0 plan 48).
        syncService.SettingsSaved += (_, _) => Dispatcher.BeginInvoke(RefreshPcNames);
        _neighbors.CardsChanged += (_, _) => RefreshPcNames();
        _neighbors.OnlineChanged += (_, _) => pcNames.Refresh();
        viewModel.SettingsChanged += (_, _) => pcNames.Refresh();
        Dispatcher.BeginInvoke(DispatcherPriority.Background, RefreshPcNames);
        viewModel.UseLocalSettings(new LocalSettingsStore(Path.Combine(AppPaths.DataDirectory, LocalSettings.FileName))); // before the window registers hotkeys
        var usage = new UsageLog(Path.Combine(AppPaths.DataDirectory, UsageLog.FileName)); // this PC's own: never synced (0.12.0 WP4)
        usage.Load();
        viewModel.UseUsage(usage);
        var usageSaver = new UsageSaver(usage, viewModel.ShortcutIds, read => Dispatcher.InvokeAsync(read).Task);

        // Chinese in Taipei Sans TC Light where this PC has it (0.12.0 WP5), the font and the size chosen for the app's
        // text (0.13.0 WP4), the bar's and the dialogs' (0.14.0 WP2): now, and again after each Save.
        var chineseFonts = new ChineseFontService(Http);
        dialogs.ChineseFonts = chineseFonts;
        var toldMissingFont = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void ApplyFonts()
        {
            var settings = viewModel.Model.Settings;
            var file = chineseFonts.Find();
            var (bar, dialogs) = UiFontChain.Found(settings, UiFonts.IsInstalled, (family, use) =>
            {
                if (toldMissingFont.Add($"{use}|{family}")) // once per run, family and use
                {
                    var text = use == FontUse.Bar ? "the bar's text" : "dialog and menu text";
                    AppLog.Default.Info("Fonts", $"The font \"{family}\" chosen for {text} is not on this PC; Windows' own is used");
                }
            });
            UiFonts.Configure(ChineseFonts.UsesTaipei(settings.ChineseFont, CultureInfo.CurrentUICulture, file is not null) ? file : null, bar, dialogs, settings.DialogTextFactor);
        }

        ApplyFonts();
        viewModel.SettingsChanged += (_, _) => ApplyFonts();

        // An install from Settings applies at once, as the next start would, whatever Save or Cancel does then (0.12.1,
        // review 28 F4: Cancel kept the Windows font for the run, the next start took the font).
        chineseFonts.Installed += (_, _) => Dispatcher.BeginInvoke(ApplyFonts);

        // First paint; the bar window refines this once it has a handle (backdrop, High Contrast, settings changes).
        ThemeManager.Apply(ThemeManager.EffectivePalette(viewModel.Palette));
        _fluentDialogsSetting = () => viewModel.Model.Settings.FluentDialogs;
        DialogTheme.Configure(_fluentDialogsSetting());
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        SystemEvents.TimeChanged += OnTimeChanged;

        _sync = new SyncCoordinator(syncService, viewModel, dialogs.Confirm) { Notify = dialogs.Show, IsBarUnconfirmed = () => isUnconfirmed };
        _sync.ConfirmBar = () =>
        {
            if (isUnconfirmed)
            {
                ConfirmBar();
                viewModel.SaveNow(); // the answer counts once the bar is in its file, and it may not have been saved yet
            }
        };
        viewModel.LayoutReplaced += (_, _) => ConfirmBar(); // an earlier layout restored, or a copy loaded: the user's choice
        dialogs.SyncViewModelFactory = () => new SyncViewModel(_sync, dialogs);
        viewModel.FlushBeforeExit = () => Task.WhenAll(_sync.FlushPendingAsync(TimeSpan.FromSeconds(5)), usageSaver.FlushAsync());
        viewModel.FlushData = usageSaver.FlushAsync; // before the data is copied to a new folder (0.13.0 WP1)
        _neighbors.CardsChanged += (_, _) => viewModel.FollowNeighbors(_neighbors.Cards); // the Computer icons follow their PCs' cards (WP3)
        _neighbors.CardsChanged += (_, _) => viewModel.RefreshPcIcons(); // a Send to PC icon's line needs its PC's card (0.20.0 plan 45 WP2)
        pcSends.Changed += (_, _) => viewModel.RefreshPcIcons(); // "sending … 42 %" in the tooltip (0.19.0 plan 44 WP4)
        _neighbors.OnlineChanged += (_, _) => viewModel.RefreshPcIcons(); // the dot and the tooltip's line (WP6)
        drives.Changed += (_, _) => viewModel.RefreshDriveIcons();
        viewModel.MappedDrive = letter => drives.List.Find(letter); // a grey tile offers its drive (WP4)
        viewModel.ConnectDrive = mapping => drives.ConnectAsync(mapping, byUser: true); // the click on the tile's offer
        drives.RootChanged += (_, root) => viewModel.DriveChanged(root); // the grey tiles of the letter follow at once
        _ = Task.Run(() => DriveCache.Purge(cacheDirectory, TimeSpan.FromDays(1)));

        // A portable copy never adds a Run entry by itself on the PCs it visits: only when the option is turned on there.
        var startup = CreateStartupRegistration();
        void FollowStartList(LauncherSettings settings)
        {
            if (settings.IsStartupUnread)
            {
                // Two switches that could not be read say nothing: Windows' list stays as it is, and they say what it says.
                (settings.StartWithWindows, settings.StartHidden) = startup?.Registered ?? (false, false);
                settings.IsStartupUnread = false;
            }
        }

        FollowStartList(viewModel.Model.Settings);
        var applied = (viewModel.Model.Settings.StartWithWindows, viewModel.Model.Settings.StartHidden);
        ApplyStartupRegistration(startup, viewModel.Model.Settings, mayAdd: !DataLocation.IsPortableCopy);
        viewModel.SettingsChanged += (_, _) =>
        {
            var settings = viewModel.Model.Settings;
            FollowStartList(settings);
            if ((settings.StartWithWindows, settings.StartHidden) == applied)
            {
                return;
            }

            var justTicked = settings.StartWithWindows && !applied.StartWithWindows;
            applied = (settings.StartWithWindows, settings.StartHidden);
            var change = ApplyStartupRegistration(startup, settings, mayAdd: !DataLocation.IsPortableCopy);
            if (change == StartupChange.NotAdded)
            {
                if (dialogs.Confirm(Strings.Settings_StartWithWindows, string.Format(Strings.Startup_PortableQuestion, startup?.ExecutablePath)))
                {
                    change = ApplyStartupRegistration(startup, settings, mayAdd: true);
                }
                else if (justTicked)
                {
                    // No to what was just ticked: the option goes off again, instead of showing on while nothing starts.
                    // When it was on already (set on another PC, carried by the stick or a synced copy) and only Start
                    // hidden changed, it stays on: off here would take the entry away on that PC at its next start.
                    var off = settings.Clone();
                    off.StartWithWindows = false;
                    applied = (false, off.StartHidden);
                    viewModel.ApplySettings(off);
                }
            }

            if (change == StartupChange.LeftToAnotherCopy)
            {
                dialogs.Inform(Strings.Settings_StartWithWindows, string.Format(Strings.Startup_AnotherCopy, startup?.RegisteredExecutable));
            }
        };

        // Only an icon added or saved on this PC counts (its local mark); one that came with a synced bar does not.
        _inbox.HasSendIcon = () => viewModel.Model.SpecialIconsOf(SpecialIconKinds.SendToDevice).Any(icon => trust.IsApproved(FolderInbox.IconMark(icon.Id)));

        // 0.20.0 plan 51 WP1: a file refused because this PC does not receive is offered on the bar, and a click turns
        // receiving on; receiving turned on some other way takes the offer away. WP3: the card says whether this PC
        // receives, as the direct inbox's rule says (any thread may ask it), and is written again when that changes.
        var inbox = _inbox;
        _neighbors.Receives = () => ((Core.Sync.Direct.IDirectInbox)inbox).Receives;
        inbox.ReceiveOffered += sender => viewModel.OfferReceiving(sender, inbox.TurnReceivingOn);
        inbox.ReceivingChanged += (_, _) =>
        {
            if (inbox.IsReceiving)
            {
                viewModel.WithdrawReceiveOffer();
            }

            _neighbors.Nudge();
        };

        // 0.14.0 WP5, A3: Settings' Send to PC tab (this PC's name, receiving, the receive folder), and icons that follow a renamed PC.
        _inbox.HasSendTargets = viewModel.HasSendTargets;
        _inbox.FollowNames = viewModel.FollowDeviceNames;
        viewModel.ApplyThisPc = choice =>
        {
            _inbox.ApplyThisPc(choice);
            _neighbors.ShareSetting = choice.ShareNeighbors;
            _neighbors.Nudge(); // this PC's name may be new: its card says it
            _direct.Apply(choice.DirectConnect, choice.StunServer); // and a step: the share switch decides whether it works too
            if (syncService.Settings.ShowTransfers != choice.ShowTransfers)
            {
                syncService.Settings.ShowTransfers = choice.ShowTransfers;
                syncService.SaveSettings();
                AppLog.Default.Info("Direct", choice.ShowTransfers ? "The Transfers window shows again" : "The Transfers window is turned off");
            }

            _transfers.Show = choice.ShowTransfers;
        };
        dialogs.ThisPcNow = () => new ThisPcSettings(
            syncService.Settings.DeviceName,
            syncService.Settings.ReceiveFiles,
            syncService.Settings.ReceiveFolder,
            InboxService.DownloadsPath(),
            DataFolders.Current.Directory,
            syncService.UsesFolder ? syncService.Settings.SyncFolder : null,
            syncService.UsesFolder ? SyncSetup.Folder : syncService.IsGoogleConnected ? SyncSetup.Drive : SyncSetup.None,
            syncService.Settings.ShareNeighbors,
            syncService.Settings.DirectConnect,
            syncService.Settings.StunServer,
            syncService.Settings.ShowTransfers);
        var window = new MainWindow(viewModel) { Inbox = _inbox, OpenDrives = letter => dialogs.ShowDrives(drives, letter), OpenPluginLog = id =>
        {
            if (id is not null)
            {
                dialogs.ShowPluginLog(id);
            }
        } };
        window.DrivesSettled += (_, _) => _ = drives.RefreshAsync(); // one made or removed by other software
        MainWindow = window;
        SessionEnding += (_, _) => window.EndSession(); // sign-out or shutdown: what waits is written first (review 28 U1)
        window.TrayReady += (_, _) =>
        {
            dialogs.Notifier = window.TryNotify;
            if (DataLocation.PortableFolderIsUnusable)
            {
                dialogs.Notify(Strings.App_Name, string.Format(Strings.App_PortableReadOnly, DataLocation.NamedFolder, DataLocation.Directory)); // once, at start
            }
            else if (DataLocation.KeptInProgramFolder)
            {
                dialogs.Notify(Strings.App_Name, string.Format(Strings.App_PortableKeptInProgram, DataLocation.NamedFolder)); // review 33 R1, once
            }
        };
        if (startHidden)
        {
            // The handle is enough: SourceInitialized creates the tray icon and registers the hotkey, and the bar
            // appears on the first Show() from either of them.
            new WindowInteropHelper(window).EnsureHandle();
            AppLog.Default.Info("App", "Started hidden; the bar waits in the tray");
        }
        else
        {
            window.Show();
        }

        _networkChanged = () => Dispatcher.BeginInvoke(drives.NetworkChanged); // a drive that failed at start for want of it (review 72 F2)
        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
        System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, async () =>
        {
            await drives.StartAsync(); // after the bar shows
            await drives.ForAdministrators.BeginAsync(); // the same ones for programs run as administrator, when that is on
        });

        // 0.21.0 plan 56: the plugins whose tiles are on the bar, each in a process of its own, once the bar shows.
        _plugins = new PluginHosts(viewModel, syncService, trust, (title, text) => dialogs.Inform(title, text), Dispatcher, AppPaths.DataDirectory, PluginHosts.HostProgram(Environment.ProcessPath), Elevation.IsElevated()) { ShowNotice = dialogs.Show };
        pluginTiles.Use(_plugins);
        _plugins.OffersChanged += (_, _) =>
        {
            specialIcons.PluginKinds = [.. _plugins.Offers.Select(offer => new PluginKindHandler(pluginTiles, offer))];
            specialIcons.PluginsWaiting = _plugins.Waiting;
        };

        // Plugins between this PC and the others: the folders it searches, the sync place, and the direct connection.
        var pluginInbox = new PluginInbox(AppPaths.DataDirectory, new PluginArrivals(Path.Combine(AppPaths.DataDirectory, PluginArrivals.FileName)))
        {
            NameOfPc = id => FolderInbox.ShownName(_inbox.NameOfPc?.Invoke(id), id),
        };
        pluginInbox.Sweep(withParts: true); // before a connection is made
        _pluginExchange = new PluginExchange(_plugins, viewModel, syncService, pluginInbox, dialogs.Show, Dispatcher) { Peers = new DirectPluginPeers(_direct, _neighbors, pcSends) };
        _inbox.Plugins = pluginInbox;
        var pluginDesk = new PluginDesk(_plugins, viewModel, _pluginExchange);
        viewModel.ShowPlugins = id => dialogs.ShowPlugins(pluginDesk, id);
        window.OpenPlugins = file => dialogs.ShowPlugins(pluginDesk, null, file);
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            _plugins.Begin();
            _pluginExchange.Begin();
        });
        ListenForShowRequests(window);
        _inbox.Start();
        _neighbors.Start();
        _direct?.Start();
        _commandPipe = new CommandPipe(received => Dispatcher.Invoke(() => window.Take(received))); // the answer the sender gets
        _commandPipe.Start();
        if (commands.Count > 0)
        {
            Dispatcher.BeginInvoke(() => window.Run(commands), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }

        void TellPutAside(string files)
        {
            dialogs.Choose(Strings.App_LayoutPutAsideTitle, HeldStart.PutAside(files), [Strings.Common_OK], defaultButton: 0, cancelButton: 0);
            storage.Told();
        }

        storage.PutAsideLater = files => Dispatcher.BeginInvoke(() => TellPutAside(files), DispatcherPriority.ApplicationIdle); // not within the save that did it
        if (isUnconfirmed)
        {
            var answer = dialogs.Choose(Strings.App_LayoutStillHeldTitle, $"{HeldStart.Describe(load)}\n\n{Strings.App_LayoutHeldQuestion}", [Strings.Common_Yes, Strings.Common_No], defaultButton: 1, cancelButton: 1);
            storage.Told(); // of what was put aside until now; what the answer puts aside is told of on its own
            if (answer == 0)
            {
                ConfirmBar();
                viewModel.SaveNow(); // the repairs, and a bar that was saved beside its file (review 85 L4)
                _sync.ScheduleUpload(); // what was changed while it was held
            }
        }
        else if (load.UnreadableKeptAt is { } putAside)
        {
            TellPutAside(putAside); // the hold ended in the run before, and the program before this was said
        }

        if (!load.IsUnconfirmed && model.RepairCount > 0)
        {
            // Persist the repaired structure so the next start is clean.
            viewModel.SaveNow();
        }

        if (load.NewerVersion is not null)
        {
            dialogs.ShowInfo(Strings.App_LayoutNewerTitle, Strings.App_LayoutNewer);
        }

        _ = _sync.RunStartupCheckAsync();
        _ = viewModel.WarmCatalogIconsAsync();
    }

    /// <summary>
    /// Windows' time or time zone changed: .NET keeps the local zone it first read, so a clock tile on "this PC's time"
    /// would go on showing the old zone until a restart (review 24 C1).
    /// </summary>
    private static void OnTimeChanged(object? sender, EventArgs e) => TimeZoneInfo.ClearCachedData();

    private Action? _networkChanged;

    private void OnNetworkAddressChanged(object? sender, EventArgs e) => _networkChanged?.Invoke();

    private void OnNetworkAvailabilityChanged(object? sender, System.Net.NetworkInformation.NetworkAvailabilityEventArgs e) => _networkChanged?.Invoke();

    protected override void OnExit(ExitEventArgs e)
    {
        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        AppLog.Default.Info("App", "Exiting");
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        SystemEvents.TimeChanged -= OnTimeChanged;
        _commandPipe?.Dispose();
        _pluginExchange?.Dispose();
        _plugins?.Dispose();
        _inbox?.Dispose();
        _transfers?.Dispose();
        _direct?.Dispose(); // the connections close before the cards' service goes
        _neighbors?.Dispose();
        CommandTileRunner.StopAll(); // a command tile's run must not outlive the bar
        _showWait?.Unregister(null);
        _showEvent?.Dispose();
        _monitor?.Dispose();
        _windows?.Dispose();
        _tracker?.Dispose();
        _instanceMutex?.Dispose();
        if (RestartOnExit)
        {
            StartAgain();
        }

        base.OnExit(e);
    }

    /// <summary>
    /// Set before the bar exits to start the program again once it is gone (0.13.0 WP1): a new data folder takes effect, or
    /// this PC's bar is brought in. The new process starts after the single-instance mutex is let go, so it is the bar.
    /// </summary>
    internal static bool RestartOnExit { get; set; }

    private static void StartAgain()
    {
        try
        {
            var program = Environment.ProcessPath ?? throw new InvalidOperationException("The program's path is not known.");
            Core.Launching.ProcessLauncher.StartNow(new System.Diagnostics.ProcessStartInfo(program) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory })?.Dispose();
            AppLog.Default.Info("App", "Started again");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            AppLog.Default.Error("App", "Could not start again", ex);
        }
    }

    /// <summary>
    /// This PC's bar into a portable copy (0.13.0 WP1), before the bar is read: when Settings asked for it (its request file
    /// is in the data folder, and the bar that asked has exited, so nothing of it is written over the import), or, asked
    /// once here, when a portable copy starts with no bar of its own while this PC has one in <c>%LocalAppData%</c>.
    /// "Start empty" saves the empty bar, so the question does not come again.
    /// </summary>
    private void BringThisPcBar()
    {
        var data = DataLocation.Directory;
        var thisPc = DataLocation.ThisPcDirectory;
        var request = Path.Combine(data, DataImport.RequestFile);
        var asked = File.Exists(request);
        if (asked)
        {
            try
            {
                File.Delete(request);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Default.Warning("App", $"The import request could not be removed: {ex.Message}");
            }
        }
        else if (!DataImport.OffersThisPcBar(DataLocation.IsPortable, data, thisPc))
        {
            return;
        }

        if (!asked)
        {
            ApplySavedLanguage(Path.Combine(thisPc, LayoutStorage.FileName)); // the question in the language of the bar it offers
            var answer = AskBeforeTheBar(() => ChoiceWindow.Ask(
                null,
                Strings.Data_Title,
                string.Format(Strings.Data_StartQuestion, thisPc),
                [Strings.Data_Import, Strings.Data_StartEmpty],
                defaultButton: 1,
                cancelButton: 1));
            if (Dispatcher.HasShutdownStarted)
            {
                return; // Windows ended the session: that is no answer, and the question comes again (review 86 S13)
            }

            if (answer != 0)
            {
                AppLog.Default.Info("App", "This PC's bar was offered to the portable copy; it starts empty");
                try
                {
                    new LayoutStorage(LayoutStorage.GetDefaultFilePath()).Save(new LauncherLayout());
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    AppLog.Default.Warning("App", $"The empty bar could not be saved: {ex.Message}");
                }

                return;
            }
        }

        var drive = DataLocation.StorageDrive(DataLocation.ProgramDirectory, Environment.GetEnvironmentVariable("SystemDrive"));
        if (AskBeforeTheBar(() => BusyWindow.Wait(Strings.App_Name, Strings.Data_Bringing, () => DataImport.Run(thisPc, data, drive, DateTimeOffset.Now, ThisDevice.Id))) is not { } result)
        {
            return; // Windows ended the session
        }

        AppLog.Default.Info("App", $"This PC's bar brought from {thisPc}: {string.Join(", ", result.Copied)}{(result.KeptAside.Count > 0 ? $"; kept aside: {string.Join(", ", result.KeptAside)}" : string.Empty)}");
        if (result.Problem is not null)
        {
            AppLog.Default.Error("App", $"This PC's bar could not be brought in full: {result.Problem}");
            MessageBox.Show(string.Format(Strings.Data_CopyFailed, data, result.Problem), Strings.App_Name, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>
    /// A window before the bar's: with no main window yet, WPF takes the first one for it, and closing it would end the app
    /// (<see cref="ShutdownMode.OnMainWindowClose"/>).
    /// </summary>
    private T AskBeforeTheBar<T>(Func<T> ask)
    {
        if (Dispatcher.HasShutdownStarted)
        {
            return ask(); // the session ended during the window before; each one says so itself
        }

        var mode = ShutdownMode;
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            return ask();
        }
        finally
        {
            if (!Dispatcher.HasShutdownStarted)
            {
                MainWindow = null;
                ShutdownMode = mode; // not to be changed once the app ends
            }
        }
    }

    /// <summary>
    /// Takes the single-instance mutex and creates the show event; when another instance holds the mutex,
    /// signals that instance and returns false.
    /// </summary>
    /// <summary>
    /// Hands the command line to the running bar (<see cref="CommandPipe"/>), trying for a few seconds: that bar may
    /// still be starting. This start may hand it the foreground (<c>--show</c>, <c>--launch</c>).
    /// </summary>
    private static CommandPipe.SendResult HandOver(IReadOnlyList<BarCommand> commands)
    {
        NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY);
        var result = CommandPipe.SendResult.NoAnswer;
        for (var attempt = 0; attempt < 5 && result == CommandPipe.SendResult.NoAnswer; attempt++)
        {
            result = CommandPipe.Send(commands, TimeSpan.FromSeconds(2));
        }

        return result; // a refusal is not tried again: the other bar runs with other rights and will not change its mind
    }

    private bool ClaimSingleInstance(bool signalShow)
    {
        _instanceMutex = new Mutex(initiallyOwned: true, InstanceMutexName, out var createdNew);
        if (createdNew)
        {
            // Create the event right away: a second copy started during this one's startup must find it.
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            return true;
        }

        try
        {
            if (!signalShow)
            {
                throw new WaitHandleCannotBeOpenedException(); // the command line says what to do instead
            }

            using var show = EventWaitHandle.OpenExisting(ShowEventName);
            // This process is the one the user just started, so it may hand the foreground to the running instance.
            NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY);
            show.Set();
        }
        catch (Exception ex) when (ex is WaitHandleCannotBeOpenedException or UnauthorizedAccessException or IOException)
        {
            // The other instance is starting up or shutting down; nothing more to do.
        }

        _instanceMutex.Dispose();
        _instanceMutex = null;
        return false;
    }

    /// <summary>Waits (off the UI thread) for a second instance to ask for the bar, then shows it.</summary>
    private void ListenForShowRequests(MainWindow window)
    {
        if (_showEvent is null)
        {
            return;
        }

        _showWait = ThreadPool.RegisterWaitForSingleObject(
            _showEvent,
            (_, _) => Dispatcher.BeginInvoke(() =>
            {
                AppLog.Default.Info("App", "Show request received from another instance");
                window.ShowFromOtherInstance();
            }),
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);
    }

    /// <summary>Windows switched between light and dark mode: recolour the dialog brushes (the Fluent theme itself follows on its own).</summary>
    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General && _fluentDialogsSetting is { } setting)
        {
            Dispatcher.BeginInvoke(() => DialogTheme.Configure(setting()));
        }
    }

    /// <summary>The Run-key registration for this executable, or <see langword="null"/> when the executable path is unknown.</summary>
    private static StartupRegistration? CreateStartupRegistration()
    {
        var executable = Environment.ProcessPath;
        return string.IsNullOrEmpty(executable) ? null : new StartupRegistration(new RegistryRunKey(), executable, portable: DataLocation.IsPortableCopy);
    }

    /// <summary>
    /// Writes, repairs or removes this program's Run entry so it matches the settings (see <see cref="StartupRegistration.Apply"/>);
    /// registry trouble is logged, never fatal.
    /// </summary>
    private static StartupChange ApplyStartupRegistration(StartupRegistration? startup, LauncherSettings settings, bool mayAdd)
    {
        if (startup is null)
        {
            return StartupChange.None;
        }

        try
        {
            var change = startup.Apply(settings.StartWithWindows, settings.StartHidden, mayAdd);
            switch (change)
            {
                case StartupChange.Written:
                    AppLog.Default.Info("App", $"Registered to start with Windows{(settings.StartHidden ? " (hidden)" : string.Empty)}: {startup.ExecutablePath}");
                    break;
                case StartupChange.Removed:
                    AppLog.Default.Info("App", "No longer starts with Windows");
                    break;
                case StartupChange.LeftToAnotherCopy:
                    AppLog.Default.Info("App", $"Start with Windows is left to another copy: {startup.RegisteredExecutable}");
                    break;
            }

            return change;
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            AppLog.Default.Warning("App", $"The Run registry entry could not be updated: {ex.Message}");
            return StartupChange.None;
        }
    }

    private static SyncService CreateSyncService()
    {
        var machine = MachineIdentity.Key();
        var settingsStore = new SyncSettingsStore(SyncSettingsStore.GetDefaultFilePath(), new DpapiSecretProtector(), machine);
        var settings = settingsStore.Load();
        if (settings.AdoptMachine(machine) || !File.Exists(settingsStore.FilePath))
        {
            // The device id tells this PC's saves from other PCs' saves, so it must be the same at every start.
            try
            {
                settingsStore.Save(settings);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Default.Warning("Sync", $"The device id could not be saved yet: {ex.Message}");
            }
        }

        // Per-PC locations belong to this PC and user, not to the data folder (portable mode, copied data).
        ThisDevice.Id = machine ?? settings.DeviceId;
        ThisDevice.IsOfThisMachine = machine is not null; // otherwise the id is the data folder's: approvals last until the program ends
        if (machine is null)
        {
            AppLog.Default.Warning("App", "This PC's own id could not be read; commands and checks approved here stay approved only until the program ends");
        }
        var tokenStore = new DpapiTokenStore(DpapiTokenStore.FileForThisPc(Path.GetDirectoryName(settingsStore.FilePath)!, machine, DataLocation.IsPortable));
        var auth = new GoogleAuthorization(Http, tokenStore, () => settings.Credentials);
        var drive = new GoogleDriveClient(Http, auth);
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3);
        return new SyncService(auth, drive, settings, () => settingsStore.Save(settings), version, files: drive);
    }

    private static HttpClient CreateHttpClient()
    {
        // Uploads and downloads can legitimately take longer than any fixed limit; callers apply per-request timeouts.
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0";
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"DesktopIconGrid/{version}");
        return client;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLog.Default.Error("App", "Unhandled exception", e.Exception);
        MessageBox.Show(
            string.Format(Strings.App_UnexpectedError, e.Exception.Message, Path.Combine(AppPaths.LogsDirectory, "app.log")),
            Strings.App_UnexpectedErrorTitle,
            MessageBoxButton.OK,
            MessageBoxImage.Error);

        if (MainWindow is null)
        {
            // Nothing is on screen yet: a handled exception here would leave a window-less process behind.
            Shutdown(1);
            return;
        }

        e.Handled = true;
    }
}
