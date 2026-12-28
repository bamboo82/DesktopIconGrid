using System.IO;
using System.Runtime.InteropServices;
using DesktopIconGrid.Core.Drives;
using DesktopIconGrid.Services;
using Microsoft.Win32;
using Xunit.Abstractions;

namespace DesktopIconGrid.App.Tests;

/// <summary>0.20.0 plan 52 WP1: one real virtual drive to a temporary folder, made and removed, and its label.</summary>
[Collection(WpfWindowsCollection.Name)]
public sealed class WindowsDriveMakerTests(ITestOutputHelper output)
{
    [Fact]
    public async Task A_real_virtual_drive_is_made_labelled_and_removed()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var maker = new WindowsDriveMaker();
        var free = "ZYXWVUTSRQPONMLKJIHGFE".Where(letter => maker.Look(letter).Owner == DriveOwner.None).ToList();
        if (free.Count == 0)
        {
            return; // no letter is free here
        }

        Assert.Equal(DriveOwner.Disk, maker.Look(Path.GetTempPath()[0]).Owner);
        var folder = Directory.CreateTempSubdirectory("dig-drive-").FullName;
        File.WriteAllText(Path.Combine(folder, "here.txt"), "x");
        var mapping = DriveMapping.Make(free[0], folder, "Grid test")!;
        var desk = new DriveDesk(maker);
        try
        {
            Assert.True((await desk.ConnectAsync(mapping)).Ok);
            Assert.True(File.Exists(mapping.Drive + @"\here.txt"));
            Assert.Equal(DriveStateKind.Connected, DriveState.Of(mapping, maker.Look(mapping.Letter)).Kind);
            var (key, value) = WindowsDriveMaker.LabelKey(mapping);
            using (var label = Registry.CurrentUser.OpenSubKey(key))
            {
                Assert.Equal("Grid test", label!.GetValue(value));
            }

            var info = default(FileInfoOfShell);
            SHGetFileInfo(mapping.Drive + "\\", 0, ref info, (uint)Marshal.SizeOf<FileInfoOfShell>(), 0x200); // SHGFI_DISPLAYNAME
            output.WriteLine($"The shell calls it: {info.DisplayName}");

            TryLabelKeys(mapping);

            // Another path's definition is not ours to remove.
            var other = mapping with { Path = Path.GetTempPath().TrimEnd('\\') };
            Assert.Equal(DriveFailure.LetterTaken, (await desk.DisconnectAsync(other)).Failure);
            Assert.NotEqual(0, maker.Remove(other, force: false));
            Assert.True(File.Exists(mapping.Drive + @"\here.txt"));

            Assert.True((await desk.DisconnectAsync(mapping)).Ok);
            Assert.Equal(DriveOwner.None, maker.Look(mapping.Letter).Owner);
            using var after = Registry.CurrentUser.OpenSubKey(key);
            Assert.Null(after?.GetValue(value));
        }
        finally
        {
            maker.Remove(mapping, force: false);
            maker.Label(mapping, string.Empty);
            Directory.Delete(folder, recursive: true);
        }

        Assert.Equal(DriveFailure.NoFolder, (await desk.ConnectAsync(mapping)).Failure); // the folder is gone
    }

    /// <summary>
    /// Which per-user key the shell takes a virtual drive's name from (plan 52, question 1): each tried alone, the name read
    /// by a new process, so nothing cached answers. It only prints; the maker's own key follows from it.
    /// </summary>
    private void TryLabelKeys(DriveMapping mapping)
    {
        const string Explorer = @"Software\Microsoft\Windows\CurrentVersion\Explorer\";
        new WindowsDriveMaker().Label(mapping, string.Empty);
        output.WriteLine($"no key: {NameInANewProcess(mapping)}");
        foreach (var (path, value) in new[]
        {
            ($@"Software\Classes\Applications\Explorer.exe\Drives\{mapping.Letter}\DefaultLabel", string.Empty),
            ($@"{Explorer}DriveIcons\{mapping.Letter}\DefaultLabel", string.Empty),
            ($@"{Explorer}MountPoints2\{mapping.Letter}", "_LabelFromReg"),
            ($@"{Explorer}MountPoints2\{mapping.Letter}", "_LabelFromDesktopINI"),
        })
        {
            using (var key = Registry.CurrentUser.CreateSubKey(path))
            {
                key.SetValue(value, "Tried");
            }

            output.WriteLine($"{path} [{value}]: {NameInANewProcess(mapping)}");
            using (var key = Registry.CurrentUser.OpenSubKey(path, writable: true))
            {
                key!.DeleteValue(value, throwOnMissingValue: false);
            }
        }

        new WindowsDriveMaker().Label(mapping, mapping.Label);
    }

    private static string NameInANewProcess(DriveMapping mapping)
    {
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell.exe")
        {
            ArgumentList = { "-NoProfile", "-Command", $"(New-Object -ComObject Shell.Application).NameSpace('{mapping.Drive}\\').Self.Name" },
            RedirectStandardOutput = true,
            CreateNoWindow = true,
        })!;
        var name = process.StandardOutput.ReadToEndAsync();
        return process.WaitForExit(30_000) ? name.Result.Trim() : "(no answer)";
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileInfoOfShell
    {
        public nint Icon;
        public int IconIndex;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string TypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHGetFileInfoW", ExactSpelling = true)]
    private static extern nint SHGetFileInfo(string path, uint attributes, ref FileInfoOfShell info, uint size, uint flags);
}
