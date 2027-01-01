namespace DesktopIconGrid.Core.Storage;

/// <summary>
/// Which of the layout's files one is: what the user is told about a bar that came from it, and what its copy in the history is
/// called. A copy can have been several, when they held the same.
/// </summary>
[Flags]
public enum LayoutFileKind
{
    /// <summary><c>layout.json</c>.</summary>
    Main = 1,

    /// <summary><c>layout.json.bak</c>: the layout before the last save.</summary>
    Backup = 2,

    /// <summary><c>layout.json.meanwhile</c>: the bar saved while <c>layout.json</c> had to be left alone.</summary>
    Meanwhile = 4,

    /// <summary><c>layout.json.chosen</c>: such a bar after the user chose it, until it can take the file's place.</summary>
    Chosen = 8,
}

/// <summary>
/// Every file operation of <see cref="LayoutStorage"/> and <see cref="LayoutHistory"/>, one method each, so that the tests can
/// have a file held by another program on every system, and end the program after any one of them (review 86).
/// </summary>
internal class LayoutFiles
{
    public static LayoutFiles Disk { get; } = new();

    /// <summary>
    /// Whether there is a file. False only when the place can be looked at and the file is not there: a drive that is not ready, a
    /// share that does not answer or a folder that may not be read throws, as <see cref="File.Exists"/> would call it "no file",
    /// and a bar on it a first start.
    /// </summary>
    /// <exception cref="IOException">The place cannot be reached.</exception>
    /// <exception cref="UnauthorizedAccessException">The place may not be looked at.</exception>
    public virtual bool IsThere(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException ex)
        {
            // No folder yet is a first start; no drive is a stick that is not in.
            return Path.GetPathRoot(path) is { Length: > 0 } root && !System.IO.Directory.Exists(root) ? throw new IOException(ex.Message, ex) : false;
        }
    }

    public virtual byte[] Read(string path) => File.ReadAllBytes(path);

    public virtual DateTime WrittenAt(string path) => File.GetLastWriteTimeUtc(path);

    /// <summary>Makes a new file and has it on the disk before it returns.</summary>
    public virtual void WriteNew(string path, byte[] bytes)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush(flushToDisk: true);
    }

    /// <summary>A copy at a name no file has.</summary>
    public virtual void Copy(string from, string to) => File.Copy(from, to);

    public virtual void Move(string from, string to, bool overwrite) => File.Move(from, to, overwrite);

    /// <summary>Puts <paramref name="from"/> in <paramref name="to"/>'s place, which becomes <paramref name="backup"/>.</summary>
    public virtual void Replace(string from, string to, string backup) => File.Replace(from, to, backup, ignoreMetadataErrors: true);

    public virtual void Delete(string path) => File.Delete(path);

    public virtual void MakeFolder(string folder) => System.IO.Directory.CreateDirectory(folder);

    /// <summary>The files of a folder whose names fit; none when there is no such folder.</summary>
    public virtual IReadOnlyList<string> List(string folder, string pattern) =>
        System.IO.Directory.Exists(folder) ? System.IO.Directory.GetFiles(folder, pattern) : [];

    public virtual IReadOnlyList<string> ListFolders(string folder, string pattern) =>
        System.IO.Directory.Exists(folder) ? System.IO.Directory.GetDirectories(folder, pattern) : [];

    public virtual void DeleteFolder(string folder) => System.IO.Directory.Delete(folder, recursive: true);

    /// <summary>A sharing or lock violation, which only another program's open file gives.</summary>
    public static bool IsHeldByAnother(Exception ex) =>
        ex is IOException && ((ex.HResult & 0xFFFF) is 32 or 33 || (!OperatingSystem.IsWindows() && ex.HResult == 11)); // EWOULDBLOCK, for the tests

    public static bool IsTrouble(Exception ex) => ex is IOException or UnauthorizedAccessException;
}
