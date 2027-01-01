using System.Diagnostics;
using System.IO;
using DesktopIconGrid.Core.Plugins;
using DesktopIconGrid.Core.Plugins.Hosting;
using DesktopIconGrid.Core.Tests.Plugins.Hosting;
using DesktopIconGrid.Services;

namespace DesktopIconGrid.App.Tests;

/// <summary>
/// The bar's exe as a plugin's host, for real (0.21.0 plan 56): the one beside these tests, or the published one
/// <c>DIG_PLUGIN_HOST</c> names, as CI does for both single-file forms. The plugins are packed, installed and approved first.
/// </summary>
[Collection("This device")]
public sealed class PluginHostProcessTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static readonly string? Published = Environment.GetEnvironmentVariable("DIG_PLUGIN_HOST");

    private static string Program => string.IsNullOrEmpty(Published) ? Path.Combine(AppContext.BaseDirectory, "DesktopIconGrid.exe") : Published;

    private static HostWorld World(TimeProvider? time = null) => new(time, folder => new PluginProcess(Program, folder));

    /// <summary>A tile of the test plugin that did what it says.</summary>
    private static Guid Run(HostWorld world, string what)
    {
        if (world.Store.List().Count == 0)
        {
            world.Install(BuiltPlugins.Test);
            world.Runner.Begin();
        }

        var tile = world.AddTest(what);
        world.UntilState(tile, PluginTileState.Running);
        world.Until(() => world.Runner.ViewOf(tile).Face is not null, () => "no face");
        Assert.True(world.Runner.Click(tile));
        return tile;
    }

    private static PluginProcess ProcessOf(HostWorld world) => (PluginProcess)world.Processes.Last();

    private static string DataOf(HostWorld world, string file) => Path.Combine(world.Data, PluginRunner.DataName, "com.example.test", file);

    /// <summary>Moves the runner's clock on, as quickly as the real host answers its pings.</summary>
    private static async Task Advance(HostWorld world, ManualTime time, int seconds)
    {
        for (var i = 0; i < seconds; i++)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            await world.Runner.IdleAsync();
            for (var wait = 0; wait < 200 && world.Runner.IsAsked("com.example.test"); wait++)
            {
                await Task.Delay(10);
            }
        }
    }

    [Fact]
    public void The_sample_runs_in_a_process_of_its_own_which_ends_with_the_bar()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var world = World();
        world.Install(BuiltPlugins.Sample);
        var watch = Stopwatch.StartNew();
        world.Runner.Begin();
        var tile = world.AddTile("plugin:com.example.clock-words/words", ("style", "digits"));
        world.Until(() => world.Runner.ViewOf(tile) is { State: PluginTileState.Running, Face.Pixels.Length: 48 * 48 * 4 }, () => "no face");
        output.WriteLine($"{Program}: the first face after {watch.ElapsedMilliseconds} ms, private memory {ProcessOf(world).PrivateBytes >> 20} MB");
        using var host = Process.GetProcessById(ProcessOf(world).Id);
        Assert.NotEqual(Environment.ProcessId, host.Id);
        Assert.Equal(0, host.MainWindowHandle);
        world.Runner.Dispose();
        Assert.True(host.WaitForExit(1000));
        Assert.Contains("Plugin com.example.clock-words: plugin> Goodbye", world.Lines());
    }

    [Fact]
    public void The_host_loads_nothing_of_wpf_or_the_bar_and_its_command_line_says_nothing()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var world = World();
        world.UntilText(Run(world, "assemblies"), "written");
        var loaded = File.ReadAllLines(DataOf(world, "assemblies.txt"));
        output.WriteLine($"{loaded.Length}: {string.Join(' ', loaded)}");
        Assert.DoesNotContain(loaded, name => name.StartsWith("Presentation", StringComparison.Ordinal) || name is "WindowsBase" or "System.Xaml" or "System.Windows.Forms" or "SIPSorcery" or "System.Speech");
        Assert.Equal(["DesktopIconGrid", "DesktopIconGrid.Core", "DesktopIconGrid.Plugin.Abstractions"], loaded.Where(name => name.StartsWith("DesktopIconGrid", StringComparison.Ordinal)).Order());

        world.UntilText(Run(world, "environment"), "written");
        var about = File.ReadAllLines(DataOf(world, "environment.txt"));
        Assert.Matches(@"--plugin-host""? ""?\d+""? ""?\d+""?\s*\z", about[0]);
        Assert.Equal(Path.Combine(world.Data, PluginRunner.DataName, "com.example.test"), about[1], ignoreCase: true);

        foreach (var name in new[] { "DesktopIconGrid.Core", "DesktopIconGrid", "SIPSorcery", "PresentationFramework" })
        {
            var tile = Run(world, "load:" + name);
            world.UntilText(tile, name == "PresentationFramework" ? "LOADED PresentationFramework" : "refused FileNotFoundException"); // the framework's own it may use
        }
    }

    [Theory]
    [InlineData("throw-later", "code 0xE0434352")]
    [InlineData("exit", "code 7")]
    [InlineData("overflow", "code 0xC00000")]
    public void A_host_that_falls_is_seen_at_once_and_started_again(string what, string code)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var world = World();
        var tile = Run(world, what);
        world.UntilLogged("Failed, and is started again: its process ended (" + code);
        if (what == "throw-later")
        {
            Assert.Contains(world.Lines(), line => line.Contains("thrown on a timer", StringComparison.Ordinal)); // its last words
        }

        world.Until(() => world.Processes.Count == 2, () => "not started again");
        world.UntilState(tile, PluginTileState.Running);
    }

    [Fact]
    public async Task A_host_that_hangs_is_ended_when_it_does_not_answer()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var time = new ManualTime();
        using var world = World(time);
        Run(world, "keys");
        await Advance(world, time, 35);
        Assert.Single(world.Processes); // one that answers runs on
        Run(world, "hang");
        using var host = Process.GetProcessById(ProcessOf(world).Id);
        await Advance(world, time, 22);
        world.UntilLogged("it did not answer for 10 seconds");
        Assert.True(host.WaitForExit(2000));
    }

    [Fact]
    public async Task A_host_that_takes_all_its_memory_lives_and_is_a_failure_after_a_minute()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var time = new ManualTime();
        using var world = World(time);
        Run(world, "allocate");
        world.UntilLogged("System.OutOfMemoryException"); // thrown in the call, which the host outlives
        var bytes = ProcessOf(world).PrivateBytes;
        output.WriteLine($"{bytes >> 20} MB");
        Assert.InRange(bytes, PluginRunner.NearLimit, PluginRunner.MostBytes);
        await Advance(world, time, 55);
        Assert.Single(world.Processes);
        await Advance(world, time, 8);
        world.UntilLogged("more than 280 MB");
    }

    [Fact]
    public async Task What_a_plugin_started_ends_with_it_and_its_files_are_free()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var world = World();
        var tile = Run(world, "start-child");
        world.Until(() => world.Runner.ViewOf(tile).Face?.Text?.StartsWith("child ", StringComparison.Ordinal) == true, () => "no child");
        using var child = Process.GetProcessById(int.Parse(world.Runner.ViewOf(tile).Face!.Text![6..], System.Globalization.CultureInfo.InvariantCulture));
        Assert.False(child.HasExited);
        Assert.False(world.Store.Remove("com.example.test")); // in use, and all of it is still there
        using (await world.Runner.HoldAsync("com.example.test"))
        {
            Assert.True(child.WaitForExit(2000));
            Assert.True(world.Store.Remove("com.example.test"));
        }

        Assert.Equal(PluginTileState.NotInstalled, world.StateOf(tile));
    }

    [Fact]
    public async Task A_build_folder_can_be_built_into_while_its_plugin_runs()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var time = new ManualTime();
        using var world = World(time);
        var folder = Path.Combine(world.Data, "build");
        foreach (var file in Directory.GetFiles(BuiltPlugins.Test, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(folder, Path.GetRelativePath(BuiltPlugins.Test, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        world.Rules = new PluginFolderRules(new PluginDrives(), []); // the real look at the drive
        Assert.Equal(PluginApproved.Kept, world.Trust.ApproveFolder(folder, "com.example.test", world.Rules));
        world.Choices = world.Choices with { BuildFolders = [folder] };
        world.Runner.Begin();
        var tile = world.AddTest("keys");
        world.UntilState(tile, PluginTileState.Running);

        var assembly = Path.Combine(folder, "lib", "TestPlugin.dll");
        var bytes = File.ReadAllBytes(assembly);
        File.Delete(assembly);
        File.WriteAllBytes(assembly, bytes);
        await Advance(world, time, 3);
        world.Until(() => world.Processes.Count == 2, () => "the new build was not taken");
        world.UntilState(tile, PluginTileState.Running);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1")]
    [InlineData("one two")]
    [InlineData("0 0")]
    [InlineData("1 2 3")]
    public void Wrong_arguments_end_with_a_code_and_no_window(string arguments)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var process = Process.Start(new ProcessStartInfo(Program, $"{PluginHostMain.Argument} {arguments}") { UseShellExecute = false })!;
        Assert.True(process.WaitForExit(15_000));
        Assert.Equal(PluginHostMain.WrongArguments, process.ExitCode);
    }

    [Fact]
    public void An_exe_in_a_folder_with_a_space_and_chinese_characters_is_a_host_too()
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(Published))
        {
            return; // the single file is easily copied
        }

        var folder = Directory.CreateTempSubdirectory("dig 圖示 格線 ").FullName;
        try
        {
            var program = Path.Combine(folder, "圖示 格線.exe");
            File.Copy(Published, program);
            using var world = new HostWorld(null, working => new PluginProcess(program, working));
            world.UntilText(Run(world, "keys"), "None");
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                output.WriteLine(ex.Message);
            }
        }
    }

    private static ProcessStartInfo Ping(bool isByShell) => new("ping.exe", "-n 60 127.0.0.1") { UseShellExecute = isByShell, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };

    /// <summary>Whether a pipe ends when its one writer here lets go, while a program runs that was started when its end could be inherited.</summary>
    private static async Task<bool> EndsDespite(Func<ProcessStartInfo, Process?> start, bool isByShell)
    {
        using var pipe = new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.In, HandleInheritability.Inheritable);
        using var program = start(Ping(isByShell))!;
        try
        {
            pipe.DisposeLocalCopyOfClientHandle();
            return await Task.WhenAny(Task.Run(() => pipe.ReadByte()), Task.Delay(1500)) is Task<int>;
        }
        finally
        {
            program.Kill();
            program.WaitForExit();
        }
    }

    /// <summary>What <see cref="Core.Launching.ProcessLauncher"/> believes of Windows: only a start without the shell inherits.</summary>
    [Fact]
    public async Task A_start_by_the_shell_inherits_nothing_and_one_without_it_does()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Assert.True(await EndsDespite(Process.Start, isByShell: true));
        Assert.False(await EndsDespite(Process.Start, isByShell: false));
    }

    [Fact]
    public async Task Programs_started_beside_hosts_hold_none_of_their_pipes()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var stop = new CancellationTokenSource();
        var others = new System.Collections.Concurrent.ConcurrentBag<Process>();
        var starting = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested && others.Count < 150)
            {
                others.Add(Core.Launching.ProcessLauncher.StartNow(Ping(isByShell: false))!);
            }
        });
        try
        {
            var hosts = Enumerable.Range(0, 20).Select(_ => new PluginProcess(Program, Path.GetTempPath())).ToList();
            await stop.CancelAsync();
            await starting;
            output.WriteLine($"{others.Count} programs beside {hosts.Count} hosts");
            Assert.NotEmpty(others);
            foreach (var host in hosts)
            {
                host.End();
                Assert.True(host.HasEnded(TimeSpan.FromSeconds(5)));
                var read = Task.Run(() => host.FromHost.ReadByte());
                Assert.True(await Task.WhenAny(read, Task.Delay(3000)) == read, "its pipe is held open by another program");
                Assert.Equal(-1, await read);
                host.Dispose();
            }
        }
        finally
        {
            await stop.CancelAsync();
            await starting;
            foreach (var other in others)
            {
                other.Kill();
                other.Dispose();
            }
        }
    }

    /// <summary>The start has a Main of our own now: the bar's way through it still gives a bar.</summary>
    [Fact]
    public void Started_as_ever_the_program_is_the_bar()
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(Published))
        {
            return; // a copy that is portable, which only the single file can be
        }

        var folder = Directory.CreateTempSubdirectory("dig-bar-").FullName;
        var program = Path.Combine(folder, "DesktopIconGrid.exe");
        foreach (var file in Directory.GetFiles(Path.GetDirectoryName(Published)!))
        {
            File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
        }

        File.WriteAllText(Path.Combine(folder, "portable.txt"), ".");
        using var bar = Process.Start(new ProcessStartInfo(program, "--hidden") { UseShellExecute = false })!;
        try
        {
            var log = Path.Combine(folder, "logs", "app.log");
            string Text()
            {
                try
                {
                    return File.Exists(log) ? File.ReadAllText(log) : "no log";
                }
                catch (IOException)
                {
                    return "being written";
                }
            }

            for (var i = 0; i < 300 && !bar.HasExited && !Text().Contains("Started hidden", StringComparison.Ordinal); i++)
            {
                Thread.Sleep(100);
            }

            Assert.False(bar.HasExited, Text());
            Assert.Contains("Started hidden", Text(), StringComparison.Ordinal);
            Assert.DoesNotContain("[Error", Text(), StringComparison.Ordinal);
        }
        finally
        {
            bar.Kill();
            bar.WaitForExit();
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                output.WriteLine(ex.Message); // the scanner has it: the machine is thrown away
            }
        }
    }

    [Fact]
    public void A_plugins_secret_opens_under_its_own_purpose_only()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var kept = new DpapiSecretProtector(DpapiSecretProtector.PluginSecrets).Protect("鑰匙");
        Assert.Equal("鑰匙", new DpapiSecretProtector(DpapiSecretProtector.PluginSecrets).Unprotect(kept));
        Assert.Null(new DpapiSecretProtector(DpapiSecretProtector.Accounts).Unprotect(kept));
        Assert.DoesNotContain("鑰匙", kept, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("#80202020", "#F0F0F0", true)]
    [InlineData("#F3F3F3", "#FF1A1A1A", false)]
    public void A_themes_colours_are_told_without_their_opacity(string background, string text, bool isDark)
    {
        var palette = Core.Models.ThemeCatalog.Resolve(new Core.Models.LauncherSettings()) with { Background = background, Foreground = text, Accent = "#80112233" };
        var theme = PluginHosts.ThemeOf(palette);
        Assert.Equal((isDark, "#112233"), (theme.IsDark, theme.Accent));
        Assert.All([theme.Background, theme.Text, theme.Accent], color => Assert.Matches(@"\A#[0-9A-F]{6}\z", color));
    }
}
