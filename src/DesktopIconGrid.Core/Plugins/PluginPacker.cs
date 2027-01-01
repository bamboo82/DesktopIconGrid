using System.Buffers.Binary;
using System.Text;

namespace DesktopIconGrid.Core.Plugins;

/// <summary>
/// Makes a package from a folder laid out like one (<c>plugin.json</c>, <c>lib\</c>). The same files give the same bytes on any PC,
/// so two people can compare one SHA-256: the files in the order of their paths, one time for all, nothing of the PC it was made
/// on, and <b>not compressed</b>. Compressed bytes are the compressor's, and that changes with .NET and with the processor. It is
/// written here rather than by .NET's <c>ZipArchive</c>, which also writes down the system it ran on.
/// </summary>
public static class PluginPacker
{
    private const ushort Version = 20;
    private const ushort NamesAreUtf8 = 0x800;
    private const ushort Date = (1 << 5) | 1; // 1980-01-01, the first a zip can say

    private static readonly uint[] CrcTable = MakeCrcTable();

    public const string IconName = "icon.png";

    /// <summary>
    /// Packs <c>plugin.json</c>, <c>icon.png</c> and <c>lib\</c>, and nothing else that lies there: a source, a key, an editor's
    /// folder. In <c>lib\</c> no name that begins with a dot, and the <c>.pdb</c> files only when asked.
    /// </summary>
    /// <exception cref="PluginException">What it would make is no package the bar would take.</exception>
    /// <exception cref="IOException">The folder cannot be read, or the target not written.</exception>
    public static void Pack(string folder, string target, bool withSymbols = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        var package = Pack(Read(folder, withSymbols));
        PluginPackage.Open(new MemoryStream(package, writable: false)).Dispose(); // refused here rather than on the other PC
        var temporary = target + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, package);
            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    /// <summary>What <see cref="Pack(string, string, bool)"/> takes of a folder, read once.</summary>
    /// <exception cref="PluginException">Too many files, too many bytes, or a link.</exception>
    /// <exception cref="IOException">The folder cannot be read, or one of its files is being written.</exception>
    internal static List<(string Path, byte[] Bytes)> Read(string folder, bool withSymbols)
    {
        var files = new List<(string Path, byte[] Bytes)>();
        var left = PluginPackage.MaxBytes;
        foreach (var (path, file) in PluginFolder.Files(folder, path => IsPacked(path, withSymbols)))
        {
            if (files.Count == PluginPackage.MaxEntries)
            {
                throw new PluginException(PluginProblem.TooManyEntries, folder);
            }

            if ((left -= file.Length) < 0)
            {
                throw new PluginException(PluginProblem.TooLarge, path);
            }

            files.Add((path, File.ReadAllBytes(file.FullName)));
        }

        return files;
    }

    internal static bool IsPacked(string path, bool withSymbols) =>
        path is PluginManifest.FileName or IconName or PluginPackage.LibraryFolder
        || (path.StartsWith(PluginPackage.LibraryFolder, StringComparison.Ordinal) && !path.Contains("/.", StringComparison.Ordinal)
            && (withSymbols || !path.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)));

    internal static byte[] Pack(IEnumerable<(string Path, byte[] Bytes)> files)
    {
        using var zip = new MemoryStream();
        using var list = new MemoryStream();
        var count = 0;
        Span<byte> common = stackalloc byte[26];
        foreach (var (path, bytes) in files.OrderBy(file => file.Path, StringComparer.Ordinal))
        {
            var name = Encoding.UTF8.GetBytes(path);
            var at = (uint)zip.Position;
            var crc = Crc(bytes);

            // The part both headers share: version needed, flags, no compression, time, date, CRC, both sizes, name, no extra.
            common.Clear();
            BinaryPrimitives.WriteUInt16LittleEndian(common, Version);
            BinaryPrimitives.WriteUInt16LittleEndian(common[2..], NamesAreUtf8);
            BinaryPrimitives.WriteUInt16LittleEndian(common[8..], Date);
            BinaryPrimitives.WriteUInt32LittleEndian(common[10..], crc);
            BinaryPrimitives.WriteUInt32LittleEndian(common[14..], (uint)bytes.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(common[18..], (uint)bytes.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(common[22..], (ushort)name.Length);

            Number(zip, 0x04034B50, 4);
            zip.Write(common);
            zip.Write(name);
            zip.Write(bytes);

            Number(list, 0x02014B50, 4);
            Number(list, Version, 2); // made by: a plain DOS system, whatever this runs on
            list.Write(common);
            Number(list, 0, 10); // no comment, first disk, no attributes
            Number(list, at, 4);
            list.Write(name);
            count++;
        }

        var listAt = (uint)zip.Position;
        list.WriteTo(zip);
        Number(zip, 0x06054B50, 4);
        Number(zip, 0, 4);
        Number(zip, (uint)count, 2);
        Number(zip, (uint)count, 2);
        Number(zip, (uint)list.Length, 4);
        Number(zip, listAt, 4);
        Number(zip, 0, 2);
        return zip.ToArray();
    }

    private static void Number(Stream to, uint value, int bytes)
    {
        Span<byte> buffer = stackalloc byte[10];
        buffer.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, value);
        to.Write(buffer[..bytes]);
    }

    private static uint Crc(ReadOnlySpan<byte> bytes)
    {
        var crc = uint.MaxValue;
        foreach (var value in bytes)
        {
            crc = CrcTable[(byte)(crc ^ value)] ^ (crc >> 8);
        }

        return ~crc;
    }

    private static uint[] MakeCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var value = i;
            for (var bit = 0; bit < 8; bit++)
            {
                value = (value & 1) != 0 ? 0xEDB88320 ^ (value >> 1) : value >> 1;
            }

            table[i] = value;
        }

        return table;
    }
}
