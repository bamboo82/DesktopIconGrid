using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Sync.Direct;
using Microsoft.Extensions.Logging;
using LogLevel = Microsoft.Extensions.Logging.LogLevel;
using SIPSorcery.Net;

namespace DesktopIconGrid.Services;

/// <summary>
/// The one class that speaks to the WebRTC engine (SIPSorcery; the owner's choice, 2026-12-05). It makes a data
/// connection only: no audio, video or SIP, one channel named <see cref="ChannelLabel"/>. The engine gathers candidates
/// as soon as the connection is made, so an offer or answer waits for that (at most the options' time) and goes out
/// whole. The engine itself refuses a peer whose DTLS certificate does not match the fingerprint in the SDP that came
/// through the sync place (shown in plan 44's spike and in <c>PeerLinkTests</c>), which is who the other PC is.
/// </summary>
public sealed class PeerLink : IPeerLink
{
    /// <summary>The one channel's label; a channel with another label is closed at once.</summary>
    public const string ChannelLabel = "dig";

    private readonly RTCPeerConnection _connection;
    private readonly TaskCompletionSource _gathered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TimeSpan _gatherTimeout;
    private RTCDataChannel? _channel;
    private bool _isOfferer;
    private int _opened;
    private int _closed;

    public PeerLink(PeerLinkOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        EngineLog.Attach();
        _gatherTimeout = options.GatherTimeout;
        var configuration = new RTCConfiguration
        {
            iceServers = options.StunServer is { Length: > 0 } stun ? [new RTCIceServer { urls = "stun:" + stun }] : [],
        };
        _connection = new RTCPeerConnection(configuration);
        _connection.onicegatheringstatechange += state =>
        {
            if (state == RTCIceGatheringState.complete)
            {
                _gathered.TrySetResult();
            }
        };
        if (_connection.iceGatheringState == RTCIceGatheringState.complete)
        {
            _gathered.TrySetResult();
        }

        _connection.onconnectionstatechange += state =>
        {
            // Disconnected may come back; the keep-alive decides about a silent peer (plan 44 WP3).
            if (state is RTCPeerConnectionState.failed or RTCPeerConnectionState.closed)
            {
                RaiseClosed();
            }
        };
        _connection.ondatachannel += channel =>
        {
            if (_isOfferer || channel.label != ChannelLabel || Interlocked.CompareExchange(ref _channel, channel, null) is not null)
            {
                channel.close();
                return;
            }

            Use(channel);
            if (channel.IsOpened)
            {
                RaiseOpened();
            }
        };
    }

    public bool IsOpen => Volatile.Read(ref _opened) == 1 && Volatile.Read(ref _closed) == 0 && _channel?.readyState == RTCDataChannelState.open;

    private readonly object _sendLock = new();

    public long BufferedAmount => (long)(_channel?.bufferedAmount ?? 0);

    public event EventHandler? Opened;

    public event EventHandler? Closed;

    public event EventHandler<PeerMessage>? MessageReceived;

    public async Task<string> OfferAsync(CancellationToken cancellationToken)
    {
        _isOfferer = true;
        var channel = await _connection.createDataChannel(ChannelLabel).ConfigureAwait(false);
        _channel = channel;
        Use(channel);
        await GatheredAsync(cancellationToken).ConfigureAwait(false);
        var offer = _connection.createOffer(null);
        await _connection.setLocalDescription(offer).ConfigureAwait(false);
        return offer.sdp;
    }

    public async Task<string> AnswerAsync(string offerSdp, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(offerSdp);
        var result = _connection.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = offerSdp });
        if (result != SetDescriptionResultEnum.OK)
        {
            throw new PeerLinkException($"The offer was refused: {result}");
        }

        await GatheredAsync(cancellationToken).ConfigureAwait(false);
        var answer = _connection.createAnswer(null);
        await _connection.setLocalDescription(answer).ConfigureAwait(false);
        return answer.sdp;
    }

    public void TakeAnswer(string answerSdp)
    {
        ArgumentNullException.ThrowIfNull(answerSdp);
        var result = _connection.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.answer, sdp = answerSdp });
        if (result != SetDescriptionResultEnum.OK)
        {
            throw new PeerLinkException($"The answer was refused: {result}");
        }
    }

    public void Send(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        lock (_sendLock) // a file's bytes and a keep-alive come from two threads
        {
            if (IsOpen)
            {
                _channel!.send(text);
            }
        }
    }

    public void Send(byte[] data, int offset, int count)
    {
        ArgumentNullException.ThrowIfNull(data);
        lock (_sendLock)
        {
            if (IsOpen)
            {
                _channel!.send(data, offset, count);
            }
        }
    }

    public void Close()
    {
        try
        {
            _connection.close();
        }
        catch (Exception exception) when (exception is ObjectDisposedException or InvalidOperationException or System.Net.Sockets.SocketException)
        {
            AppLog.Default.Debug("Direct", $"Closing the connection: {exception.Message}");
        }

        RaiseClosed();
    }

    public void Dispose()
    {
        Close();
        _connection.Dispose();
    }

    private async Task GatheredAsync(CancellationToken cancellationToken)
    {
        // What was gathered by then goes out: a STUN server that does not answer costs 5 s, not the connection.
        await Task.WhenAny(_gathered.Task, Task.Delay(_gatherTimeout, cancellationToken)).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
    }

    private void Use(RTCDataChannel channel)
    {
        channel.onopen += RaiseOpened;
        channel.onclose += RaiseClosed;
        channel.onmessage += (_, protocol, data) =>
        {
            if (Volatile.Read(ref _closed) == 1)
            {
                return;
            }

            var message = protocol switch
            {
                DataChannelPayloadProtocols.WebRTC_String => PeerMessage.OfText(System.Text.Encoding.UTF8.GetString(data)),
                DataChannelPayloadProtocols.WebRTC_String_Empty => PeerMessage.OfText(string.Empty),
                DataChannelPayloadProtocols.WebRTC_Binary_Empty => PeerMessage.OfBytes([]),
                _ => PeerMessage.OfBytes(data),
            };
            MessageReceived?.Invoke(this, message);
        };
    }

    private void RaiseOpened()
    {
        if (Volatile.Read(ref _closed) == 0 && Interlocked.Exchange(ref _opened, 1) == 0)
        {
            Opened?.Invoke(this, EventArgs.Empty);
        }
    }

    private void RaiseClosed()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 0)
        {
            Closed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// The engine's own logging goes to the program's log at Debug only (plan 44 WP1): its lines carry addresses and
    /// ports, which the log at Info leaves out. Its Debug and Trace lines (every STUN packet) are not taken at all.
    /// </summary>
    private sealed class EngineLog : ILoggerFactory, ILogger
    {
        private static int _attached;

        public static void Attach()
        {
            if (Interlocked.Exchange(ref _attached, 1) == 0)
            {
                SIPSorcery.LogFactory.Set(new EngineLog());
            }
        }

        public ILogger CreateLogger(string categoryName) => this;

        public void AddProvider(ILoggerProvider provider)
        {
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information && logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                var text = formatter(state, exception);
                AppLog.Default.Debug("WebRTC", exception is null ? text : $"{text} ({exception.GetType().Name}: {exception.Message})");
            }
        }

        public void Dispose()
        {
        }
    }
}
