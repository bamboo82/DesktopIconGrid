using System.Diagnostics;
using System.Runtime.InteropServices;
using DesktopIconGrid.Core.Sync;
using DesktopIconGrid.Core.Sync.Direct;
using Microsoft.Win32.SafeHandles;

namespace DesktopIconGrid.Core.Tests;

/// <summary>
/// What counts as a link (review 70 E1): a reparse point with a link target (a symbolic link, a junction or a mount
/// point), never the reparse point OneDrive puts on every file and folder it keeps.
/// </summary>
public sealed class FileLinksTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "dig-links-" + Guid.NewGuid().ToString("N"));

    public FileLinksTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Theory]
    [InlineData(FileAttributes.ReparsePoint, null, false)] // a OneDrive file: a reparse point without a link target
    [InlineData(FileAttributes.ReparsePoint | FileAttributes.Directory, null, false)] // a OneDrive folder
    [InlineData(FileAttributes.ReparsePoint | FileAttributes.Offline | (FileAttributes)0x400000, null, false)] // online-only, recalled when read
    [InlineData(FileAttributes.ReparsePoint, "C:\\Elsewhere\\file.txt", true)] // a symbolic link to a file
    [InlineData(FileAttributes.ReparsePoint | FileAttributes.Directory, "C:\\Elsewhere", true)] // a link or junction to a folder
    [InlineData(FileAttributes.Archive, null, false)]
    [InlineData(FileAttributes.Normal, "C:\\Elsewhere", false)] // a target without the attribute is no link
    public void A_link_is_a_reparse_point_with_a_link_target(FileAttributes attributes, string? target, bool isLink) =>
        Assert.Equal(isLink, FileLinks.IsLink(attributes, target));

    [Fact]
    public void Plain_files_and_folders_are_no_links_and_links_to_them_are()
    {
        var file = Path.Combine(_root, "plain.txt");
        File.WriteAllText(file, "x");
        var folder = Directory.CreateDirectory(Path.Combine(_root, "plain")).FullName;
        Assert.False(FileLinks.IsLink(new FileInfo(file)));
        Assert.False(FileLinks.IsLink(new DirectoryInfo(folder)));

        var fileLink = Path.Combine(_root, "file-link.txt");
        var folderLink = Path.Combine(_root, "folder-link");
        try
        {
            File.CreateSymbolicLink(fileLink, file);
            Directory.CreateSymbolicLink(folderLink, folder);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return; // Windows without the right to make symbolic links: checked where they can be made (Linux, the CI's admin)
        }

        Assert.True(FileLinks.IsLink(new FileInfo(fileLink)));
        Assert.True(FileLinks.IsLink(new DirectoryInfo(folderLink)));

        // A link whose target is gone is a link still.
        File.Delete(file);
        Assert.True(FileLinks.IsLink(new FileInfo(fileLink)));
    }

    /// <summary>
    /// On Windows: a junction (made without admin rights) is a link; a file with a reparse point of another kind (a tag
    /// of no Microsoft filter, as OneDrive's tags are no link either) is not, and a folder walk sends it.
    /// </summary>
    [Fact]
    public void On_windows_a_junction_is_a_link_and_another_reparse_point_is_a_file_to_send()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var tree = Directory.CreateDirectory(Path.Combine(_root, "Tree")).FullName;
        var outside = Directory.CreateDirectory(Path.Combine(_root, "Outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "secret.txt"), "s");
        File.WriteAllText(Path.Combine(tree, "plain.txt"), "p");
        var tagged = Path.Combine(tree, "tagged.txt");
        File.WriteAllText(tagged, "tagged");
        var junction = Path.Combine(tree, "junction");
        using (var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junction}\" \"{outside}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!)
        {
            mklink.StandardOutput.ReadToEnd();
            mklink.WaitForExit();
            Assert.Equal(0, mklink.ExitCode);
        }

        var error = Reparse.SetOtherTag(tagged);
        Assert.True(error == 0, $"FSCTL_SET_REPARSE_POINT failed with Windows error {error}");
        try
        {
            var taggedInfo = new FileInfo(tagged);
            Assert.True((taggedInfo.Attributes & FileAttributes.ReparsePoint) != 0);
            Assert.Null(taggedInfo.LinkTarget);
            Assert.False(FileLinks.IsLink(taggedInfo));
            Assert.True(FileLinks.IsLink(new DirectoryInfo(junction)));

            var walk = FolderSend.Walk(tree);

            Assert.Equal(["plain.txt", "tagged.txt"], walk.Files.Select(entry => entry.Name).Order());
            Assert.Equal(1, walk.Skipped);
        }
        finally
        {
            Reparse.Remove(tagged);
        }
    }

    /// <summary>Sets and takes off a reparse point of a tag no filter handles (Windows only).</summary>
    private static class Reparse
    {
        private const uint Tag = 0x00001234; // not a Microsoft tag (bit 31 clear), not a name surrogate (bit 29 clear)
        private const uint SetReparsePoint = 0x000900A4;
        private const uint DeleteReparsePoint = 0x000900AC;
        private const int HeaderSize = 24; // tag, data length, reserved, GUID
        private static readonly Guid Owner = new("6b1a7c38-2f0e-4c1e-9a44-1d3e5f7a9b20");

        public static int SetOtherTag(string path)
        {
            byte[] data = [1, 2, 3, 4];
            var buffer = new byte[HeaderSize + data.Length];
            BitConverter.TryWriteBytes(buffer.AsSpan(0, 4), Tag);
            BitConverter.TryWriteBytes(buffer.AsSpan(4, 2), (ushort)data.Length);
            Owner.TryWriteBytes(buffer.AsSpan(8, 16));
            data.CopyTo(buffer, HeaderSize);
            return Control(path, SetReparsePoint, buffer);
        }

        public static void Remove(string path)
        {
            var buffer = new byte[HeaderSize];
            BitConverter.TryWriteBytes(buffer.AsSpan(0, 4), Tag);
            Owner.TryWriteBytes(buffer.AsSpan(8, 16));
            Control(path, DeleteReparsePoint, buffer);
        }

        private static int Control(string path, uint code, byte[] buffer)
        {
            using var handle = CreateFileW(path, 0x80000000 | 0x40000000, 7, IntPtr.Zero, 3, 0x00200000 | 0x02000000, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                return Marshal.GetLastPInvokeError();
            }

            return DeviceIoControl(handle, code, buffer, buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero) ? 0 : Marshal.GetLastPInvokeError();
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, int inputSize, IntPtr output, int outputSize, out int returned, IntPtr overlapped);
    }
}
