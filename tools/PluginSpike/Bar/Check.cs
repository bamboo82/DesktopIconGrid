using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PluginSpike;

/// <summary>Runs the trial's lines S0 to S3 and S5 to S7 by itself. No network, no question from Windows, nothing left behind.</summary>
internal sealed class Check(Action<string> write)
{
    private const long MostBytes = 400L << 20;
    private const string MainFile = "PluginSpike.Sample.dll";

    private readonly string _work = Path.Combine(Path.GetTempPath(), "PluginSpike-" + Guid.NewGuid().ToString("N")[..8]);
    private string _plugin = "";
    private int _wrong;

    public int Run(string[] args)
    {
        _plugin = args.Length > 0 ? Path.GetFullPath(args[0]) : Path.Combine(AppContext.BaseDirectory, "plugin");
        Say("--", $"{RuntimeInformation.OSDescription}, {RuntimeInformation.FrameworkDescription}, {Environment.ProcessorCount} processors, " +
            $"{(RuntimeEnvironment.GetRuntimeDirectory().StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase) ? "self-contained single file" : "framework-dependent")}, exe {new FileInfo(Environment.ProcessPath!).Length >> 20} MB");
        if (!File.Exists(Path.Combine(_plugin, MainFile)))
        {
            Say("--", $"no plugin in {_plugin}: see README.md");
            return 2;
        }

        Directory.CreateDirectory(_work);
        try
        {
            foreach (var (name, line) in new (string, Action)[] { ("S0", Loads), ("S1", Unloads), ("S2", Misbehaves), ("S3", Inherits), ("S3", DiesWithTheBar), ("S5", BringsItsOwn), ("S6", Floods), ("S7", RunsFromABuildFolder) })
            {
                try
                {
                    line();
                }
                catch (Exception ex)
                {
                    Must(name, false, $"the check itself failed: {ex}");
                }
            }
        }
        finally
        {
            try
            {
                Directory.Delete(_work, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Say("--", $"left behind: {_work} ({ex.GetType().Name})");
            }
        }

        Say("--", _wrong == 0 ? "done, nothing unexpected" : $"done, {_wrong} UNEXPECTED");
        return _wrong == 0 ? 0 : 1;
    }

    private void Say(string name, FormattableString text) => write($"{name}  {FormattableString.Invariant(text)}");

    private void Say(string name, string text) => write($"{name}  {text}");

    /// <summary>A line that must hold for the plan to hold.</summary>
    private void Must(string name, bool holds, FormattableString text) => Must(name, holds, FormattableString.Invariant(text));

    private void Must(string name, bool holds, string text)
    {
        _wrong += holds ? 0 : 1;
        write($"{name}  {(holds ? "ok" : "UNEXPECTED")}  {text}");
    }

    private string MainIn(string folder) => Path.Combine(folder, MainFile);

    private string Copy(string name)
    {
        var folder = Path.Combine(_work, name);
        foreach (var file in Directory.EnumerateFiles(_plugin, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(folder, Path.GetRelativePath(_plugin, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }

        return folder;
    }

    private static string Memory(int id)
    {
        using var process = Process.GetProcessById(id);
        return FormattableString.Invariant($"private {process.PrivateMemorySize64 / 1048576.0:0.0} MB, working set {process.WorkingSet64 / 1048576.0:0.0} MB");
    }

    // ---- S0 ----

    private void Loads()
    {
        using var job = new Job();
        for (var run = 1; run <= 3; run++)
        {
            using var host = new HostProcess(job, MainIn(_plugin), []);
            var resolver = host.Ask("start");
            var ready = host.MillisecondsSinceStart;
            Must("S0", !resolver.StartsWith("ERROR", StringComparison.Ordinal) && resolver is not ("GONE" or "NO ANSWER"), $"start {run}: our Main after {host.MillisecondsToMain:0} ms, plugin started after {ready:0} ms; AssemblyDependencyResolver: {resolver}");
            if (run > 1)
            {
                continue;
            }

            var where = host.Ask("call", "where");
            Must("S0", where.StartsWith("plugin; contract from Default", StringComparison.Ordinal), $"the plugin's context is {where}");
            var about = host.Ask("host");
            Must("S0", about.Contains("WPF: none", StringComparison.Ordinal), $"the host holds {about}");
            var own = host.Ask("call", "bars-own:PluginSpike");
            Must("S0", own.StartsWith("refused", StringComparison.Ordinal), $"the plugin asks for the bar's own assembly: {own}");
            Thread.Sleep(3000);
            Say("S0", $"one idle host alone: {Memory(host.Process.Id)}");
        }

        var hosts = Enumerable.Range(0, 4).Select(_ => new HostProcess(job, MainIn(_plugin), [])).ToList();
        try
        {
            hosts.ForEach(host => host.Ask("start"));
            Say("S0", $"four started at once: the last one's plugin after {hosts.Max(host => host.MillisecondsSinceStart):0} ms");
            Thread.Sleep(3000);
            foreach (var host in hosts)
            {
                Say("S0", $"an idle host of four: {Memory(host.Process.Id)}");
            }
        }
        finally
        {
            hosts.ForEach(host => host.Dispose());
        }
    }

    // ---- S1 ----

    private void Unloads()
    {
        using var job = new Job();
        foreach (var (name, calls) in new[] { ("nothing else done", Array.Empty<string>()), ("package and native DLL used", ["package", "native"]), ("a timer left running", ["keep-timer"]) })
        {
            var folder = Copy("unload-" + calls.Length + (calls.Contains("keep-timer") ? "t" : ""));
            using var host = new HostProcess(job, MainIn(folder), []);
            var start = host.Ask("start");
            var answers = calls.Select(call => host.Ask("call", call)).ToList();
            var unloaded = host.Ask("unload");
            var files = Directory.GetFiles(folder, "*", SearchOption.AllDirectories);
            var locked = files.Where(file => !Try(() => File.Delete(file))).Select(Path.GetFileName).ToList();
            Say("S1", $"{name} (start: {start}): the context is {unloaded}; files that cannot be deleted while the host lives: {(locked.Count == 0 ? "none" : string.Join(", ", locked))} of {files.Length}");
            host.Dispose();
            Must("S1", files.All(file => !File.Exists(file) || Try(() => File.Delete(file))), $"{name}: after the host ended every file could be deleted");
        }
    }

    private static bool Try(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // ---- S2 ----

    private void Misbehaves()
    {
        using var job = new Job(MostBytes);
        using (var host = new HostProcess(job, MainIn(_plugin), []))
        {
            var answer = host.Ask("start", "throw");
            Must("S2", answer.Contains("thrown in Start", StringComparison.Ordinal) && host.Ask("ping") == "pong", $"throws in Start: {answer}, after {host.MillisecondsSinceStart:0} ms from the start; the host lives");
        }

        Case("throws in a call", "throw", ends: false);
        Case("throws on a timer 300 ms later", "throw-later", ends: true);
        Case("exits the process", "exit", ends: true);
        Case("calls itself without end", "overflow", ends: true);
        Case($"allocates without end (job: {MostBytes >> 20} MB a process)", "allocate", ends: null);
        Case($"allocates native memory without end (job: {MostBytes >> 20} MB a process)", "allocate-native", ends: null);

        using (var host = new HostProcess(job, MainIn(_plugin), []))
        {
            host.Ask("start");
            var watch = Stopwatch.StartNew();
            var call = host.Ask("call", "hang", 100);
            var ping = host.Ask("ping", "", 2000);
            var seen = watch.ElapsedMilliseconds;
            host.Process.End();
            var ended = host.Process.HasEnded(5000);
            Must("S2", call == "NO ANSWER" && ping == "NO ANSWER" && ended, $"hangs in a call: a ping with 2 s to answer got none, seen after {seen} ms; ended from outside after {watch.ElapsedMilliseconds - seen} ms more");
        }

        void Case(string name, string what, bool? ends)
        {
            using var host = new HostProcess(job, MainIn(_plugin), []);
            host.Ask("start");
            var watch = Stopwatch.StartNew();
            var answer = host.Ask("call", what, 60_000);
            var answered = watch.ElapsedMilliseconds;
            var ended = ends == false ? host.Closed.Wait(1000) : host.Closed.Wait(5000);
            var at = watch.ElapsedMilliseconds;
            var code = ended && host.Process.HasEnded(5000) ? $"the pipe ended and the process with {host.Process.ExitCode}, after {at} ms" : $"the host lives, a ping gives {host.Ask("ping", "", 2000)}";
            Must("S2", ends is null || ended == ends, $"{name}: answer \"{answer}\" after {answered} ms; {code}; its memory at most {host.Process.PeakMegabytes} MB");
        }
    }

    // ---- S3 ----

    private void Inherits()
    {
        // Something every child would get that is made with "inherit handles": the check that looking finds it at all.
        using var bait = new FileStream(Path.Combine(_work, "bait"), FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Inheritable);
        using var job = new Job();
        foreach (var listed in new[] { true, false })
        {
            List<(nint Value, bool IsInheritable, int Known)> found = [];
            var isIn = false;
            using var host = new HostProcess(job, MainIn(_plugin), [], (made, pipes) =>
            {
                isIn = job.Has(made);
                found = made.Handles([.. pipes, bait.SafeFileHandle.DangerousGetHandle()]);
            }, listed);
            var inherited = found.Where(handle => handle.IsInheritable).ToList();
            var hasPipes = inherited.Any(handle => handle.Known == 0) && inherited.Any(handle => handle.Known == 1);
            var hasBait = found.Any(handle => handle.Known == 2);
            if (listed)
            {
                Must("S3", isIn, $"the job has the process before its first instruction: {isIn}");
                Must("S3", hasPipes && !hasBait && inherited.Count == 2, $"looked at from outside before its first instruction, with the list: {found.Count} handles, {inherited.Count} inherited, the two pipes {(hasPipes ? "among them" : "MISSING")}, an inheritable file of the bar's {(hasBait ? "TOO" : "not")}");
                Must("S3", host.Ask("start") == "works" || host.Ask("ping") == "pong", "and it answers over them");
            }
            else
            {
                Must("S3", hasBait, $"the same without the list, to see that the look finds it: {found.Count} handles, {inherited.Count} inherited, the bar's file {(hasBait ? "among them" : "NOT FOUND")}");
            }
        }
    }

    /// <summary>A second bar with two hosts that would stay without their pipe, and a program one of them started; this one kills that bar.</summary>
    private void DiesWithTheBar()
    {
        using var bar = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, ["--hold", _plugin]) { UseShellExecute = false, RedirectStandardOutput = true })!;
        var ids = (bar.StandardOutput.ReadLine() ?? "").Split(' ').Select(id => int.Parse(id, CultureInfo.InvariantCulture)).ToList();
        var children = ids.Select(Process.GetProcessById).ToList();
        children.ForEach(child => _ = child.SafeHandle); // opened now, so that no later process of the same number is meant
        var before = children.Count(child => !child.HasExited);
        using (var kill = Process.Start(new ProcessStartInfo("taskkill", ["/f", "/pid", $"{bar.Id}"]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!)
        {
            kill.WaitForExit();
        }

        bar.WaitForExit();
        var watch = Stopwatch.StartNew();
        var gone = children.Count(child => child.WaitForExit(5000));
        Must("S3", before == 3 && gone == 3, $"taskkill /f on a bar with two hosts that do not watch their pipe, and a program one plugin started: {before} lived before, {gone} were gone {watch.ElapsedMilliseconds} ms after the bar");
    }

    public static int Hold(string[] args)
    {
        var job = new Job();
        var main = Path.Combine(args[0], MainFile);
        var hosts = Enumerable.Range(0, 2).Select(_ => new HostProcess(job, main, ["stay"])).ToList();
        hosts.ForEach(host => host.Ask("start"));
        Console.WriteLine($"{hosts[0].Process.Id} {hosts[1].Process.Id} {hosts[0].Ask("call", "start-child")}");
        Thread.Sleep(Timeout.Infinite);
        GC.KeepAlive(job);
        return 0;
    }

    // ---- S5 ----

    private void BringsItsOwn()
    {
        using var job = new Job();
        using var host = new HostProcess(job, MainIn(_plugin), []);
        host.Ask("start");
        var bars = typeof(Microsoft.Extensions.Logging.ILogger).Assembly.GetName().Version;
        var package = host.Ask("call", "package");
        Must("S5", package.EndsWith("in plugin", StringComparison.Ordinal) && !package.StartsWith($"{bars}", StringComparison.Ordinal), $"Microsoft.Extensions.Logging.Abstractions: the plugin has {package}, the bar {bars}");
        var native = host.Ask("call", "native");
        Must("S5", native.Length > 0 && char.IsAsciiDigit(native[0]), $"a native DLL of a package (SQLite): {native}");
        Say("S5", $"found: {host.Ask("found")}");
    }

    // ---- S6 ----

    private void Floods()
    {
        // The bar's drawing thread, with one picture for each of four tiles.
        Dispatcher? drawing = null;
        WriteableBitmap[] tiles = [];
        var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            drawing = Dispatcher.CurrentDispatcher;
            tiles = [.. Enumerable.Range(0, 4).Select(_ => new WriteableBitmap(256, 256, 96, 96, PixelFormats.Bgra32, null))];
            ready.Set();
            Dispatcher.Run();
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();

        using var job = new Job();
        foreach (var (name, inBar, inHost, side) in new[]
        {
            ("text only, no limiter", false, false, 0),
            ("256 x 256, no limiter", false, false, 256),
            ("256 x 256, the limiter in the bar", true, false, 256),
            ("256 x 256, the limiter in the host and in the bar", true, true, 256),
        })
        {
            var (came, drawn, ticks, worst) = (0, 0, 0L, 0L);
            var hosts = Enumerable.Range(0, 4).Select(_ => new HostProcess(job, MainIn(_plugin), [])).ToList();
            try
            {
                for (var i = 0; i < 4; i++)
                {
                    var tile = tiles[i];
                    var last = -1000L;
                    hosts[i].Face = raw =>
                    {
                        Interlocked.Increment(ref came);
                        var now = Environment.TickCount64;
                        if (inBar && now - last < 250)
                        {
                            return;
                        }

                        last = now;
                        var began = Stopwatch.GetTimestamp();
                        var (message, bytes) = Wire.Unpack(raw);
                        var size = (int)message["side"]!;
                        drawing!.Invoke(() =>
                        {
                            _ = (string?)message["text"];
                            if (size == 256 && bytes.Length == size * size * 4)
                            {
                                tile.WritePixels(new(0, 0, size, size), bytes.ToArray(), size * 4, 0);
                            }
                        });
                        var took = Stopwatch.GetTimestamp() - began;
                        Interlocked.Increment(ref drawn);
                        Interlocked.Add(ref ticks, took);
                        InterlockedMax(ref worst, took);
                    };
                    hosts[i].Ask("start");
                    hosts[i].Ask("limit", inHost ? "250" : "0");
                }

                using var self = Process.GetCurrentProcess();
                var cpu = self.TotalProcessorTime;
                var hostsBefore = Cpu(hosts);
                var watch = Stopwatch.StartNew();
                var answers = Task.WhenAll(hosts.Select(host => Task.Run(() => host.Ask("call", $"flood:50:5:{side}", 60_000)))).GetAwaiter().GetResult();
                watch.Stop();
                self.Refresh();
                var used = (self.TotalProcessorTime - cpu).TotalMilliseconds / watch.ElapsedMilliseconds * 100;
                var hostsUsed = (Cpu(hosts) - hostsBefore) / watch.ElapsedMilliseconds * 100;
                Must("S6", answers.All(answer => answer.StartsWith("250 in", StringComparison.Ordinal)), $"{name}: 4 x 50 a second for {watch.ElapsedMilliseconds} ms (a plugin: {answers[0]}); {came} came, {drawn} drawn; the bar {used:0.0} % of one processor, the four hosts {hostsUsed:0.0} %; a drawn one took {ticks * 1000.0 / Stopwatch.Frequency / Math.Max(drawn, 1):0.00} ms, at worst {worst * 1000.0 / Stopwatch.Frequency:0.0} ms");
            }
            finally
            {
                hosts.ForEach(host => host.Dispose());
            }
        }

        drawing!.InvokeShutdown();

        static double Cpu(List<HostProcess> hosts) => hosts.Sum(host =>
        {
            using var process = Process.GetProcessById(host.Process.Id);
            return process.TotalProcessorTime.TotalMilliseconds;
        });
    }

    private static void InterlockedMax(ref long most, long value)
    {
        var seen = Volatile.Read(ref most);
        while (value > seen && Interlocked.CompareExchange(ref most, value, seen) is var now && now != seen)
        {
            seen = now;
        }
    }

    // ---- S7 ----

    private void RunsFromABuildFolder()
    {
        using var job = new Job();
        foreach (var (name, streams) in new[] { ("from its files", false), ("from streams", true) })
        {
            var folder = Copy(streams ? "build-streams" : "build-files");
            using var host = new HostProcess(job, MainIn(folder), streams ? ["streams"] : []);
            var start = host.Ask("start");
            var ready = host.MillisecondsSinceStart;
            Say("S7", $"loaded {name}: started after {ready:0} ms ({start}); {host.Ask("call", "where")}; package {host.Ask("call", "package")}; native {host.Ask("call", "native")}");

            // What a build does: it writes the new file over the old one.
            var files = Directory.GetFiles(folder, "*", SearchOption.AllDirectories);
            var locked = files.Where(file => !Try(() => File.Copy(Path.Combine(_plugin, Path.GetRelativePath(folder, file)), file, overwrite: true))).ToList();
            var renamed = locked.Where(file => Try(() => File.Move(file, file + ".old"))).ToList();
            Say("S7", $"loaded {name}: a build cannot write {(locked.Count == 0 ? "nothing: every file is free" : string.Join(", ", locked.Select(Path.GetFileName)))}; of those could be renamed: {renamed.Count}");
        }

        var build = Copy("build-shadow");
        var bytes = Directory.EnumerateFiles(build, "*", SearchOption.AllDirectories).Sum(file => new FileInfo(file).Length);
        var watch = Stopwatch.StartNew();
        var shadow = Copy("shadow");
        var copying = watch.Elapsed.TotalMilliseconds;
        using (var host = new HostProcess(job, MainIn(shadow), []))
        {
            var start = host.Ask("start");
            Say("S7", $"a copy of the folder: {bytes / 1048576.0:0.0} MB copied in {copying:0} ms, started after {host.MillisecondsSinceStart:0} ms ({start}); package {host.Ask("call", "package")}; native {host.Ask("call", "native")}");
            Must("S7", Directory.GetFiles(build, "*", SearchOption.AllDirectories).All(file => Try(() => File.Copy(Path.Combine(_plugin, Path.GetRelativePath(build, file)), file, overwrite: true))), "a copy of the folder: a build can write every file while the host runs");
        }

        Must("S7", Try(() => Directory.Delete(shadow, recursive: true)), "and the copy can be deleted when the host has ended");
    }
}
