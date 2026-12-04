using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Sync;

namespace DesktopIconGrid.Core.Tests.Sync;

/// <summary>
/// 0.17.0 WP4: which copy this device is linked to, one rule for the sync and for the dialog's 已連結 tag: the copy with
/// the linked file id, else the first that is not a sync program's conflict copy and has the linked name.
/// </summary>
public sealed class LinkedCopyTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("dig-linked-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static RemoteProfile Copy(string name, string fileId, string? nameInside = null) =>
        new(name, fileId, null, "PC-2", 10) { NameInside = nameInside };

    [Fact]
    public void The_copy_with_the_linked_file_id_is_the_one_whatever_its_name()
    {
        var home = Copy("Home", "h");
        var work = Copy("Work", "w");
        var renamed = Copy("Work (old)", "w2");

        Assert.Equal(work, SyncService.LinkedCopy([home, work, renamed], "Work", "w"));
        Assert.Equal(renamed, SyncService.LinkedCopy([home, work, renamed], "Work", "w2")); // the id wins over the name
    }

    [Fact]
    public void Without_an_id_or_with_one_no_copy_has_it_is_the_first_copy_of_the_linked_name_in_any_case()
    {
        var home = Copy("Home", "h");
        var work = Copy("Work", "w");

        Assert.Equal(work, SyncService.LinkedCopy([home, work], "work", linkedFileId: null));
        Assert.Equal(work, SyncService.LinkedCopy([home, work], "WORK", "deleted-since")); // the file was written again under another id
        Assert.Null(SyncService.LinkedCopy([home], "Work", "w")); // not in the list
    }

    [Fact]
    public void A_sync_programs_conflict_copy_is_never_taken_by_its_name()
    {
        // Work-LAPTOP.json says "Work" inside; Work.json that says "Home" inside is a copy of Home kept under Work's file name.
        var conflictCopy = Copy("Work-LAPTOP", "Work-LAPTOP.json", nameInside: "Work");
        var homeUnderWorksName = Copy("Work", "Work (2).json", nameInside: "Home");
        var work = Copy("Work", "Work.json", nameInside: "Work");
        Assert.True(conflictCopy.IsConflictCopy && homeUnderWorksName.IsConflictCopy && !work.IsConflictCopy);

        Assert.Equal(work, SyncService.LinkedCopy([conflictCopy, homeUnderWorksName, work], "Work", linkedFileId: null));
        Assert.Null(SyncService.LinkedCopy([conflictCopy, homeUnderWorksName], "Work", linkedFileId: null));
        Assert.Null(SyncService.LinkedCopy([conflictCopy], "Work-LAPTOP", linkedFileId: null));
    }

    [Fact]
    public void Of_two_copies_with_one_name_it_is_the_one_with_the_id()
    {
        var first = Copy("Work", "id1");
        var second = Copy("Work", "id2");

        Assert.Equal(second, SyncService.LinkedCopy([first, second], "Work", "id2"));
        Assert.Equal(first, SyncService.LinkedCopy([first, second], "Work", "id1"));
        Assert.Equal(first, SyncService.LinkedCopy([first, second], "Work", linkedFileId: null)); // without one, the first
    }

    [Fact]
    public void Nothing_is_linked_without_a_name()
    {
        var work = Copy("Work", "w");

        Assert.Null(SyncService.LinkedCopy([work], linkedName: null, "w"));
        Assert.Null(SyncService.LinkedCopy([work], " ", "w"));
        Assert.Null(SyncService.LinkedCopy([], "Work", "w"));
    }

    [Fact]
    public async Task The_service_finds_the_copy_the_list_tags_and_none_while_it_is_not_linked()
    {
        var settings = new SyncSettings { DeviceName = "PC-1", SyncFolder = _folder };
        var auth = new GoogleAuthorization(new HttpClient(), new InMemoryTokenStore(), () => new OAuthClientCredentials("id", "secret"));
        var service = new SyncService(auth, new NoDrive(), settings, () => { });
        var layout = new LauncherLayout { Items = [new ShortcutItem { Name = "Editor", Location = @"C:\ed.exe" }] };

        await service.SaveProfileAsync("Home", layout, CancellationToken.None);
        var work = await service.SaveProfileAsync("Work", layout, CancellationToken.None);
        File.Copy(Path.Combine(_folder, "Work.json"), Path.Combine(_folder, "Work-LAPTOP.json")); // a sync program's copy of it

        var copies = await service.ListProfilesAsync(CancellationToken.None);
        Assert.Equal(["Home", "Work", "Work-LAPTOP"], copies.Select(c => c.Name));
        Assert.Equal(work.FileId, service.LinkedCopyAmong(copies)?.FileId);
        Assert.Equal(await service.FindLinkedProfileAsync(CancellationToken.None), service.LinkedCopyAmong(copies));

        await service.UnlinkAsync();
        Assert.Null(service.LinkedCopyAmong(copies));
        Assert.Null(await service.FindLinkedProfileAsync(CancellationToken.None));
    }

    /// <summary>Google Drive is not used here: the copies are in a folder.</summary>
    private sealed class NoDrive : IDriveClient
    {
        public Task<DriveUser> GetUserAsync(CancellationToken cancellationToken) => throw new InvalidOperationException();

        public Task<IReadOnlyList<DriveFile>> ListFilesAsync(CancellationToken cancellationToken) => throw new InvalidOperationException();

        public Task<DriveFile> UploadJsonAsync(string fileName, string json, IReadOnlyDictionary<string, string> appProperties, string? existingFileId, CancellationToken cancellationToken) =>
            throw new InvalidOperationException();

        public Task<string> DownloadTextAsync(string fileId, CancellationToken cancellationToken) => throw new InvalidOperationException();

        public Task DeleteAsync(string fileId, CancellationToken cancellationToken) => throw new InvalidOperationException();
    }
}
