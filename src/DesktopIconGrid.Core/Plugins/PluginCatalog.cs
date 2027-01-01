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

/// <summary>A plugin that runs from a build folder (開發模式).</summary>
public sealed record BuildFolderPlugin(string Folder, PluginManifest Manifest);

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
}

/// <param name="FromPc">The PC that sent it, when its arrival was noted.</param>
public sealed record AvailablePlugin(FoundPlugin Found, PluginRelation Relation, string? FromPc);

/// <summary>The two lists of the window 插件, made from what the store, the trust and the last look into the folders say. It reads and changes nothing.</summary>
public sealed record PluginCatalog(IReadOnlyList<PluginEntry> Installed, IReadOnlyList<AvailablePlugin> Available)
{
    /// <summary>Reads what is installed: each package's manifest, and the whole package's hash where no approval has it.</summary>
    public static IReadOnlyList<KnownPlugin> Known(PluginStore store, PluginTrust trust)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(trust);
        var approvals = trust.Approvals;
        var known = new List<KnownPlugin>();
        foreach (var place in store.List())
        {
            try
            {
                var approval = approvals.FirstOrDefault(approval => approval.Id == place.Id && approval.Version == place.Version.ToString() && approval.Hash.StartsWith(place.Hash8, StringComparison.Ordinal));
                if (approval is not null)
                {
                    using var package = PluginPackage.Open(place.PackageFile);
                    known.Add(new KnownPlugin(place, package.Manifest, approval.Hash, IsApproved: true));
                }
                else
                {
                    using var package = PluginStore.OpenPackage(place);
                    known.Add(new KnownPlugin(place, package.Manifest, package.Hash, IsApproved: false));
                }
            }
            catch (PluginException ex)
            {
                Diagnostics.AppLog.Default.Warning("Plugins", $"{place.PackageFile} is not listed: {ex.Message}");
            }
        }

        return known;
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
        var packages = found.Where(package => !known.Any(plugin => plugin.Hash == package.Hash)).DistinctBy(package => package.Hash).ToList();

        var installed = new List<PluginEntry>();
        foreach (var plugin in current.Values.Where(plugin => !buildFolders.Any(folder => folder.Manifest.Id == plugin.Place.Id)))
        {
            installed.Add(new PluginEntry(plugin.Manifest, StateOf(plugin.Place.Id, plugin.IsApproved), plugin, null, UpdateOf(plugin.Place.Id, plugin.Place.Version)));
        }

        foreach (var folder in buildFolders.DistinctBy(folder => folder.Manifest.Id))
        {
            installed.Add(new PluginEntry(folder.Manifest, StateOf(folder.Manifest.Id, isApproved: true), current.GetValueOrDefault(folder.Manifest.Id), folder.Folder, null));
        }

        return new PluginCatalog(
            [.. installed.OrderBy(entry => entry.Manifest.Name.En, StringComparer.OrdinalIgnoreCase).ThenBy(entry => entry.Manifest.Id, StringComparer.Ordinal)],
            [.. packages.Select(package => new AvailablePlugin(package, RelationOf(package), arrivals.Of(package.Hash)?.Pc))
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
                _ => PluginRelation.SameVersion,
            };
    }
}
