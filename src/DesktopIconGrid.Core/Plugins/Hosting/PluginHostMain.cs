using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using DesktopIconGrid.Plugin;

namespace DesktopIconGrid.Core.Plugins.Hosting;

/// <summary>
/// The host's side: one plugin in a process of its own, with two pipes to the bar and nothing else. It writes no log file, reads
/// none of the bar's data and opens no folder but the plugin's; what it has to say goes to the bar. It ends when its pipe does.
/// <para>
/// The bar's exe runs it before anything of the bar is touched, so this file and those it uses name no <c>AppLog</c>, no data
/// location, no device and no command line (a test reads them for it).
/// </para>
/// </summary>
public sealed class PluginHostMain : IPluginHost, IBar
{
    /// <summary>The argument that makes the bar's exe a host; two pipe handles follow.</summary>
    public const string Argument = "--plugin-host";

    /// <summary>The exit code for wrong arguments. There is no window: nobody asked for one.</summary>
    public const int WrongArguments = 2;

    /// <summary>The bar said nothing, or something else than a start.</summary>
    public const int NotStarted = 3;

    /// <summary>How long a plugin has to stop.</summary>
    internal static readonly TimeSpan StopTime = TimeSpan.FromSeconds(2);

    private readonly Stream _output;
    private readonly IReadOnlySet<string> _framework;
    private readonly bool _isOwnProcess;
    private readonly BarStart _start;
    private readonly PluginThread _thread;
    private readonly Pace<PluginFace> _faces;
    private readonly Pace<IReadOnlyList<PluginMenuLine>> _menus;
    private readonly Lock _writing = new();
    private readonly ConcurrentDictionary<Guid, Tile> _tiles = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<BarMessage>> _asked = new();
    private readonly TaskScheduler _inOrder = new ConcurrentExclusiveSchedulerPair().ExclusiveScheduler;
    private readonly Dictionary<string, ITileFactory> _factories = [];
    private PluginManifest? _manifest;
    private PluginLoadContext? _context;
    private IBarPlugin? _plugin;
    private readonly PluginQuotas _quotas = new(TimeProvider.System);
    private readonly Lock _logGate = new();
    private long _logSecond = TimeProvider.System.GetTimestamp();
    private int _logged;
    private int _leftOut;
    private int _number;
    private bool _isDebugged;

    private PluginHostMain(Stream output, IReadOnlySet<string> framework, bool isOwnProcess, BarStart start)
    {
        _output = output;
        _framework = framework;
        _isOwnProcess = isOwnProcess;
        _start = start;
        Language = CultureOf(start.Language);
        Theme = ThemeOf(start.Theme);
        PictureSize = start.PictureSize;
        _thread = new PluginThread(ex => LogProblem("A call failed", ex));
        _faces = new Pace<PluginFace>(TimeProvider.System, (tile, face) => Say(new HostFace(tile, face)));
        _menus = new Pace<IReadOnlyList<PluginMenuLine>>(TimeProvider.System, (tile, lines) => Say(new HostMenu(tile, lines)));
    }

    public string DataFolder => _start.DataFolder;

    public CultureInfo Language { get; private set; }

    public BarTheme Theme { get; private set; }

    private int PictureSize { get; set; }

    public event EventHandler? LookChanged;

    IBar IPluginHost.Bar => this;

    /// <summary>Runs until the bar says stop or its pipe ends; gives the exit code.</summary>
    /// <param name="framework">The names of the framework's assemblies: what a plugin may take from the host besides the contract.</param>
    /// <param name="isOwnProcess">False in tests, where the process is not the plugin's alone.</param>
    public static int Run(Stream input, Stream output, IReadOnlySet<string> framework, bool isOwnProcess = true)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(framework);
        if (Next(input) is not BarStart start)
        {
            return NotStarted;
        }

        var host = new PluginHostMain(output, framework, isOwnProcess, start);
        if (isOwnProcess)
        {
            // The last words of a plugin that throws on a thread of its own; the process ends after them.
            AppDomain.CurrentDomain.UnhandledException += (_, e) => host.LastWords(e.ExceptionObject as Exception);
            TaskScheduler.UnobservedTaskException += (_, e) => host.LogProblem("A task failed and nobody looked", e.Exception);
        }

        using var watch = new Timer(_ => host.Look(), null, TimeSpan.Zero, TimeSpan.FromMilliseconds(200));
        host._thread.Do(host.Begin);
        while (Next(input) is { } message and not BarStop)
        {
            host.Take(message);
        }

        host._thread.Do(host.End);
        host._thread.Finish(StopTime);
        host._faces.Dispose();
        host._menus.Dispose();
        return 0;
    }

    public void Log(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        SayLine(false, text);
    }

    public void LogProblem(string text, Exception? exception = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        SayLine(true, exception is null ? text : $"{text}: {exception}");
    }

    /// <summary>As many in a second as the log takes: a plugin that writes in a loop costs the pipe no more than that.</summary>
    private void SayLine(bool isProblem, string text)
    {
        int leftOut;
        lock (_logGate)
        {
            BeginLogSecond();
            if (_logged == PluginLog.PerSecond)
            {
                _leftOut = Math.Min(_leftOut + 1, PluginMessageLimits.MaxLeftOut);
                return;
            }

            _logged++;
            (leftOut, _leftOut) = (_leftOut, 0);
        }

        Say(new HostLog(isProblem, PluginMessageLimits.LogText(text), leftOut));
    }

    private bool BeginLogSecond()
    {
        if (TimeProvider.System.GetElapsedTime(_logSecond) < TimeSpan.FromSeconds(1))
        {
            return false;
        }

        (_logSecond, _logged) = (TimeProvider.System.GetTimestamp(), 0);
        return true;
    }

    /// <summary>Whatever was written before: the process ends after this.</summary>
    private void LastWords(Exception? exception) => Say(new HostLog(true, PluginMessageLimits.LogText($"The plugin ends: an exception on a thread of its own: {exception}")));

    public void Notify(string title, string text)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(text);
        Uses(PluginUse.Notices, "notices");
        if (_quotas.Notices.Take())
        {
            SayChecked(new HostNotice(Lines(title), Lines(text)));
        }
        else
        {
            LogProblem($"{PluginRunner.TooManyNotices}: {title}");
        }
    }

    public async Task<IReadOnlyList<BarEntry>> GetItemsAsync(CancellationToken cancellationToken = default)
    {
        Uses(PluginUse.BarRead, "bar-read");
        if (!_quotas.Reads.Take() || await Ask(number => new HostReadBar(number), cancellationToken).ConfigureAwait(false) is not BarItems answer)
        {
            throw new InvalidOperationException($"The bar does not say its items now; it does so at most {PluginQuotas.ReadsAMinute} times a minute");
        }

        if (answer.IsCut)
        {
            LogProblem($"The bar has more items than it says at once; these are the first {answer.Items.Count}");
        }

        return [.. answer.Items.Select(item => new BarEntry(item.Id, item.Name, item.Kind switch { "shortcut" => BarEntryKind.Shortcut, "group" => BarEntryKind.Group, _ => BarEntryKind.Tile }))];
    }

    public async Task<bool> LaunchAsync(Guid item, CancellationToken cancellationToken = default)
    {
        Uses(PluginUse.BarLaunch, "bar-launch");
        if (_quotas.Launches.Take())
        {
            return await Ask(number => new HostLaunch(number, item), cancellationToken).ConfigureAwait(false) is BarAnswer { IsDone: true };
        }

        LogProblem("Too many starts in a minute; not started");
        return false;
    }

    public async Task<bool> OpenAsync(string target, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (PluginOpenTarget.Of(target) is null)
        {
            throw new ArgumentException("neither an http or https address nor the full path of a file or folder", nameof(target));
        }

        if (_quotas.Opens.Take())
        {
            return await Ask(number => new HostOpen(number, target), cancellationToken).ConfigureAwait(false) is BarAnswer { IsDone: true };
        }

        LogProblem("Too many things to open in a minute; not opened");
        return false;
    }

    private static BarMessage? Next(Stream input)
    {
        try
        {
            while (PluginWire.Read(input) is { } bytes)
            {
                if (PluginMessages.FromBar(bytes) is { } message)
                {
                    return message;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ObjectDisposedException)
        {
            // The bar is gone.
        }

        return null;
    }

    private static CultureInfo CultureOf(string name)
    {
        try
        {
            return CultureInfo.GetCultureInfo(name);
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.InvariantCulture;
        }
    }

    private static BarTheme ThemeOf(PluginTheme theme) => new(theme.IsDark, theme.Background, theme.Text, theme.Accent);

    /// <summary>
    /// A text as the bar takes it: line feeds only, and plain spaces. .NET writes dates and numbers with no-break spaces in many
    /// languages, English among them, which the bar refuses as characters nobody can see.
    /// </summary>
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(text))]
    private static string? Lines(string? text) => text?.ReplaceLineEndings("\n").Replace('\u00A0', ' ').Replace('\u202F', ' ').Replace('\u2009', ' ');

    /// <summary>On the plugin's thread.</summary>
    private void Begin()
    {
        try
        {
            FollowLanguage();
            _manifest = PluginManifest.Parse(File.ReadAllBytes(Path.Combine(_start.Folder, PluginManifest.FileName)));
            _context = new PluginLoadContext(Path.GetFullPath(Path.Combine(_start.Folder, PluginPackage.LibraryFolder, _manifest.Assembly)), _framework);
            var type = _context.LoadMain().GetType(_manifest.Type, throwOnError: true)!;
            if (!typeof(IBarPlugin).IsAssignableFrom(type))
            {
                throw new InvalidOperationException($"{type} is no {nameof(IBarPlugin)}");
            }

            _plugin = (IBarPlugin)Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.Public | BindingFlags.DoNotWrapExceptions, null, null, null)!;
            _plugin.Start(this);
            foreach (var kind in _manifest.Tiles)
            {
                _factories[kind.Kind] = _plugin.GetTiles(kind.Kind) ?? throw new InvalidOperationException($"{nameof(IBarPlugin.GetTiles)}(\"{kind.Kind}\") gave nothing");
            }
        }
        catch (Exception ex)
        {
            _factories.Clear();
            Say(new HostFailed(PluginMessageLimits.LogText(ex.ToString())));
            return;
        }

        SayForms();
        Say(new HostReady(PluginApi.Version));
    }

    private void End()
    {
        foreach (var id in _tiles.Keys)
        {
            Remove(id);
        }

        _plugin?.Stop();
    }

    private void Take(BarMessage message)
    {
        switch (message)
        {
            case BarPing ping:
                _thread.Do(() => Say(new HostPong(ping.Number)));
                break;
            case BarItems { Number: var number }:
                Answered(number, message);
                break;
            case BarAnswer { Number: var number }:
                Answered(number, message);
                break;
            case BarSecret { Number: var number }:
                Answered(number, message);
                break;
            case BarLook look:
                _thread.Do(() => ChangeLook(look));
                break;
            case BarTile tile:
                _thread.Do(() => Set(tile));
                break;
            case BarTileGone gone:
                _thread.Do(() => Remove(gone.Tile));
                break;
            case BarClick click:
                Call(click.Tile, tile => tile.Clicked((click.Ctrl ? ClickKeys.Ctrl : 0) | (click.Shift ? ClickKeys.Shift : 0) | (click.Alt ? ClickKeys.Alt : 0)));
                break;
            case BarWheel wheel:
                Call(wheel.Tile, tile => tile.Wheel(wheel.Steps));
                break;
            case BarDrop drop:
                Call(drop.Tile, tile => tile.Dropped(drop.Paths));
                break;
            case BarDropText drop:
                Call(drop.Tile, tile => tile.DroppedText(drop.Text));
                break;
            case BarMenuLine line:
                Call(line.Tile, tile => tile.MenuChosen(line.Line));
                break;
        }
    }

    private void Call(Guid id, Action<ITile> call) => _thread.Do(() =>
    {
        if (_tiles.TryGetValue(id, out var site) && site.Made is { } tile)
        {
            call(tile);
        }
    });

    private void Set(BarTile message)
    {
        if (!_factories.TryGetValue(message.Kind, out var factory))
        {
            return; // the start failed
        }

        if (!_tiles.TryGetValue(message.Tile, out var site))
        {
            site = _tiles[message.Tile] = new Tile(this, message.Tile, message.Kind);
        }

        site.Name = message.Name;
        site.Settings = new Dictionary<string, string>(message.Settings, StringComparer.OrdinalIgnoreCase);
        site.Number = message.Number;
        if (site.Made is { } made)
        {
            made.SettingsChanged();
        }
        else
        {
            site.Made = factory.Create(site);
        }
    }

    private void Remove(Guid id)
    {
        if (_tiles.TryRemove(id, out var site))
        {
            _faces.Forget(id);
            _menus.Forget(id);
            try
            {
                site.Made?.Dispose();
            }
            catch (Exception ex)
            {
                LogProblem("A tile's Dispose failed", ex); // the others have their turn
            }
        }
    }

    private void ChangeLook(BarLook look)
    {
        Language = CultureOf(look.Language);
        Theme = ThemeOf(look.Theme);
        PictureSize = look.PictureSize;
        FollowLanguage();
        LookChanged?.Invoke(this, EventArgs.Empty);
        SayForms();
    }

    private void FollowLanguage()
    {
        CultureInfo.CurrentUICulture = Language;
        if (_isOwnProcess)
        {
            CultureInfo.DefaultThreadCurrentUICulture = Language;
        }
    }

    private void SayForms()
    {
        foreach (var (kind, factory) in _factories)
        {
            try
            {
                SayChecked(new HostForm(kind, [.. factory.Form.Select(FieldOf)]));
            }
            catch (Exception ex)
            {
                LogProblem($"The form of {kind} failed", ex);
            }
        }
    }

    private static PluginField FieldOf(FormField field)
    {
        static string? Number(double? value) => value?.ToString("R", CultureInfo.InvariantCulture);
        return field switch
        {
            TextField text => new PluginField(text.Name, PluginFieldType.Text, Lines(text.Label), Lines(text.Hint), text.Default),
            NumberField number => new PluginField(number.Name, PluginFieldType.Number, Lines(number.Label), Lines(number.Hint), Number(number.Default), null, number.Min, number.Max),
            ChoiceField choice => new PluginField(choice.Name, PluginFieldType.Choice, Lines(choice.Label), Lines(choice.Hint), choice.Default, [.. choice.Options.Select(option => new PluginChoice(option.Value, Lines(option.Text)))]),
            TickField tick => new PluginField(tick.Name, PluginFieldType.Tick, Lines(tick.Label), Lines(tick.Hint), tick.Default ? "true" : "false"),
            ColorField color => new PluginField(color.Name, PluginFieldType.Color, Lines(color.Label), Lines(color.Hint), color.Default),
            SecretField secret => new PluginField(secret.Name, PluginFieldType.Secret, Lines(secret.Label), Lines(secret.Hint)),
            _ => throw new NotSupportedException($"{field?.GetType()} is no field of this contract"),
        };
    }

    private void Uses(PluginUse use, string name)
    {
        if (_manifest?.Uses.Contains(use) != true)
        {
            throw new InvalidOperationException($"{PluginManifest.FileName} does not have \"{name}\" in \"uses\"");
        }
    }

    private async Task<BarMessage> Ask(Func<int, HostMessage> question, CancellationToken cancellationToken)
    {
        var number = Interlocked.Increment(ref _number);
        var answer = _asked[number] = new TaskCompletionSource<BarMessage>();
        try
        {
            Say(question(number));
            return await answer.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _asked.TryRemove(number, out _);
        }
    }

    private void Answered(int number, BarMessage answer)
    {
        if (_asked.TryRemove(number, out var asked))
        {
            // One after another, and what waits for it at once: so two answers are heard in the order they came. Not on this thread, which
            // reads, nor on the plugin's, which may be blocked on this very answer.
            Task.Factory.StartNew(() => asked.TrySetResult(answer), CancellationToken.None, TaskCreationOptions.HideScheduler, _inOrder);
        }
    }

    /// <summary>Said by the bar's own limits: the bar would refuse it too, and here the author learns of it beside the call.</summary>
    private bool SayChecked(HostMessage message)
    {
        if (PluginMessageLimits.Refusal(message, _manifest!, _tiles.ToDictionary(tile => tile.Key, tile => tile.Value.Kind)) is not { } refusal)
        {
            Say(message);
            return true;
        }

        LogProblem($"Not shown, over a limit: {refusal}");
        return false;
    }

    private void Say(HostMessage message)
    {
        var bytes = PluginMessages.Write(message);
        try
        {
            lock (_writing)
            {
                PluginWire.Write(_output, bytes);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The bar is gone: the reading side ends this process.
        }
    }

    /// <summary>Five times a second.</summary>
    private void Look()
    {
        var leftOut = 0;
        lock (_logGate)
        {
            if (_leftOut > 0 && BeginLogSecond())
            {
                (leftOut, _leftOut) = (_leftOut, 0);
            }
        }

        if (leftOut > 0)
        {
            Say(new HostLog(true, string.Empty, leftOut)); // nothing follows that would say it
        }

        if (Debugger.IsAttached != _isDebugged)
        {
            _isDebugged = !_isDebugged;
            Say(new HostDebugged(_isDebugged));
        }
    }

    private sealed class Tile(PluginHostMain host, Guid id, string kind) : ITileSite
    {
        private int _number;

        public Guid Id => id;

        public string Kind => kind;

        public string Name { get; set; } = string.Empty;

        public int PictureSize => host.PictureSize;

        public IReadOnlyDictionary<string, string> Settings { get; set; } = new Dictionary<string, string>();

        /// <summary>Of <see cref="Settings"/>, as the bar counts them.</summary>
        public int Number { get => Volatile.Read(ref _number); set => Volatile.Write(ref _number, value); }

        public ITile? Made { get; set; }

        private bool IsOnBar => host._tiles.GetValueOrDefault(id) == this;

        public async Task<string?> GetSecretAsync(string name, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(name);
            if (!IsOnBar)
            {
                return null;
            }

            var settings = Number;
            return host._quotas.Secrets.Take() && await host.Ask(number => new HostReadSecret(number, id, name, settings), cancellationToken).ConfigureAwait(false) is BarSecret secret
                ? settings == Number ? secret.Value : null // it belongs to settings the tile has no more
                : throw new InvalidOperationException($"The bar does not say the secret now; it does so at most {PluginQuotas.SecretsAMinute} times a minute");
        }

        public void Show(TileFace face)
        {
            ArgumentNullException.ThrowIfNull(face);
            var shown = new PluginFace(Lines(face.Text), Lines(face.Caption), face.Glyph, face.Gauge, (PluginTone)face.Tone, Lines(face.ToolTip), face.Picture?.Width ?? 0, face.Picture?.Height ?? 0)
            {
                Pixels = face.Picture?.Pixels.ToArray(), // it may wait, and the plugin may draw the next one in the same array
            };
            if (IsAllowed(new HostFace(id, shown)))
            {
                host._faces.Offer(id, shown);
            }
        }

        public void SetMenu(IReadOnlyList<MenuEntry> entries)
        {
            ArgumentNullException.ThrowIfNull(entries);
            IReadOnlyList<PluginMenuLine> lines = [.. entries.Select(entry => new PluginMenuLine(entry.Id, Lines(entry.Text), entry.IsTicked, entry.IsEnabled))];
            if (IsAllowed(new HostMenu(id, lines)))
            {
                host._menus.Offer(id, lines);
            }
        }

        private bool IsAllowed(HostMessage message)
        {
            if (!IsOnBar)
            {
                return false;
            }

            if (PluginMessageLimits.Refusal(message, host._manifest!, new Dictionary<Guid, string> { [id] = kind }) is not { } refusal)
            {
                return true;
            }

            host.LogProblem($"Not shown, over a limit: {refusal}");
            return false;
        }
    }
}
