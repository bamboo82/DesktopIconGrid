using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Plugins;
using DesktopIconGrid.Core.Plugins.Hosting;
using DesktopIconGrid.Core.Storage;
using DesktopIconGrid.Plugin;

namespace DesktopIconGrid.Core.Tests.Plugins.Hosting;

/// <summary>The parts of the host by themselves, and what may be in a message to one (plan 56).</summary>
[Collection("This device")]
public sealed class PluginHostingPartsTests
{
    private static readonly Guid One = Guid.NewGuid();
    private static readonly Guid Two = Guid.NewGuid();

    // ----- limits --------------------------------------------------------------------------------------------

    [Fact]
    public void A_pace_passes_the_first_at_once_then_four_a_second_and_always_the_last()
    {
        var time = new ManualTime();
        var passed = new List<(Guid, int)>();
        using var pace = new Pace<int>(time, (tile, value) => passed.Add((tile, value)));
        for (var i = 0; i < 100; i++)
        {
            pace.Offer(One, i);
            time.Advance(TimeSpan.FromMilliseconds(20)); // 50 a second for 2 seconds
        }

        Assert.InRange(passed.Count, 7, 9);
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal((One, 99), passed[^1]);
        Assert.InRange(passed.Count, 8, 9);

        passed.Clear();
        pace.Offer(One, 1);
        pace.Offer(Two, 2); // another tile's is its own
        pace.Offer(One, 3);
        pace.Forget(One); // gone: 3 goes nowhere
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal([(One, 1), (Two, 2)], passed);
    }

    [Fact]
    public void A_quota_is_free_again_as_time_goes()
    {
        var time = new ManualTime();
        var quota = new Quota(time, 2, TimeSpan.FromMinutes(1));
        Assert.True(quota.Take());
        time.Advance(TimeSpan.FromSeconds(30));
        Assert.True(quota.Take());
        Assert.False(quota.Take());
        time.Advance(TimeSpan.FromSeconds(30));
        Assert.True(quota.Take());
        Assert.False(quota.Take());
    }

    private static (AppLog Bar, PluginLog Plugin, Func<IReadOnlyList<LogEntry>> Own) LogAt(ManualTime time, string? file = null)
    {
        var log = new AppLog();
        if (file is not null)
        {
            log.AttachFile(file);
        }

        return (log, new PluginLog("com.example.a", log, time), () => log.Beside.SelectMany(own => own.Snapshot()).ToList());
    }

    [Fact]
    public void A_plugins_lines_are_printable_one_each_twenty_a_second_and_the_rest_is_said_once()
    {
        var time = new ManualTime();
        var (log, plugin, own) = LogAt(time);
        plugin.Plugin(false, "one\n2027-01-02 [Error] App: not the bar's\u202E\u0007\n\n" + new string('x', 600));
        Assert.Equal(["plugin> one", "plugin> 2027-01-02 [Error] App: not the bar's", "plugin> " + new string('x', PluginLog.MaxLine)], own().Select(entry => entry.Message));
        Assert.All(own(), entry => Assert.Equal(("Plugin com.example.a", null), (entry.Category, entry.Details)));

        for (var i = 0; i < 50; i++)
        {
            plugin.Plugin(true, $"{i}");
        }

        plugin.Bar("the bar's own are not counted");
        Assert.Equal(PluginLog.PerSecond, own().Count);
        plugin.Flush();
        Assert.Equal(PluginLog.PerSecond, own().Count); // its second is not over
        time.Advance(TimeSpan.FromSeconds(1));
        plugin.Flush();
        plugin.Flush();
        Assert.Equal("33 more line(s) in a second were left out", own()[^1].Message);
        plugin.Plugin(false, string.Empty, leftOut: 7); // what the host left out itself
        time.Advance(TimeSpan.FromSeconds(1));
        plugin.Flush();
        Assert.Equal("7 more line(s) in a second were left out", own()[^1].Message);
        Assert.Equal(PluginLog.PerSecond + 2, own().Count);
        Assert.Equal(PluginLog.MaxLast, plugin.Last.Count);
        Assert.Equal(["the bar's own are not counted"], log.Snapshot().Select(entry => entry.Message));
    }

    [Theory]
    [InlineData("Started: version 9.9")]
    [InlineData("\u202EEnded: no tile of it is left")]
    [InlineData("harmless\nNot started: its files are not the approved ones")]
    [InlineData("harmless\rStopped after 3 restarts")]
    [InlineData("harmless\u2028Failed, and is started again")]
    public void No_line_of_a_plugins_looks_like_one_of_the_bars(string forged)
    {
        var (log, plugin, own) = LogAt(new ManualTime());
        plugin.Plugin(false, forged);
        Assert.NotEmpty(own());
        Assert.All(own().Select(entry => entry.Message).Concat(plugin.Last), line => Assert.StartsWith(PluginLog.Mark, line));
        plugin.Bar("It had this opened: https://example.com/?a\nplugin> b");
        Assert.DoesNotContain(log.Snapshot(), entry => entry.Message.StartsWith(PluginLog.Mark, StringComparison.Ordinal) || entry.Message.Contains('\n'));
    }

    [Fact]
    public void A_plugin_that_never_stops_writing_leaves_the_bars_log_as_it_was()
    {
        var folder = Directory.CreateTempSubdirectory("dig-log-").FullName;
        try
        {
            var time = new ManualTime();
            var file = Path.Combine(folder, "app.log");
            var (log, plugin, own) = LogAt(time, file);
            log.Info("Sync", "the bar's own story");
            for (var second = 0; second < 1800; second++)
            {
                for (var i = 0; i < 25; i++)
                {
                    plugin.Plugin(true, $"{second} {i} " + new string('x', PluginLog.MaxLine));
                }

                time.Advance(TimeSpan.FromSeconds(1));
            }

            Assert.Equal(["the bar's own story", "It wrote 3000 lines within an hour; what it writes in the rest of that hour is left out"], log.Snapshot().Select(entry => entry.Message));
            Assert.Equal(2, File.ReadAllLines(file).Length);
            Assert.StartsWith("plugin> 1799 19 ", plugin.Last[^1], StringComparison.Ordinal); // its last words are kept all the same
            var files = Directory.GetFiles(Path.Combine(folder, "plugins", "com.example.a"));
            Assert.Equal(["plugin.log", "plugin.previous.log"], files.Select(Path.GetFileName).Order());
            Assert.All(files, path => Assert.InRange(new FileInfo(path).Length, 1, PluginLog.MaxFileBytes + 1000));

            time.Advance(TimeSpan.FromMinutes(31)); // the next hour
            plugin.Plugin(false, "again");
            Assert.Equal("plugin> again", own()[^1].Message);
            plugin.Bar("about it");
            Assert.EndsWith("Plugin com.example.a: about it", File.ReadAllLines(files.Single(path => path.EndsWith("plugin.log", StringComparison.Ordinal)))[^1]); // in both
            Assert.Equal("about it", log.Snapshot()[^1].Message);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // ----- what may be opened --------------------------------------------------------------------------------

    [Theory]
    [InlineData("https://example.com/a?b=c", "https://example.com/a?b=c")]
    [InlineData("HTTP://example.com", "http://example.com/")]
    [InlineData("https://", null)]
    [InlineData("", null)]
    [InlineData("example.com", null)]
    [InlineData("file:///etc/passwd", null)]
    [InlineData("ms-settings:", null)]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("notes.txt", null)]
    [InlineData("https://example.com/\u202Egpj.exe", null)]
    [InlineData("https://example.com/a\nb", null)]
    public void Only_a_page_or_a_full_path_is_opened(string target, string? opened) => Assert.Equal(opened, PluginOpenTarget.Of(target));

    [Fact]
    public void A_path_to_open_is_plain_and_whole()
    {
        var folder = Path.GetTempPath();
        Assert.Equal(Path.Combine(folder, "a.txt"), PluginOpenTarget.Of(Path.Combine(folder, "b", "..", "a.txt")));
        Assert.Null(PluginOpenTarget.Of(Path.Combine(folder, new string('x', PluginOpenTarget.MaxLength))));
        if (OperatingSystem.IsWindows())
        {
            Assert.All([@"\\?\C:\a.txt", @"\\.\C:\a.txt", "//./C:/a.txt", @"C:\a.txt:hidden", "C:a.txt", @"\a.txt"], path => Assert.Null(PluginOpenTarget.Of(path)));
            Assert.Equal(@"C:\a.txt", PluginOpenTarget.Of(@"C:/a.txt"));
            Assert.Equal(@"\\server\share\a.txt", PluginOpenTarget.Of(@"\\server\share\a.txt"));
        }
    }

    // ----- the thread and the copies -------------------------------------------------------------------------

    [Fact]
    public async Task Work_sent_to_the_plugins_thread_after_its_end_keeps_nobody_waiting()
    {
        var thread = new PluginThread(_ => { });
        var done = 0;
        thread.Send(_ => done++, null);
        Assert.True(thread.Finish(TimeSpan.FromSeconds(5)));
        await Task.Run(() => thread.Send(_ => done++, null)).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, done);

        var busy = new PluginThread(_ => { });
        busy.Do(() => Thread.Sleep(300));
        var sent = Task.Run(() => busy.Send(_ => done++, null));
        busy.Finish(TimeSpan.Zero);
        await sent.WaitAsync(TimeSpan.FromSeconds(5)); // it was there before the end, or not: it ends in both cases
    }

    [Fact]
    public void A_copy_that_cannot_be_finished_leaves_nothing()
    {
        if (!OperatingSystem.IsLinux())
        {
            return; // where a path has an end at 4096 characters
        }

        var folder = Directory.CreateTempSubdirectory("dig-copy-").FullName;
        try
        {
            var cache = folder;
            while (cache.Length < 4000)
            {
                cache = Path.Combine(cache, new string('c', Math.Clamp(4000 - cache.Length - 1, 1, 100)));
            }

            var source = Path.Combine(folder, "source");
            foreach (var file in Directory.GetFiles(BuiltPlugins.Test, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(source, Path.GetRelativePath(BuiltPlugins.Test, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }

            File.WriteAllText(Path.Combine(source, "lib", new string('z', 60)), "the last of them, and too long there");
            Directory.CreateDirectory(cache);
            Assert.ThrowsAny<IOException>(() => PluginBuildCopy.Make(source, cache));
            Assert.Empty(Directory.GetFileSystemEntries(cache));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>The host's files name nothing of the bar: one that did would bring its start into a plugin's process.</summary>
    [Fact]
    public void The_hosts_files_name_nothing_of_the_bar()
    {
        foreach (var file in new[]
        {
            "DesktopIconGrid/PluginHost/HostMode.cs", "DesktopIconGrid.Core/Plugins/Hosting/PluginHostMain.cs", "DesktopIconGrid.Core/Plugins/Hosting/PluginThread.cs",
            "DesktopIconGrid.Core/Plugins/Hosting/PluginLoadContext.cs", "DesktopIconGrid.Core/Plugins/Hosting/PluginWire.cs", "DesktopIconGrid.Core/Plugins/Hosting/Pace.cs", "DesktopIconGrid.Core/Plugins/Hosting/PluginQuotas.cs",
        })
        {
            var code = string.Join('\n', File.ReadLines(Path.Combine(BuiltPlugins.Root, "src", file)).Select(line => line.Split("//")[0]));
            foreach (var name in new[] { "AppLog", "DataLocation", "ThisDevice", "BarCommands", "AppPaths", "System.Windows", "LayoutStorage" })
            {
                Assert.False(System.Text.RegularExpressions.Regex.IsMatch(code, $@"\b{name}\b"), $"{file}: {name}");
            }
        }
    }

    /// <summary>Every program of the bar's goes through <see cref="DesktopIconGrid.Core.Launching.ProcessLauncher"/>, which waits while a host's pipes can be inherited.</summary>
    [Fact]
    public void No_program_is_started_past_the_launcher()
    {
        var files = new[] { "DesktopIconGrid", "DesktopIconGrid.Core" }.SelectMany(project => Directory.GetFiles(Path.Combine(BuiltPlugins.Root, "src", project), "*.cs", SearchOption.AllDirectories))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && Path.GetFileName(file) is not ("ProcessLauncher.cs" or "PluginProcess.cs"));
        Assert.All(files, file => Assert.DoesNotMatch(@"\bProcess\.Start\(|\bCreateProcess\b|new Process\b", string.Join('\n', File.ReadLines(file).Select(line => line.Split("//")[0]))));
    }

    [Theory]
    [InlineData(new byte[] { })]
    [InlineData(new byte[] { 5, 0 })]
    [InlineData(new byte[] { 5, 0, 0, 0, 1, 2 })]
    public void A_pipe_that_ends_in_the_middle_is_an_end(byte[] bytes) => Assert.Null(PluginWire.Read(new MemoryStream(bytes)));

    [Theory]
    [InlineData(new byte[] { 3, 0, 0, 0, 1, 2, 3 })]
    [InlineData(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF })]
    [InlineData(new byte[] { 1, 0, 0x10, 0 })]
    public void A_length_that_cannot_be_is_refused_before_anything_is_set_aside(byte[] bytes) => Assert.Throws<InvalidDataException>(() => PluginWire.Read(new MemoryStream(bytes)));

    [Fact]
    public void A_host_without_a_start_ends_with_a_code()
    {
        static int Run(byte[] input) => PluginHostMain.Run(new MemoryStream(input), new MemoryStream(), new HashSet<string>(), isOwnProcess: false);
        Assert.Equal(PluginHostMain.NotStarted, Run([]));
        var ping = new MemoryStream();
        PluginWire.Write(ping, PluginMessages.Write(new BarPing(1)));
        Assert.Equal(PluginHostMain.NotStarted, Run(ping.ToArray()));
    }

    // ----- what a host is told -------------------------------------------------------------------------------

    /// <summary>
    /// Every kind of message the bar has for a host is sent for real, in a data folder full of the bar's own secrets, and none of
    /// them is in the bytes. A new kind of message fails here until it is sent too.
    /// </summary>
    [Fact]
    public void No_message_to_a_host_has_a_secret_a_token_or_a_path_of_the_bars()
    {
        const string Mark = "NEVER-TELL";
        using var world = new HostWorld();
        foreach (var file in new[] { "accounts.json", "sync.json", "google-token.dat", "command-trust.json", "this-pc.json", "layout.json" })
        {
            File.WriteAllText(Path.Combine(world.Data, file), $$"""{ "{{Mark}}": "{{Mark}}" }""");
        }

        // A bar with a shortcut whose target and arguments the names do not give away, and a second plugin with secrets of its own.
        var model = new LauncherModel();
        var word = new ShortcutItem { Name = "Word", Location = $@"C:\{Mark}\word.exe", Parameters = Mark };
        model.Add(word);
        model.Add(new SpecialIconItem { Name = "Command", Kind = "command", Settings = { ["command"] = Mark } });
        world.Items.AddRange(PluginBarItems.Of(model));
        Assert.Equal([("Word", "shortcut"), ("Command", "special")], world.Items.Select(item => (item.Name, item.Kind)));

        world.Install(BuiltPlugins.Sample);
        world.Install(BuiltPlugins.Test);
        var other = world.AddTile("plugin:com.example.clock-words/words", ("caption", Mark + "-of-the-other"));
        world.KeepSecret(other, "code", Mark + "-code");
        world.Runner.Begin();
        world.UntilState(other, PluginTileState.Running);
        world.Sent.Clear();

        // Now everything the bar can say to the test plugin.
        var tile = world.AddTest("bar");
        world.KeepSecret(tile, "key", "its own");
        world.UntilState(tile, PluginTileState.Running);
        world.Runner.Click(tile);
        world.UntilText(tile, "Word=Shortcut Command=Tile");
        world.Until(() => world.Runner.ViewOf(tile).Menu.Count > 0, () => "no menu");
        world.Runner.ChooseMenuLine(tile, "one");
        world.Runner.Wheel(tile, 1);
        world.Runner.Drop(tile, ["dropped by the user"]);
        world.Runner.DropText(tile, "dropped too");
        foreach (var (what, shown) in new[] { ("secret:key", "secret of 7"), ($"launch:{word.Id}", "launched True") })
        {
            world.Set(tile, "plugin:com.example.test/shows", ("do", what));
            world.KeepSecret(tile, "key", "its own"); // with these settings
            world.UntilText(tile, "do " + what);
            world.Runner.Click(tile);
            world.UntilText(tile, shown);
        }

        world.Runner.LookChanged();
        world.UntilLogged("look: en");
        world.Until(() => Kinds(world).Contains("ping"), () => "no ping"); // after 10 seconds
        var second = world.AddTest("keys");
        world.UntilText(second, "do keys");
        world.Remove(tile); // not the last one: that would end the host instead
        world.Until(() => Kinds(world).Contains("tile-gone"), () => "the tile was not taken away");
        world.Runner.Dispose();

        var kinds = typeof(BarMessage).GetCustomAttributes<JsonDerivedTypeAttribute>().Select(type => (string)type.TypeDiscriminator!).ToList();
        Assert.Equal(typeof(BarMessage).Assembly.GetTypes().Count(type => type.BaseType == typeof(BarMessage)), kinds.Count);
        Assert.Equal(kinds.Order(), Kinds(world).Distinct().Order());

        var own = new[]
        {
            Path.Combine(world.Data, PluginStore.FolderName, "com.example.test"), Path.Combine(world.Data, PluginRunner.DataName, "com.example.test"),
        };
        foreach (var message in world.Sent)
        {
            var text = Encoding.UTF8.GetString(message);
            Assert.DoesNotContain(Mark, text, StringComparison.OrdinalIgnoreCase);
            foreach (var value in Texts(JsonOf(message)).Where(value => value.Contains(Path.DirectorySeparatorChar) || value.Contains(Path.GetTempPath(), StringComparison.Ordinal)))
            {
                Assert.Contains(own, folder => value.StartsWith(folder, StringComparison.Ordinal));
            }
        }

        // A secret is in the one answer to its own plugin's question, and nowhere else.
        Assert.Single(world.Sent, message => Encoding.UTF8.GetString(message).Contains("its own", StringComparison.Ordinal));
    }

    private static JsonElement JsonOf(byte[] message)
    {
        var length = BitConverter.ToInt32(message, 4);
        return JsonDocument.Parse(message.AsMemory(8, length)).RootElement;
    }

    private static IEnumerable<string> Kinds(HostWorld world) => world.Sent.Select(message => JsonOf(message).GetProperty("is").GetString()!);

    private static IEnumerable<string> Texts(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().SelectMany(member => Texts(member.Value).Prepend(member.Name)),
        JsonValueKind.Array => element.EnumerateArray().SelectMany(Texts),
        JsonValueKind.String => [element.GetString()!],
        _ => [],
    };

    /// <summary>
    /// The host's side is run before anything of the bar is touched, and must not touch it: a log file, a data folder and a device id
    /// are the bar's, and a command line is its user's.
    /// </summary>
    [Fact]
    public void The_hosts_side_names_nothing_of_the_bar()
    {
        var folder = Path.Combine(BuiltPlugins.Root, "src", "DesktopIconGrid.Core", "Plugins", "Hosting");
        foreach (var file in new[] { "PluginHostMain.cs", "PluginThread.cs", "PluginLoadContext.cs", "PluginWire.cs", "Pace.cs" })
        {
            var code = string.Join('\n', File.ReadLines(Path.Combine(folder, file)).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));
            foreach (var name in new[] { "AppLog", "DataLocation", "ThisDevice", "BarCommands", "LayoutStorage", "System.Windows" })
            {
                Assert.DoesNotContain(name, code, StringComparison.Ordinal);
            }
        }
    }

    // ----- the contract ------------------------------------------------------------------------------------------

    /// <summary>
    /// The contract cannot change by accident: this list is what plugins are built against. Whoever changes it raises
    /// <see cref="PluginApi.Version"/> unless it was never released.
    /// </summary>
    [Fact]
    public void The_contract_is_the_one_written_down()
    {
        Assert.Equal(PluginManifest.CurrentApi, PluginApi.Version);
        Assert.Equal(new Version(PluginApi.Version, 0, 0, 0), typeof(IBarPlugin).Assembly.GetName().Version);
        Assert.All(typeof(IBarPlugin).Assembly.GetReferencedAssemblies(), name => Assert.StartsWith("System.", name.Name));
        var members = typeof(IBarPlugin).Assembly.GetExportedTypes().OrderBy(type => type.Name, StringComparer.Ordinal).SelectMany(type =>
            type.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Where(member => member is not MethodInfo { IsSpecialName: true } && member.Name is not ("value__" or "Equals" or "GetHashCode" or "ToString" or "<Clone>$" or "Deconstruct"))
                .Select(member => $"{type.Name}: {member}").Order(StringComparer.Ordinal).Prepend(type.Name));
        var file = Path.Combine(BuiltPlugins.Root, "src", "DesktopIconGrid.Plugin.Abstractions", "Contract.txt");
        var now = string.Join('\n', members) + "\n";
        if (Environment.GetEnvironmentVariable("DIG_WRITE_CONTRACT") == "1")
        {
            File.WriteAllText(file, now);
        }

        Assert.Equal(File.ReadAllText(file).ReplaceLineEndings("\n"), now);
    }

    // ----- this PC's own -----------------------------------------------------------------------------------------

    [Fact]
    public void What_this_pc_chose_for_its_plugins_is_kept_apart_from_the_bar_and_normalized()
    {
        var folder = Directory.CreateTempSubdirectory("dig-this-pc-").FullName;
        var target = Directory.CreateTempSubdirectory("dig-other-pc-").FullName;
        var (id, isOwn) = (ThisDevice.Id, ThisDevice.IsOfThisMachine);
        try
        {
            (ThisDevice.Id, ThisDevice.IsOfThisMachine) = ("pc-a", true);
            var store = new LocalSettingsStore(Path.Combine(folder, LocalSettings.FileName));
            var full = Path.GetFullPath(folder);
            var chosen = new LocalSettings
            {
                DisabledPlugins = ["com.example.a", "com.example.a", "No Id", null!],
                PluginsPaused = true,
                PluginFolders = [full, "relative", full.ToUpperInvariant(), new string('x', 2000), null!],
                PluginBuildFolders = [full],
            };
            chosen.Normalize();
            Assert.True(store.Save(chosen));
            var read = store.Load().Clone();
            Assert.Equal(["com.example.a"], read.DisabledPlugins);
            Assert.True(read.PluginsPaused);
            Assert.Equal([full], read.PluginFolders);
            Assert.Equal([full], read.PluginBuildFolders);

            // Another PC with the same data folder has none of it, and no copy takes it along.
            ThisDevice.Id = "pc-b";
            Assert.Null(store.Load().PluginsPaused);
            Assert.Null(store.Load().PluginBuildFolders);
            new LayoutStorage(Path.Combine(folder, LayoutStorage.FileName)).Save(new LauncherLayout { Items = [new ShortcutItem { Name = "a", Location = "b" }] });
            File.WriteAllText(Path.Combine(folder, PluginSecrets.FileName), "{}");
            Assert.Null(DataImport.Run(folder, target, null, DateTimeOffset.Now).Problem);
            Assert.False(File.Exists(Path.Combine(target, LocalSettings.FileName)));
            Assert.False(File.Exists(Path.Combine(target, PluginSecrets.FileName)));
            var bar = File.ReadAllText(Path.Combine(folder, LayoutStorage.FileName));
            Assert.DoesNotContain("plugin", bar, StringComparison.OrdinalIgnoreCase); // what sync takes: the layout, and it has no place for them
        }
        finally
        {
            (ThisDevice.Id, ThisDevice.IsOfThisMachine) = (id, isOwn);
            Directory.Delete(folder, recursive: true);
            Directory.Delete(target, recursive: true);
        }
    }

    [Fact]
    public void Secrets_are_by_plugin_tile_and_field_and_go_with_the_plugin()
    {
        using var world = new HostWorld();
        var secrets = world.Secrets;
        Assert.True(secrets.Keep("com.example.a", One, "Key", "hidden-1", "s"));
        Assert.True(secrets.Keep("com.example.a", Two, "key", "hidden-2", "s"));
        Assert.True(secrets.Keep("com.example.ab", One, "key", "hidden-3", "s"));
        Assert.Equal(("hidden-1", "hidden-2", "hidden-3"), (secrets.Find("com.example.a", One, "KEY", "s"), secrets.Find("com.example.a", Two, "key", "s"), secrets.Find("com.example.ab", One, "key", "s")));
        Assert.Null(secrets.Find("com.example.a", One, "other", "s"));
        Assert.Equal(["key"], secrets.FieldsOf("com.example.a", One));
        Assert.DoesNotContain("hidden", File.ReadAllText(Path.Combine(world.Data, PluginSecrets.FileName)), StringComparison.Ordinal);
        Assert.False(secrets.Keep("com.example.a", One, "key", new string('x', PluginSecrets.MaxLength + 1), "s"));
        Assert.True(secrets.Keep("com.example.a", One, "key", string.Empty, "s")); // emptied is forgotten
        Assert.Null(secrets.Find("com.example.a", One, "key", "s"));
        Assert.True(secrets.ForgetPlugin("com.example.a"));

        // Kept for settings that were confirmed here, and given with no others until those are.
        secrets.Keep("com.example.d", One, "key", "typed", "mine");
        secrets.Keep("com.example.d", One, "pin", "typed-2", "mine");
        secrets.Keep("com.example.d", Two, "key", "another tile's", "mine");
        Assert.Equal((null, true, false), (secrets.Find("com.example.d", One, "key", "theirs"), secrets.IsHeld("com.example.d", One, "theirs"), secrets.IsHeld("com.example.d", One, "mine")));
        Assert.True(secrets.Confirm("com.example.d", One, "theirs"));
        Assert.Equal(("typed", "typed-2", null), (secrets.Find("com.example.d", One, "key", "theirs"), secrets.Find("com.example.d", One, "pin", "theirs"), secrets.Find("com.example.d", One, "key", "mine")));
        Assert.Equal("another tile's", secrets.Find("com.example.d", Two, "key", "mine"));

        // A tile that left the bar takes its own along, and nobody else's.
        secrets.Keep("com.example.c", One, "key", "stays", "s");
        secrets.Keep("com.example.c", Two, "key", "goes", "s");
        Assert.True(secrets.ForgetAllBut(new HashSet<Guid> { One }));
        Assert.Equal(("stays", null), (secrets.Find("com.example.c", One, "key", "s"), secrets.Find("com.example.c", Two, "key", "s")));
        Assert.True(secrets.ForgetPlugin("com.example.c"));
        Assert.Null(secrets.Find("com.example.a", Two, "key", "s"));
        Assert.Equal("hidden-3", secrets.Find("com.example.ab", One, "key", "s"));
        Assert.DoesNotContain("hidden", new BarSecret(1, "hidden").ToString(), StringComparison.Ordinal);
    }
}
