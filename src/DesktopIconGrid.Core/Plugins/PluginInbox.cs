using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Sync;
using DesktopIconGrid.Core.Sync.Direct;

namespace DesktopIconGrid.Core.Plugins;

/// <param name="Path">Where it waits.</param>
/// <param name="IsTold">The user is told of it: once for a package from a PC, and of one a minute from each.</param>
public sealed record PluginArrived(string Path, string Hash, PluginManifest Manifest, string Pc, bool IsTold);

/// <summary>
/// The plugins other PCs sent here over the direct connection (0.21.0 plan 56): each waits in <c>plugin-inbox\</c> in the bar's data folder
/// until it is installed, taken off the list, or too old. Not the receive folder: nothing there is opened or started, and nothing of it
/// is installed or approved by itself. Each is named after its content here, whatever the sender called it.
/// </summary>
/// <remarks>Used on the connections' threads and the window's.</remarks>
public sealed class PluginInbox(string dataDirectory, PluginArrivals arrivals)
{
    public const string FolderName = "plugin-inbox";

    /// <summary>How many wait at most; the next is refused.</summary>
    public const int MaxWaiting = 20;

    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);

    /// <summary>A PC that sends one after another is told of once in this time.</summary>
    public static readonly TimeSpan NoticeEvery = TimeSpan.FromMinutes(1);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _told = new(StringComparer.OrdinalIgnoreCase);

    public string Folder { get; } = Path.Combine(dataDirectory, FolderName);

    public PluginArrivals Arrivals => arrivals;

    /// <summary>A PC's name by its id, as the notices say it.</summary>
    public Func<string, string> NameOfPc { get; set; } = id => FolderInbox.ShownName(null, id);

    /// <summary>Whether this package is installed and approved here, so that it need not wait.</summary>
    public Func<string, bool> IsHere { get; set; } = _ => false;

    internal Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.UtcNow;

    /// <summary>A package came that did not wait yet; raised on the connection's thread.</summary>
    public event Action<PluginArrived>? Arrived;

    /// <summary>Why a package of this size is not taken now, in the connection's words; <see langword="null"/> when it is.</summary>
    public string? Refusal(long size) =>
        size > PluginPackage.MaxBytes ? FileMessages.TooLarge
        : Waiting().Count >= MaxWaiting ? FileMessages.Full : null;

    /// <summary>
    /// Takes a file that came whole: looked at as any package, then given its own name. What is no package is removed. The reason for the
    /// sender, or <see langword="null"/> when it is kept.
    /// </summary>
    public string? Take(string part, string fromId)
    {
        ArgumentNullException.ThrowIfNull(part);
        PluginArrived arrived;
        try
        {
            string hash;
            PluginManifest manifest;
            using (var package = PluginPackage.Open(part))
            {
                (hash, manifest) = (package.Hash, package.Manifest);
            }

            var pc = NameOfPc(fromId);
            if (IsHere(hash))
            {
                File.Delete(part);
                AppLog.Default.Info("Plugins", $"{manifest.Id} {manifest.Version} from {pc} is installed here already, so it does not wait ({hash})");
                return null;
            }

            arrived = new PluginArrived(Path.Combine(Folder, PluginPackage.SharedName(manifest, hash)), hash, manifest, pc, IsTold: false);
            lock (_gate)
            {
                if (IsWaiting(arrived.Path, hash))
                {
                    File.Delete(part); // its age goes on, or a PC that sends it again and again would keep it here for good (review 93 X1)
                    AppLog.Default.Info("Plugins", $"{manifest.Id} {manifest.Version} from {pc} waits here already ({hash})");
                    return null;
                }

                if (!File.Exists(arrived.Path) && Waiting().Count >= MaxWaiting)
                {
                    File.Delete(part);
                    return FileMessages.Full; // another came meanwhile
                }

                File.SetLastWriteTimeUtc(part, Clock().UtcDateTime); // its age is counted from now
                File.Move(part, arrived.Path, overwrite: true); // what lay there under this name was not what it says
            }
        }
        catch (PluginException ex)
        {
            AppLog.Default.Warning("Plugins", $"What {NameOfPc(fromId)} sent as a plugin is not kept: {ex.Message}");
            File.Delete(part);
            return FileMessages.Bad;
        }

        arrived = arrived with { IsTold = arrivals.Add(arrived.Hash, arrived.Pc, Clock()) && IsTimeToTell(fromId) };
        AppLog.Default.Info("Plugins", $"{arrived.Manifest.Id} {arrived.Manifest.Version} came from {arrived.Pc} and waits to be installed or removed ({arrived.Hash})");
        Arrived?.Invoke(arrived);
        return null;
    }

    /// <summary>Removes one that waits; only from this folder.</summary>
    public bool Remove(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!string.Equals(Path.GetDirectoryName(path), Folder, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("not in the plugins' inbox", nameof(path));
        }

        return Delete(path);
    }

    /// <summary>Drops what waited too long.</summary>
    /// <param name="withParts">Also what never came whole; only before a connection is made.</param>
    public void Sweep(bool withParts = false)
    {
        foreach (var file in Files(withParts ? "*" : "*" + PluginPackage.Extension))
        {
            if (withParts && file.Name.EndsWith(FolderInbox.PartSuffix, StringComparison.OrdinalIgnoreCase))
            {
                Delete(file.FullName);
            }
            else if (file.Name.EndsWith(PluginPackage.Extension, StringComparison.OrdinalIgnoreCase) && Clock().UtcDateTime - file.LastWriteTimeUtc > MaxAge && Delete(file.FullName))
            {
                AppLog.Default.Info("Plugins", $"{file.Name}, which another PC sent, waited over {MaxAge.TotalDays:0} days and is removed");
            }
        }
    }

    private bool IsTimeToTell(string fromId)
    {
        lock (_gate)
        {
            var now = Clock();
            if (_told.TryGetValue(fromId, out var last) && (now - last).Duration() < NoticeEvery)
            {
                return false; // the window lists it
            }

            _told[fromId] = now;
            return true;
        }
    }

    private static bool IsWaiting(string path, string hash)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            using var package = PluginPackage.Open(path);
            return package.Hash == hash;
        }
        catch (PluginException)
        {
            return false;
        }
    }

    private List<FileInfo> Waiting() => Files("*" + PluginPackage.Extension);

    private List<FileInfo> Files(string pattern)
    {
        try
        {
            return Directory.Exists(Folder) ? [.. new DirectoryInfo(Folder).EnumerateFiles(pattern)] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static bool Delete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Default.Warning("Plugins", $"{path} could not be removed: {ex.Message}");
            return false;
        }
    }
}
