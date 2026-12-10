using System.Text.Json;
using System.Text.Json.Nodes;

namespace DesktopIconGrid.Core.Sync.Direct;

/// <summary>
/// One connection to another PC once its offer and answer went through the sync place (0.19.0 plan 44 WP3). When the
/// channel opens each side sends <c>hello</c> (<c>id</c>, <c>session</c>, <c>version</c>) first; anything else first, a
/// hello with another id or session, or bytes before it close the connection. <see cref="IsOnline"/> is the channel open
/// and the hello passed. A keep-alive goes every <see cref="KeepAliveEvery"/>; no word for <see cref="SilenceLimit"/>
/// closes it; a connection not online by its deadline closes too. What comes after the hello (WP4's file messages and
/// bytes) is passed on by <see cref="MessageReceived"/>.
/// </summary>
/// <remarks>The link's events come on the engine's threads; this class locks, and raises its own events on those threads.</remarks>
public sealed class DirectPeer : IDisposable
{
    public static readonly TimeSpan KeepAliveEvery = TimeSpan.FromSeconds(20);

    public static readonly TimeSpan SilenceLimit = TimeSpan.FromSeconds(60);

    /// <summary>The largest text accepted before the hello passed: a hello is a hundred bytes.</summary>
    public const int MaxHelloBytes = 1024;

    private readonly object _lock = new();
    private readonly Func<DateTimeOffset> _clock;
    private readonly string _version;
    private DateTimeOffset _openBy;
    private DateTimeOffset _lastHeard;
    private DateTimeOffset _lastSent;
    private bool _helloSent;
    private bool _helloPassed;
    private bool _closed;
    private DirectEnd _end;

    /// <param name="openBy">When the connection must be online by, else it is closed (a try that never opened).</param>
    public DirectPeer(IPeerLink link, string ownId, string peerId, string session, DateTimeOffset openBy, Func<DateTimeOffset> clock, string version)
    {
        Link = link ?? throw new ArgumentNullException(nameof(link));
        OwnId = ownId.ToLowerInvariant();
        PeerId = peerId.ToLowerInvariant();
        Session = session.ToLowerInvariant();
        _openBy = openBy;
        _clock = clock;
        _version = version;
        _lastHeard = _lastSent = clock();
        link.Opened += (_, _) => OnOpened();
        link.Closed += (_, _) => OnClosed();
        link.MessageReceived += (_, message) => OnMessage(message);
        link.StepTaken += (_, step) =>
        {
            if (step.Kind == PeerLinkStepKind.Failed)
            {
                Ends(DirectEnd.NetworkLost);
            }
            else if (step.Kind == PeerLinkStepKind.ClosedThere)
            {
                Ends(DirectEnd.ClosedThere);
            }
        };
        if (link.IsOpen)
        {
            OnOpened();
        }
    }

    public IPeerLink Link { get; }

    public string OwnId { get; }

    public string PeerId { get; }

    public string Session { get; }

    /// <summary>The other PC's version, as its hello said (at most 20 characters).</summary>
    public string? PeerVersion { get; private set; }

    public bool IsOnline
    {
        get
        {
            lock (_lock)
            {
                return _helloPassed && !_closed && Link.IsOpen;
            }
        }
    }

    public bool IsClosed
    {
        get
        {
            lock (_lock)
            {
                return _closed;
            }
        }
    }

    /// <summary>Why the connection ended (0.19.0 plan 47 L5): the first reason told; <see cref="DirectEnd.None"/> while it has not.</summary>
    public DirectEnd End
    {
        get
        {
            lock (_lock)
            {
                return _end;
            }
        }
    }

    /// <summary>How long nothing has come from the other PC (plan 47 L8).</summary>
    public TimeSpan SilentFor
    {
        get
        {
            lock (_lock)
            {
                return _clock() - _lastHeard;
            }
        }
    }

    /// <summary>Became online (the hello passed) or went offline (closed after it was online).</summary>
    public event EventHandler? OnlineChanged;

    /// <summary>Closed, for whatever reason; raised once.</summary>
    public event EventHandler? Closed;

    /// <summary>A message after the hello that is not a keep-alive.</summary>
    public event EventHandler<PeerMessage>? MessageReceived;

    /// <summary>The time passes: a keep-alive when due, and a close after silence or a missed deadline.</summary>
    public void Tick()
    {
        var now = _clock();
        var close = false;
        var ping = false;
        lock (_lock)
        {
            if (_closed)
            {
                return;
            }

            if (!_helloPassed)
            {
                close = now >= _openBy;
                if (close && _end == DirectEnd.None)
                {
                    _end = DirectEnd.NotOpened;
                }
            }
            else if (now - _lastHeard >= SilenceLimit)
            {
                close = true;
                if (_end == DirectEnd.None)
                {
                    _end = DirectEnd.KeepAliveLost;
                }
            }
            else if (now - _lastSent >= KeepAliveEvery)
            {
                ping = true;
                _lastSent = now;
            }
        }

        if (close)
        {
            Close();
        }
        else if (ping)
        {
            Link.Send("{\"type\":\"ping\"}");
        }
    }

    /// <summary>Sends a text message after the hello; false when not online.</summary>
    public bool Send(string text)
    {
        if (!IsOnline)
        {
            return false;
        }

        lock (_lock)
        {
            _lastSent = _clock();
        }

        Link.Send(text);
        return true;
    }

    /// <summary>Sends bytes after the hello; false when not online.</summary>
    public bool Send(byte[] data, int offset, int count)
    {
        if (!IsOnline)
        {
            return false;
        }

        lock (_lock)
        {
            _lastSent = _clock();
        }

        Link.Send(data, offset, count);
        return true;
    }

    public void Close() => Link.Close(); // the link's Closed follows, once

    /// <summary>Closes the connection for <paramref name="why"/>, unless it already ended for another reason (plan 47 L5).</summary>
    public void Close(DirectEnd why)
    {
        Ends(why);
        Close();
    }

    private void Ends(DirectEnd why)
    {
        lock (_lock)
        {
            if (_end == DirectEnd.None && !_closed)
            {
                _end = why;
            }
        }
    }

    public void Dispose() => Link.Dispose();

    private void OnOpened()
    {
        lock (_lock)
        {
            if (_helloSent || _closed)
            {
                return;
            }

            _helloSent = true;
            _lastSent = _clock();
        }

        var hello = new JsonObject { ["type"] = "hello", ["id"] = OwnId, ["session"] = Session, ["version"] = _version };
        Link.Send(hello.ToJsonString());
    }

    private void OnClosed()
    {
        bool wasOnline;
        lock (_lock)
        {
            if (_closed)
            {
                return;
            }

            wasOnline = _helloPassed;
            _closed = true;
        }

        if (wasOnline)
        {
            OnlineChanged?.Invoke(this, EventArgs.Empty);
        }

        Closed?.Invoke(this, EventArgs.Empty);
    }

    private void OnMessage(PeerMessage message)
    {
        bool passed;
        lock (_lock)
        {
            if (_closed)
            {
                return;
            }

            _lastHeard = _clock();
            passed = _helloPassed;
        }

        if (passed)
        {
            if (message.Text is { } text && IsPing(text))
            {
                return;
            }

            MessageReceived?.Invoke(this, message);
            return;
        }

        if (message.Text is not { Length: > 0 and <= MaxHelloBytes } hello || ReadHello(hello) is not { } version)
        {
            Close(DirectEnd.BadHello); // bytes, a long text, or anything else before the hello
            return;
        }

        lock (_lock)
        {
            if (_closed)
            {
                return;
            }

            _helloPassed = true;
            PeerVersion = version;
        }

        OnlineChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The hello's version when it is a hello from the PC and session expected, else <see langword="null"/>.</summary>
    private string? ReadHello(string text)
    {
        try
        {
            if (JsonNode.Parse(text) is not JsonObject hello
                || hello["type"]?.GetValueKind() != JsonValueKind.String || (string?)hello["type"] != "hello"
                || hello["id"]?.GetValueKind() != JsonValueKind.String || !string.Equals((string?)hello["id"], PeerId, StringComparison.OrdinalIgnoreCase)
                || hello["session"]?.GetValueKind() != JsonValueKind.String || !string.Equals((string?)hello["session"], Session, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var version = hello["version"]?.GetValueKind() == JsonValueKind.String ? (string?)hello["version"] : null;
            return version is { Length: > 0 and <= 20 } && version.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '+') ? version : "?";
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsPing(string text) => text == "{\"type\":\"ping\"}";
}
