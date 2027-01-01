using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;

namespace DesktopIconGrid.Core.Plugins.Hosting;

/// <summary>
/// A copy of a build folder (開發模式), from which its plugin runs: the folder itself is never held open, so the author can build
/// while the plugin runs.
/// </summary>
/// <param name="Hash">The SHA-256 of the package these files would make, as the packer says it; for the log, so that it is known which build ran.</param>
internal sealed record PluginBuildCopy(string Folder, PluginManifest Manifest, string Hash)
{
    /// <summary>Copies what a package would hold, and the <c>.pdb</c> files. Everything is read before anything is written.</summary>
    /// <param name="cache">The folder the copies lie in; this one gets a new name there.</param>
    /// <exception cref="PluginException">It is no plugin's, or not a whole one yet.</exception>
    /// <exception cref="IOException">It cannot be read now, or the copy not written.</exception>
    public static PluginBuildCopy Make(string source, string cache)
    {
        var files = PluginPacker.Read(source, withSymbols: true);
        var bytes = PluginPacker.Pack(files.Where(file => PluginPacker.IsPacked(file.Path, withSymbols: false)));
        PluginManifest manifest;
        using (var package = PluginPackage.Open(new MemoryStream(bytes, writable: false)))
        {
            manifest = package.Manifest; // by a package's own rules: the manifest, the paths, the assembly in lib\
        }

        CheckAssembly(files.First(file => file.Path.Equals(PluginPackage.LibraryFolder + manifest.Assembly, StringComparison.OrdinalIgnoreCase)).Bytes);
        var folder = Path.Combine(cache, $"{manifest.Id}-{Guid.NewGuid():N}");
        try
        {
            foreach (var (path, content) in files)
            {
                var target = Path.Combine(folder, path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllBytes(target, content);
            }
        }
        catch
        {
            Delete(folder); // half a copy is of no use
            throw;
        }

        return new PluginBuildCopy(folder, manifest, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    /// <summary>What the folder holds now, by names, sizes and dates; <see langword="null"/> when that cannot be told, as while it is built.</summary>
    public static string? SignatureOf(string source)
    {
        try
        {
            var text = new StringBuilder();
            foreach (var (path, file) in PluginFolder.Files(source, path => PluginPacker.IsPacked(path, withSymbols: true)).Take(PluginPackage.MaxEntries + 1).OrderBy(file => file.Path, StringComparer.Ordinal))
            {
                text.Append(path).Append('|').Append(file.Length).Append('|').Append(file.LastWriteTimeUtc.Ticks).Append('\n');
            }

            return text.ToString();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PluginException)
        {
            return null;
        }
    }

    /// <summary>The manifest lying in a build folder, or <see langword="null"/>.</summary>
    public static PluginManifest? ManifestOf(string source)
    {
        try
        {
            var file = new FileInfo(Path.Combine(source, PluginManifest.FileName));
            return file.LinkTarget is null && file.Length <= PluginManifest.MaxBytes ? PluginManifest.Parse(File.ReadAllBytes(file.FullName)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PluginException)
        {
            return null;
        }
    }

    public static void Delete(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Gone already, or still in use: the next start of the bar empties the cache.
        }
    }

    /// <summary>A compiler writes the file in steps: one that is half there has no metadata to read.</summary>
    private static void CheckAssembly(byte[] bytes)
    {
        try
        {
            using var file = new PEReader(new MemoryStream(bytes, writable: false));
            if (file.HasMetadata && file.GetMetadataReader() is { IsAssembly: true } reader && reader.TypeDefinitions.Count > 0)
            {
                return;
            }
        }
        catch (Exception ex) when (ex is BadImageFormatException or InvalidOperationException or IOException or ArgumentException)
        {
            // Said below.
        }

        throw new PluginException(PluginProblem.NoAssembly, "the assembly cannot be read");
    }
}
