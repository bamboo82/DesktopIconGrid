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
    [InlineData("lib/NUL .txt")]
    [InlineData("lib/COM¹")]
    [InlineData("lib/lpt³.a.b")]
    [InlineData("lib/Weather.dll\U000E0061")] // a tag character: two files that look alike
    [InlineData("lib/Weather.dll\uFE0F")]
    [InlineData("lib/⚙\uFE0F.dll")]
    [InlineData("lib/\u3164")]
    public void A_bad_path_refuses_the_whole_package(string path)
    {
        Assert.Equal(PluginProblem.BadPath, Refused(Package(more: (path, [1]))));
        Assert.Equal(PluginProblem.BadPath, Refused(Zipped(ManifestFile, Library, (path, [1]))));
    }

    [Theory]
    [InlineData("lib/Ä.dll", "lib/ä.dll")]
    [InlineData("lib/Ж", "LIB/ж/a")]
    [InlineData("σ", "Σ")]
    public void Capitals_make_no_other_name_outside_ascii_either(string one, string other) =>
        Assert.Equal(PluginProblem.BadPath, Refused(Package(more: [(one, [1]), (other, [1])])));

    /// <summary>A package whose directory says zip64 sizes, written by hand: files whose sizes add up over what a number holds.</summary>
    internal static byte[] WithZip64Sizes(params long[] sizes)
    {
        using var zip = new MemoryStream();
        using var list = new MemoryStream();
        foreach (var (size, i) in sizes.Select((size, i) => (size, i)))
        {
            var name = Encoding.UTF8.GetBytes($"a{i}");
            var at = (uint)zip.Position;
            byte[] common = [20, 0, 0, 8, 0, 0, 0, 0, 33, 0, 0, 0, 0, 0];
            using (var writer = new BinaryWriter(zip, Encoding.UTF8, leaveOpen: true))
            {
                writer.Write(0x04034B50);
                writer.Write(common);
                writer.Write(0);
                writer.Write(0);
                writer.Write((ushort)name.Length);
                writer.Write((ushort)0);
                writer.Write(name);
            }

            using (var writer = new BinaryWriter(list, Encoding.UTF8, leaveOpen: true))
            {
                writer.Write(0x02014B50);
                writer.Write((ushort)45);
                writer.Write(common);
                writer.Write(0);
                writer.Write(uint.MaxValue); // "see the extra field"
                writer.Write((ushort)name.Length);
                writer.Write((ushort)12);
                writer.Write(new byte[10]);
                writer.Write(at);
                writer.Write(name);
                writer.Write((ushort)1);
                writer.Write((ushort)8);
                writer.Write(size);
            }
        }

        var listAt = (uint)zip.Position;
        list.WriteTo(zip);
        using (var writer = new BinaryWriter(zip, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(0x06054B50);
            writer.Write(0);
            writer.Write((ushort)sizes.Length);
            writer.Write((ushort)sizes.Length);
            writer.Write((uint)list.Length);
            writer.Write(listAt);
            writer.Write((ushort)0);
        }

        return zip.ToArray();
    }

    /// <summary>Review 85 P1: the sum of the sizes was more than a number holds, and ended the look into every folder.</summary>
    [Fact]
    public void Sizes_beyond_any_number_are_refused_as_too_large()
    {
        Assert.Equal(PluginProblem.TooLarge, Refused(WithZip64Sizes(long.MaxValue, long.MaxValue)));
        Assert.Equal(PluginProblem.TooLarge, Refused(WithZip64Sizes(PluginPackage.MaxUnpackedBytes + 1)));
        Assert.NotEqual(PluginProblem.NoManifest, Refused(WithZip64Sizes(-1)));
    }

    /// <summary>No byte of a package, made into another, gives anything but a package or a refusal.</summary>
    [Fact]
    public void Whatever_the_bytes_are_it_opens_or_is_refused()
    {
        var good = Zipped(ManifestFile, ("lib/Weather.dll", [1, 2, 3]));
        for (var at = 0; at < good.Length; at++)
        {
            foreach (var value in new byte[] { 0, 1, 0x7F, 0x80, 0xFF })
            {
                var bad = good.ToArray();
                bad[at] = value;
                try
                {
                    using var package = Open(bad);
                    package.UnpackTo(Path.Combine(_folder, $"{at}-{value}"));
                }
                catch (PluginException)
                {
                    // refused
                }
            }
        }
    }

    [Fact]
    public void A_link_in_a_package_is_a_plain_file_here()
    {
        using var bytes = new MemoryStream();
        bytes.Write(Package(more: ("lib/link", "/etc/passwd"u8.ToArray())));
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Update, leaveOpen: true))
        {
            zip.GetEntry("lib/link")!.ExternalAttributes = unchecked((int)0xA1FF0000); // as Unix marks one
        }

        using var package = Open(bytes.ToArray());
        package.UnpackTo(Path.Combine(_folder, "x"));
        var file = new FileInfo(Path.Combine(_folder, "x", "lib", "link"));
        Assert.Null(file.LinkTarget);
        Assert.Equal("/etc/passwd", File.ReadAllText(file.FullName));
    }

    /// <summary>A stranger's text in a refusal goes to the log and the window.</summary>
    [Fact]
    public void A_refusal_holds_no_line_break_nothing_hidden_and_200_characters()
    {
        var refusal = Assert.Throws<PluginException>(() => Open(Package(more: ("a\n2027-01-01 [Error] \u202Efake" + new string('x', 5000), [1]))).Dispose());
        Assert.Equal(PluginProblem.BadPath, refusal.Problem);
        Assert.StartsWith("a2027-01-01 [Error] fake", refusal.Detail, StringComparison.Ordinal);
        Assert.Equal(200, refusal.Detail.Length);
        Assert.DoesNotContain('\n', refusal.Message);
        Assert.InRange(refusal.Message.Length, 200, 230);
    }

    private sealed class FaultyStream(byte[] bytes) : MemoryStream(bytes)
    {
        public bool IsBroken { get; set; }

        public override int Read(byte[] buffer, int offset, int count) => IsBroken ? throw new IOException("bad sector") : base.Read(buffer, offset, count);

        public override int Read(Span<byte> buffer) => IsBroken ? throw new IOException("bad sector") : base.Read(buffer);
    }

    [Fact]
    public void A_read_that_fails_while_hashing_or_copying_is_a_refusal()
    {
        var file = new FaultyStream(Package());
        using var package = PluginPackage.Open(file);
        file.IsBroken = true;
        Assert.Equal(PluginProblem.NotReadable, ProblemOf(() => _ = package.Hash));
        Assert.Equal(PluginProblem.NotReadable, ProblemOf(() => package.CopyTo(new MemoryStream())));
    }

    [Fact]
    public void The_packer_takes_what_a_plugin_is_and_leaves_what_lies_about()
    {
        var from = Path.Combine(_folder, "from");
        foreach (var path in new[] { "plugin.json", "icon.png", "lib/Weather.dll", "lib/Weather.pdb", "lib/.secret", "lib/.vs/a", "key.pfx", "readme.txt", ".git/config", "obj/a.dll" })
        {
            var file = Path.Combine(from, path);
            Write(Path.GetDirectoryName(file)!, Path.GetFileName(file), path == "plugin.json" ? ManifestFile.Item2 : [1]);
        }

        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(Path.Combine(from, "elsewhere"), "/"); // not even looked at
        }

        string[] Packed(bool withSymbols)
        {
            PluginPacker.Pack(from, Path.Combine(_folder, "p"), withSymbols);
            using var package = PluginPackage.Open(Path.Combine(_folder, "p"));
            return [.. package.Files.Select(file => file.Path)];
        }

        Assert.Equal(["icon.png", "lib/Weather.dll", "plugin.json"], Packed(false));
        Assert.Equal(["icon.png", "lib/Weather.dll", "lib/Weather.pdb", "plugin.json"], Packed(true));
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
