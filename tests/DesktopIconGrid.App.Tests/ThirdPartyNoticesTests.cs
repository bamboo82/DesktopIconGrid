using System.IO;
using DesktopIconGrid.Core;
using DesktopIconGrid.Resources;
using DesktopIconGrid.ViewModels;

namespace DesktopIconGrid.App.Tests;

/// <summary>0.19.0 plan 44 WP1: the licences of what the program ships go next to it, and About opens them.</summary>
[Collection(WpfWindowsCollection.Name)]
public sealed class ThirdPartyNoticesTests(WpfThread wpf) : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("dig-notices-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void The_notices_are_next_to_the_program_with_the_engines_two_sections_and_each_package()
    {
        var path = Path.Combine(AppContext.BaseDirectory, LauncherViewModel.NoticesFileName);
        Assert.True(File.Exists(path), path);
        var text = File.ReadAllText(path);
        foreach (var expected in new[]
        {
            "## 1. BSD 3-Clause \"New\" or \"Revised\" License",
            "## 2. Additional Use Restriction",
            "SIPSorceryMedia.Abstractions 10.0.21",
            "BouncyCastle.Cryptography 2.7.0",
            "CommunityToolkit.HighPerformance 8.4.2",
            "Concentus 2.2.2",
            "SIPSorcery.WebSocketSharp 0.0.1",
            "Microsoft.Extensions.Logging.Abstractions 10.0.11",
            "DnsClient 1.8.0",
            "Apache License",
        })
        {
            Assert.Contains(expected, text, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("## 3. GNU Lesser", text, StringComparison.Ordinal); // FFmpeg's section: not shipped
    }

    [Fact]
    public void About_offers_the_notices_beside_OK_which_stays_the_default()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        wpf.Invoke(() =>
        {
            using var bar = new TestBar(_directory, new LauncherModel());
            bar.ViewModel.AboutCommand.Execute(null);
            Assert.StartsWith("Desktop Icon Grid ", Assert.Single(bar.Dialogs.Choices), StringComparison.Ordinal);
            Assert.Equal([Strings.Common_OK, Strings.About_Notices], bar.Dialogs.LastButtons);
            Assert.Empty(bar.Dialogs.Notices); // OK opens nothing
        });
    }
}
