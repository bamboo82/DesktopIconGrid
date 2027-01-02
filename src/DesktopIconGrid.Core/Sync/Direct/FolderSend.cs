using System.Globalization;

namespace DesktopIconGrid.Core.Sync.Direct;

/// <summary>The limit a folder is over: nothing of it is sent (0.20.0 plan 45 WP1).</summary>
public enum FolderLimit
{
    /// <summary>More than <see cref="FolderSend.MaxFiles"/> files.</summary>
    Files,

    /// <summary>A file more than <see cref="FolderSend.MaxLevels"/> folders down.</summary>
    Levels,

    /// <summary>A file larger than <see cref="FolderInbox.MaxFileSize"/>.</summary>
    FileSize,

    /// <summary>More than <see cref="FolderSend.MaxSize"/> in all.</summary>
    Size,
}

/// <summary>One file of a folder: where it is here, the folders between (<c>/</c>-separated, empty at the top), its name and size.</summary>
public sealed record FolderFile(string FullPath, string Path, string Name, long Size);

/// <summary>
/// A folder to send over the direct connection (0.20.0 plan 45 WP1, review 64 Q3), walked before anything is sent:
/// files only; a symbolic link, junction or mount point (<see cref="FileLinks.IsLink(FileSystemInfo)"/>) is neither
/// followed nor sent, while any other reparse point (OneDrive's files and folders, review 70 E1) is walked as what it is;
/// an empty folder inside is not made on the other PC. Over a limit (<see cref="MaxFiles"/>, <see cref="MaxLevels"/>, <see cref="FolderInbox.MaxFileSize"/> a file,
/// <see cref="MaxSize"/> in all) the walk stops and <see cref="Over"/> says which, and nothing is sent.
/// </summary>
public sealed class FolderSend
{
    /// <summary>The most files in one folder sent.</summary>
    public const int MaxFiles = 5000;

    /// <summary>The most folders between the folder sent and a file in it.</summary>
    public const int MaxLevels = 16;

    /// <summary>The most bytes in one folder sent.</summary>
    public const long MaxSize = 20L * 1024 * 1024 * 1024;

    /// <summary>The first version that takes a folder (its <c>hello</c> says it).</summary>
    public static readonly Version FirstVersion = new(0, 20, 0);

    private FolderSend(string root, string name, IReadOnlyList<FolderFile> files, long size, FolderLimit? over, int skipped)
    {
        Root = root;
        Name = name;
        Files = files;
        Size = size;
        Over = over;
        Skipped = skipped;
    }

    /// <summary>The folder's full path on this PC, for this PC's own log only (review 70 E3).</summary>
    public string Root { get; }

    /// <summary>The folder's own name, as the other PC gets it.</summary>
    public string Name { get; }

    /// <summary>Its files, a folder's files before its subfolders', each level by name.</summary>
    public IReadOnlyList<FolderFile> Files { get; }

    /// <summary>Their bytes in all.</summary>
    public long Size { get; }

    /// <summary>The limit it is over, or <see langword="null"/>; <see cref="Files"/> is then only what was found before.</summary>
    public FolderLimit? Over { get; }

    /// <summary>The links and junctions left out.</summary>
    public int Skipped { get; }

    /// <summary>
    /// Walks <paramref name="folder"/> (the folder itself is taken as given; inside it no link is followed).
    /// Throws what reading a folder throws (<see cref="IOException"/>, <see cref="UnauthorizedAccessException"/>): a
    /// folder that cannot be read whole is not sent in part.
    /// </summary>
    public static FolderSend Walk(string folder) => Walk(folder, MaxFiles, MaxLevels, FolderInbox.MaxFileSize, MaxSize);

    /// <summary>The walk with its limits given (tests: small ones instead of a 20 GB folder).</summary>
    internal static FolderSend Walk(string folder, int maxFiles, int maxLevels, long maxFileSize, long maxSize) =>
        Walk(folder, maxFiles, maxLevels, maxFileSize, maxSize, FileLinks.IsLink);

    /// <summary>
    /// The walk with the link rule given: tests make every entry look as OneDrive's do (a reparse point without a link
    /// target), which Linux cannot make.
    /// </summary>
    internal static FolderSend Walk(string folder, int maxFiles, int maxLevels, long maxFileSize, long maxSize, Func<FileSystemInfo, bool> isLink)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(isLink);
        var root = new DirectoryInfo(folder);
        if (!root.Exists)
        {
            throw new DirectoryNotFoundException(folder);
        }

        var name = root.Name.TrimEnd(':', '\\', '/');
        var files = new List<FolderFile>();
        long size = 0;
        var skipped = 0;
        var pending = new Stack<(DirectoryInfo Folder, string[] Between)>();
        pending.Push((root, []));
        while (pending.Count > 0)
        {
            var (current, between) = pending.Pop();
            var entries = current.GetFileSystemInfos().OrderBy(entry => entry.Name, StringComparer.Ordinal).ToList();
            var subfolders = new List<DirectoryInfo>();
            foreach (var entry in entries)
            {
                if (isLink(entry))
                {
                    skipped++; // a symbolic link or junction: neither followed nor sent (review 70 E1: only those)
                    continue;
                }

                if (entry is DirectoryInfo subfolder)
                {
                    subfolders.Add(subfolder);
                    continue;
                }

                var file = (FileInfo)entry;
                FolderLimit? over = between.Length > maxLevels ? FolderLimit.Levels
                    : files.Count >= maxFiles ? FolderLimit.Files
                    : file.Length > maxFileSize ? FolderLimit.FileSize
                    : size + file.Length > maxSize ? FolderLimit.Size
                    : null;
                if (over is not null)
                {
                    return new FolderSend(root.FullName, name, files, size, over, skipped);
                }

                files.Add(new FolderFile(file.FullName, string.Join('/', between), file.Name, file.Length));
                size += file.Length;
            }

            // In reverse onto the stack, so the first by name is walked first.
            for (var i = subfolders.Count - 1; i >= 0; i--)
            {
                pending.Push((subfolders[i], [.. between, subfolders[i].Name]));
            }
        }

        return new FolderSend(root.FullName, name, files, size, null, skipped);
    }

    /// <summary>
    /// Whether a PC whose <c>hello</c> said <paramref name="version"/> takes a folder: 0.20.0 or later. The version is
    /// read up to its first character that is neither a digit nor a dot; anything unreadable is too old.
    /// </summary>
    public static bool TakesFolders(string? version) => IsAtLeast(version, FirstVersion);

    /// <summary>Whether a version as a hello says it is <paramref name="least"/> or later; what cannot be read is not.</summary>
    internal static bool IsAtLeast(string? version, Version least)
    {
        var number = new string((version ?? string.Empty).TakeWhile(c => char.IsAsciiDigit(c) || c == '.').ToArray()).Trim('.');
        return Version.TryParse(number.Contains('.', StringComparison.Ordinal) ? number : number + ".0", out var parsed)
            && Normal(parsed) >= least;
    }

    private static Version Normal(Version version) =>
        new(version.Major, Math.Max(0, version.Minor), Math.Max(0, version.Build));

    /// <summary>A limit's amount as the notice says it ("5,000", "16", "2 GB", "20 GB").</summary>
    public static string Amount(FolderLimit limit) => limit switch
    {
        FolderLimit.Files => MaxFiles.ToString("N0", CultureInfo.CurrentCulture),
        FolderLimit.Levels => MaxLevels.ToString(CultureInfo.CurrentCulture),
        FolderLimit.FileSize => $"{FolderInbox.MaxFileSize / (1024 * 1024 * 1024)} GB",
        _ => $"{MaxSize / (1024 * 1024 * 1024)} GB",
    };
}
