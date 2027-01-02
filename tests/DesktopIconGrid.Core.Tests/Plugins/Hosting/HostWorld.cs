using System.IO; // for the App tests, which share this file
using System.Collections.Concurrent;
using System.IO.Pipes;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Drives;
using DesktopIconGrid.Core.Plugins;
using DesktopIconGrid.Core.Plugins.Hosting;
using DesktopIconGrid.Core.SpecialIcons;
using DesktopIconGrid.Core.Sync;

namespace DesktopIconGrid.Core.Tests.Plugins.Hosting;

/// <summary>The plugins built with the tests.</summary>
internal static class BuiltPlugins
{
#if DEBUG
    private const string Configuration = "Debug";
#else
    private const string Configuration = "Release";
#endif

    public static string Root { get; } = FindRoot();

    public static string Sample => Path.Combine(Root, "samples", "ClockWords", "bin", "plugin", Configuration);

    public static string Test => Path.Combine(Root, "tests", "DesktopIconGrid.TestPlugin", "bin", "plugin", Configuration);

    private static string FindRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "DesktopIconGrid.slnx")))
        {
            folder = folder.Parent ?? throw new InvalidOperationException("The tests do not run inside the repository");
        }

        return folder.FullName;
    }
}

/// <summary>A host on threads of this process: the real host's code over real pipes, without a process of its own.</summary>
internal sealed class InProcess : IPluginProcess
{
    private static readonly HashSet<string> Framework = [.. Directory.GetFiles(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "*.dll").Select(file => Path.GetFileNameWithoutExtension(file)!)];

    private readonly AnonymousPipeServerStream _to = new(PipeDirection.Out);
    private readonly AnonymousPipeServerStream _from = new(PipeDirection.In);
    private readonly Thread _thread;
    private volatile bool _isKilled;

    public InProcess(ConcurrentQueue<byte[]>? sent = null)
    {
        ToHost = sent is null ? _to : new Recorder(_to, sent);
        var input = new AnonymousPipeClientStream(PipeDirection.In, _to.ClientSafePipeHandle);
        var output = new AnonymousPipeClientStream(PipeDirection.Out, _from.ClientSafePipeHandle);
        _thread = new Thread(() =>
        {
            PluginHostMain.Run(input, output, Framework, isOwnProcess: false);
            output.Dispose();
            input.Dispose();
        }) { IsBackground = true };
        _thread.Start();
    }

    public Stream ToHost { get; }

    public Stream FromHost => _from;

    public long PrivateBytes => 0;

    public bool IsDebugged => false;

    public string Ending => "code 0";

    public bool HasEnded(TimeSpan wait) => _isKilled || _thread.Join(wait);

    public void End()
    {
        _isKilled = true;
        _to.Dispose(); // it ends by itself at this
    }

    public void Dispose() => _to.Dispose();

    private sealed class Recorder(Stream inner, ConcurrentQueue<byte[]> sent) : Stream
    {
        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush() => inner.Flush();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            sent.Enqueue(buffer.ToArray());
            inner.Write(buffer);
        }
    }
}

/// <summary>A process the test speaks for: what the bar sends is read by the test, and the host's words are the test's.</summary>
internal sealed class ScriptedProcess : IPluginProcess
{
    private readonly AnonymousPipeServerStream _to = new(PipeDirection.Out);
    private readonly AnonymousPipeServerStream _from = new(PipeDirection.In);
    private readonly AnonymousPipeClientStream _in;
    private readonly AnonymousPipeClientStream _out;
    private readonly BlockingCollection<BarMessage> _heard = [];
    private readonly ManualResetEventSlim _wasToldToStop = new();

    public ScriptedProcess()
    {
        _in = new AnonymousPipeClientStream(PipeDirection.In, _to.ClientSafePipeHandle);
        _out = new AnonymousPipeClientStream(PipeDirection.Out, _from.ClientSafePipeHandle);
        new Thread(() =>
        {
            while (PluginWire.Read(_in) is { } bytes)
            {
                var message = PluginMessages.FromBar(bytes)!;
                if (message is BarStop)
                {
                    _wasToldToStop.Set();
                }

                if (message is BarPing ping && AnswersPings)
                {
                    Say(new HostPong(ping.Number));
                }

                _heard.Add(message);
                while (IsDeaf && !IsEnded)
                {
                    Thread.Sleep(20);
                }
            }

            _heard.CompleteAdding();
        }) { IsBackground = true }.Start();
    }

    public Stream ToHost => _to;

    public Stream FromHost => _from;

    public long PrivateBytes { get; set; }

    public bool IsDebugged { get; set; }

    public string Ending => "code 7";

    public bool AnswersPings { get; set; }

    /// <summary>It uses all the time it is given to stop.</summary>
    public bool IsSlowToStop { get; set; }

    /// <summary>It reads nothing from now on.</summary>
    public bool IsDeaf { get; set; }

    public bool IsEnded { get; private set; }

    public bool WasEnded { get; private set; }

    public void Say(HostMessage message) => PluginWire.Write(_out, PluginMessages.Write(message));

    public void SayRaw(byte[] bytes)
    {
        _out.Write(bytes);
    }

    /// <summary>The next message of this kind; others before it are passed over.</summary>
    public T Hear<T>()
        where T : BarMessage
    {
        while (_heard.TryTake(out var message, TimeSpan.FromSeconds(10)))
        {
            if (message is T wanted)
            {
                return wanted;
            }
        }

        throw new InvalidOperationException($"no {typeof(T).Name} came");
    }

    /// <summary>It ends by itself.</summary>
    public void Crash()
    {
        IsEnded = true;
        _out.Dispose();
    }

    /// <summary>Takes its time to stop: it hears that it should, and is ended all the same.</summary>
    public bool HasEnded(TimeSpan wait)
    {
        if (IsSlowToStop && !IsEnded)
        {
            Thread.Sleep(wait);
        }

        return IsEnded || (_wasToldToStop.Wait(wait) && IsEnded);
    }

    public void End()
    {
        WasEnded = true;
        new Thread(() =>
        {
            // A process that is ended stops in the middle of a write. The test's thread cannot: what it still writes is taken.
            try
            {
                _from.CopyTo(Stream.Null);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                // Gone.
            }
        }) { IsBackground = true }.Start();
        Crash();
    }

    public void Dispose() => _to.Dispose();
}

/// <summary>A data folder, a store with approved plugins, a bar that writes down what it is asked, and a runner over them.</summary>
internal sealed class HostWorld : IPluginBar, IDisposable
{
    private readonly List<PluginBarTile> _tiles = [];

    public HostWorld(TimeProvider? time = null, Func<string, IPluginProcess>? start = null, bool hasHost = true)
    {
        Data = Directory.CreateTempSubdirectory("dig-host-").FullName;
        Store = new PluginStore(Data, PluginSamples.App);
        Secrets = new PluginSecrets(Memory = new ProtectedAccountMemory(Path.Combine(Data, PluginSecrets.FileName), new Reversed()));
        Runner = new PluginRunner(new PluginRunnerParts(Store, Trust, TileTrust, Secrets, () => Rules, () => Choices, this, !hasHost ? null : folder =>
        {
            WorkingFolders.Enqueue(folder);
            var process = start?.Invoke(folder) ?? new InProcess(Sent);
            Processes.Enqueue(process);
            return process;
        }, Data, Log, time ?? TimeProvider.System));
    }

    public string Data { get; }

    public PluginStore Store { get; }

    public PluginTrust Trust { get; } = new(null);

    public CommandTrust TileTrust { get; } = new(null);

    public IAccountMemory Memory { get; }

    public PluginSecrets Secrets { get; }

    public AppLog Log { get; } = new();

    public PluginRunner Runner { get; }

    public PluginFolderRules Rules { get; set; } = PluginSamples.Anywhere;

    public PluginChoices Choices { get; set; } = new(false, new HashSet<string>(), []);

    public ConcurrentQueue<IPluginProcess> Processes { get; } = [];

    public ConcurrentQueue<string> WorkingFolders { get; } = [];

    /// <summary>Every message to a host that is <see cref="InProcess"/>, as it went into the pipe.</summary>
    public ConcurrentQueue<byte[]> Sent { get; } = [];

    public ConcurrentQueue<string> Notices { get; } = [];

    public ConcurrentQueue<Guid> Launched { get; } = [];

    public List<BarItem> Items { get; } = [];

    public bool IsAdministrator { get; set; }

    public string Language { get; set; } = "en";

    public PluginTheme Theme { get; set; } = new(true, "#202020", "#FFFFFF", "#4CC2FF");

    public int PictureSize { get; set; } = 48;

    /// <summary>The name the next tile gets.</summary>
    public string TileName { get; set; } = "A tile";

    /// <summary>What the bar throws whatever it is asked, when it does.</summary>
    public Exception? Failure { get; set; }

    IReadOnlyList<BarItem> IPluginBar.Items => Failure is null ? Items : throw Failure;

    public ConcurrentQueue<string> Opened { get; } = [];

    public Task<bool> OpenAsync(string target)
    {
        Opened.Enqueue(target);
        return Failure is null ? Task.FromResult(true) : Task.FromException<bool>(Failure);
    }

    public Task<bool> LaunchAsync(Guid item)
    {
        Launched.Enqueue(item);
        return Failure is not null ? Task.FromException<bool>(Failure) : Task.FromResult(Items.Exists(other => other.Id == item && other.Kind == "shortcut"));
    }

    public void Notify(PluginManifest plugin, string title, string text) => Notices.Enqueue($"{plugin.Name.En}|{title}|{text}");

    /// <summary>Packs a build folder, installs it and, unless told otherwise, approves it.</summary>
    public InstalledPlugin Install(string folder, bool isApproved = true)
    {
        var file = Path.Combine(Data, "one" + PluginPackage.Extension);
        PluginPacker.Pack(folder, file);
        using var package = PluginPackage.Open(file);
        var (plugin, approval) = Store.Install(package);
        if (isApproved)
        {
            Trust.Approve(approval);
        }

        return plugin;
    }

    /// <summary>A tile of the test plugin's kind "shows" that does this at a click.</summary>
    public Guid AddTest(string what) => AddTile("plugin:com.example.test/shows", ("do", what));

    public Guid AddTile(string kind, params (string Name, string Value)[] settings) => Set(Guid.NewGuid(), kind, settings);

    public Guid Set(Guid id, string kind, params (string Name, string Value)[] settings)
    {
        _tiles.RemoveAll(tile => tile.Id == id);
        _tiles.Add(new PluginBarTile(id, kind, TileName, settings.ToDictionary(setting => setting.Name, setting => setting.Value)));
        Runner.SetTiles([.. _tiles]);
        return id;
    }

    /// <summary>As an OK in the tile's Properties: with the settings it has now.</summary>
    public void KeepSecret(Guid id, string field, string value)
    {
        var tile = _tiles.Single(tile => tile.Id == id);
        var kind = PluginTile.Parse(tile.Kind)!;
        Assert.True(Secrets.Keep(kind.Id, id, field, value, kind.HashOf(tile.Settings, null)!));
    }

    public void Remove(Guid id)
    {
        _tiles.RemoveAll(tile => tile.Id == id);
        Runner.SetTiles([.. _tiles]);
    }

    public void Idle() => Runner.IdleAsync().GetAwaiter().GetResult();

    public PluginTileState StateOf(Guid tile)
    {
        Runner.IdleAsync().GetAwaiter().GetResult();
        return Runner.ViewOf(tile).State;
    }

    public void UntilState(Guid tile, PluginTileState state) => Until(() => Runner.ViewOf(tile).State == state, () => $"{Runner.ViewOf(tile).State}, not {state}");

    public void UntilText(Guid tile, string text) => Until(() => Runner.ViewOf(tile).Face?.Text == text, () => $"\"{Runner.ViewOf(tile).Face?.Text}\", not \"{text}\"");

    public void UntilLogged(string text) => Until(() => Lines().Any(line => line.Contains(text, StringComparison.Ordinal)), () => $"no \"{text}\"");

    /// <summary>The lines of the bar's log and of each plugin's own.</summary>
    public IReadOnlyList<string> Lines() => [.. Log.Beside.Prepend(Log).SelectMany(log => log.Snapshot()).Select(entry => $"{entry.Category}: {entry.Message}")];

    public void Until(Func<bool> isSo, Func<string> what)
    {
        for (var i = 0; i < 1000 && !isSo(); i++)
        {
            Thread.Sleep(15);
        }

        Assert.True(isSo(), $"{what()}\n{string.Join('\n', Lines())}");
    }

    public void Dispose()
    {
        Runner.Dispose();
        for (var i = 0; ; i++)
        {
            try
            {
                Directory.Delete(Data, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && OperatingSystem.IsWindows())
            {
                // A plugin loaded in the tests' own process (InProcess) keeps its file until its context is collected, which is the
                // collector's to choose; a real host's files are free once it has ended, and its own tests look at that.
                if (i == 20)
                {
                    return;
                }

                GC.Collect();
                GC.WaitForPendingFinalizers();
                Thread.Sleep(10);
            }
        }
    }

    private sealed class Reversed : ISecretProtector
    {
        public string Protect(string secret) => new([.. secret.Reverse()]);

        public string? Unprotect(string protectedValue) => new([.. protectedValue.Reverse()]);
    }
}
