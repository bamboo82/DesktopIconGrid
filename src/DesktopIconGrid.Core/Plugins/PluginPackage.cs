using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using DesktopIconGrid.Core.Storage;

namespace DesktopIconGrid.Core.Plugins;

/// <param name="Path">Inside the package, with <c>/</c> between the parts.</param>
/// <param name="Size">As the package's list says; what is unpacked is counted by itself.</param>
public sealed record PluginFile(string Path, long Size);

/// <summary>
/// A <c>.digplugin</c> file, open for reading and not to be written by others until it is disposed, so that what was looked at,
/// hashed and unpacked is one and the same. Opening reads the list and the manifest only. Nothing in it is trusted.
/// </summary>
public sealed partial class PluginPackage : IDisposable
{
    public const string Extension = ".digplugin";
    public const string LibraryFolder = "lib/";
    public const long MaxBytes = 50L << 20;
    public const long MaxUnpackedBytes = 200L << 20;
    public const int MaxEntries = 500;

    private readonly Stream _file;
    private readonly ZipArchive _zip;
    private readonly List<ZipArchiveEntry> _entries;
    private string? _hash;

    private PluginPackage(Stream file, ZipArchive zip, List<ZipArchiveEntry> entries, PluginManifest manifest)
    {
        _file = file;
        _zip = zip;
        _entries = entries;
        Manifest = manifest;
        Files = [.. entries.Select(entry => new PluginFile(entry.FullName, entry.Length))];
    }

    public PluginManifest Manifest { get; }

    public IReadOnlyList<PluginFile> Files { get; }

    /// <summary>The package's identity: the SHA-256 of the whole file, in small letters. Reads it all the first time.</summary>
    /// <exception cref="PluginException">It could not be read to its end.</exception>
    public string Hash
    {
        get
        {
            if (_hash is null)
            {
                try
                {
                    _file.Position = 0;
                    _hash = Convert.ToHexStringLower(SHA256.HashData(_file));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new PluginException(PluginProblem.NotReadable, ex.Message);
                }
            }

            return _hash;
        }
    }

    /// <exception cref="PluginException">It is refused.</exception>
    public static PluginPackage Open(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        FileStream file;
        try
        {
            file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new PluginException(PluginProblem.NotReadable, ex.Message);
        }

        return Open(file);
    }

    /// <param name="file">Can seek; closed with the package, and when it is refused.</param>
    internal static PluginPackage Open(Stream file)
    {
        ZipArchive? zip = null;
        try
        {
            CheckList(file);
            file.Position = 0;
            zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
            var all = zip.Entries; // at most MaxEntries: counted above
            var entries = new List<ZipArchiveEntry>();
            var left = MaxUnpackedBytes;
            foreach (var entry in all)
            {
                var isFolder = entry.FullName.EndsWith('/');
                if (!PluginPaths.IsPlain(isFolder ? entry.FullName[..^1] : entry.FullName) || (isFolder && entry.Length != 0))
                {
                    throw new PluginException(PluginProblem.BadPath, entry.FullName);
                }

                // It says so itself; one that lies is stopped while unpacking. One by one: a zip64 size can be any number (review 85 P1).
                if (entry.Length < 0 || entry.Length > left)
                {
                    throw new PluginException(PluginProblem.TooLarge, entry.FullName);
                }

                left -= entry.Length;
                if (!isFolder)
                {
                    entries.Add(entry); // a folder by itself, as some tools write one, has nothing to say
                }
            }

            if (PluginPaths.FirstClash(entries.Select(entry => entry.FullName)) is { } clash)
            {
                throw new PluginException(PluginProblem.BadPath, clash);
            }

            var manifest = ReadManifest(entries.Find(entry => entry.FullName == PluginManifest.FileName));
            if (!entries.Exists(entry => entry.FullName == LibraryFolder + manifest.Assembly))
            {
                throw new PluginException(PluginProblem.NoAssembly, manifest.Assembly);
            }

            return new PluginPackage(file, zip, entries, manifest);
        }
        catch (Exception ex)
        {
            zip?.Dispose();
            file.Dispose();
            throw ex switch
            {
                PluginException => ex,
                IOException or UnauthorizedAccessException => new PluginException(PluginProblem.NotReadable, ex.Message),
                _ => new PluginException(PluginProblem.NoZip, ex.Message), // whatever .NET's reader makes of a stranger's bytes
            };
        }
    }

    /// <summary>
    /// Unpacks every file into <paramref name="folder"/>, which is empty or not there, and gives each file's SHA-256 as it was
    /// written. What is written is counted, whatever the package says of its sizes.
    /// </summary>
    /// <exception cref="PluginException">It is refused; what was written stays for the caller to remove.</exception>
    public IReadOnlyDictionary<string, string> UnpackTo(string folder, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        var left = MaxUnpackedBytes;
        var buffer = new byte[81920];
        try
        {
            foreach (var entry in _entries)
            {
                var path = Path.Combine(folder, entry.FullName.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using var from = entry.Open();
                using var to = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                var written = 0L;
                for (int read; (read = from.Read(buffer)) > 0; written += read)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if ((left -= read) < 0)
                    {
                        throw new PluginException(PluginProblem.TooLarge, entry.FullName);
                    }

                    to.Write(buffer, 0, read);
                    hash.AppendData(buffer, 0, read);
                }

                if (written != entry.Length)
                {
                    throw new PluginException(PluginProblem.NoZip, $"{entry.FullName}: {written} bytes, not {entry.Length}");
                }

                hashes[entry.FullName] = Convert.ToHexStringLower(hash.GetHashAndReset());
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
        {
            throw new PluginException(PluginProblem.NoZip, ex.Message);
        }

        return hashes;
    }

    /// <summary>Copies the whole file, from its beginning.</summary>
    /// <exception cref="PluginException">It grew over the limit meanwhile, or could not be read.</exception>
    public void CopyTo(Stream target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var buffer = new byte[81920];
        var left = MaxBytes;
        _file.Position = 0;
        while (true)
        {
            int read;
            try
            {
                read = _file.Read(buffer);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new PluginException(PluginProblem.NotReadable, ex.Message);
            }

            if (read == 0)
            {
                return;
            }

            if ((left -= read) < 0)
            {
                throw new PluginException(PluginProblem.TooLarge, "copy");
            }

            target.Write(buffer, 0, read);
        }
    }

    public void Dispose()
    {
        _zip.Dispose();
        _file.Dispose();
    }

    /// <summary>
    /// The package's name where PCs exchange it: <c>Weather-1.2.0-0123456789abcdef.digplugin</c>, so that the same file is there
    /// once and a list needs no download.
    /// </summary>
    public static string SharedName(PluginManifest manifest, string hash)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(hash);
        return $"{FileNames.Safe(manifest.Name.En)}-{manifest.Version}-{hash[..16]}{Extension}";
    }

    /// <summary>
    /// Whether a file's name says what its content is. In a shared place it must; elsewhere only a name that has the form and
    /// says something else is refused (a person may name a file as they like).
    /// </summary>
    public static bool IsNameOf(string fileName, PluginManifest manifest, string hash, bool isShared)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(hash);
        return ClaimOf(fileName) is { } claim ? hash.StartsWith(claim.Hash, StringComparison.Ordinal) && claim.Version == manifest.Version.ToString() : !isShared;
    }

    /// <summary>What a name of the shared form says of its file, the first 16 of the hash in small letters; <see langword="null"/> for any other name.</summary>
    public static (string Version, string Hash)? ClaimOf(string fileName) =>
        SharedForm().Match(fileName) is { Success: true } match ? (match.Groups["version"].Value, match.Groups["hash"].Value.ToLowerInvariant()) : null;

    /// <summary>
    /// Walks the zip's own list before .NET's reader does, which takes as many entries as there are: one list, at the very end,
    /// with as many entries as it says and nothing between or after. No tool writes a small archive in another way.
    /// </summary>
    private static void CheckList(Stream file)
    {
        const int EndSize = 22;
        const int HeaderSize = 46;
        if (file.Length > MaxBytes)
        {
            throw new PluginException(PluginProblem.TooLarge, $"{file.Length} bytes");
        }

        if (file.Length < EndSize)
        {
            throw NoZip("too short");
        }

        Span<byte> buffer = stackalloc byte[HeaderSize];
        var endAt = file.Length - EndSize;
        var end = buffer[..EndSize];
        file.Position = endAt;
        file.ReadExactly(end);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(end[10..]);
        long size = BinaryPrimitives.ReadUInt32LittleEndian(end[12..]);
        long at = BinaryPrimitives.ReadUInt32LittleEndian(end[16..]);
        if (BinaryPrimitives.ReadUInt32LittleEndian(end) != 0x06054B50 || BinaryPrimitives.ReadUInt32LittleEndian(end[4..]) != 0
            || BinaryPrimitives.ReadUInt16LittleEndian(end[8..]) != count || at + size != endAt)
        {
            throw NoZip("no list at the end");
        }

        if (count > MaxEntries)
        {
            throw new PluginException(PluginProblem.TooManyEntries, $"{count}");
        }

        for (var i = 0; i < count; i++)
        {
            if (at + HeaderSize > endAt)
            {
                throw NoZip("the list is too short");
            }

            file.Position = at;
            file.ReadExactly(buffer);
            if (BinaryPrimitives.ReadUInt32LittleEndian(buffer) != 0x02014B50)
            {
                throw NoZip("the list is broken");
            }

            at += HeaderSize + BinaryPrimitives.ReadUInt16LittleEndian(buffer[28..]) + BinaryPrimitives.ReadUInt16LittleEndian(buffer[30..]) + BinaryPrimitives.ReadUInt16LittleEndian(buffer[32..]);
        }

        if (at != endAt)
        {
            throw NoZip("more in the list than it says");
        }

        static PluginException NoZip(string detail) => new(PluginProblem.NoZip, detail);
    }

    private static PluginManifest ReadManifest(ZipArchiveEntry? entry)
    {
        if (entry is null)
        {
            throw new PluginException(PluginProblem.NoManifest, PluginManifest.FileName);
        }

        using var stream = entry.Open();
        var bytes = new byte[PluginManifest.MaxBytes + 1];
        return PluginManifest.Parse(bytes.AsSpan(0, stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false)));
    }

    [GeneratedRegex(@"-(?<version>[0-9]+\.[0-9]+\.[0-9]+)-(?<hash>[0-9a-f]{16})\.digplugin\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SharedForm();
}
