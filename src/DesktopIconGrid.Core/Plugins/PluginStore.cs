using System.Text.RegularExpressions;

namespace DesktopIconGrid.Core.Plugins;

/// <param name="Hash8">The first 8 of the package's SHA-256, as its folder's name has them; the whole is the trust's, or the package's own.</param>
/// <param name="Folder">The unpacked files.</param>
/// <param name="PackageFile">The package itself, kept beside the folder: what is approved on another PC, sent and put into the sync place.</param>
public sealed record InstalledPlugin(string Id, PluginVersion Version, string Hash8, string Folder, string PackageFile);

/// <summary>
/// The installed plugins of a data folder: <c>plugins\&lt;id&gt;\&lt;version&gt;-&lt;hash8&gt;\</c> and beside each the package it came
/// from. Installing approves nothing: that is <see cref="PluginTrust"/>'s, and what it approved is compared with what lies here
/// before every start (<see cref="FirstChange"/>). A folder is never changed once it is there.
/// </summary>
public sealed partial class PluginStore
{
    public const string FolderName = "plugins";

    private const string Temporary = ".tmp-";

    public PluginStore(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        Root = Path.Combine(dataDirectory, FolderName);
    }

    public string Root { get; }

    /// <summary>Unpacks a package to its place and gives each file's SHA-256 as written, for the approval.</summary>
    /// <exception cref="PluginException">The package is refused; nothing of it is left.</exception>
    /// <exception cref="IOException">It could not be written, or the same version is in use.</exception>
    public (InstalledPlugin Plugin, IReadOnlyDictionary<string, string> Files) Install(PluginPackage package, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        var plugin = PlaceOf(package.Manifest.Id, package.Manifest.Version, package.Hash[..8]);
        var temporary = NewTemporary();
        try
        {
            var unpacked = Path.Combine(temporary, "files");
            var files = package.UnpackTo(unpacked, cancellationToken);
            var copy = Path.Combine(temporary, "package");
            using (var to = new FileStream(copy, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                package.CopyTo(to);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(plugin.Folder)!);
            if (Directory.Exists(plugin.Folder) && FirstChange(plugin.Folder, files) is not null)
            {
                Directory.Move(plugin.Folder, Path.Combine(temporary, "before")); // someone changed it: this one is as the package has it
            }

            if (!Directory.Exists(plugin.Folder))
            {
                Directory.Move(unpacked, plugin.Folder);
            }

            File.Move(copy, plugin.PackageFile, overwrite: true);
            return (plugin, files);
        }
        finally
        {
            Discard(temporary);
        }
    }

    /// <summary>Everything installed, by id and version. A folder whose name is none of ours is left alone and not listed.</summary>
    public IReadOnlyList<InstalledPlugin> List()
    {
        var found = new List<InstalledPlugin>();
        foreach (var id in Folders(Root).Where(PluginManifest.IsId))
        {
            foreach (var name in Folders(Path.Combine(Root, id)))
            {
                if (FolderForm().Match(name) is { Success: true } match && PluginVersion.Parse(match.Groups[1].Value) is { } version)
                {
                    found.Add(PlaceOf(id, version, match.Groups[2].Value));
                }
            }
        }

        return [.. found.OrderBy(plugin => plugin.Id, StringComparer.Ordinal).ThenBy(plugin => plugin.Version).ThenBy(plugin => plugin.Hash8, StringComparer.Ordinal)];

        static IEnumerable<string> Folders(string folder)
        {
            try
            {
                return [.. new DirectoryInfo(folder).EnumerateDirectories().Where(entry => entry.LinkTarget is null).Select(entry => entry.Name)];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return []; // no plugins yet
            }
        }
    }

    /// <summary>The package an installed plugin came from, read anew and compared with its place's name.</summary>
    /// <exception cref="PluginException">It is not there, or is another one now.</exception>
    public static PluginPackage OpenPackage(InstalledPlugin plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        var package = PluginPackage.Open(plugin.PackageFile);
        if (package.Manifest.Id == plugin.Id && package.Manifest.Version == plugin.Version && package.Hash.StartsWith(plugin.Hash8, StringComparison.Ordinal))
        {
            return package;
        }

        package.Dispose();
        throw new PluginException(PluginProblem.Changed, plugin.PackageFile);
    }

    /// <summary>
    /// The first difference between a folder and the files approved for it, or <see langword="null"/> when there is none: one that
    /// changed, one that is missing, one more, or a link. To be asked before every start. It finds an exchange by mistake or by a
    /// sync program, not a program that runs as the user and is quicker (plan 56, Q6).
    /// </summary>
    public static string? FirstChange(string folder, IReadOnlyDictionary<string, string> approved)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(approved);
        try
        {
            var seen = 0;
            foreach (var (path, file) in PluginFolder.Files(folder))
            {
                if (!approved.TryGetValue(path, out var hash) || !string.Equals(hash, PluginFolder.HashOf(file.FullName), StringComparison.OrdinalIgnoreCase))
                {
                    return path;
                }

                seen++;
            }

            return seen == approved.Count ? null : approved.Keys.FirstOrDefault(path => !File.Exists(Path.Combine(folder, path))) ?? folder;
        }
        catch (PluginException ex)
        {
            return ex.Detail;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    /// <summary>
    /// Removes a plugin with all its versions, once its host has ended; false when a file is still in use, and then all of it is
    /// still there. Nothing but this PC's <c>plugins\</c> is touched.
    /// </summary>
    public bool Remove(string id)
    {
        if (!PluginManifest.IsId(id))
        {
            throw new ArgumentException("no plugin id", nameof(id));
        }

        return MoveAway([Path.Combine(Root, id)]);
    }

    /// <summary>Removes one version, after an update took its place.</summary>
    public bool Remove(InstalledPlugin plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        var place = PlaceOf(plugin.Id, plugin.Version, plugin.Hash8);
        return MoveAway([place.Folder, place.PackageFile]);
    }

    /// <summary>Deletes what an install or a removal that was cut short left behind.</summary>
    public void CleanUp()
    {
        if (Directory.Exists(Root))
        {
            foreach (var folder in Directory.GetDirectories(Root, Temporary + "*"))
            {
                Discard(folder);
            }
        }
    }

    /// <summary>A folder is moved first and deleted then: Windows refuses the move while a file in it is in use, so none is left half deleted.</summary>
    private bool MoveAway(string[] paths)
    {
        var temporary = NewTemporary();
        try
        {
            for (var i = 0; i < paths.Length; i++)
            {
                var to = Path.Combine(temporary, $"{i}");
                if (Directory.Exists(paths[i]))
                {
                    Directory.Move(paths[i], to);
                }
                else if (File.Exists(paths[i]))
                {
                    File.Move(paths[i], to);
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            Discard(temporary);
        }
    }

    private string NewTemporary()
    {
        var folder = Path.Combine(Root, Temporary + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static void Discard(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Diagnostics.AppLog.Default.Warning("Plugins", $"{folder} could not be deleted yet: {ex.Message}"); // CleanUp, at a later start
        }
    }

    private InstalledPlugin PlaceOf(string id, PluginVersion version, string hash8)
    {
        var folder = Path.Combine(Root, id, $"{version}-{hash8}");
        return new InstalledPlugin(id, version, hash8, folder, folder + PluginPackage.Extension);
    }

    [GeneratedRegex(@"\A([0-9.]+)-([0-9a-f]{8})\z")]
    private static partial Regex FolderForm();
}
