using System.Collections.Concurrent;

namespace DesktopIconGrid.Core.Plugins.Hosting;

/// <summary>A host's process as the bar holds it; the app makes real ones, tests others.</summary>
public interface IPluginProcess : IDisposable
{
    Stream ToHost { get; }

    Stream FromHost { get; }

    /// <summary>The memory of its own it has now; 0 when that cannot be told.</summary>
    long PrivateBytes { get; }

    /// <summary>Whether Windows says a debugger holds it.</summary>
    bool IsDebugged { get; }

    /// <summary>How it ended, for the log.</summary>
    string Ending { get; }

    bool HasEnded(TimeSpan wait);

    /// <summary>Ends it and everything it started, at once.</summary>
    void End();
}

/// <summary>What a link tells the runner. Called on the link's own threads.</summary>
internal interface IPluginLinkOwner
{
    void Ready(PluginLink link);

    /// <summary>It is of no more use, for this reason; said once.</summary>
    void Lost(PluginLink link, string why);

    void Shown(PluginLink link, Guid tile);

    void Notice(PluginLink link, HostNotice notice);

    void ReadBar(PluginLink link, int number);

    void Launch(PluginLink link, HostLaunch launch);

    string? SecretOf(PluginLink link, Guid tile, string field);
}

/// <summary>
/// The bar's side of one living host: writes on one thread, so that no one waits for a host that does not read, and reads on
/// another, where each message goes through <see cref="PluginMessages.FromHost"/> and whatever that refuses is a line in the
/// plugin's log and nothing else.
/// </summary>
internal sealed class PluginLink : IDisposable
{
    /// <summary>When a host has not taken this many messages it has long stopped reading.</summary>
    private const int MostWaiting = 1000;

    private readonly BlockingCollection<byte[]> _out = new(MostWaiting);
    private readonly ConcurrentDictionary<Guid, string> _tiles = new();
    private readonly ConcurrentDictionary<Guid, bool> _gone = new();
    private readonly ConcurrentDictionary<Guid, PluginFace> _faces = new();
    private readonly ConcurrentDictionary<Guid, IReadOnlyList<PluginMenuLine>> _menus = new();
    private readonly ConcurrentDictionary<string, IReadOnlyList<PluginField>> _forms = new();
    private readonly Pace<PluginFace> _facePace;
    private readonly Pace<IReadOnlyList<PluginMenuLine>> _menuPace;
    private readonly PluginManifest _manifest;
    private readonly PluginLog _log;
    private readonly IPluginLinkOwner _owner;
    private int _isLost;
    private volatile int _pong;
    private volatile bool _isDebugged;

    public PluginLink(string id, IPluginProcess process, PluginManifest manifest, PluginLog log, TimeProvider time, IPluginLinkOwner owner)
    {
        Id = id;
        Process = process;
        _manifest = manifest;
        _log = log;
        _owner = owner;
        _facePace = new Pace<PluginFace>(time, (tile, face) =>
        {
            _faces[tile] = face;
            owner.Shown(this, tile);
        });
        _menuPace = new Pace<IReadOnlyList<PluginMenuLine>>(time, (tile, lines) =>
        {
            _menus[tile] = lines;
            owner.Shown(this, tile);
        });
        Notices = new Quota(time, 5, TimeSpan.FromMinutes(1));
        Launches = new Quota(time, 10, TimeSpan.FromMinutes(1));
    }

    public string Id { get; }

    public IPluginProcess Process { get; }

    public Quota Notices { get; }

    public Quota Launches { get; }

    /// <summary>The number of the last ping it answered.</summary>
    public int Pong => _pong;

    public bool SaysDebugged => _isDebugged;

    public IReadOnlyDictionary<string, IReadOnlyList<PluginField>> Forms => _forms;

    /// <summary>Begins to read and write.</summary>
    public void Begin()
    {
        new Thread(Write) { IsBackground = true, Name = "To plugin " + Id }.Start();
        new Thread(Listen) { IsBackground = true, Name = "From plugin " + Id }.Start();
    }

    public PluginFace? FaceOf(Guid tile) => _faces.GetValueOrDefault(tile);

    public IReadOnlyList<PluginMenuLine> MenuOf(Guid tile) => _menus.GetValueOrDefault(tile) ?? [];

    /// <summary>Gives it a tile, or the tile's new settings.</summary>
    public bool Give(BarTile tile)
    {
        _gone.TryRemove(tile.Tile, out _);
        _tiles[tile.Tile] = tile.Kind; // before it is sent: the answer may be quick
        return Send(tile);
    }

    /// <summary>Takes a tile away. Its id stays known, so that what is on its way is dropped and not called a mistake.</summary>
    public void Take(Guid tile)
    {
        _gone[tile] = true;
        Send(new BarTileGone(tile));
        _facePace.Forget(tile);
        _menuPace.Forget(tile);
        _faces.TryRemove(tile, out _);
        _menus.TryRemove(tile, out _);
    }

    /// <summary>Puts a message on its way; never waits. False when it is not sent.</summary>
    public bool Send(BarMessage message)
    {
        byte[] bytes;
        try
        {
            bytes = PluginMessages.Write(message);
        }
        catch (ArgumentException ex)
        {
            _log.Bar($"Not sent to the plugin: {ex.Message}", isProblem: true);
            return false;
        }

        try
        {
            if (_out.TryAdd(bytes))
            {
                return true;
            }
        }
        catch (InvalidOperationException)
        {
            return false; // it ends
        }

        Lose("it does not take what it is told");
        return false;
    }

    /// <summary>Asks it to stop; <see cref="Dispose"/> waits no longer than given there.</summary>
    public void Stop()
    {
        Interlocked.Exchange(ref _isLost, 1); // its end is no failure now
        Send(new BarStop());
        _out.CompleteAdding();
    }

    /// <summary>Ends the process, the sooner the better: waits for one that was asked to stop at most <paramref name="wait"/>.</summary>
    public void End(TimeSpan wait)
    {
        Interlocked.Exchange(ref _isLost, 1);
        _out.CompleteAdding();
        if (!Process.HasEnded(wait))
        {
            Process.End();
            Process.HasEnded(TimeSpan.FromSeconds(5)); // its files are free after this
        }

        Dispose();
    }

    public void Dispose()
    {
        _facePace.Dispose();
        _menuPace.Dispose();
        Process.Dispose();
    }

    private void Lose(string why)
    {
        if (Interlocked.Exchange(ref _isLost, 1) == 0)
        {
            _owner.Lost(this, why);
        }
    }

    private void Write()
    {
        try
        {
            foreach (var message in _out.GetConsumingEnumerable())
            {
                PluginWire.Write(Process.ToHost, message);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // It is gone; the reading side says so.
        }
    }

    private void Listen()
    {
        var why = "its process ended";
        try
        {
            while (PluginWire.Read(Process.FromHost) is { } bytes)
            {
                if (PluginMessages.FromHost(bytes, _manifest, _tiles, out var refusal) is { } message)
                {
                    Hear(message);
                }
                else
                {
                    _log.Plugin(true, $"A message was refused: {refusal}");
                }
            }

            if (Process.HasEnded(TimeSpan.FromSeconds(1)))
            {
                why = $"its process ended ({Process.Ending})";
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidDataException or InvalidOperationException)
        {
            why = ex is InvalidDataException ? $"it does not speak as a host does: {ex.Message}" : why;
        }

        Lose(why);
    }

    private void Hear(HostMessage message)
    {
        switch (message)
        {
            case HostReady:
                _owner.Ready(this);
                break;
            case HostPong pong:
                _pong = pong.Number;
                break;
            case HostDebugged debugged:
                _isDebugged = debugged.IsDebugged;
                break;
            case HostFace face when !_gone.ContainsKey(face.Tile):
                _facePace.Offer(face.Tile, face.Face);
                break;
            case HostMenu menu when !_gone.ContainsKey(menu.Tile):
                _menuPace.Offer(menu.Tile, menu.Lines);
                break;
            case HostForm form:
                _forms[form.Kind] = form.Fields;
                break;
            case HostNotice notice:
                _owner.Notice(this, notice);
                break;
            case HostReadBar question:
                _owner.ReadBar(this, question.Number);
                break;
            case HostLaunch launch:
                _owner.Launch(this, launch);
                break;
            case HostReadSecret question:
                Send(new BarSecret(question.Number, SecretFor(question)));
                break;
            case HostLog line:
                _log.Plugin(line.IsProblem, line.Text);
                break;
            case HostFailed failed:
                _log.Plugin(true, failed.Text);
                Lose("it could not start");
                break;
        }
    }

    /// <summary>Only a secret field of the form of a tile it has now.</summary>
    private string? SecretFor(HostReadSecret question)
    {
        if (_gone.ContainsKey(question.Tile) || !_tiles.TryGetValue(question.Tile, out var kind)
            || _forms.GetValueOrDefault(kind)?.Any(field => field.Type == PluginFieldType.Secret && field.Name.Equals(question.Name, StringComparison.OrdinalIgnoreCase)) != true)
        {
            return null;
        }

        var secret = _owner.SecretOf(this, question.Tile, question.Name);
        if (secret is not null)
        {
            _log.Hide(secret); // before it can come back
        }

        return secret;
    }
}
