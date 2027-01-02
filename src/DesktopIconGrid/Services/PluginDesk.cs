using System.IO;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Plugins;
using DesktopIconGrid.Core.Plugins.Hosting;
using DesktopIconGrid.Core.SpecialIcons;
using DesktopIconGrid.Core.Storage;
using DesktopIconGrid.Resources;
using DesktopIconGrid.ViewModels;

namespace DesktopIconGrid.Services;

/// <summary>What there is, as one look found it.</summary>
/// <param name="Broken">Installed, but neither the files nor the package say any more what they are.</param>
/// <param name="EmptyFolders">Build folders this PC has in its list, and in which no plugin lies now.</param>
/// <param name="Found">Files the user gave since the program started, read whole.</param>
/// <param name="Places">What lies in each installed plugin's place and in each build folder, by its path.</param>
public sealed record PluginLook(
    IReadOnlyList<KnownPlugin> Known, IReadOnlyList<InstalledPlugin> Broken, IReadOnlyList<BuildFolderPlugin> Folders, IReadOnlyList<string> EmptyFolders,
    IReadOnlyList<FoundPlugin> Found, IReadOnlyList<RefusedPluginFile> Refused, IReadOnlyDictionary<string, PluginPlaceDetails> Places);

/// <param name="Made">When the folder was made: an installed one's is when it was installed.</param>
public sealed record PluginPlaceDetails(IReadOnlyList<PluginFile> Files, DateTime? Made);

/// <summary>What a file of an update is to the version it takes the place of.</summary>
public enum PluginFileChange
{
    None,
    New,
    Changed,
    Gone,
}

public sealed record PluginFileLine(string Path, long Size, PluginFileChange Change);

/// <summary>Everything the approval window shows. What is approved is this and nothing read later.</summary>
/// <param name="From">The file or folder the user gave.</param>
/// <param name="Hash">The package's whole SHA-256; <see langword="null"/> for a build folder, whose files may change with each build.</param>
/// <param name="Before">The version that is approved now, and goes.</param>
public sealed record PluginToApprove(PluginManifest Manifest, string From, string? Hash, IReadOnlyList<PluginFileLine> Files, PluginVersion? Before)
{
    public bool IsFolder => Hash is null;

    /// <summary>A line about where it came from, for one nobody chose as a file here.</summary>
    public string? Note { get; init; }
}

public enum PluginDone
{
    Done,

    /// <summary>The user said no, and nothing is different from before.</summary>
    Cancelled,

    /// <summary>Approved, and only until the program ends (<see cref="PluginApproved.UntilExit"/>).</summary>
    UntilExit,

    /// <summary>This very package is installed and approved already.</summary>
    AlreadyHere,
    TooManyApprovals,
    TooManyFolders,

    /// <summary>A file of it is still in use.</summary>
    InUse,

    /// <summary>It was to be removed, but its approval could not be taken out of this PC's file, and would be back with the next start.</summary>
    StillApproved,

    /// <summary>It was to be installed, but an approval left from before could not be taken out of this PC's file: nobody would be asked at the next start.</summary>
    OldApprovalStays,

    /// <summary>It is removed, but not all of its data or its passwords.</summary>
    DataLeft,
    Refused,
    Failed,
}

/// <param name="Folder">Why a build folder is refused.</param>
/// <param name="Detail">Windows' words, or what the refusal is about.</param>
public sealed record PluginResult(PluginDone Done, PluginProblem? Problem = null, PluginFolderProblem? Folder = null, string? Detail = null, string? Id = null)
{
    public bool IsDone => Done is PluginDone.Done or PluginDone.UntilExit or PluginDone.DataLeft;
}

/// <summary>
/// What the window 插件 does, without the window (0.21.0 plan 56): looks, installs, approves, turns off, removes, exports. Called on the
/// bar's thread; files are read and written on others. The questions are asked on the bar's thread in between, by what the caller gives.
/// </summary>
internal sealed class PluginDesk(PluginHosts hosts, LauncherViewModel bar, PluginExchange? exchange = null)
{
    private readonly PluginScan _scan = new(hosts.Store.App);
    private readonly List<string> _files = [];

    /// <summary>An approval from before could not be taken out of this PC's file, so nothing may be put where it counts.</summary>
    private sealed class OldApprovalException(string name) : Exception(name);

    public PluginHosts Hosts => hosts;

    public LauncherViewModel Bar => bar;

    /// <summary>What other places have; tests of the rest have none.</summary>
    public PluginExchange? Exchange => exchange;

    /// <summary>As administrator the bar runs no plugin and installs none: what is approved then would be by a program with more rights than the user's.</summary>
    public bool CanInstall => !hosts.IsAdministrator;

    /// <summary>Takes files into the list of those that can be installed, until the program ends.</summary>
    public void AddFiles(IEnumerable<string> paths)
    {
        foreach (var path in paths.Where(path => !_files.Contains(path, StringComparer.OrdinalIgnoreCase)))
        {
            _files.Insert(0, path);
        }

        if (_files.Count > PluginScan.MaxPackages)
        {
            _files.RemoveRange(PluginScan.MaxPackages, _files.Count - PluginScan.MaxPackages);
        }
    }

    public void RemoveFile(string path) => _files.RemoveAll(file => file.Equals(path, StringComparison.OrdinalIgnoreCase));

    public async Task<PluginLook> LookAsync()
    {
        var folders = bar.Local.PluginBuildFolders ?? [];
        var rules = hosts.RulesNow();
        var reads = Task.WhenAll(_files.Select(path => _scan.ReadFileAsync(path)).ToList());
        var (known, broken, built, empty, places) = await Task.Run(() =>
        {
            var broken = new List<InstalledPlugin>();
            IReadOnlyList<KnownPlugin> known = [];
            try
            {
                known = PluginCatalog.Known(hosts.Store, hosts.Trust, broken);
            }
            catch (Exception ex)
            {
                AppLog.Default.Error("Plugins", "What is installed could not be read", ex);
            }

            var built = folders.Select(folder => (Folder: folder, Manifest: PluginBuildFolder.ManifestOf(folder))).ToList();
            var places = known.Select(plugin => plugin.Place.Folder).Concat(built.Where(entry => entry.Manifest is not null).Select(entry => entry.Folder)).Distinct(StringComparer.OrdinalIgnoreCase)
                .ToDictionary(folder => folder, folder => new PluginPlaceDetails(PluginStore.FilesIn(folder), MadeAt(folder)), StringComparer.OrdinalIgnoreCase);
            return (known, broken,
                built.Where(entry => entry.Manifest is not null).Select(entry => new BuildFolderPlugin(entry.Folder, entry.Manifest!, hosts.Trust.IsFolderApproved(entry.Folder, entry.Manifest!.Id, rules))).ToList(),
                built.Where(entry => entry.Manifest is null).Select(entry => entry.Folder).ToList(), places);
        });
        var files = await reads;
        return new PluginLook(known, broken, built, empty, [.. files.Select(file => file.Found).OfType<FoundPlugin>()], [.. files.Select(file => file.Refused).OfType<RefusedPluginFile>()], places);
    }

    /// <summary>
    /// Copies the package into the store, asks with what lies there, and with a yes puts it in the place of the version before. With a
    /// no the copy goes again, so that nothing waits that nobody wants.
    /// </summary>
    /// <param name="ask">Shows the approval window.</param>
    /// <param name="askOlder">Asked once more for a version lower than the approved one.</param>
    /// <param name="from">Where it is from, when <paramref name="path"/> is a copy made for this.</param>
    public async Task<PluginResult> InstallAsync(string path, Func<PluginToApprove, bool> ask, Func<PluginToApprove, bool> askOlder, string? from = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!CanInstall)
        {
            return new PluginResult(PluginDone.Cancelled);
        }

        InstalledPlugin? made = null; // the copy, as long as nothing says that it stays
        try
        {
            var (copied, others, broken, lines, manifest, wasHere) = await Task.Run(() => Copy(path));
            var id = copied.Plugin.Id;
            if (wasHere && hosts.Trust.ApprovalOf(copied.Approval.Hash) is not null)
            {
                hosts.Runner.Refresh(); // a changed file of it was put right
                return new PluginResult(PluginDone.AlreadyHere, Id: id);
            }

            var before = others.Where(plugin => plugin.IsApproved).MaxBy(plugin => plugin.Place.Version);
            made = wasHere && before is null ? null : copied.Plugin; // one that waits by itself stays; beside an approved one nobody would see it
            var question = new PluginToApprove(manifest, from ?? path, copied.Approval.Hash, lines, before?.Place.Version);
            if (!ask(question) || (before is not null && before.Place.Version > manifest.Version && !askOlder(question)))
            {
                return new PluginResult(PluginDone.Cancelled, Id: id);
            }

            PluginApproved approved;
            using (await hosts.Runner.HoldAsync(id)) // its host ends, and only the new one starts after this
            {
                approved = await Task.Run(() =>
                {
                    var result = hosts.Trust.Approve(copied.Approval);
                    if (result == PluginApproved.Full && before is not null && hosts.Trust.RemovePackage(before.Hash))
                    {
                        result = hosts.Trust.Approve(copied.Approval); // it takes that one's place
                    }

                    if (result == PluginApproved.Full)
                    {
                        return result;
                    }

                    made = null;
                    others.ForEach(other => hosts.Trust.RemovePackage(other.Hash));
                    foreach (var place in others.Select(other => other.Place).Concat(broken).Where(place => !hosts.Store.Remove(place)))
                    {
                        AppLog.Default.Warning("Plugins", $"{place.Folder} is no longer used and could not be removed");
                    }

                    return result;
                });
            }

            if (approved == PluginApproved.Full)
            {
                return new PluginResult(PluginDone.TooManyApprovals, Id: id);
            }

            RemoveFile(path);
            AppLog.Default.Info("Plugins", $"{id} {manifest.Version} is approved on this PC ({copied.Approval.Hash}), from {Mended(from ?? path)}");
            return new PluginResult(approved == PluginApproved.UntilExit ? PluginDone.UntilExit : PluginDone.Done, Id: id);
        }
        catch (OldApprovalException ex)
        {
            return new PluginResult(PluginDone.OldApprovalStays, Detail: ex.Message);
        }
        catch (Exception ex) when (ex is PluginException or IOException or UnauthorizedAccessException)
        {
            return Failed(from ?? path, ex);
        }
        finally
        {
            if (made is { } left)
            {
                await Task.Run(() => hosts.Store.Remove(left)); // whatever ended it before the approval
            }
        }
    }

    /// <summary>
    /// Installs one that was found, as <see cref="InstallAsync"/>, from a copy made now: what its name says must be in it, and what is asked
    /// about is what was copied, whatever the file becomes meanwhile.
    /// </summary>
    public async Task<PluginResult> InstallFoundAsync(FoundPlugin found, Func<PluginToApprove, bool> ask, Func<PluginToApprove, bool> askOlder)
    {
        ArgumentNullException.ThrowIfNull(found);
        if (!CanInstall)
        {
            return new PluginResult(PluginDone.Cancelled);
        }

        var temporary = Directory.CreateTempSubdirectory("dig-plugin-").FullName;
        try
        {
            var copy = Path.Combine(temporary, "package" + PluginPackage.Extension);
            if (found.Shared is { } shared)
            {
                await exchange!.FetchAsync(shared, copy);
            }
            else
            {
                await exchange!.CopyAsync(found.FilePath, copy);
            }

            var (manifest, hash) = await Task.Run(() =>
            {
                using var package = PluginPackage.Open(copy);
                return (package.Manifest, package.Hash);
            });
            if (!PluginPackage.IsNameOf(found.Shared?.Name ?? Path.GetFileName(found.FilePath), manifest, hash, found.Place.Kind == PluginPlaceKind.Sync))
            {
                await exchange!.FoundOutAsync(found, manifest, hash);
                throw new PluginException(PluginProblem.NameIsNotContent, hash);
            }

            var result = await InstallAsync(copy, ask, askOlder, found.FilePath);
            if ((result.IsDone || result.Done == PluginDone.AlreadyHere) && found.Place.Kind == PluginPlaceKind.Received)
            {
                await exchange!.RemoveReceivedAsync(found.FilePath);
            }

            return result;
        }
        catch (Exception ex) when (ex is PluginException or IOException or UnauthorizedAccessException or TimeoutException)
        {
            return Failed(found.FilePath, ex);
        }
        finally
        {
            await Task.Run(() => Delete(temporary));
        }
    }

    /// <summary>Adds a folder to those that are searched; false when there are as many as may be.</summary>
    public bool AddSearchedFolder(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        var before = bar.Local.PluginFolders ?? [];
        if (before.Contains(folder, StringComparer.OrdinalIgnoreCase))
        {
            return true;
        }

        if (before.Count >= PluginScan.MaxFolders)
        {
            return false;
        }

        Change(local => local.PluginFolders = [.. before, folder]);
        return true;
    }

    public void RemoveSearchedFolder(string folder) =>
        Change(local => local.PluginFolders = local.PluginFolders?.Where(other => !other.Equals(folder, StringComparison.OrdinalIgnoreCase)).ToList());

    /// <summary>傳送到電腦: the kept package, while it is still the approved one.</summary>
    /// <returns>Why it did not go, in words; <see langword="null"/> when it did.</returns>
    public async Task<string?> SendAsync(KnownPlugin plugin, PluginPeer peer)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        PluginPackage package;
        try
        {
            package = await Task.Run(() => PluginStore.OpenPackage(plugin.Place, plugin.Hash));
        }
        catch (PluginException ex)
        {
            AppLog.Default.Warning("Plugins", $"{plugin.Place.Id} is not sent: {ex.Message}");
            return Strings.Plugins_ProblemKeptChanged;
        }

        using (package) // held: nobody writes to it meanwhile
        {
            return await exchange!.Peers!.SendAsync(peer, plugin.Place.PackageFile, PluginPackage.SharedName(package.Manifest, package.Hash));
        }
    }

    /// <summary>Approves an installed package that waits, as <see cref="InstallAsync"/>: from a copy of the package kept beside it, which it puts there again.</summary>
    public async Task<PluginResult> ApproveInstalledAsync(KnownPlugin plugin, Func<PluginToApprove, bool> ask, Func<PluginToApprove, bool> askOlder)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        var temporary = Directory.CreateTempSubdirectory("dig-plugin-").FullName;
        try
        {
            var copy = Path.Combine(temporary, Path.GetFileName(plugin.Place.PackageFile));
            await Task.Run(() => _scan.CopyAsync(plugin.Place.PackageFile, copy));
            return await InstallAsync(copy, ask, askOlder, plugin.Place.PackageFile);
        }
        catch (Exception ex) when (ex is PluginException or IOException or UnauthorizedAccessException)
        {
            return Failed(plugin.Place.PackageFile, ex);
        }
        finally
        {
            await Task.Run(() => Delete(temporary));
        }
    }

    /// <summary>開發模式: approves a build folder, whatever is built into it from then on.</summary>
    public async Task<PluginResult> ApproveFolderAsync(string folder, Func<PluginToApprove, bool> ask)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        if (!CanInstall)
        {
            return new PluginResult(PluginDone.Cancelled);
        }

        try
        {
            var rules = hosts.RulesNow();
            var question = await Task.Run(() => LookAtFolder(folder, rules));
            var id = question.Manifest.Id;
            var before = bar.Local.PluginBuildFolders ?? [];
            var others = await Task.Run(() => before.Where(other => !other.Equals(question.From, StringComparison.OrdinalIgnoreCase) && PluginBuildFolder.ManifestOf(other)?.Id != id).ToList());
            if (others.Count >= PluginBuildFolder.MaxFolders)
            {
                return new PluginResult(PluginDone.TooManyFolders, Id: id);
            }

            if (!ask(question))
            {
                return new PluginResult(PluginDone.Cancelled, Id: id);
            }

            var approved = await Task.Run(() =>
            {
                var result = hosts.Trust.ApproveFolder(question.From, id, rules);
                if (result != PluginApproved.Full)
                {
                    before.Where(other => !others.Contains(other) && !other.Equals(question.From, StringComparison.OrdinalIgnoreCase)).ToList().ForEach(other => Disapprove(other)); // it leaves the list, and nothing would say that it may still run
                }

                return result;
            });
            if (approved == PluginApproved.Full)
            {
                return new PluginResult(PluginDone.TooManyApprovals, Id: id);
            }

            Change(local => local.PluginBuildFolders = [question.From, .. others]); // one folder for a plugin: the last one chosen
            AppLog.Default.Info("Plugins", $"{id} runs from {Mended(question.From)}, which is approved on this PC, after every build without a question");
            return new PluginResult(approved == PluginApproved.UntilExit ? PluginDone.UntilExit : PluginDone.Done, Id: id);
        }
        catch (Exception ex) when (ex is PluginException or IOException or UnauthorizedAccessException)
        {
            return Failed(folder, ex);
        }
    }

    public void SetEnabled(string id, bool isEnabled) => Change(local =>
    {
        var disabled = (local.DisabledPlugins ?? []).Where(other => other != id);
        local.DisabledPlugins = isEnabled ? [.. disabled] : [id, .. disabled];
    });

    public void SetPaused(bool isPaused) => Change(local => local.PluginsPaused = isPaused);

    /// <summary>
    /// Ends a plugin and removes it from this PC; its tiles stay on the bar. One that runs from a build folder leaves that folder as it is,
    /// and an installed one of the same id runs again.
    /// </summary>
    /// <param name="withData">Also what it keeps in the folder the bar gives it, and the passwords kept for it.</param>
    public async Task<PluginResult> RemoveAsync(string id, string? buildFolder, bool withData)
    {
        if (!PluginManifest.IsId(id))
        {
            throw new ArgumentException("no plugin id", nameof(id));
        }

        try
        {
            var isAllGone = true;
            using (await hosts.Runner.HoldAsync(id))
            {
                // The approval first: files without one do nothing, and an approval without its files would wait for the next of that name.
                if (buildFolder is not null)
                {
                    if (!await RemoveFolderAsync(buildFolder))
                    {
                        return new PluginResult(PluginDone.StillApproved, Id: id);
                    }

                    withData &= !await Task.Run(() => hosts.Store.List().Any(plugin => plugin.Id == id)); // the installed one's too
                }
                else if (await Task.Run(() => !hosts.Trust.RemovePlugin(id, hosts.TileTrust) ? PluginDone.StillApproved : hosts.Store.Remove(id) ? PluginDone.Done : PluginDone.InUse) is not PluginDone.Done and var problem)
                {
                    return new PluginResult(problem, Id: id);
                }
                else if (bar.Local.DisabledPlugins?.Contains(id) == true)
                {
                    SetEnabled(id, isEnabled: true); // one that is installed later begins anew
                }

                if (withData)
                {
                    isAllGone = await Task.Run(() => hosts.Secrets.ForgetPlugin(id) & Delete(Path.Combine(hosts.DataDirectory, PluginRunner.DataName, id)));
                }
            }

            AppLog.Default.Info("Plugins", $"{id} was removed{(buildFolder is null ? string.Empty : $" from {Mended(buildFolder)}")}{(withData ? ", with its data" : string.Empty)}");
            return new PluginResult(isAllGone ? PluginDone.Done : PluginDone.DataLeft, Id: id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Failed(id, ex);
        }
    }

    /// <summary>Takes a build folder's approval away, and it off this PC's list; false, and it stays there, when the approval could not be taken out of the file.</summary>
    public async Task<bool> RemoveFolderAsync(string folder)
    {
        if (!await Task.Run(() => Disapprove(folder)))
        {
            return false;
        }

        Change(local => local.PluginBuildFolders = local.PluginBuildFolders?.Where(other => !other.Equals(folder, StringComparison.OrdinalIgnoreCase)).ToList());
        return true;
    }

    private bool Disapprove(string folder)
    {
        try
        {
            return hosts.Trust.RemoveFolder(folder);
        }
        catch (PluginException)
        {
            return true; // it is no folder that could have been approved
        }
    }

    /// <summary>
    /// Writes a plugin's package for another PC: the kept one, or for a build folder one made now, which is the same to the byte for the
    /// same files.
    /// </summary>
    /// <param name="askWhere">Gets the name to propose and the SHA-256; <see langword="null"/> cancels.</param>
    public async Task<PluginResult> ExportAsync(KnownPlugin? installed, string? buildFolder, Func<string, string, string?> askWhere)
    {
        var temporary = Directory.CreateTempSubdirectory("dig-plugin-").FullName;
        var source = buildFolder ?? installed?.Place.PackageFile ?? throw new ArgumentException("neither installed nor built", nameof(installed));
        try
        {
            var copy = Path.Combine(temporary, "package");
            var (name, hash) = await Task.Run(() =>
            {
                if (buildFolder is not null)
                {
                    PluginPacker.Pack(buildFolder, copy);
                }
                else
                {
                    File.Copy(source, copy);
                }

                using var package = PluginPackage.Open(copy);
                return buildFolder is null && package.Hash != installed!.Hash
                    ? throw new PluginException(PluginProblem.KeptChanged, source)
                    : (PluginPackage.SharedName(package.Manifest, package.Hash), package.Hash);
            });
            if (askWhere(name, hash) is not { } target)
            {
                return new PluginResult(PluginDone.Cancelled);
            }

            await Task.Run(() => File.Copy(copy, target, overwrite: true));
            AppLog.Default.Info("Plugins", $"{Mended(source)} was exported to {Mended(target)} ({hash})");
            return new PluginResult(PluginDone.Done, Detail: hash);
        }
        catch (Exception ex) when (ex is PluginException or IOException or UnauthorizedAccessException)
        {
            return Failed(source, ex);
        }
        finally
        {
            await Task.Run(() => Delete(temporary));
        }
    }

    /// <summary>A change of this PC's own settings.</summary>
    public void Change(Action<LocalSettings> change)
    {
        var local = bar.Local.Clone();
        change(local);
        bar.ApplyLocalSettings(local);
    }

    private ((InstalledPlugin Plugin, PluginApproval Approval) Copied, List<KnownPlugin> Others, List<InstalledPlugin> Broken, List<PluginFileLine> Lines, PluginManifest Manifest, bool WasHere) Copy(string path)
    {
        using var package = PluginPackage.Open(path);
        var wasHere = hosts.Store.List().Any(place => place.Id == package.Manifest.Id && place.Version == package.Manifest.Version && package.Hash.StartsWith(place.HashStart, StringComparison.Ordinal));
        if (!wasHere)
        {
            // An approval that outlived its files: with it the copy would be approved, and could start, before anybody was asked.
            // Also with none in memory: one that a failed write left in the file is taken out now, or nothing is installed (review 93 X8).
            if (hosts.Trust.ApprovalOf(package.Hash) is not null)
            {
                AppLog.Default.Info("Plugins", $"{package.Manifest.Id} {package.Manifest.Version} was approved once and is no longer here: it is asked about anew");
            }

            if (!hosts.Trust.RemovePackage(package.Hash))
            {
                throw new OldApprovalException(package.Manifest.Name.For(System.Globalization.CultureInfo.CurrentUICulture));
            }
        }

        var copied = hosts.Store.Install(package);
        try
        {
            return LookAtCopy(package, copied, wasHere);
        }
        catch when (!wasHere)
        {
            hosts.Store.Remove(copied.Plugin);
            throw;
        }
    }

    private ((InstalledPlugin Plugin, PluginApproval Approval) Copied, List<KnownPlugin> Others, List<InstalledPlugin> Broken, List<PluginFileLine> Lines, PluginManifest Manifest, bool WasHere) LookAtCopy(
        PluginPackage package, (InstalledPlugin Plugin, PluginApproval Approval) copied, bool wasHere)
    {
        var broken = new List<InstalledPlugin>();
        var others = PluginCatalog.Known(hosts.Store, hosts.Trust, broken).Where(plugin => plugin.Place.Id == copied.Plugin.Id && plugin.Place.Folder != copied.Plugin.Folder).ToList();
        broken.RemoveAll(place => place.Id != copied.Plugin.Id || place.Folder == copied.Plugin.Folder);
        var before = others.Where(plugin => plugin.IsApproved).MaxBy(plugin => plugin.Place.Version);
        var files = before is null ? null : hosts.Trust.ApprovalOf(before.Hash)?.Files;
        var lines = package.Files.Select(file => new PluginFileLine(file.Path, file.Size,
            files is null ? PluginFileChange.None
            : !files.TryGetValue(file.Path, out var hash) ? PluginFileChange.New
            : hash.Equals(copied.Approval.Files[file.Path], StringComparison.OrdinalIgnoreCase) ? PluginFileChange.None : PluginFileChange.Changed));
        var gone = files?.Keys.Where(file => !copied.Approval.Files.ContainsKey(file)).Select(file => new PluginFileLine(file, 0, PluginFileChange.Gone)) ?? [];
        return (copied, others, broken, [.. lines.Concat(gone).OrderBy(line => line.Path, StringComparer.Ordinal)], package.Manifest, wasHere);
    }

    private PluginToApprove LookAtFolder(string folder, PluginFolderRules rules)
    {
        var (path, manifest, files) = PluginBuildFolder.Read(folder, rules, hosts.Store.App);
        return new PluginToApprove(manifest, path, null, [.. files.Select(file => new PluginFileLine(file.Path, file.Size, PluginFileChange.None))], null);
    }

    private static PluginResult Failed(string what, Exception ex)
    {
        AppLog.Default.Warning("Plugins", $"{Mended(what)}: {ex.Message}");
        return ex is PluginException refused ? new PluginResult(PluginDone.Refused, refused.Problem, refused.Folder, refused.Detail) : new PluginResult(PluginDone.Failed, Detail: ex.Message);
    }

    private static string Mended(string path) => ShowableText.Mend(path, "\uFFFD");

    private static DateTime? MadeAt(string folder)
    {
        try
        {
            return Directory.GetCreationTime(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Whether the folder is gone.</summary>
    private static bool Delete(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
            // there was none
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Default.Warning("Plugins", $"{folder} could not be deleted: {ex.Message}");
            return false;
        }

        return true;
    }
}
