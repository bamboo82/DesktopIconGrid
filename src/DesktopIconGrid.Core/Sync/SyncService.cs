using System.Globalization;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Resources;
using DesktopIconGrid.Core.Storage;

namespace DesktopIconGrid.Core.Sync;

public enum AutoUploadOutcome
{
    /// <summary>Not connected, not linked, or auto-upload is off.</summary>
    Skipped,

    Uploaded,

    /// <summary>Another device saved the linked copy after this device last synced; nothing was uploaded.</summary>
    Conflict,

    /// <summary>The linked copy could not be read (a sync program may be writing it); nothing was uploaded, try again later.</summary>
    Postponed,

    /// <summary>
    /// A copy was loaded, or this device was linked elsewhere or unlinked, while the upload waited its turn (see
    /// <see cref="SyncService.LinkGeneration"/>): the bar it carried is not the one for the copy now linked. Nothing was
    /// uploaded.
    /// </summary>
    LinkChanged,
}

/// <summary>A copy that cannot be read right now, which a save leaves alone (a sync program may be writing it).</summary>
public sealed class CopyBusyException(string message) : IOException(message);

public sealed record AutoUploadResult(AutoUploadOutcome Outcome, RemoteProfile? Remote = null)
{
    /// <summary>The copies a sync program kept of the linked copy (<see cref="RemoteProfile.IsConflictCopy"/>), to point out.</summary>
    public IReadOnlyList<RemoteProfile> ConflictCopies { get; init; } = [];
}

/// <summary>
/// The linked copy when another device saved it since this device last synced (<see langword="null"/> otherwise), and the
/// copies a sync program kept of it (<see cref="RemoteProfile.IsConflictCopy"/>).
/// </summary>
public sealed record LinkedCopyCheck(RemoteProfile? Newer, IReadOnlyList<RemoteProfile> ConflictCopies);

/// <summary>
/// Orchestrates the sync: listing the named settings copies, saving the current layout as a copy, loading one, and
/// keeping track of the copy this device is linked to. The copies live on Google Drive (after connecting an account)
/// or, when <see cref="SyncSettings.SyncFolder"/> is set, as files in that folder with no sign-in
/// (<see cref="FolderSyncClient"/>). The Google account also serves Google Drive Buckets, whichever is used for copies.
/// One operation on the copies or the link runs at a time, with the storage chosen at its start (see
/// <see cref="ExclusiveAsync{T}"/>).
/// </summary>
public sealed class SyncService
{
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromSeconds(2);

    private readonly GoogleAuthorization _auth;
    private readonly IDriveClient _drive;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _linkGeneration;
    private FolderSyncClient? _folder;
    private readonly Action _saveSettings;
    private readonly Func<DateTimeOffset> _clock;
    private readonly string? _appVersion;

    public SyncService(
        GoogleAuthorization auth,
        IDriveClient drive,
        SyncSettings settings,
        Action saveSettings,
        string? appVersion = null,
        Func<DateTimeOffset>? clock = null,
        IDriveFiles? files = null)
    {
        _auth = auth;
        _drive = drive;
        Settings = settings;
        _saveSettings = saveSettings;
        _appVersion = appVersion;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        Files = files ?? drive as IDriveFiles;
    }

    public SyncSettings Settings { get; }

    /// <summary>Browsing and transfers for arbitrary Drive files; <see langword="null"/> when the client cannot do that.</summary>
    public IDriveFiles? Files { get; }

    /// <summary>True when the stored sign-in covers the whole Drive (needed by Google Drive Buckets).</summary>
    public bool HasFullDriveAccess => _auth.HasScope(GoogleAuthorization.FullDriveScope);

    /// <summary>Signs in (again) with the full Drive scope unless it was already granted.</summary>
    public async Task EnsureFullDriveAccessAsync(CancellationToken cancellationToken)
    {
        if (HasFullDriveAccess)
        {
            return;
        }

        await _auth.AuthorizeAsync(cancellationToken, [GoogleAuthorization.FullDriveScope]).ConfigureAwait(false);
        var user = await _drive.GetUserAsync(cancellationToken).ConfigureAwait(false);
        Settings.AccountEmail = user.EmailAddress;
        SaveSettings();
        if (!HasFullDriveAccess)
        {
            AppLog.Default.Warning("Sync", "Full Google Drive access was not granted on the consent screen");
            throw new GoogleAuthException("Access to your whole Google Drive was not granted. Sign in again and tick the Drive permission.");
        }

        AppLog.Default.Info("Sync", $"Full Google Drive access granted for {user.EmailAddress ?? "the account"}");
    }

    public bool HasCredentials => Settings.Credentials.IsComplete;

    /// <summary>The copies are kept in <see cref="SyncSettings.SyncFolder"/> rather than on Google Drive.</summary>
    public bool UsesFolder => Settings.SyncFolder is not null;

    /// <summary>The copies can be reached: a folder is chosen, or the Google account is connected.</summary>
    public bool IsConnected => UsesFolder || IsGoogleConnected;

    /// <summary>A Google account is connected (for copies on Google Drive, and for buckets).</summary>
    public bool IsGoogleConnected => _auth.IsAuthorized;

    /// <summary>Where the copies are read and written: the chosen folder, or Google Drive.</summary>
    private IDriveClient Copies
    {
        get
        {
            if (Settings.SyncFolder is not { } folder)
            {
                return _drive;
            }

            if (_folder is null || !string.Equals(_folder.Folder, Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase))
            {
                _folder = new FolderSyncClient(folder);
            }

            return _folder;
        }
    }

    private Plugins.ISharedPlugins? _sharedPlugins;
    private string? _sharedPluginsAt;

    /// <summary>
    /// The plugins in the sync place in use, or <see langword="null"/> without one (0.21.0 plan 56). Not under the lock of the copies: a
    /// package's name is its content, so nothing can come of two at once, and an upload may take minutes the layout's must not wait for.
    /// </summary>
    public Plugins.ISharedPlugins? SharedPlugins
    {
        get
        {
            var at = Settings.SyncFolder is { } folder ? "folder:" + folder : IsGoogleConnected && Files is not null ? "drive:" + Settings.AccountEmail : null;
            if (at != _sharedPluginsAt)
            {
                _sharedPlugins = at is null ? null : Settings.SyncFolder is { } now ? new Plugins.FolderSharedPlugins(now) : new Plugins.DriveSharedPlugins(Files!, Settings.AccountEmail);
                _sharedPluginsAt = at;
            }

            return _sharedPlugins;
        }
    }

    private string StorageName => Settings.SyncFolder ?? "Google Drive";

    /// <summary>
    /// Changes whenever a copy is loaded (the linked one again included) and whenever this device is linked to another
    /// copy or unlinked; always inside the lock. An automatic upload passes the value it read when it took the bar, and
    /// writes nothing when the value moved while it waited: that bar was replaced by the load, or belongs to a copy
    /// this device has left.
    /// </summary>
    public int LinkGeneration => Volatile.Read(ref _linkGeneration);

    private void LinkChanged() => Interlocked.Increment(ref _linkGeneration);

    /// <summary>
    /// Runs <paramref name="operation"/> alone, on the storage in use when it starts. An upload that listed one folder so
    /// finishes there before the copies move elsewhere, instead of writing that folder's file name into the next one,
    /// and nothing links this device again to a copy it was unlinked from while the operation waited for the network.
    /// </summary>
    private async Task<T> ExclusiveAsync<T>(Func<IDriveClient, Task<T>> operation, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await operation(Copies).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private Task ExclusiveAsync(Func<IDriveClient, Task> operation, CancellationToken cancellationToken) =>
        ExclusiveAsync(async copies =>
        {
            await operation(copies).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    /// <summary>
    /// Keeps the copies in <paramref name="folder"/> from now on, creating it when needed, on a worker: a network share
    /// that is off can take a minute to answer. The device is unlinked: the copy it was linked to is elsewhere. The
    /// copies themselves are not moved. An operation that is running (an upload) finishes first.
    /// </summary>
    public async Task UseFolderAsync(string folder, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        var full = Path.GetFullPath(folder.Trim());
        await ExclusiveAsync(async _ =>
        {
            await Task.Run(() => Directory.CreateDirectory(full), cancellationToken).ConfigureAwait(false);
            if (string.Equals(Settings.SyncFolder, full, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            Settings.SyncFolder = full;
            ForgetLink();
            SaveSettings();
            AppLog.Default.Info("Sync", $"Settings copies are kept in the folder {full}");
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Keeps the copies on Google Drive again; the device is unlinked from the folder's copy. A running upload finishes first.</summary>
    public Task UseGoogleDriveAsync(CancellationToken cancellationToken = default) => ExclusiveAsync(_ =>
    {
        if (Settings.SyncFolder is not null)
        {
            Settings.SyncFolder = null;
            ForgetLink();
            SaveSettings();
            AppLog.Default.Info("Sync", "Settings copies are kept on Google Drive");
        }

        return Task.CompletedTask;
    }, cancellationToken);

    /// <summary>Connected and linked to a named copy.</summary>
    public bool IsLinked => IsConnected && !string.IsNullOrWhiteSpace(Settings.LinkedProfile);

    public async Task<DriveUser> ConnectAsync(CancellationToken cancellationToken)
    {
        await _auth.AuthorizeAsync(cancellationToken).ConfigureAwait(false);
        var user = await _drive.GetUserAsync(cancellationToken).ConfigureAwait(false);
        Settings.AccountEmail = user.EmailAddress;
        SaveSettings();
        AppLog.Default.Info("Sync", $"Connected to Google Drive as {user.EmailAddress ?? "an account"}");
        return user;
    }

    /// <summary>Signs out of Google. A link to a copy on Google Drive goes with it; one to a copy in a folder stays.</summary>
    public async Task DisconnectAsync(CancellationToken cancellationToken)
    {
        await _auth.RevokeAsync(cancellationToken).ConfigureAwait(false);
        await ExclusiveAsync(_ =>
        {
            Settings.AccountEmail = null;
            if (!UsesFolder)
            {
                ForgetLink();
            }

            SaveSettings();
            return Task.CompletedTask;
        }, cancellationToken).ConfigureAwait(false);
        AppLog.Default.Info("Sync", "Disconnected from Google Drive");
    }

    public Task<IReadOnlyList<RemoteProfile>> ListProfilesAsync(CancellationToken cancellationToken) =>
        ExclusiveAsync(copies => ListAsync(copies, cancellationToken), cancellationToken);

    private static async Task<IReadOnlyList<RemoteProfile>> ListAsync(IDriveClient copies, CancellationToken cancellationToken)
    {
        var files = await copies.ListFilesAsync(cancellationToken).ConfigureAwait(false);
        return files
            .Select(RemoteProfile.FromFile)
            .OfType<RemoteProfile>()
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>Saves the layout as the copy called <paramref name="name"/>, replacing an existing copy with that name, and links this device to it.</summary>
    public Task<RemoteProfile> SaveProfileAsync(string name, LauncherLayout layout, CancellationToken cancellationToken) =>
        SaveProfileAsync(name, layout, fileId: null, cancellationToken);

    /// <summary>
    /// Saves the layout as the copy called <paramref name="name"/> and links this device to it. The copy that is
    /// replaced is <paramref name="fileId"/> when given, otherwise the linked copy when its name matches, otherwise
    /// the first copy with that name; duplicate names on Drive therefore never swap files.
    /// </summary>
    public async Task<RemoteProfile> SaveProfileAsync(string name, LauncherLayout layout, string? fileId, CancellationToken cancellationToken)
    {
        name = NormalizeProfileName(name);
        ArgumentNullException.ThrowIfNull(layout);
        return await ExclusiveAsync(copies => SaveAsync(copies, name, layout, fileId, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    private async Task<RemoteProfile> SaveAsync(IDriveClient copies, string name, LauncherLayout layout, string? fileId, CancellationToken cancellationToken)
    {
        var profiles = await ListAsync(copies, cancellationToken).ConfigureAwait(false);
        fileId ??= string.Equals(Settings.LinkedProfile, name, StringComparison.OrdinalIgnoreCase) ? Settings.LinkedFileId : null;
        // A file of the copy's own name that cannot be read now is taken for it ("Home: desk" in Home_ desk.json, listed
        // under its file name meanwhile): a numbered file written beside it would be a second "Home: desk".
        var ownFile = FileNames.Safe(name) + RemoteProfile.FileExtension;
        var existing = (fileId is null ? null : profiles.FirstOrDefault(p => string.Equals(p.FileId, fileId, StringComparison.Ordinal)))
                       ?? profiles.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                       ?? (copies is FolderSyncClient ? profiles.FirstOrDefault(p => p.Unreadable && string.Equals(p.FileId, ownFile, StringComparison.OrdinalIgnoreCase)) : null);
        if (existing is { Unreadable: true })
        {
            // A sync program may be writing it: what it holds is not known, and a write now may leave a conflict copy.
            throw new CopyBusyException(string.Format(CultureInfo.CurrentCulture, CoreStrings.Sync_CopyBusy, existing.Name));
        }

        // The caller's name, not the one the copy is listed under: a copy whose file name was taken by another file
        // (config (2).json) or could not be read just now (listed as its file name) keeps the name it has. Only the
        // spelling of the stored name is kept when the two differ in case alone.
        var now = _clock();
        // A readable original keeps the name this listing gives it: the caller's may come from a listing made while a sync
        // program wrote it ("Home_ desk" for "Home: desk"). Anything else gets the caller's.
        var savedName = existing is { IsConflictCopy: false, Unreadable: false } ? existing.Name : name;
        var profile = SyncProfile.FromLayout(savedName, layout, Settings.DeviceName, now, _appVersion, Settings.DeviceId);
        var file = await copies.UploadJsonAsync(
            profile.Name + RemoteProfile.FileExtension,
            profile.ToJson(),
            profile.ToAppProperties(),
            existing?.FileId,
            cancellationToken).ConfigureAwait(false);

        if (!string.Equals(Settings.LinkedProfile, profile.Name, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Settings.LinkedFileId, file.Id, StringComparison.Ordinal))
        {
            LinkChanged();
        }

        Settings.LinkedProfile = profile.Name;
        Settings.LinkedFileId = file.Id;
        Settings.LastSyncedAt = file.ModifiedTime ?? now; // Drive's clock (or the file's time in a folder), not this PC's
        Settings.LastRevision = profile.Revision;
        SaveSettings();
        AppLog.Default.Info("Sync", $"Saved settings copy \"{profile.Name}\" to {StorageName} ({layout.Items.Count} items, {(existing is null ? "new" : "replaced")})");

        return RemoteProfile.FromFile(file) ?? new RemoteProfile(profile.Name, file.Id, now, Settings.DeviceName, file.Size);
    }

    /// <summary>
    /// Downloads a copy and links this device to it. The caller applies the returned layout. A sync program's conflict
    /// copy (<see cref="RemoteProfile.IsConflictCopy"/>) is loaded, but the device stays linked to the copy it is a copy
    /// of, the one the other PCs upload to; with the conflict copy's revision remembered, the next upload asks before it
    /// replaces another PC's save there.
    /// </summary>
    public async Task<SyncProfile> LoadProfileAsync(RemoteProfile remote, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(remote);
        return await ExclusiveAsync(copies => LoadAsync(copies, remote, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    private async Task<SyncProfile> LoadAsync(IDriveClient copies, RemoteProfile remote, CancellationToken cancellationToken)
    {
        var json = await copies.DownloadTextAsync(remote.FileId, cancellationToken).ConfigureAwait(false);
        var profile = SyncProfile.FromJson(json);
        if (string.IsNullOrWhiteSpace(profile.Name))
        {
            profile.Name = remote.Name;
        }

        // Linked under the name the copy holds: the listing may be older than the file (made while a sync program wrote
        // it, and listed under its file name).
        var linkedName = profile.Name;
        var linkedFileId = remote.FileId;
        if (remote.IsConflictCopy)
        {
            var listing = await ListAsync(copies, cancellationToken).ConfigureAwait(false);
            var safe = FileNames.Safe(profile.Name.Trim());
            var ownFile = safe + RemoteProfile.FileExtension;

            // A file of the copy's own name that cannot be read now is taken for it, unless numbered ones are listed: one
            // of them may be this name's, and that one another name's ("Home? desk" next to "Home: desk").
            var numbered = listing.Any(p => FolderSyncClient.NumberAfter(Path.GetFileNameWithoutExtension(p.FileId), safe) >= 2); // as the listing numbers them
            var original = listing.FirstOrDefault(p => !p.IsConflictCopy && string.Equals(p.Name, profile.Name, StringComparison.OrdinalIgnoreCase))
                           ?? (copies is FolderSyncClient && !numbered
                               ? listing.FirstOrDefault(p => p.Unreadable && string.Equals(p.FileId, ownFile, StringComparison.OrdinalIgnoreCase))
                               : null);

            // None left: the next upload writes it again. Unless that file is taken by something else (another program's
            // config.json), for a name that needs no change: then this copy is the one there is.
            linkedFileId = original?.FileId
                ?? (copies is FolderSyncClient folder && string.Equals(FileNames.Safe(profile.Name.Trim()), profile.Name.Trim(), StringComparison.Ordinal)
                    && folder.FileNameIsTaken(profile.Name) ? remote.FileId : null);
        }

        // The link moves only once sync.json holds it: should the save fail, this PC stays linked as it was, with the bar
        // that goes with it, and an upload waiting for its turn goes to the copy it was meant for.
        var before = (Settings.LinkedProfile, Settings.LinkedFileId, Settings.LastSyncedAt, Settings.LastRevision);
        Settings.LinkedProfile = linkedName;
        Settings.LinkedFileId = linkedFileId;
        Settings.LastSyncedAt = remote.SavedAt ?? profile.SavedAt;
        Settings.LastRevision = profile.Revision ?? remote.Revision;
        try
        {
            SaveSettings();
        }
        catch
        {
            (Settings.LinkedProfile, Settings.LinkedFileId, Settings.LastSyncedAt, Settings.LastRevision) = before;
            throw;
        }

        LinkChanged(); // even for the linked copy again: an upload of the bar this replaces must not follow
        AppLog.Default.Info("Sync", $"Loaded settings copy \"{remote.Name}\" (saved by {profile.SavedBy} on {profile.SavedAt.LocalDateTime:g}, {profile.Layout.Items.Count} items)");
        return profile;
    }

    public async Task DeleteProfileAsync(RemoteProfile remote, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(remote);
        await ExclusiveAsync(async copies =>
        {
            await copies.DeleteAsync(remote.FileId, cancellationToken).ConfigureAwait(false);
            AppLog.Default.Info("Sync", $"Deleted settings copy \"{remote.Name}\" from {StorageName}");
            if (string.Equals(Settings.LinkedFileId, remote.FileId, StringComparison.Ordinal)
                || (Settings.LinkedFileId is null && string.Equals(Settings.LinkedProfile, remote.Name, StringComparison.OrdinalIgnoreCase)))
            {
                ForgetLink();
                SaveSettings();
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Unlinks this device from its copy, after an upload that is running.</summary>
    public Task UnlinkAsync(CancellationToken cancellationToken = default) => ExclusiveAsync(_ =>
    {
        ForgetLink();
        SaveSettings();
        return Task.CompletedTask;
    }, cancellationToken);

    private void ForgetLink()
    {
        LinkChanged();
        Settings.LinkedProfile = null;
        Settings.LinkedFileId = null;
        Settings.LastSyncedAt = null;
        Settings.LastRevision = null;
    }

    /// <summary>The Drive entry for the linked copy, or <see langword="null"/> when not linked or the copy was deleted.</summary>
    public async Task<RemoteProfile?> FindLinkedProfileAsync(CancellationToken cancellationToken) =>
        (await ExclusiveAsync(copies => FindLinkedAsync(copies, cancellationToken), cancellationToken).ConfigureAwait(false)).Linked;

    /// <summary>
    /// Which of <paramref name="copies"/> is the copy linked as <paramref name="linkedName"/>: the one whose file id is
    /// <paramref name="linkedFileId"/>, else the first that is not a sync program's conflict copy and has that name, in any
    /// case; none when no name is linked or no copy is it. One rule for the sync (uploads, the startup check) and for the
    /// dialog's list (its 已連結 tag, its first selection), so the two cannot disagree (0.17.0 WP4).
    /// </summary>
    public static RemoteProfile? LinkedCopy(IEnumerable<RemoteProfile> copies, string? linkedName, string? linkedFileId)
    {
        ArgumentNullException.ThrowIfNull(copies);
        if (string.IsNullOrWhiteSpace(linkedName))
        {
            return null;
        }

        RemoteProfile? byName = null;
        foreach (var copy in copies)
        {
            if (linkedFileId is not null && string.Equals(copy.FileId, linkedFileId, StringComparison.Ordinal))
            {
                return copy;
            }

            if (byName is null && !copy.IsConflictCopy && string.Equals(copy.Name, linkedName, StringComparison.OrdinalIgnoreCase))
            {
                byName = copy;
            }
        }

        return byName;
    }

    /// <summary>
    /// The copy among <paramref name="copies"/> this device is linked to, by
    /// <see cref="LinkedCopy(IEnumerable{RemoteProfile}, string?, string?)"/>; none while it is not linked.
    /// </summary>
    public RemoteProfile? LinkedCopyAmong(IEnumerable<RemoteProfile> copies) =>
        IsLinked ? LinkedCopy(copies, Settings.LinkedProfile, Settings.LinkedFileId) : null;

    /// <summary>The linked copy and the copies a sync program kept of it, read while the link cannot change.</summary>
    private async Task<(RemoteProfile? Linked, IReadOnlyList<RemoteProfile> ConflictCopies)> FindLinkedAsync(IDriveClient copies, CancellationToken cancellationToken)
    {
        if (!IsLinked)
        {
            return (null, []);
        }

        var profiles = await ListAsync(copies, cancellationToken).ConfigureAwait(false);
        var linked = LinkedCopy(profiles, Settings.LinkedProfile, Settings.LinkedFileId);
        var conflictCopies = profiles
            .Where(p => p.IsConflictCopy && p != linked && string.Equals(p.NameInside, Settings.LinkedProfile, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return (linked, conflictCopies);
    }

    /// <summary>The linked copy, when another device saved it after this device last synced (one that cannot be read is asked about later).</summary>
    public async Task<RemoteProfile?> CheckForNewerCopyAsync(CancellationToken cancellationToken) =>
        (await CheckLinkedCopyAsync(cancellationToken).ConfigureAwait(false)).Newer;

    /// <summary>What the startup check reports: the newer linked copy, if any, and the copies a sync program kept of it.</summary>
    public Task<LinkedCopyCheck> CheckLinkedCopyAsync(CancellationToken cancellationToken) => ExclusiveAsync(async copies =>
    {
        var (remote, conflictCopies) = await FindLinkedAsync(copies, cancellationToken).ConfigureAwait(false);
        return new LinkedCopyCheck(remote is { Unreadable: false } && IsNewerThanLocal(remote, Settings) ? remote : null, conflictCopies);
    }, cancellationToken);

    /// <summary>
    /// Uploads the layout, taken just now, to the linked copy unless another device saved a newer version in the
    /// meantime, in which case nothing is written and the conflict is reported.
    /// </summary>
    public Task<AutoUploadResult> AutoUploadAsync(LauncherLayout layout, CancellationToken cancellationToken) =>
        AutoUploadAsync(layout, LinkGeneration, cancellationToken);

    /// <summary>
    /// Uploads the layout to the linked copy unless another device saved a newer version in the meantime (nothing is
    /// written and the conflict is reported), or a copy was loaded or the link changed since the layout was taken at
    /// <paramref name="takenAt"/> (a <see cref="LinkGeneration"/>): then the layout is not the bar for the linked copy
    /// any more, and nothing is written either.
    /// </summary>
    public Task<AutoUploadResult> AutoUploadAsync(LauncherLayout layout, int takenAt, CancellationToken cancellationToken) => ExclusiveAsync(async copies =>
    {
        if (takenAt != LinkGeneration)
        {
            AppLog.Default.Info("Sync", "Auto-upload dropped: a copy was loaded, or the link changed, while it waited");
            return new AutoUploadResult(AutoUploadOutcome.LinkChanged);
        }

        if (!IsLinked || !Settings.AutoUpload)
        {
            return new AutoUploadResult(AutoUploadOutcome.Skipped);
        }

        var (remote, conflictCopies) = await FindLinkedAsync(copies, cancellationToken).ConfigureAwait(false);
        if (remote is { Unreadable: true })
        {
            AppLog.Default.Warning("Sync", $"Auto-upload postponed: \"{remote.Name}\" cannot be read right now");
            return new AutoUploadResult(AutoUploadOutcome.Postponed, remote) { ConflictCopies = conflictCopies };
        }

        if (remote is not null && IsNewerThanLocal(remote, Settings))
        {
            AppLog.Default.Warning("Sync", $"Auto-upload skipped: \"{remote.Name}\" was saved by {remote.SavedBy ?? "another device"} after this device last synced");
            return new AutoUploadResult(AutoUploadOutcome.Conflict, remote) { ConflictCopies = conflictCopies };
        }

        RemoteProfile saved;
        try
        {
            saved = await SaveAsync(copies, NormalizeProfileName(Settings.LinkedProfile!), layout, remote?.FileId ?? Settings.LinkedFileId, cancellationToken).ConfigureAwait(false);
        }
        catch (CopyBusyException)
        {
            // It could not be read any more by the time the save listed the folder: the same as above, try again later.
            AppLog.Default.Warning("Sync", $"Auto-upload postponed: \"{remote?.Name ?? Settings.LinkedProfile}\" cannot be read right now");
            return new AutoUploadResult(AutoUploadOutcome.Postponed, remote) { ConflictCopies = conflictCopies };
        }

        return new AutoUploadResult(AutoUploadOutcome.Uploaded, saved) { ConflictCopies = conflictCopies };
    }, cancellationToken);

    /// <summary>
    /// True when the copy was saved by a different device after this device's last sync. With revisions on both sides
    /// that means another revision than the one this device last wrote or read: in a folder, a sync program carries the
    /// writer's own file time, a write while offline moves this device's last sync forward before the sync program has
    /// caught up, and a clock can be wrong. On Google Drive a later time counts as well, since the time there is Drive's
    /// own: an update from 0.7.0 names only the properties it knows, and Drive keeps the others, so the copy still
    /// shows the revision of the save before it. Without revisions (copies or settings from before 0.8.0) the times
    /// decide, as before.
    /// </summary>
    public static bool IsNewerThanLocal(RemoteProfile remote, SyncSettings settings)
    {
        ArgumentNullException.ThrowIfNull(remote);
        ArgumentNullException.ThrowIfNull(settings);
        var sameDevice = remote.SavedById is not null
            ? string.Equals(remote.SavedById, settings.DeviceId, StringComparison.Ordinal)
            : string.Equals(remote.SavedBy, settings.DeviceName, StringComparison.OrdinalIgnoreCase);
        if (sameDevice)
        {
            return false;
        }

        var savedLater = remote.SavedAt is { } savedAt && (settings.LastSyncedAt is null || savedAt > settings.LastSyncedAt.Value + ClockTolerance);
        if (remote.Revision is { } revision && settings.LastRevision is { } last)
        {
            var onDrive = settings.SyncFolder is null;
            return !string.Equals(revision, last, StringComparison.Ordinal) || (onDrive && savedLater);
        }

        return savedLater;
    }

    public static string NormalizeProfileName(string name)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("Give the settings copy a name.", nameof(name));
        }

        if (trimmed.Length > 80)
        {
            throw new ArgumentException("The name is too long (80 characters at most).", nameof(name));
        }

        if (trimmed.IndexOfAny(['/', '\\']) >= 0 || trimmed.EndsWith(RemoteProfile.FileExtension, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The name cannot contain slashes or end with .json.", nameof(name));
        }

        return trimmed;
    }

    public void SaveSettings()
    {
        _saveSettings();
        SettingsSaved?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// The settings were written, this PC's name among them (from Settings or the Sync window): This PC's name tile follows a
    /// rename at once (0.19.0 plan 48). Raised on the thread that saved.
    /// </summary>
    public event EventHandler? SettingsSaved;

    /// <summary>
    /// After this PC uploaded a layout naming <paramref name="storedName"/> (0.15.0 WP5b): puts that picture from
    /// <paramref name="folder"/> beside the copies unless it is there, and when the picture this PC last synced was another,
    /// deletes that one from the sync place unless a copy this PC can see still names it (when unsure, it stays). Run after
    /// the layout's upload, on its own: a failure here is the caller's to log, the layout is up all the same, and the next
    /// upload tries again (<see cref="SyncSettings.LastSyncedPicture"/> moves only once all went well). True when a picture
    /// was uploaded.
    /// </summary>
    public Task<bool> SyncPictureAfterUploadAsync(string? storedName, string folder, CancellationToken cancellationToken) => ExclusiveAsync(async copies =>
    {
        if (copies is not ISyncPictures pictures)
        {
            return false;
        }

        storedName = BackgroundImage.IsStoredName(storedName) ? storedName : null;
        var uploaded = storedName is not null && await PictureSync.UploadIfMissingAsync(pictures, folder, storedName, cancellationToken).ConfigureAwait(false);
        var previous = Settings.LastSyncedPicture;
        if (previous is not null && !string.Equals(previous, storedName, StringComparison.OrdinalIgnoreCase))
        {
            var named = await PictureNamesInCopiesAsync(copies, cancellationToken).ConfigureAwait(false);
            await PictureSync.DeleteIfUnnamedAsync(pictures, previous, named, cancellationToken).ConfigureAwait(false);
        }

        if (!string.Equals(previous, storedName, StringComparison.OrdinalIgnoreCase))
        {
            Settings.LastSyncedPicture = storedName;
            SaveSettings();
        }

        return uploaded;
    }, cancellationToken);

    /// <summary>
    /// Down (0.15.0 WP5b): fetches the stored picture <paramref name="storedName"/> from beside the copies into
    /// <paramref name="folder"/>, through <see cref="PictureSync.FetchAsync"/>'s checks; <paramref name="decodes"/> is the
    /// caller's check that Windows decodes the bytes as the type their name says.
    /// </summary>
    public Task<PictureFetch> FetchPictureAsync(string storedName, string folder, Func<byte[], bool, bool> decodes, CancellationToken cancellationToken) =>
        ExclusiveAsync(
            copies => copies is ISyncPictures pictures
                ? PictureSync.FetchAsync(pictures, folder, storedName, decodes, cancellationToken)
                : Task.FromResult(PictureFetch.NotThere),
            cancellationToken);

    /// <summary>
    /// The pictures the profile copies in the sync place name, read from each copy; <see langword="null"/> when one cannot be
    /// read (it may name the picture), so that the tidy keeps it.
    /// </summary>
    private static async Task<IReadOnlyCollection<string>?> PictureNamesInCopiesAsync(IDriveClient copies, CancellationToken cancellationToken)
    {
        try
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in await copies.ListFilesAsync(cancellationToken).ConfigureAwait(false))
            {
                if (file.AppProperties.ContainsKey(FolderSyncClient.UnreadableProperty))
                {
                    AppLog.Default.Info("Sync", $"The copy {file.Name} cannot be read now: the old background picture stays in the sync place");
                    return null;
                }

                if (PictureSync.NamedIn(await copies.DownloadTextAsync(file.Id, cancellationToken).ConfigureAwait(false)) is { } name)
                {
                    names.Add(name);
                }
            }

            return names;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or DriveException or HttpRequestException)
        {
            AppLog.Default.Info("Sync", $"The copies could not all be read ({ex.Message}): the old background picture stays in the sync place");
            return null;
        }
    }
}
