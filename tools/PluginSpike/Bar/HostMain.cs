using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using PluginSpike.Contract;

namespace PluginSpike;

/// <summary>
/// The host's side: two inherited pipes, one thread that reads them, one that the plugin is called on. It writes no log, opens no
/// folder but the plugin's, and ends when its pipe does.
/// </summary>
internal sealed class HostMain : IPluginHost
{
    private readonly Stream _out;
    private readonly Lock _writing = new();
    private readonly BlockingCollection<Action> _calls = [];
    private readonly Dictionary<string, long> _shown = [];
    private readonly string _main;
    private readonly bool _fromStreams;
    private PluginContext? _context;
    private IPlugin? _plugin;
    private int _limitMilliseconds;

    private HostMain(Stream output, string main, bool fromStreams)
    {
        _out = output;
        _main = main;
        _fromStreams = fromStreams;
    }

    public string StartText { get; private set; } = "";

    /// <param name="args">The pipe to read, the pipe to write, the plugin's assembly, then <c>streams</c> and <c>stay</c> if wanted.</param>
    public static int Run(string[] args, long began)
    {
        if (args.Length < 3)
        {
            return 2; // no message box: nobody asked for a window
        }

        if (OperatingSystem.IsWindows())
        {
            Native.SetErrorMode(Native.NoErrorBoxes); // a plugin's crash shows no window of Windows' own
        }

        using var input = new AnonymousPipeClientStream(PipeDirection.In, args[0]);
        using var output = new AnonymousPipeClientStream(PipeDirection.Out, args[1]);
        var host = new HostMain(output, args[2], args.Contains("streams"));
        new Thread(host.CallPlugin) { IsBackground = true, Name = "Plugin" }.Start();
        host.Say(new JsonObject { ["is"] = "here", ["at"] = began });
        host.Listen(input);
        if (args.Contains("stay"))
        {
            Thread.Sleep(Timeout.Infinite); // for the check: only the job may end this one
        }

        return 0;
    }

    public void Show(string text, int side, byte[]? pixels)
    {
        if (_limitMilliseconds > 0)
        {
            var now = Environment.TickCount64;
            if (_shown.TryGetValue("tile", out var last) && now - last < _limitMilliseconds)
            {
                return;
            }

            _shown["tile"] = now;
        }

        Say(new JsonObject { ["is"] = "face", ["text"] = text, ["side"] = side }, pixels);
    }

    private void Say(JsonObject message, byte[]? bytes = null)
    {
        var all = Wire.Pack(message, bytes);
        lock (_writing)
        {
            _out.Write(all);
        }
    }

    private void Listen(Stream input)
    {
        while (Wire.Read(input) is { } raw)
        {
            var (message, _) = Wire.Unpack(raw);
            var number = (int)message["n"]!;
            var text = (string?)message["text"] ?? "";
            switch ((string?)message["do"])
            {
                case "start":
                    StartText = text;
                    Do(number, () =>
                    {
                        Load();
                        return Invariant($"{_context!.ResolverState}");
                    });
                    break;
                case "call":
                    Do(number, () => _plugin!.Call(text));
                    break;
                case "limit":
                    Do(number, () => $"{_limitMilliseconds = int.Parse(text)}");
                    break;
                case "ping":
                    Do(number, () => "pong"); // on the plugin's thread: a call that hangs is seen
                    break;
                case "host":
                    Do(number, About);
                    break;
                case "found":
                    Do(number, () => string.Join(", ", _context!.Found));
                    break;
                case "unload":
                    Do(number, Unload);
                    break;
            }
        }
    }

    private static string Invariant(FormattableString text) => FormattableString.Invariant(text);

    private void Do(int number, Func<string> work) => _calls.Add(() =>
    {
        var answer = new JsonObject { ["is"] = "answer", ["n"] = number };
        try
        {
            answer["text"] = work();
        }
        catch (Exception ex)
        {
            answer["error"] = $"{ex.GetType().Name}: {ex.Message}";
        }

        Say(answer);
    });

    private void CallPlugin()
    {
        foreach (var call in _calls.GetConsumingEnumerable())
        {
            call();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Load()
    {
        _context = new PluginContext(_main, _fromStreams);
        var type = _context.LoadMain(_main).GetExportedTypes().Single(type => typeof(IPlugin).IsAssignableFrom(type));
        _plugin = (IPlugin)Activator.CreateInstance(type)!;
        _plugin.Start(this);
    }

    private static string About()
    {
        var loaded = AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetName().Name!).ToList();
        var wpf = loaded.Where(name => name.StartsWith("Presentation", StringComparison.Ordinal) || name is "WindowsBase" or "System.Xaml").ToList();
        return Invariant($"{loaded.Count} assemblies, of WPF: {(wpf.Count == 0 ? "none" : string.Join(' ', wpf))}; framework names known: {PluginContext.FrameworkCount}");
    }

    /// <summary>Lets go of the plugin and its context and says after how many collections it was gone.</summary>
    private string Unload()
    {
        var context = LetGo();
        var watch = Stopwatch.StartNew();
        for (var i = 1; i <= 20; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            if (!context.IsAlive)
            {
                return Invariant($"gone after {i} collections, {watch.ElapsedMilliseconds} ms");
            }

            Thread.Sleep(50);
        }

        return "STILL THERE after 20 collections";
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private WeakReference LetGo()
    {
        _plugin!.Stop();
        _plugin = null;
        var context = new WeakReference(_context);
        _context!.Unload();
        _context = null;
        return context;
    }
}
