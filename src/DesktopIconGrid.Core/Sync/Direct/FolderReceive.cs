using DesktopIconGrid.Core.Storage;

namespace DesktopIconGrid.Core.Sync.Direct;

/// <summary>Why a file of a folder was not admitted (0.20.0 plan 45 WP1).</summary>
public enum FolderRefusal
{
    /// <summary>Admitted.</summary>
    None,

    /// <summary>Its path leaves the folder or is not a path the sender makes (empty, <c>.</c>, <c>..</c>, <c>\</c>, too deep): the connection closes.</summary>
    Leaves,

    /// <summary>More files than the <c>folder</c> message said: the connection closes.</summary>
    TooMany,

    /// <summary>More bytes than the <c>folder</c> message said: the connection closes.</summary>
    TooMuch,

    /// <summary>A name Windows cannot keep (a device name, a trailing dot or space, a colon) or one already received: the folder fails.</summary>
    Bad,

    /// <summary>Larger than <see cref="FolderInbox.MaxFileSize"/>: the folder fails.</summary>
    TooLarge,

    /// <summary>Its folders could not be made: the folder fails.</summary>
    Disk,
}

/// <summary>
/// A folder arriving over the direct connection (0.20.0 plan 45 WP1, review 64 Q2 and Q3). It is written into
/// <c>&lt;receive folder&gt;\&lt;name&gt;.part\</c>, each file as <c>.part</c> inside it and given its name there when
/// its hash passed and it was marked; at the end the count and the bytes are checked and the directory gets a name made
/// free again (<see cref="FolderInbox.Unique"/>) by a move that never replaces anything. <see cref="Remove"/> leaves
/// nothing of it. Each file's path is checked before anything is written: relative, <c>/</c>-separated, at most
/// <see cref="FolderSend.MaxLevels"/> folders, no empty, <c>.</c> or <c>..</c> part; no device name (<c>CON</c>,
/// <c>NUL</c>, <c>COM1</c>…, with or without an extension), trailing dot or space, or colon in any part; each part then
/// through <see cref="FolderInbox.PlainName"/>; and never a path received before, whatever its case.
/// </summary>
/// <remarks>Used under <see cref="FileTransfers"/>' lock; not thread-safe on its own.</remarks>
public sealed class FolderReceive
{
    private readonly HashSet<string> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _folders = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _target;
    private readonly string _name;

    /// <summary>Makes the <c>.part</c> directory; throws what making it throws.</summary>
    /// <param name="target">The receive folder.</param>
    /// <param name="name">The folder's name as received; it is made plain here.</param>
    public FolderReceive(string id, string target, string name, int files, long size, string? fellBackFrom)
    {
        Id = id;
        _target = target;
        _name = FolderInbox.PlainName(name);
        Files = files;
        Size = size;
        FellBackFrom = fellBackFrom;
        Directory.CreateDirectory(target);
        var destination = FolderInbox.Unique(target, _name, isFolder: true);
        Part = destination + FolderInbox.PartSuffix;
        var made = Directory.CreateDirectory(Part);
        if (made.EnumerateFileSystemInfos().Any())
        {
            throw new IOException($"{Part} is in use"); // made by someone else meanwhile: never written into
        }
    }

    public string Id { get; }

    /// <summary>Its name as received, made plain: for the log.</summary>
    public string Name => _name;

    /// <summary>The files the <c>folder</c> message said.</summary>
    public int Files { get; }

    /// <summary>The bytes the <c>folder</c> message said.</summary>
    public long Size { get; }

    public string? FellBackFrom { get; }

    /// <summary>The directory written into until the end.</summary>
    public string Part { get; }

    /// <summary>The files admitted.</summary>
    public int Admitted { get; private set; }

    /// <summary>The bytes of the files admitted.</summary>
    public long AdmittedBytes { get; private set; }

    /// <summary>The files that arrived whole and were named.</summary>
    public int Arrived { get; private set; }

    /// <summary>The bytes of those files.</summary>
    public long ArrivedBytes { get; private set; }

    /// <summary>Whether every file was marked as downloaded.</summary>
    public bool AllMarked { get; private set; } = true;

    /// <summary>
    /// Takes the next file: where to write it (its <c>.part</c>) and its name in the end, or why not. Its folders are
    /// made inside <see cref="Part"/>.
    /// </summary>
    /// <param name="path">The folders between, <c>/</c>-separated; empty or <see langword="null"/> at the top.</param>
    public (FolderRefusal Refusal, string? Arriving, string? Final) Admit(string? path, string name, long size)
    {
        var parts = string.IsNullOrEmpty(path) ? [] : path.Split('/');
        if (parts.Length > FolderSend.MaxLevels || parts.Append(name).Any(Leaves))
        {
            return (FolderRefusal.Leaves, null, null);
        }

        if (Admitted >= Files)
        {
            return (FolderRefusal.TooMany, null, null);
        }

        if (size < 0 || AdmittedBytes + size > Size)
        {
            return (FolderRefusal.TooMuch, null, null);
        }

        if (size > FolderInbox.MaxFileSize)
        {
            return (FolderRefusal.TooLarge, null, null);
        }

        if (parts.Append(name).Any(part => !IsKeepable(part)))
        {
            return (FolderRefusal.Bad, null, null);
        }

        // Kept by their plain names joined with "/", which no plain name holds; the disk path is made by Path.Combine.
        var plainFolders = parts.Select(FolderInbox.PlainName).ToArray();
        var plainName = FolderInbox.PlainName(name);
        var relative = string.Join('/', plainFolders.Append(plainName));
        var between = string.Empty;
        foreach (var folder in plainFolders)
        {
            between = between.Length == 0 ? folder : $"{between}/{folder}";
            if (_files.Contains(between))
            {
                return (FolderRefusal.Bad, null, null); // a folder where a file is already
            }
        }

        var arriving = relative + FolderInbox.PartSuffix;
        if (_files.Contains(relative) || _folders.Contains(relative) || _files.Contains(arriving) || _folders.Contains(arriving))
        {
            return (FolderRefusal.Bad, null, null); // received before, a folder there, or something in the way of its .part
        }

        var final = Path.Combine([Part, .. plainFolders, plainName]);
        if (!Path.GetFullPath(final).StartsWith(Path.GetFullPath(Part) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return (FolderRefusal.Leaves, null, null);
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(final)!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return (FolderRefusal.Disk, null, null);
        }

        between = string.Empty;
        foreach (var folder in plainFolders)
        {
            between = between.Length == 0 ? folder : $"{between}/{folder}";
            _folders.Add(between);
        }

        _files.Add(relative);
        Admitted++;
        AdmittedBytes += size;
        return (FolderRefusal.None, final + FolderInbox.PartSuffix, final);
    }

    /// <summary>A file arrived whole and was named.</summary>
    public void Arrive(long size, bool marked)
    {
        Arrived++;
        ArrivedBytes += size;
        AllMarked &= marked;
    }

    /// <summary>
    /// The end: every file the <c>folder</c> message said arrived, with its bytes, else <see langword="null"/>. Then the
    /// directory gets a free name by a move that never replaces (tried again with another name if one came in its way).
    /// Throws what the move throws.
    /// </summary>
    public string? Finish()
    {
        if (Arrived != Files || ArrivedBytes != Size)
        {
            return null;
        }

        for (var attempt = 0; ; attempt++)
        {
            var final = FolderInbox.Unique(_target, _name, isFolder: true, own: Part);
            try
            {
                Directory.Move(Part, final);
                return final;
            }
            catch (IOException) when (attempt < 2 && (File.Exists(final) || Directory.Exists(final)))
            {
                // Something took the name between the look and the move: another name.
            }
        }
    }

    /// <summary>Nothing of it stays, as far as it can be removed (a file a scanner holds stays, in a <c>.part</c> directory).</summary>
    public void Remove()
    {
        try
        {
            if (!Directory.Exists(Part))
            {
                return;
            }

            foreach (var file in Directory.EnumerateFiles(Part, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(Part, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Diagnostics.AppLog.Default.Warning("Direct", $"A folder that did not arrive could not be removed whole: {ex.Message}");
        }
    }

    /// <summary>A part no sender makes: empty, <c>.</c>, <c>..</c>, or with a separator of either kind in it.</summary>
    private static bool Leaves(string part) =>
        part.Length is 0 or > FileMessages.MaxNameLength || part is "." or ".." || part.Contains('\\', StringComparison.Ordinal) || part.Contains('/', StringComparison.Ordinal);

    /// <summary>
    /// A part Windows keeps as sent (review 64 Q3): no colon (an alternate stream), no trailing dot or space, and not a
    /// device name with or without an extension. Other characters Windows forbids become <c>_</c> by <see cref="FolderInbox.PlainName"/>.
    /// </summary>
    private static bool IsKeepable(string part) =>
        !part.Contains(':', StringComparison.Ordinal)
        && !part.EndsWith('.') && !part.EndsWith(' ')
        && !FileNames.IsDeviceName(part);
}
