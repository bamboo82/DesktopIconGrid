using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Input;
using DesktopIconGrid.Core.SpecialIcons;
using DesktopIconGrid.Core.Sync;
using DesktopIconGrid.Infrastructure;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;

namespace DesktopIconGrid.ViewModels;

/// <summary>Backs the "Sync across PCs" dialog: where the copies are kept, the Google account, and the copies.</summary>
public sealed class SyncViewModel : ObservableObject
{
    public const string CloudConsoleUrl = "https://console.cloud.google.com/apis/credentials";

    private readonly SyncCoordinator _sync;
    private readonly IDialogService _dialogs;
    private CancellationTokenSource? _operation;
    private bool _isBusy;
    private string _statusText = string.Empty;
    private RemoteProfile? _selectedProfile;
    private string _newProfileName;
    private bool _isConnecting;
    private bool _connectFailed;
    private bool _hasBucketIcon;

    /// <summary>
    /// The folder last in use while this window is open: choosing Google Drive takes the folder out of the settings (that
    /// is the choice), and the picker opens there again when a folder is chosen once more (0.16.1 WP2).
    /// </summary>
    private string? _lastFolder;

    public SyncViewModel(SyncCoordinator sync, IDialogService dialogs)
    {
        _sync = sync;
        _dialogs = dialogs;
        _newProfileName = Settings.LinkedProfile ?? string.Empty;
        _hasBucketIcon = ReadBucketIcon();
        _lastFolder = Settings.SyncFolder;
        _sync.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is null or nameof(SyncCoordinator.Status))
            {
                OnPropertyChanged(nameof(BackgroundStatus));
                NotifyStatusLines();
            }
        };

        ConnectCommand = new RelayCommand(() => _ = ConnectAsync(), () => HasCredentials && !IsBusy && !IsGoogleConnected);
        CancelCommand = new RelayCommand(() => _operation?.Cancel(), () => IsBusy);
        DisconnectCommand = new RelayCommand(() => _ = DisconnectAsync(), () => IsGoogleConnected && !IsBusy);
        ChooseFolderCommand = new RelayCommand(() => _ = ChooseFolderAsync(), () => !IsBusy);
        UseGoogleCommand = new RelayCommand(() => _ = UseGoogleDriveAsync(), () => !IsBusy);
        RefreshCommand = new RelayCommand(() => _ = RefreshAsync(), () => IsConnected && !IsBusy);
        SaveAsCommand = new RelayCommand(() => _ = SaveAsAsync(), () => IsConnected && !IsBusy && !string.IsNullOrWhiteSpace(NewProfileName));
        OverwriteCommand = new RelayCommand(() => _ = OverwriteAsync(), () => IsConnected && !IsBusy && SelectedProfile is not null);
        LoadCommand = new RelayCommand(() => _ = LoadAsync(), () => IsConnected && !IsBusy && SelectedProfile is not null);
        DeleteCommand = new RelayCommand(() => _ = DeleteAsync(), () => IsConnected && !IsBusy && SelectedProfile is not null);
        UnlinkCommand = new RelayCommand(() => _ = UnlinkAsync(), () => !IsBusy && Settings.LinkedProfile is not null);
        OpenConsoleCommand = new RelayCommand(OpenCloudConsole);
    }

    private SyncService Service => _sync.Service;

    private SyncSettings Settings => Service.Settings;

    /// <summary>sync.json could not be read at start: these settings only stand in for it and are not saved (<see cref="SyncSettings.IsStandIn"/>).</summary>
    public bool SettingsNotRead => Settings.IsStandIn;

    // ----- credentials and device ---------------------------------------------------------------

    public string ClientId
    {
        get => Settings.ClientId ?? string.Empty;
        set
        {
            Settings.ClientId = value;
            SaveSettings();
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasCredentials));
            OnPropertyChanged(nameof(ShowCredentials));
        }
    }

    public string ClientSecret
    {
        get => Settings.ClientSecret ?? string.Empty;
        set
        {
            Settings.ClientSecret = value;
            SaveSettings();
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasCredentials));
            OnPropertyChanged(nameof(ShowCredentials));
        }
    }

    public string DeviceName
    {
        get => Settings.DeviceName;
        set
        {
            Settings.DeviceName = value;
            SaveSettings();
            OnPropertyChanged();
        }
    }

    public bool AutoUpload
    {
        get => Settings.AutoUpload;
        set
        {
            Settings.AutoUpload = value;
            SaveSettings();
            OnPropertyChanged();
            if (value)
            {
                _sync.ScheduleUpload();
            }
        }
    }

    /// <summary>The same tick as in the window 插件 (0.21.0 plan 56), which does what follows from it.</summary>
    public bool SharePlugins
    {
        get => Settings.SharePlugins;
        set
        {
            Settings.SharePlugins = value;
            SaveSettings();
            OnPropertyChanged();
        }
    }

    public bool CheckAtStartup
    {
        get => Settings.CheckAtStartup;
        set
        {
            Settings.CheckAtStartup = value;
            SaveSettings();
            OnPropertyChanged();
        }
    }

    public bool HasCredentials => Service.HasCredentials;

    /// <summary>Expand the credentials section until credentials are entered.</summary>
    public bool ShowCredentials => !HasCredentials;

    public string CredentialsHelp => Strings.Sync_ConsoleHelp;

    // ----- where the copies are kept ---------------------------------------------------------------

    public bool UsesFolder => Service.UsesFolder;

    public bool UsesGoogle => !UsesFolder;

    public string SyncFolder => Settings.SyncFolder ?? string.Empty;

    /// <summary>Picks the folder for the copies (a OneDrive, Dropbox or network folder) and keeps them there from now on.</summary>
    public ICommand ChooseFolderCommand { get; }

    public ICommand UseGoogleCommand { get; }

    /// <summary>Where the folder picker opens the first time: the OneDrive folder when there is one.</summary>
    public static string? SuggestedFolder()
    {
        var oneDrive = Environment.GetEnvironmentVariable("OneDrive");
        return !string.IsNullOrWhiteSpace(oneDrive) ? oneDrive : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    }

    /// <summary>The folder choice, and then the folder's copies listed (tests await it; the command does not).</summary>
    internal async Task ChooseFolderAsync()
    {
        var folder = _dialogs.PickFolder(Strings.Sync_PickFolderTitle, Settings.SyncFolder ?? _lastFolder ?? SuggestedFolder());
        if (folder is null || !ConfirmUnlink(folder))
        {
            NotifyStateChanged(); // the radio button goes back to what is in use
            return;
        }

        await RunAsync(WaitingStatus(), async ct =>
        {
            try
            {
                await Service.UseFolderAsync(folder, ct); // after an upload that is running; the folder is made on a worker
                _lastFolder = Settings.SyncFolder;
                StatusText = string.Format(Strings.Sync_UsingFolder, Settings.SyncFolder);
            }
            catch (ArgumentException ex)
            {
                StatusText = ex.Message;
            }
        });

        Profiles.Clear();
        NotifyStateChanged();
        if (IsConnected)
        {
            await RefreshAsync();
        }
    }

    internal async Task UseGoogleDriveAsync()
    {
        if (!UsesFolder || !ConfirmUnlink(newFolder: null))
        {
            NotifyStateChanged();
            return;
        }

        await RunAsync(WaitingStatus(), async ct =>
        {
            await Service.UseGoogleDriveAsync(ct);
            StatusText = Strings.Sync_UsingGoogle;
        });

        Profiles.Clear();
        NotifyStateChanged();
        if (IsConnected)
        {
            await RefreshAsync();
        }
    }

    /// <summary>A linked device is unlinked when the copies move: asks first. True to go ahead.</summary>
    private bool ConfirmUnlink(string? newFolder)
    {
        var sameFolder = newFolder is not null && UsesFolder
                         && string.Equals(System.IO.Path.GetFullPath(newFolder), Settings.SyncFolder, StringComparison.OrdinalIgnoreCase);
        return sameFolder
               || Settings.LinkedProfile is not { } linked
               || _dialogs.Confirm(Strings.Sync_SwitchStorageTitle, string.Format(Strings.Sync_SwitchUnlinks, linked));
    }

    // ----- connection -----------------------------------------------------------------------------

    /// <summary>The copies can be reached: a folder is chosen, or the Google account is connected.</summary>
    public bool IsConnected => Service.IsConnected;

    public bool IsGoogleConnected => Service.IsGoogleConnected;

    public bool IsGoogleNotConnected => !IsGoogleConnected;

    /// <summary>The Google account's state (for copies on Google Drive, and for buckets).</summary>
    public string ConnectionText => IsGoogleConnected
        ? string.Format(Strings.Sync_ConnectedAs, Settings.AccountEmail ?? Strings.Common_AGoogleAccount)
        : Strings.Sync_NotConnected;

    // ----- what the window shows of the account (0.16.1 WP2) -------------------------------------

    /// <summary>
    /// Where the Google account's part is: its group under the choice of place while Google Drive keeps the copies; with
    /// a folder, the window's last line while an account is connected, a sign-in is under way or a bucket icon is on the
    /// bar, and nowhere otherwise. Hidden or moved, nothing in it is forgotten.
    /// </summary>
    public SyncAccountPlace AccountPlace => PlaceOfAccount(UsesGoogle, IsGoogleConnected, IsConnecting, HasBucketIcon);

    /// <summary>The rule of <see cref="AccountPlace"/>.</summary>
    internal static SyncAccountPlace PlaceOfAccount(bool usesGoogle, bool connected, bool connecting, bool bucketIcon) =>
        usesGoogle ? SyncAccountPlace.Group
        : connected || connecting || bucketIcon ? SyncAccountPlace.Line
        : SyncAccountPlace.Hidden;

    public bool ShowsAccountGroup => AccountPlace == SyncAccountPlace.Group;

    public bool ShowsAccountLine => AccountPlace == SyncAccountPlace.Line;

    /// <summary>A Google Drive bucket icon is on the bar or in one of its groups; read again whenever the window's state is told.</summary>
    public bool HasBucketIcon => _hasBucketIcon;

    /// <summary>A sign-in started here is under way: the account's line is open while it runs.</summary>
    public bool IsConnecting
    {
        get => _isConnecting;
        private set
        {
            if (SetProperty(ref _isConnecting, value))
            {
                NotifyAccountPlace();
            }
        }
    }

    /// <summary>The last sign-in started here failed (the status line says why): the account's line opens to show it.</summary>
    public bool ConnectFailed
    {
        get => _connectFailed;
        private set => SetProperty(ref _connectFailed, value);
    }

    private bool ReadBucketIcon() => _sync.ExportLayout().HasSpecialIcon(SpecialIconKinds.GoogleDriveBucket);

    private void NotifyAccountPlace()
    {
        OnPropertyChanged(nameof(AccountPlace));
        OnPropertyChanged(nameof(ShowsAccountGroup));
        OnPropertyChanged(nameof(ShowsAccountLine));
    }

    public string LinkedText
    {
        get
        {
            if (Settings.LinkedProfile is null)
            {
                return Strings.Sync_NotLinked;
            }

            var synced = Settings.LastSyncedAt is { } t ? string.Format(Strings.Sync_LastSynced, SyncCoordinator.Describe(t)) : string.Empty;
            return string.Format(Strings.Sync_LinkedTo, Settings.LinkedProfile, synced);
        }
    }

    // ----- copies ---------------------------------------------------------------------------------

    public ObservableCollection<RemoteProfile> Profiles { get; } = [];

    /// <summary>
    /// The copy in the list this device is linked to (0.17.0 WP4): its row says 已連結. Found by the rule the sync itself
    /// uses (<see cref="SyncService.LinkedCopy(IEnumerable{RemoteProfile}, string?, string?)"/>), so the tag and the
    /// uploads cannot disagree; none while this device is not linked or that copy is not in the list. Told again after
    /// every listing and every operation of the dialog.
    /// </summary>
    public RemoteProfile? LinkedCopy => Service.LinkedCopyAmong(Profiles);

    /// <summary>The row of <paramref name="row"/> is the linked copy's (<see cref="LinkedCopy"/>).</summary>
    internal static bool IsLinkedRow(RemoteProfile? row, RemoteProfile? linkedCopy) => row is not null && row == linkedCopy;

    /// <summary>
    /// A row's name for screen readers (0.17.0 WP4): the copy's name, with ", linked" on the linked copy's row. Before, a
    /// row read as the record itself, its file id included.
    /// </summary>
    internal static string RowName(RemoteProfile row, RemoteProfile? linkedCopy)
    {
        ArgumentNullException.ThrowIfNull(row);
        return IsLinkedRow(row, linkedCopy) ? string.Format(Strings.Sync_LinkedRowName, row.Name) : row.Name;
    }

    public RemoteProfile? SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (SetProperty(ref _selectedProfile, value))
            {
                if (value is not null)
                {
                    NewProfileName = value.Name;
                }

                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public string NewProfileName
    {
        get => _newProfileName;
        set
        {
            if (SetProperty(ref _newProfileName, value ?? string.Empty))
            {
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    // ----- state ----------------------------------------------------------------------------------

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(IsIdle));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public bool IsIdle => !IsBusy;

    public string StatusText
    {
        get => _statusText;
        private set
        {
            if (SetProperty(ref _statusText, value))
            {
                NotifyStatusLines();
            }
        }
    }

    public string BackgroundStatus => _sync.Status;

    /// <summary>The window's status line: <see cref="StatusText"/>, unless the background line already says it.</summary>
    public string ShownStatusText => StatusLines(StatusText, BackgroundStatus).Status;

    /// <summary>The window's background line: <see cref="BackgroundStatus"/>, unless the status line already says it.</summary>
    public string ShownBackgroundStatus => StatusLines(StatusText, BackgroundStatus).Background;

    /// <summary>
    /// The two lines under the window as shown: when one holds the other, only the fuller one, so a problem is said
    /// once ("…" and then "Startup check failed: …" with the same sentence; 0.12.2, review 29 N4).
    /// </summary>
    internal static (string Status, string Background) StatusLines(string status, string background)
    {
        status ??= string.Empty;
        background ??= string.Empty;
        if (status.Length > 0 && background.Contains(status, StringComparison.Ordinal))
        {
            return (string.Empty, background);
        }

        return background.Length > 0 && status.Contains(background, StringComparison.Ordinal) ? (status, string.Empty) : (status, background);
    }

    private void NotifyStatusLines()
    {
        OnPropertyChanged(nameof(ShownStatusText));
        OnPropertyChanged(nameof(ShownBackgroundStatus));
    }

    public ICommand ConnectCommand { get; }

    public ICommand CancelCommand { get; }

    public ICommand DisconnectCommand { get; }

    public ICommand RefreshCommand { get; }

    public ICommand SaveAsCommand { get; }

    public ICommand OverwriteCommand { get; }

    public ICommand LoadCommand { get; }

    public ICommand DeleteCommand { get; }

    public ICommand UnlinkCommand { get; }

    public ICommand OpenConsoleCommand { get; }

    public Task InitializeAsync() => IsConnected ? RefreshAsync() : Task.CompletedTask;

    /// <summary>Accepts the content of a client_secret JSON file downloaded from Google Cloud Console.</summary>
    public void ImportCredentials(string json)
    {
        if (OAuthClientCredentials.TryParseClientSecretJson(json, out var credentials))
        {
            Settings.ClientId = credentials.ClientId;
            Settings.ClientSecret = credentials.ClientSecret;
            SaveSettings();
            OnPropertyChanged(nameof(ClientId));
            OnPropertyChanged(nameof(ClientSecret));
            OnPropertyChanged(nameof(HasCredentials));
            OnPropertyChanged(nameof(ShowCredentials));
            StatusText = Strings.Sync_Imported;
            CommandManager.InvalidateRequerySuggested();
        }
        else
        {
            _dialogs.ShowError(Strings.Sync_ImportTitle, Strings.Sync_ImportInvalid);
        }
    }

    public void CancelPendingOperation() => _operation?.Cancel();

    /// <summary>The sign-in, and then the copies listed (tests await it; the command does not).</summary>
    internal async Task ConnectAsync()
    {
        if (IsBusy)
        {
            return;
        }

        ConnectFailed = false;
        IsConnecting = true;
        var outcome = RunOutcome.Failed;
        try
        {
            outcome = await RunAsync(Strings.Common_FinishSignIn, async ct =>
            {
                var user = await Service.ConnectAsync(ct);
                StatusText = string.Format(Strings.Sync_ConnectedAsDot, user.EmailAddress ?? Strings.Common_AGoogleAccount);
                await RefreshProfilesAsync(ct);
            });
        }
        finally
        {
            IsConnecting = false;
            ConnectFailed = outcome == RunOutcome.Failed && !IsGoogleConnected; // cancelled is no failure; a list that failed after it is not one of the sign-in
        }
    }

    private Task DisconnectAsync()
    {
        if (!_dialogs.Confirm(Strings.Sync_Disconnect, Strings.Sync_DisconnectQuestion))
        {
            return Task.CompletedTask;
        }

        return RunAsync(Strings.Sync_Disconnecting, async ct =>
        {
            await Service.DisconnectAsync(ct);
            if (Service.IsConnected)
            {
                await RefreshProfilesAsync(ct); // the copies are in a folder: still there
            }
            else
            {
                Profiles.Clear();
                SelectedProfile = null;
            }

            StatusText = Strings.Sync_Disconnected;
        });
    }

    /// <summary>Lists the copies again (tests await it; the command does not).</summary>
    internal Task RefreshAsync() => RunAsync(Strings.Sync_LoadingCopies, async ct =>
    {
        await RefreshProfilesAsync(ct);
        StatusText = Profiles.Count switch
        {
            0 => Strings.Sync_NoCopies,
            1 => Strings.Sync_OneCopy,
            _ => string.Format(Strings.Sync_CopyCount, Profiles.Count),
        };
    });

    /// <summary>Saves the bar as the copy named in the box (tests await it; the command does not).</summary>
    internal Task SaveAsAsync()
    {
        string name;
        try
        {
            name = SyncService.NormalizeProfileName(NewProfileName);
        }
        catch (ArgumentException ex)
        {
            StatusText = ex.Message;
            return Task.CompletedTask;
        }

        var existing = Profiles.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null
            && !_dialogs.Confirm(Strings.Sync_ReplaceCopyTitle, string.Format(Strings.Sync_ReplaceExisting, existing.Name, existing.SavedBy ?? Strings.Common_AnotherDevice, SyncCoordinator.Describe(existing.SavedAt))))
        {
            return Task.CompletedTask;
        }

        return SaveToAsync(name, existing?.FileId);
    }

    /// <summary>Replaces the selected copy with the bar, after asking (tests await it; the command does not).</summary>
    internal Task OverwriteAsync()
    {
        if (SelectedProfile is not { } selected)
        {
            return Task.CompletedTask;
        }

        // A sync program's copy keeps its own name when it is replaced (writing the original's name into it would
        // make two files of one copy again), so this PC leaves the original for it: the question says so.
        var question = selected.IsConflictCopy
            ? string.Format(Strings.Sync_ReplaceConflictCopy, selected.Name, selected.NameInside)
            : string.Format(Strings.Sync_ReplaceSelected, selected.Name);
        if (!_dialogs.Confirm(Strings.Sync_ReplaceCopyTitle, question))
        {
            return Task.CompletedTask;
        }

        return SaveToAsync(selected.Name, selected.FileId);
    }

    private Task SaveToAsync(string name, string? fileId) => RunAsync(string.Format(Strings.Sync_Saving, name), async ct =>
    {
        var saved = await Service.SaveProfileAsync(name, _sync.ExportLayout(), fileId, ct);
        _sync.ConfirmBar();
        await _sync.SyncPictureAsync(); // its background picture beside it (0.15.0 WP5b); a failure there leaves the copy saved
        await RefreshProfilesAsync(ct);
        SelectedProfile = Profiles.FirstOrDefault(p => p.FileId == saved.FileId);
        StatusText = string.Format(Strings.Sync_SavedLinked, saved.Name);
    });

    /// <summary>Loads the selected copy, after asking (tests await it; the command does not).</summary>
    internal Task LoadAsync()
    {
        if (SelectedProfile is not { } selected)
        {
            return Task.CompletedTask;
        }

        if (!_dialogs.Confirm(
                Strings.Sync_LoadCopyTitle,
                string.Format(Strings.Sync_LoadQuestion, selected.Name, selected.SavedBy ?? Strings.Common_AnotherDevice, SyncCoordinator.Describe(selected.SavedAt))))
        {
            return Task.CompletedTask;
        }

        return RunAsync(string.Format(Strings.Viewer_Loading, selected.Name), async ct =>
        {
            await _sync.LoadAndApplyAsync(selected, ct);
            StatusText = selected.IsConflictCopy
                ? string.Format(Strings.Sync_LoadedConflictCopy, selected.Name, Settings.LinkedProfile)
                : string.Format(Strings.Sync_LoadedLinked, selected.Name);
        });
    }

    private Task DeleteAsync()
    {
        if (SelectedProfile is not { } selected)
        {
            return Task.CompletedTask;
        }

        if (!_dialogs.Confirm(Strings.Sync_DeleteCopyTitle, string.Format(Strings.Sync_DeleteQuestion, selected.Name)))
        {
            return Task.CompletedTask;
        }

        return RunAsync(string.Format(Strings.Sync_Deleting, selected.Name), async ct =>
        {
            await Service.DeleteProfileAsync(selected, ct);
            await RefreshProfilesAsync(ct);
            StatusText = string.Format(Strings.Sync_Deleted, selected.Name);
        });
    }

    /// <summary>Unlinks this device (tests await it; the command does not).</summary>
    internal Task UnlinkAsync() => RunAsync(WaitingStatus(), async ct =>
    {
        await Service.UnlinkAsync(ct); // after an upload that is running, which would link this device again
        StatusText = Strings.Sync_Unlinked;
    });

    /// <summary>What the dialog says while it waits for the sync service: an automatic upload may be running.</summary>
    private string WaitingStatus() => _sync.IsUploading ? Strings.Sync_WaitingForUpload : string.Empty;

    private static void OpenCloudConsole()
    {
        try
        {
            using var process = Core.Launching.ProcessLauncher.StartNow(new ProcessStartInfo(CloudConsoleUrl) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // No browser available; the URL is shown in the dialog text anyway.
        }
    }

    private async Task RefreshProfilesAsync(CancellationToken cancellationToken)
    {
        var profiles = await Service.ListProfilesAsync(cancellationToken);
        var selectedId = SelectedProfile?.FileId;
        Profiles.Clear();
        foreach (var profile in profiles)
        {
            Profiles.Add(profile);
        }

        OnPropertyChanged(nameof(LinkedCopy));
        SelectedProfile = Profiles.FirstOrDefault(p => p.FileId == selectedId) ?? LinkedCopy; // first the tagged one (0.17.0 WP4)
    }

    /// <summary>How an operation of the dialog ended.</summary>
    private enum RunOutcome
    {
        Done,
        Cancelled,
        Failed,
        NotRun,
    }

    private async Task<RunOutcome> RunAsync(string status, Func<CancellationToken, Task> action)
    {
        if (IsBusy)
        {
            return RunOutcome.NotRun;
        }

        _operation = new CancellationTokenSource();
        IsBusy = true;
        StatusText = status;
        var outcome = RunOutcome.Done;
        try
        {
            await action(_operation.Token);
        }
        catch (OperationCanceledException)
        {
            StatusText = Strings.Common_Cancelled;
            outcome = RunOutcome.Cancelled;
        }
        catch (Exception ex) when (SyncCoordinator.IsSyncError(ex))
        {
            StatusText = ex.Message;
            outcome = RunOutcome.Failed;
        }
        finally
        {
            _operation.Dispose();
            _operation = null;
            IsBusy = false;
            NotifyStateChanged();
        }

        return outcome;
    }

    private void NotifyStateChanged()
    {
        _hasBucketIcon = ReadBucketIcon(); // a copy loaded here may have brought one, or taken it
        OnPropertyChanged(nameof(HasBucketIcon));
        NotifyAccountPlace();
        OnPropertyChanged(nameof(UsesFolder));
        OnPropertyChanged(nameof(UsesGoogle));
        OnPropertyChanged(nameof(SyncFolder));
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(IsGoogleConnected));
        OnPropertyChanged(nameof(IsGoogleNotConnected));
        OnPropertyChanged(nameof(ConnectionText));
        OnPropertyChanged(nameof(LinkedText));
        OnPropertyChanged(nameof(LinkedCopy)); // a save, a load, an unlink or a change of place moves it
        OnPropertyChanged(nameof(HasCredentials));
        OnPropertyChanged(nameof(ShowCredentials));
        CommandManager.InvalidateRequerySuggested();
    }

    private void SaveSettings()
    {
        try
        {
            Service.SaveSettings();
        }
        catch (Exception ex) when (SyncCoordinator.IsSyncError(ex))
        {
            StatusText = string.Format(Strings.Sync_SaveFailed, ex.Message);
        }
    }
}
