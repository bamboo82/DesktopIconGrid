using System.Windows;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Imports;
using DesktopIconGrid.Core.Launching;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Resources;
using DesktopIconGrid.ViewModels;
using DesktopIconGrid.Views;

namespace DesktopIconGrid.Services;

public sealed class DialogService(IIconProvider icons) : IDialogService, ILaunchPrompts
{
    /// <summary>How long *Add app…* waits for the Start menu's list (hundreds of entries, each asked for its target).</summary>
    private static readonly TimeSpan AddAppListTimeout = TimeSpan.FromSeconds(30);

    private AppLogWindow? _logWindow;

    /// <summary>Creates the view model for the sync dialog; set once sync is wired up.</summary>
    public Func<SyncViewModel>? SyncViewModelFactory { get; set; }

    /// <summary>Shows a notice without interrupting (the tray balloon); returns false when it cannot, so a message box is used instead.</summary>
    public Func<Notice, bool>? Notifier { get; set; }

    public void Notify(string title, string message) => Show(Notice.Warning(title, message));

    public void Inform(string title, string message) => Show(Notice.Information(title, message));

    public void Show(Notice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        var line = $"{notice.Title}: {notice.Message.ReplaceLineEndings(" ")}";
        if (notice.Kind == NoticeKind.Warning)
        {
            AppLog.Default.Warning("App", line);
        }
        else
        {
            AppLog.Default.Info("App", line);
        }

        if (Notifier is null || !Notifier(notice))
        {
            Show(notice.Message, notice.Title, MessageBoxButton.OK, notice.Kind == NoticeKind.Warning ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }
    }

    private DriveMappingWindow? _drivesWindow;

    /// <summary>
    /// The drive mapping window (0.20.0 plan 52 WP3), one at a time: asked for again it comes forward, with the entry of
    /// <paramref name="letter"/> chosen when one is given.
    /// </summary>
    public void ShowDrives(DriveService drives, string? letter = null)
    {
        if (_drivesWindow is not { IsLoaded: true })
        {
            _drivesWindow = new DriveMappingWindow(drives) { Owner = Application.Current?.MainWindow is { IsLoaded: true } main ? main : null };
            if (_drivesWindow.Owner is null)
            {
                _drivesWindow.WindowStartupLocation = WindowStartupLocation.CenterScreen; // the bar waits in the tray
            }

            _drivesWindow.Closed += (_, _) => _drivesWindow = null;
            _drivesWindow.Show();
        }

        if (letter is { Length: 1 })
        {
            _drivesWindow.Select(letter[0]);
        }

        _drivesWindow.Activate();
    }

    private PluginsWindow? _pluginsWindow;

    /// <summary>
    /// The window 插件 (0.21.0 plan 56), one at a time: asked for again it comes forward, at the plugin with <paramref name="id"/> when one
    /// is given. One that stood before a dialog opened over the bar is disabled with the bar, so it is opened anew beside the dialog.
    /// </summary>
    /// <param name="file">A package to choose instead, which a notice is about.</param>
    internal void ShowPlugins(PluginDesk desk, string? id, string? file = null)
    {
        if (_pluginsWindow is { IsLoaded: true, IsEnabledNow: false } standing)
        {
            if (standing.IsAsking)
            {
                standing.Activate();
                (standing.OwnedWindows.OfType<Window>().LastOrDefault(window => window.IsVisible) ?? standing).Activate(); // its own question is open over it
                return;
            }

            standing.Close();
        }

        if (_pluginsWindow is not { IsLoaded: true })
        {
            _pluginsWindow = new PluginsWindow(desk) { Owner = Application.Current?.MainWindow is { IsLoaded: true } main ? main : null, ShowLog = ShowPluginLog };
            if (_pluginsWindow.Owner is null)
            {
                _pluginsWindow.WindowStartupLocation = WindowStartupLocation.CenterScreen; // the bar waits in the tray
            }

            _pluginsWindow.Closed += (_, _) => _pluginsWindow = null;
            _pluginsWindow.Show();
        }

        if (id is not null && _pluginsWindow.ViewModel.IsIdle) // what it is doing is about the plugin that is chosen
        {
            _pluginsWindow.ViewModel.Select(id);
        }
        else if (file is not null && _pluginsWindow.ViewModel.IsIdle)
        {
            _pluginsWindow.ViewModel.SelectFile(file);
        }

        if (_pluginsWindow.WindowState == WindowState.Minimized)
        {
            _pluginsWindow.WindowState = WindowState.Normal;
        }

        _pluginsWindow.Activate();
    }

    public void ShowAppLog()
    {
        if (_logWindow is { IsLoaded: true })
        {
            _logWindow.Activate();
            return;
        }

        var dispatcher = Application.Current?.Dispatcher ?? System.Windows.Threading.Dispatcher.CurrentDispatcher;
        _logWindow = new AppLogWindow { DataContext = new AppLogViewModel(AppLog.Default, dispatcher), Owner = Application.Current?.MainWindow };
        _logWindow.Closed += (_, _) => _logWindow = null;
        _logWindow.Show();
    }

    /// <summary>
    /// 連線記錄… (0.19.0 plan 47 W2.1): the program's log on its <c>Direct</c> lines, following the newest, and on one PC's
    /// (its id's start) when <paramref name="peerId"/> is given. A log window that stood before a dialog opened over the
    /// bar is disabled with the bar until that dialog closes: it is opened anew, so it can be used beside the dialog.
    /// </summary>
    public void ShowConnectionLog(string? peerId)
    {
        if (_logWindow is { IsLoaded: true } standing && !standing.IsEnabledNow)
        {
            standing.Close();
        }

        ShowAppLog();
        if (_logWindow?.DataContext is AppLogViewModel log)
        {
            log.FilterTo("Direct", peerId is null ? null : DesktopIconGrid.Core.Sync.Direct.DirectStory.Short(peerId.ToLowerInvariant()));
        }
    }

    /// <summary>The program's log on one plugin's lines (0.21.0 plan 56).</summary>
    public void ShowPluginLog(string id)
    {
        ShowAppLog();
        (_logWindow?.DataContext as AppLogViewModel)?.FilterTo($"Plugin {id}", null);
    }

    /// <summary>The direct connection's actions for Settings' Neighbors map (0.19.0 plan 47); none in tests.</summary>
    public IDirectActions? Direct { get; set; }

    public void ShowSync() => ShowSync(Owner);

    private void ShowSync(Window? owner)
    {
        if (SyncViewModelFactory is null)
        {
            ShowInfo(Strings.Sync_Notification, Strings.Sync_NotAvailable);
            return;
        }

        var window = new SyncWindow { DataContext = SyncViewModelFactory(), Owner = owner };
        window.ShowDialog();
        SyncClosed?.Invoke(); // the place may have changed: the neighbours' cards follow it at once (0.18.0 plan 42 WP1)
    }

    /// <summary>After the Sync window closed, whatever was done in it.</summary>
    public Action? SyncClosed { get; set; }

    /// <summary>Taipei Sans TC Light on this PC, for the Settings row (0.12.0 WP5); none in tests.</summary>
    public IChineseFontInstall? ChineseFonts { get; set; }

    public bool ShowItemProperties(LauncherItem item, bool isNew, int iconSize)
    {
        var viewModel = new ItemPropertiesViewModel(item, isNew, icons, item is ShortcutItem ? BrowserCatalog.Choices() : null) { BarIconSize = iconSize };
        var window = new ItemPropertiesWindow { DataContext = viewModel, Owner = Owner };
        return window.ShowDialog() == true;
    }

    public SettingsResult? ShowSettings(LauncherSettings current, DesktopIconGrid.Core.Storage.LocalSettings local, LauncherViewModel? names = null, SettingsStart start = SettingsStart.Default)
    {
        var viewModel = new SettingsViewModel(current, local);
        viewModel.UseChineseFont(ChineseFonts);
        viewModel.UseDataFolders(DataFolders.Current);
        viewModel.UseThisPc(ThisPcNow?.Invoke());
        using var map = Neighbors is { } neighbors ? new NeighborMapViewModel(neighbors) : null; // unsubscribed when the dialog has closed
        if (map is not null && names is not null)
        {
            map.HasIcon = names.HasComputerIcon; // the map's menu adds a Computer icon to this bar at once (WP3)
            map.AddIcon = names.AddComputerIcon;
        }

        if (map is not null)
        {
            map.Direct = Direct; // 檢查連線, 立即重試, the offline word's tooltip (0.19.0 plan 47)
            map.OpenLog = ShowConnectionLog;
        }

        viewModel.UseNeighbors(map);
        var window = new SettingsWindow { DataContext = viewModel, Owner = Owner, Start = start };
        var shown = names?.LayoutGeneration;
        viewModel.OpenSync = () =>
        {
            ShowSync(window); // over the Settings window, which waits for it
            if (names is not null && names.LayoutGeneration != shown)
            {
                // A copy was loaded there: the window shows its settings now, never the ones it was opened with (plan 46 WP1).
                shown = names.LayoutGeneration;
                viewModel.ReplaceBar(names.Model.Settings);
            }

            return ThisPcNow?.Invoke();
        };
        if (names is not null)
        {
            viewModel.OpenPlugins = names.ShowPlugins is { } plugins ? () => plugins(null) : null;
            viewModel.OpenNames = () => ShowNameTable(names, window, startInAlsoSay: true); // over Settings, which waits (plan 41 WP6)
        }

        return window.ShowDialog() == true
            ? new SettingsResult(viewModel.ToSettings(), viewModel.ToLocalSettings(), viewModel.PlannedMove, viewModel.ImportThisPcRequested, viewModel.ToThisPc(), viewModel.Original)
            : null;
    }

    /// <summary>The other PCs' cards for Settings' Neighbors map (0.18.0 plan 42 WP2); none in tests.</summary>
    public INeighbors? Neighbors { get; set; }

    /// <summary>This PC's name, receiving and receive folder for Settings' Send to PC tab (0.14.0 WP5, A3); none in tests.</summary>
    public Func<ThisPcSettings>? ThisPcNow { get; set; }

    public void ShowNameTable(LauncherViewModel launcher) => ShowNameTable(launcher, Owner, startInAlsoSay: false);

    /// <summary>
    /// The names table over <paramref name="owner"/>; its Save applies at once, its Cancel changes nothing. From Settings ▸
    /// Voice (0.17.0 plan 41 WP6) it starts in the first row's Also say (voice) cell.
    /// </summary>
    private static void ShowNameTable(LauncherViewModel launcher, Window? owner, bool startInAlsoSay)
    {
        var viewModel = new NameTableViewModel(launcher);
        var window = new NameTableWindow { DataContext = viewModel, Owner = owner, StartInAlsoSay = startInAlsoSay };
        if (window.ShowDialog() == true)
        {
            viewModel.Apply();
        }
    }

    public void ShowLog(LogViewerViewModel viewModel)
    {
        var window = new LogViewerWindow { DataContext = viewModel, Owner = Application.Current?.MainWindow };
        window.Show();
        window.Activate();
    }

    public void ShowFolderStack(string name, string folder, bool newestFirst, Func<string, IReadOnlyList<string>, LaunchResult>? openWith = null) =>
        new StackWindow(name, folder, newestFirst, icons) { OpenWith = openWith }.ShowAtPointer();

    public bool ConfirmApproval(string title, string intro, string details, string approveText) =>
        new CommandApprovalWindow(title, intro, details, approveText) { Owner = Owner }.ShowDialog() == true;

    public bool ConfirmDefaultNo(string title, string message)
    {
        var owner = Owner;
        var result = owner is null
            ? MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
            : MessageBox.Show(owner, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        return result == MessageBoxResult.Yes;
    }

    public bool Confirm(string title, string message) =>
        Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    public void ShowError(string title, string message) =>
        Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error);

    public void ShowInfo(string title, string message) =>
        Show(message, title, MessageBoxButton.OK, MessageBoxImage.Information);

    public string? ClipboardText()
    {
        try
        {
            return Clipboard.ContainsText() ? Clipboard.GetText() : null;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return null; // another program holds the clipboard open
        }
    }

    public string? Ask(string title, string prompt) => InputWindow.Show(Owner, title, prompt);

    public string? AskText(string title, string prompt, string? initialValue) => InputWindow.Show(Owner, title, prompt, initialValue);

    public CaptionAnswer? EditCaption(string? caption, TextLook? look, TextLookDefaults defaults) => TextLookWindows.Caption(Owner, caption, look, defaults);

    public LookAnswer? EditTextLook(WidgetLookRequest request) => TextLookWindows.Widget(Owner, request);

    public IReadOnlyList<InstalledApp> ShowAddApp(IReadOnlySet<string> locationsOnBar)
    {
        var viewModel = new AddAppViewModel(locationsOnBar);
        var window = new AddAppWindow
        {
            DataContext = viewModel,
            Owner = Owner,
            Load = async () => await IconWorker.Shared.RunAsync(InstalledApps.Enumerate, AddAppListTimeout, "installed apps") ?? [],
            IconOf = location => IconWorker.Shared.RunAsync(() => icons.GetIcon(location, 32), IconWorker.LookupTimeout, location, IconWorker.IsOnSlowStorage(location)),
        };
        return window.ShowDialog() == true ? viewModel.Chosen : [];
    }

    public ImportRequest? ShowImport(IReadOnlyList<ShortcutItem> onBar, bool canGroup)
    {
        // A copy taken here, on the window's thread: the search reads it on the worker while sync may change the bar.
        var snapshot = onBar.Select(s => (ShortcutItem)s.Clone()).ToList();
        var viewModel = new ImportViewModel(new HashSet<string>(snapshot.Select(ImportPlan.KeyOf), StringComparer.OrdinalIgnoreCase), canGroup);
        var window = new ImportWindow
        {
            DataContext = viewModel,
            Owner = Owner,
            Load = async () =>
            {
                var found = await IconWorker.Shared.RunAsync(() => ImportDiscovery.FindAll(snapshot), AddAppListTimeout, "import sources");
                if (found is null)
                {
                    AppLog.Default.Warning("Import", $"The search for shortcuts and sessions was stopped after {AddAppListTimeout.TotalSeconds:0} s");
                }

                return found;
            },
            IconOf = location => IconWorker.Shared.RunAsync(() => icons.GetIcon(location, 32), IconWorker.LookupTimeout, location, IconWorker.IsOnSlowStorage(location)),
        };
        return window.ShowDialog() == true ? new ImportRequest(viewModel.Chosen, viewModel.GroupPerSource) : null;
    }

    public Core.Storage.LayoutHistoryEntry? ShowLayoutHistory(Func<IReadOnlyList<Core.Storage.LayoutHistoryEntry>> list)
    {
        var window = new LayoutHistoryWindow(() => IconWorker.Shared.RunAsync(list, AddAppListTimeout, "layout history")) { Owner = Owner };
        return window.ShowDialog() == true ? window.Chosen : null;
    }

    public RepairResult? ShowRepair(ShortcutItem shortcut)
    {
        ArgumentNullException.ThrowIfNull(shortcut);
        var location = shortcut.EffectiveLocation;
        var viewModel = new RepairViewModel(
            shortcut,
            cancellationToken => LocationRepair.Search(location, InstalledPrograms.Folders(), InstalledPrograms.RegisteredPath, cancellationToken),
            canBeOnlyThisPc: ThisDevice.Id is not null);
        var window = new RepairWindow { DataContext = viewModel, Owner = Owner };
        return window.ShowDialog() == true ? viewModel.Result : null;
    }

    public int Choose(string title, string message, IReadOnlyList<string> buttons, int defaultButton, int? cancelButton) =>
        ChoiceWindow.Ask(Owner, title, message, buttons, defaultButton, cancelButton);

    public string? PickFolder(string title, string? initialFolder)
    {
        // A network share that is off takes up to a minute to say so: such a folder is not looked at on the UI thread,
        // and the dialog is not left to open where it was last used either, which is that share when it was picked there.
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = title, Multiselect = false, InitialDirectory = LocalFolderToOpen(initialFolder) };

        var owner = Owner;
        var picked = owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
        return picked == true && !string.IsNullOrWhiteSpace(dialog.FolderName) ? dialog.FolderName : null;
    }

    /// <summary><paramref name="folder"/> when it is on a local drive and there; otherwise Documents, or the profile folder when Documents is on a share.</summary>
    internal static string LocalFolderToOpen(string? folder)
    {
        if (!string.IsNullOrWhiteSpace(folder) && !IconWorker.IsOnSlowStorage(folder) && System.IO.Directory.Exists(folder))
        {
            return folder;
        }

        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return documents.Length > 0 && !IconWorker.IsOnSlowStorage(documents) && System.IO.Directory.Exists(documents)
            ? documents
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    private static Window? Owner
    {
        get
        {
            var application = Application.Current;
            if (application is null)
            {
                return null;
            }

            var active = application.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w.IsVisible);
            var main = application.MainWindow;
            return active ?? (main is { IsVisible: true } ? main : null);
        }
    }

    private static MessageBoxResult Show(string message, string title, MessageBoxButton buttons, MessageBoxImage image)
    {
        var owner = Owner;
        return owner is null
            ? MessageBox.Show(message, title, buttons, image)
            : MessageBox.Show(owner, message, title, buttons, image);
    }
}
