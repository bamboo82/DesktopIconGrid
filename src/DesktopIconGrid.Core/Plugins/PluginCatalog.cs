namespace DesktopIconGrid.Core.Plugins;

/// <summary>How a plugin's host is, as the bar knows it.</summary>
public enum PluginRun
{
    /// <summary>Not started yet.</summary>
    None,

    Running,

    /// <summary>Ended by an error, and not started again by itself.</summary>
    Stopped,

    /// <summary>Its files are not the approved ones (<see cref="PluginStore.FirstChange"/>), so it was not started.</summary>
    Changed,
}

public enum PluginState
{
    /// <summary>Not approved on this PC.</summary>
    Waiting,
    Disabled,

    /// <summary>All plugins are paused, or the bar runs as administrator.</summary>
    Paused,
    Changed,
    Stopped,
    Starting,
    Running,
}

/// <param name="Hash">The whole SHA-256 of its package.</param>
public sealed record KnownPlugin(InstalledPlugin Place, PluginManifest Manifest, string Hash, bool IsApproved);

/// <summary>A plugin in a build folder (開發模式), and what <see cref="PluginTrust.IsFolderApproved"/> says of it now.</summary>
public sealed record BuildFolderPlugin(string Folder, PluginManifest Manifest, bool IsApproved);

/// <summary>What the bar knows and Core does not.</summary>
public sealed record PluginSituation(bool IsPaused, IReadOnlySet<string> Disabled, IReadOnlyDictionary<string, PluginRun> Runs);

/// <param name="Installed"><see langword="null"/> for one that is only in a build folder.</param>
/// <param name="BuildFolder">Where it runs from instead of its place, or <see langword="null"/>.</param>
/// <param name="Update">The newest later version that was found.</param>
public sealed record PluginEntry(PluginManifest Manifest, PluginState State, KnownPlugin? Installed, string? BuildFolder, FoundPlugin? Update);

/// <summary>What a found package is to what is installed under its id.</summary>
public enum PluginRelation
{
    New,
    Update,
    Older,

    /// <summary>The same version with another content: someone packed it again without a new number.</summary>
    SameVersion,

    /// <summary>The same version, and not read whole yet, so it may be the very one that is installed.</summary>
    NotKnownYet,
}

/// <param name="FromPc">The PC that sent it, when its arrival was noted.</param>
public sealed record AvailablePlugin(FoundPlugin Found, PluginRelation Relation, string? FromPc);

/// <summary>The two lists of the window 插件, made from what the store, the trust and the last look into the folders say. It reads and changes nothing.</summary>
public sealed record PluginCatalog(IReadOnlyList<PluginEntry> Installed, IReadOnlyList<AvailablePlugin> Available)
{
    /// <summary>
    /// Reads what is installed. What an approved plugin says of itself is taken only from what was approved: the manifest in its folder
    /// with the approved hash, else the kept package when its whole hash is the approved one (review 85 P2).
    /// </summary>
    /// <param name="broken">Takes those of which neither is there as approved or as named: nothing can be said of them but their place.</param>
    public static IReadOnlyList<KnownPlugin> Known(PluginStore store, PluginTrust trust, ICollection<InstalledPlugin>? broken = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(trust);
        var approvals = trust.Approvals;
        var known = new List<KnownPlugin>();
        foreach (var place in store.List())
        {
            try
            {
                var here = approvals.Where(approval => approval.Id == place.Id && approval.Version == place.Version.ToString() && approval.Hash.StartsWith(place.HashStart, StringComparison.Ordinal)).ToList();
                if (here.Select(approval => (Approval: approval, Manifest: ManifestOf(place.Folder, approval))).FirstOrDefault(pair => pair.Manifest is not null) is { Manifest: { } manifest } approved)
                {
                    known.Add(new KnownPlugin(place, manifest, approved.Approval.Hash, IsApproved: true));
                    continue;
                }

                using var package = PluginStore.OpenPackage(place, hash: null);
                known.Add(new KnownPlugin(place, package.Manifest, package.Hash, IsApproved: trust.ApprovalOf(package.Hash) is not null));
            }
            catch (PluginException ex)
            {
                Diagnostics.AppLog.Default.Warning("Plugins", $"{place.Folder} cannot be read: {ex.Message}");
                broken?.Add(place);
            }
        }

        return known;
    }

    /// <summary>
    /// Removes unapproved copies beside an approved one: the bar ended while the question for a new version stood, and the copy would lie there
    /// unseen (review 92 F3). One that waits by itself stays. Before any host starts.
    /// </summary>
    public static void DropLeftOver(PluginStore store, PluginTrust trust)
    {
        foreach (var plugins in Known(store, trust).GroupBy(plugin => plugin.Place.Id).Where(plugins => plugins.Any(plugin => plugin.IsApproved)))
        {
            foreach (var plugin in plugins.Where(plugin => !plugin.IsApproved))
            {
                Diagnostics.AppLog.Default.Info("Plugins", $"{plugin.Place.Folder} was never approved and is removed: another version is");
                store.Remove(plugin.Place);
            }
        }
    }

    /// <summary>The manifest lying in a folder, when it is the approved one to the byte.</summary>
    private static PluginManifest? ManifestOf(string folder, PluginApproval approval)
    {
        try
        {
            var file = new FileInfo(Path.Combine(folder, PluginManifest.FileName));
            if (file.LinkTarget is not null || file.Length > PluginManifest.MaxBytes)
            {
                return null;
            }

            var bytes = File.ReadAllBytes(file.FullName);
            return approval.Files.GetValueOrDefault(PluginManifest.FileName) is { } hash && hash.Equals(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)), StringComparison.OrdinalIgnoreCase)
                ? PluginManifest.Parse(bytes)
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PluginException)
        {
            return null;
        }
    }

    public static PluginCatalog Make(
        IReadOnlyList<KnownPlugin> known, IReadOnlyList<BuildFolderPlugin> buildFolders, IEnumerable<FoundPlugin> found, PluginSituation situation, PluginArrivals arrivals)
    {
        ArgumentNullException.ThrowIfNull(known);
        ArgumentNullException.ThrowIfNull(buildFolders);
        ArgumentNullException.ThrowIfNull(found);
        ArgumentNullException.ThrowIfNull(situation);
        ArgumentNullException.ThrowIfNull(arrivals);

        // One line for an id: the approved version where there is one, and of several the latest.
        var current = known.GroupBy(plugin => plugin.Place.Id)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(plugin => plugin.IsApproved).ThenByDescending(plugin => plugin.Place.Version).First());
        var all = found.ToList();
        var read = all.Where(package => package.Hash is not null).DistinctBy(package => package.Hash).ToList();
        var packages = read.Concat(all.Where(package => package.Hash is null && !read.Exists(other => package.IsOrSaysItIs(other.Hash!))).DistinctBy(package => package.ClaimedHash ?? package.FilePath))
            .Where(package => !known.Any(plugin => (plugin.IsApproved || current[plugin.Place.Id] == plugin) && package.IsOrSaysItIs(plugin.Hash))).ToList(); // a copy nobody sees hides no file

        var installed = new List<PluginEntry>();
        foreach (var plugin in current.Values.Where(plugin => !buildFolders.Any(folder => folder.IsApproved && folder.Manifest.Id == plugin.Place.Id)))
        {
            installed.Add(new PluginEntry(plugin.Manifest, StateOf(plugin.Place.Id, plugin.IsApproved), plugin, null, UpdateOf(plugin.Place.Id, plugin.Place.Version)));
        }

        // An approved one stands in for the installed one; one that is not has a line of its own and takes nothing's place.
        foreach (var folder in buildFolders.Where(folder => !folder.IsApproved).Concat(buildFolders.Where(folder => folder.IsApproved).DistinctBy(folder => folder.Manifest.Id)))
        {
            installed.Add(new PluginEntry(folder.Manifest, StateOf(folder.Manifest.Id, folder.IsApproved), !folder.IsApproved ? null : current.GetValueOrDefault(folder.Manifest.Id), folder.Folder, null));
        }

        return new PluginCatalog(
            [.. installed.OrderBy(entry => entry.Manifest.Name.En, StringComparer.OrdinalIgnoreCase).ThenBy(entry => entry.Manifest.Id, StringComparer.Ordinal)],
            [.. packages.Select(package => new AvailablePlugin(package, RelationOf(package), package.Hash is null ? null : arrivals.Of(package.Hash)?.Pc))
                .OrderBy(entry => entry.Found.Manifest.Name.En, StringComparer.OrdinalIgnoreCase).ThenBy(entry => entry.Found.Manifest.Id, StringComparer.Ordinal).ThenByDescending(entry => entry.Found.Manifest.Version)]);

        PluginState StateOf(string id, bool isApproved) =>
            !isApproved ? PluginState.Waiting
            : situation.Disabled.Contains(id) ? PluginState.Disabled
            : situation.IsPaused ? PluginState.Paused
            : situation.Runs.GetValueOrDefault(id) switch
            {
                PluginRun.Running => PluginState.Running,
                PluginRun.Stopped => PluginState.Stopped,
                PluginRun.Changed => PluginState.Changed,
                _ => PluginState.Starting,
            };

        FoundPlugin? UpdateOf(string id, PluginVersion version) =>
            packages.Where(package => package.Manifest.Id == id && package.Manifest.Version > version).MaxBy(package => package.Manifest.Version);

        PluginRelation RelationOf(FoundPlugin package) => !current.TryGetValue(package.Manifest.Id, out var plugin) ? PluginRelation.New
            : package.Manifest.Version.CompareTo(plugin.Place.Version) switch
            {
                > 0 => PluginRelation.Update,
                < 0 => PluginRelation.Older,
                _ => package.Hash is null ? PluginRelation.NotKnownYet : PluginRelation.SameVersion,
            };
    }
}
