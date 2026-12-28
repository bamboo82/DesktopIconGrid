using System.IO;
using DesktopIconGrid.Core.Drives;
using DesktopIconGrid.Services;
using Microsoft.Win32;

namespace DesktopIconGrid.App.Tests;

/// <summary>0.20.0 plan 52 WP1: one real virtual drive to a temporary folder, made and removed, and its label.</summary>
[Collection(WpfWindowsCollection.Name)]
public sealed class WindowsDriveMakerTests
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

            // As Explorer names it, asked of a new process, where nothing of this one is cached.
            Assert.StartsWith("Grid test", NameInANewProcess(mapping), StringComparison.Ordinal);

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
}
