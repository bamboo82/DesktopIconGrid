using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using DesktopIconGrid.Core.Plugins;
using static DesktopIconGrid.Core.Tests.Plugins.PluginSamples;

namespace DesktopIconGrid.Core.Tests.Plugins;

public sealed class PluginPackageTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("dig-package-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static PluginPackage Open(byte[] package) => PluginPackage.Open(new MemoryStream(package));

    private static PluginProblem Refused(byte[] package) => ProblemOf(() => Open(package).Dispose());

    /// <summary>A package as another program writes one, compressed.</summary>
    private static byte[] Zipped(params (string Path, byte[] Bytes)[] files)
    {
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in files)
            {
                using var stream = zip.CreateEntry(path, CompressionLevel.Optimal).Open();
                stream.Write(content);
            }
        }

        return bytes.ToArray();
    }

    private static readonly (string, byte[]) ManifestFile = ("plugin.json", Encoding.UTF8.GetBytes(Json));

    private static readonly (string, byte[]) Library = ("lib/Weather.dll", new byte[3000]);

    [Fact]
    public void The_packer_gives_the_same_bytes_always_and_everywhere()
    {
        var package = Package(more: ("lib/de/Weather.resources.dll", [1, 2, 3]));
        Assert.Equal(package, PluginPacker.Pack([("lib/de/Weather.resources.dll", [1, 2, 3]), ("lib/Weather.dll", "not really"u8.ToArray()), ManifestFile])); // whatever the order

        // Taken once: another .NET, system or processor must give this too, or two people cannot compare.
        Assert.Equal("6eadf15d31807efaecac8fd3426171a0002b37b0018db21423f5f0a4bf066ad9", Convert.ToHexStringLower(SHA256.HashData(PluginPacker.Pack([("plugin.json", "{}"u8.ToArray()), ("lib/天氣.dll", [0, 1, 2, 255])]))));

        using var zip = new ZipArchive(new MemoryStream(package)); // and other programs read it
        Assert.Equal(["lib/Weather.dll", "lib/de/Weather.resources.dll", "plugin.json"], zip.Entries.Select(entry => entry.FullName));
        Assert.All(zip.Entries, entry => Assert.Equal(1980, entry.LastWriteTime.Year));
        using var reader = new StreamReader(zip.GetEntry("lib/Weather.dll")!.Open());
        Assert.Equal("not really", reader.ReadToEnd());
    }

    [Fact]
    public void A_folder_is_packed_opened_and_unpacked_as_it_was()
    {
        var from = Path.Combine(_folder, "from");
        Directory.CreateDirectory(Path.Combine(from, "lib", "x64"));
        File.WriteAllText(Path.Combine(from, "plugin.json"), Json);
        File.WriteAllBytes(Path.Combine(from, "lib", "Weather.dll"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(from, "lib", "x64", "native.dll"), new byte[200_000]);
        var file = Path.Combine(_folder, "w" + PluginPackage.Extension);
        PluginPacker.Pack(from, file);
        var first = File.ReadAllBytes(file);
        File.SetLastWriteTimeUtc(Path.Combine(from, "plugin.json"), DateTime.UnixEpoch);
        PluginPacker.Pack(from, file);
        Assert.Equal(first, File.ReadAllBytes(file));
        Assert.Equal(2, Directory.GetFileSystemEntries(_folder).Length);

        using var package = PluginPackage.Open(file);
        Assert.Equal("com.example.weather", package.Manifest.Id);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(first)), package.Hash);
        Assert.Equal([("lib/Weather.dll", 3L), ("lib/x64/native.dll", 200_000L), ("plugin.json", (long)Json.Length + 4)], package.Files.Select(entry => (entry.Path, entry.Size))); // 天氣: 2 characters, 6 bytes
        var to = Path.Combine(_folder, "to");
        var hashes = package.UnpackTo(to);
        Assert.Equal(3, hashes.Count);
        Assert.Null(PluginStore.FirstChange(to, hashes));
        Assert.Null(PluginStore.FirstChange(from, hashes));
        Assert.Throws<IOException>(() => package.UnpackTo(to)); // over nothing
        if (OperatingSystem.IsWindows())
        {
            Assert.Throws<IOException>(() => File.WriteAllText(file, "x")); // what was looked at is what is installed
        }
    }

    [Fact]
    public void What_would_be_no_package_is_not_packed()
    {
        var from = Path.Combine(_folder, "from");
        Write(from, "plugin.json", Encoding.UTF8.GetBytes(Json));
        var target = Path.Combine(_folder, "w");
        Assert.Equal(PluginProblem.NoAssembly, ProblemOf(() => PluginPacker.Pack(from, target)));
        Write(Path.Combine(from, "lib"), "Weather.dll", []);
        var link = Path.Combine(from, "lib", "link.dll");
        try
        {
            File.CreateSymbolicLink(link, Path.Combine(_folder, "elsewhere"));
            Assert.Equal(PluginProblem.BadPath, ProblemOf(() => PluginPacker.Pack(from, target)));
            File.Delete(link);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Windows may not let this user make links.
        }

        Assert.False(File.Exists(target));
        PluginPacker.Pack(from, target);
        Assert.True(File.Exists(target));
    }

    [Fact]
    public void Another_programs_zip_is_taken_and_its_empty_folders_left_out()
    {
        using var package = Open(Zipped(("lib/", []), ManifestFile, Library));
        Assert.Equal(2, package.Files.Count);
        var hashes = package.UnpackTo(Path.Combine(_folder, "x"));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(new byte[3000])), hashes["lib/Weather.dll"]);
    }

    [Theory]
    [InlineData("../a")]
    [InlineData("lib/../../a")]
    [InlineData("lib/./a")]
    [InlineData("/a")]
    [InlineData("//server/a")]
    [InlineData("lib//a")]
    [InlineData("C:/a")]
    [InlineData("lib/a.txt:stream")]
    [InlineData("lib\\a")]
    [InlineData("lib/a.")]
    [InlineData("lib/a ")]
    [InlineData("lib /a")]
    [InlineData(" a")]
    [InlineData("lib/NUL")]
    [InlineData("lib/com1.dll")]
    [InlineData("CON/a")]
    [InlineData("lib/a?")]
    [InlineData("lib/a\u0001")]
    [InlineData("lib/a\u202Elld.exe")]
    [InlineData("LIB/weather.DLL")]
    [InlineData("Plugin.json")]
    [InlineData("lib/Weather.dll/a")]
    [InlineData("lib")]
    public void A_bad_path_refuses_the_whole_package(string path)
    {
        Assert.Equal(PluginProblem.BadPath, Refused(Package(more: (path, [1]))));
        Assert.Equal(PluginProblem.BadPath, Refused(Zipped(ManifestFile, Library, (path, [1]))));
    }

    [Fact]
    public void Long_and_folder_paths_are_bad_too()
    {
        Assert.Equal(PluginProblem.BadPath, Refused(Package(more: (new string('a', 151), [1]))));
        Assert.Equal(PluginProblem.BadPath, Refused(Package(more: ("../", []))));
        Assert.Equal(PluginProblem.BadPath, Refused(Package(more: ("data/", [1])))); // a folder with a content
        Open(Package(more: (new string('a', 150), [1]))).Dispose();
    }

    [Fact]
    public void Without_a_manifest_or_its_assembly_it_is_refused()
    {
        Assert.Equal(PluginProblem.NoManifest, Refused(Zipped(Library)));
        Assert.Equal(PluginProblem.NoManifest, Refused(Zipped(Library, ("lib/plugin.json", ManifestFile.Item2))));
        Assert.Equal(PluginProblem.NoAssembly, Refused(Zipped(ManifestFile, ("Weather.dll", []))));
        Assert.Equal(PluginProblem.BadManifest, Refused(Package("{}"u8.ToArray())));
        Assert.Equal(PluginProblem.TooLarge, Refused(Zipped(Library, ("plugin.json", new byte[PluginManifest.MaxBytes + 1]))));
    }

    [Fact]
    public void The_entries_are_counted()
    {
        (string, byte[])[] More(int count) => [.. Enumerable.Range(0, count).Select(i => ($"data/{i}", Array.Empty<byte>()))];
        using (var full = Open(Package(more: More(498))))
        {
            Assert.Equal(500, full.Files.Count);
        }

        Assert.Equal(PluginProblem.TooManyEntries, Refused(Package(more: More(499))));
    }

    [Fact]
    public void Something_that_is_no_zip_or_hides_something_is_refused()
    {
        var good = Package();
        Assert.Equal(PluginProblem.NoZip, Refused([]));
        Assert.Equal(PluginProblem.NoZip, Refused(new byte[1000]));
        Assert.Equal(PluginProblem.NoZip, Refused(good[..^1]));
        Assert.Equal(PluginProblem.NoZip, Refused([.. good, 0])); // something after it
        Assert.Equal(PluginProblem.NoZip, Refused([0, .. good])); // or before

        // A list that says it has fewer entries than it has, or more.
        foreach (var says in new ushort[] { 1, 3 })
        {
            var lying = good.ToArray();
            BinaryPrimitives.WriteUInt16LittleEndian(lying.AsSpan(lying.Length - 14), says);
            BinaryPrimitives.WriteUInt16LittleEndian(lying.AsSpan(lying.Length - 12), says);
            Assert.Equal(PluginProblem.NoZip, Refused(lying));
        }

        Assert.Equal(PluginProblem.NotReadable, ProblemOf(() => PluginPackage.Open(Path.Combine(_folder, "none"))));
    }

    [Fact]
    public void A_file_over_the_limit_is_not_even_looked_at()
    {
        var path = Path.Combine(_folder, "big");
        using (var file = new FileStream(path, FileMode.Create))
        {
            file.SetLength(PluginPackage.MaxBytes + 1);
        }

        Assert.Equal(PluginProblem.TooLarge, ProblemOf(() => PluginPackage.Open(path)));
    }

    [Fact]
    public void What_is_unpacked_is_counted_and_not_believed()
    {
        var zeros = new byte[70 << 20]; // three of them pack to almost nothing
        Assert.Equal(PluginProblem.TooLarge, Refused(Zipped(ManifestFile, Library, ("a", zeros), ("b", zeros), ("c", zeros))));

        // The same with a list that says each is one byte long: no more than it says gets out.
        var lying = Zipped(ManifestFile, Library, ("a", zeros), ("b", zeros), ("c", zeros));
        for (var i = 0; i < lying.Length - 46; i++)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(lying.AsSpan(i)) == 0x02014B50 && BinaryPrimitives.ReadUInt32LittleEndian(lying.AsSpan(i + 24)) == zeros.Length)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(lying.AsSpan(i + 24), 1);
            }
        }

        using var package = Open(lying);
        Assert.Equal(1, package.Files.Single(file => file.Path == "a").Size);
        var to = Path.Combine(_folder, "x");
        package.UnpackTo(to);
        Assert.Equal(package.Files.Sum(file => file.Size), Directory.GetFiles(to, "*", SearchOption.AllDirectories).Sum(file => new FileInfo(file).Length));
    }

    [Fact]
    public void The_shared_name_says_what_is_in_the_file()
    {
        var (manifest, hash) = (Manifest, new string('a', 15) + "b" + new string('0', 48));
        var name = PluginPackage.SharedName(manifest, hash);
        Assert.Equal("Weather-1.2.0-aaaaaaaaaaaaaaab.digplugin", name);
        Assert.True(PluginPackage.IsNameOf(name, manifest, hash, isShared: true));
        Assert.True(PluginPackage.IsNameOf(name.ToUpperInvariant(), manifest, hash, isShared: true)); // Windows' names have no capitals
        Assert.True(PluginPackage.IsNameOf("another-name-1.2.0-aaaaaaaaaaaaaaab.digplugin", manifest, hash, isShared: true));
        foreach (var other in new[] { "Weather-1.2.0-aaaaaaaaaaaaaaac.digplugin", "Weather-1.3.0-aaaaaaaaaaaaaaab.digplugin" })
        {
            Assert.False(PluginPackage.IsNameOf(other, manifest, hash, isShared: true));
            Assert.False(PluginPackage.IsNameOf(other, manifest, hash, isShared: false));
        }

        Assert.False(PluginPackage.IsNameOf("weather.digplugin", manifest, hash, isShared: true));
        Assert.True(PluginPackage.IsNameOf("weather.digplugin", manifest, hash, isShared: false));
        Assert.StartsWith("a_b-", PluginPackage.SharedName(manifest with { Name = new PluginText("a/b") }, hash), StringComparison.Ordinal);
    }
}
