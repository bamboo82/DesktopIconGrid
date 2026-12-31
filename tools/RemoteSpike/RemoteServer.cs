using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RemoteSpike;

/// <summary>What the server hands on, once the phone typed the number. Never two phones at a time.</summary>
public interface IRemoteHandler
{
    void Connected(RemoteSession session);

    void Message(RemoteSession session, JsonObject message);

    void Gone(RemoteSession session);
}

/// <summary>One phone's WebSocket after the number.</summary>
public sealed class RemoteSession(WebSocket socket, CancellationToken stopping)
{
    private readonly SemaphoreSlim _sending = new(1, 1);

    public CancellationToken Stopping { get; } = stopping;

    public async Task SendAsync(JsonObject message)
    {
        var bytes = Encoding.UTF8.GetBytes(message.ToJsonString());
        try
        {
            await _sending.WaitAsync(Stopping).ConfigureAwait(false);
            try
            {
                await socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, Stopping).ConfigureAwait(false);
            }
            finally
            {
                _sending.Release();
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or IOException or ObjectDisposedException)
        {
            // The phone went; its reader ends too.
        }
    }

    public Task SayAsync(string text) => SendAsync(new JsonObject { ["type"] = "say", ["text"] = text });
}

/// <summary>
/// HTTPS and one WebSocket on a <see cref="TcpListener"/>, the BCL only (plan 55, option (a)). It answers the files built
/// into the program by name and nothing else, to private addresses only, and takes a WebSocket only from its own page.
/// Before the number the phone may send nothing else, and no message is over <see cref="MostText"/>.
/// </summary>
public sealed class RemoteServer(OwnCertificate certificate, IReadOnlyList<IPAddress> addresses, int port, PairCode code, IRemoteHandler handler, Action<string> log) : IDisposable
{
    public const int MostText = 4096;
    private const int MostHeader = 8192;
    private const int MostConnections = 16;
    private const int MostMessagesASecond = 250;
    private static readonly TimeSpan HeaderWait = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan CodeWait = TimeSpan.FromMinutes(2);

    private static readonly Dictionary<string, (string File, string Type)> Files = new(StringComparer.Ordinal)
    {
        ["/"] = ("index.html", "text/html; charset=utf-8"),
        ["/page.css"] = ("page.css", "text/css; charset=utf-8"),
        ["/page.js"] = ("page.js", "text/javascript; charset=utf-8"),
        ["/sw.js"] = ("sw.js", "text/javascript; charset=utf-8"),
        ["/manifest.webmanifest"] = ("manifest.webmanifest", "application/manifest+json"),
        ["/icon-192.png"] = ("icon-192.png", "image/png"),
        ["/icon-512.png"] = ("icon-512.png", "image/png"),
    };

    private readonly CancellationTokenSource _stop = new();
    private readonly List<TcpListener> _listeners = [];
    private readonly SslStreamCertificateContext _context = SslStreamCertificateContext.Create(certificate.Server, additionalCertificates: null, offline: true);
    private int _connections;
    private int _phone;

    /// <summary>10/8, 172.16/12, 192.168/16 and 169.254/16: the only ones it listens on or answers.</summary>
    public static bool IsPrivate(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        var b = address.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
    }

    public void Start()
    {
        foreach (var address in addresses)
        {
            if (!IsPrivate(address) && !IPAddress.IsLoopback(address))
            {
                throw new InvalidOperationException("Only private addresses are listened on");
            }

            var listener = new TcpListener(address, port);
            listener.Start();
            _listeners.Add(listener);
            _ = AcceptAsync(listener);
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        foreach (var listener in _listeners)
        {
            listener.Stop();
        }
    }

    private async Task AcceptAsync(TcpListener listener)
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                if (_stop.IsCancellationRequested || ex is ObjectDisposedException)
                {
                    return;
                }

                continue;
            }

            var ours = client.Client.RemoteEndPoint is IPEndPoint from && (IsPrivate(from.Address) || IPAddress.IsLoopback(from.Address));
            if (!ours || Volatile.Read(ref _connections) >= MostConnections)
            {
                client.Dispose();
                continue;
            }

            Interlocked.Increment(ref _connections);
            _ = Task.Run(async () =>
            {
                try
                {
                    using (client)
                    {
                        await ServeAsync(client).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (ex is IOException or AuthenticationException or OperationCanceledException or WebSocketException or SocketException or ObjectDisposedException)
                {
                    // The phone's browser closes connections of its own accord, the one before the warning was accepted too.
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    log($"A connection failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
                }
                finally
                {
                    Interlocked.Decrement(ref _connections);
                }
            });
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        client.NoDelay = true; // a pointer's moves are small and must not wait for each other
        await using var tls = new SslStream(client.GetStream());
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        wait.CancelAfter(HeaderWait);
        await tls.AuthenticateAsServerAsync(
            new SslServerAuthenticationOptions
            {
                ServerCertificateContext = _context,
                ApplicationProtocols = [SslApplicationProtocol.Http11],
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            },
            wait.Token).ConfigureAwait(false);

        if (await ReadHeaderAsync(tls, wait.Token).ConfigureAwait(false) is not { } request)
        {
            await AnswerAsync(tls, "400 Bad Request", "text/plain", [], string.Empty, wait.Token).ConfigureAwait(false);
            return;
        }

        var (path, headers) = request;
        var host = headers.GetValueOrDefault("host") ?? string.Empty;
        if (!addresses.Any(address => host == $"{address}:{port}"))
        {
            await AnswerAsync(tls, "421 Misdirected Request", "text/plain", [], string.Empty, wait.Token).ConfigureAwait(false); // a name that points here is not this page
            return;
        }

        if (path == "/ws")
        {
            if (headers.GetValueOrDefault("origin") != "https://" + host
                || !string.Equals(headers.GetValueOrDefault("upgrade"), "websocket", StringComparison.OrdinalIgnoreCase)
                || headers.GetValueOrDefault("sec-websocket-version") != "13"
                || headers.GetValueOrDefault("sec-websocket-key") is not { Length: > 0 and <= 64 } key)
            {
                await AnswerAsync(tls, "403 Forbidden", "text/plain", [], string.Empty, wait.Token).ConfigureAwait(false);
                return;
            }

#pragma warning disable CA5350 // The WebSocket handshake's own hash (RFC 6455): it protects nothing.
            var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
#pragma warning restore CA5350
            var answer = $"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n";
            await tls.WriteAsync(Encoding.ASCII.GetBytes(answer), wait.Token).ConfigureAwait(false);
            await tls.FlushAsync(wait.Token).ConfigureAwait(false);
            using var socket = WebSocket.CreateFromStream(tls, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.FromSeconds(10), KeepAliveTimeout = TimeSpan.FromSeconds(10) });
            await TalkAsync(socket).ConfigureAwait(false);
            return;
        }

        if (path == "/ca.crt")
        {
            // The authority without its key (which no longer exists), for the phone's settings.
            await AnswerAsync(tls, "200 OK", "application/x-x509-ca-cert", certificate.Authority.RawData, "Content-Disposition: attachment; filename=\"RemoteSpike-ca.crt\"\r\n", wait.Token).ConfigureAwait(false);
            return;
        }

        if (!Files.TryGetValue(path, out var file))
        {
            await AnswerAsync(tls, "404 Not Found", "text/plain", [], string.Empty, wait.Token).ConfigureAwait(false);
            return;
        }

        var csp = $"default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self'; manifest-src 'self'; worker-src 'self'; connect-src 'self' wss://{host}; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
        await AnswerAsync(tls, "200 OK", file.Type, Read(file.File), $"Content-Security-Policy: {csp}\r\n", wait.Token).ConfigureAwait(false);
    }

    private static byte[] Read(string file)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("page/" + file) ?? throw new FileNotFoundException(file);
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return bytes.ToArray();
    }

    private static async Task AnswerAsync(Stream stream, string status, string type, byte[] body, string more, CancellationToken token)
    {
        var head = $"HTTP/1.1 {status}\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\n{more}Connection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), token).ConfigureAwait(false);
        await stream.WriteAsync(body, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    /// <summary>A GET's path and headers (names in lower case); null for anything else, or over <see cref="MostHeader"/>.</summary>
    private static async Task<(string Path, Dictionary<string, string> Headers)?> ReadHeaderAsync(Stream stream, CancellationToken token)
    {
        var buffer = new byte[MostHeader];
        var length = 0;
        while (length < buffer.Length)
        {
            // A browser waits for the answer, so nothing of a next request comes with this one.
            var read = await stream.ReadAsync(buffer.AsMemory(length), token).ConfigureAwait(false);
            if (read == 0)
            {
                return null;
            }

            length += read;
            var end = buffer.AsSpan(0, length).IndexOf("\r\n\r\n"u8);
            if (end < 0)
            {
                continue;
            }

            if (end + 4 != length)
            {
                return null; // a body, or a second request at once: neither is ours
            }

            var lines = Encoding.ASCII.GetString(buffer, 0, end).Split("\r\n");
            var first = lines[0].Split(' ');
            if (first is not ["GET", { Length: > 0 and <= 100 } path, "HTTP/1.1"])
            {
                return null;
            }

            var headers = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var line in lines.Skip(1))
            {
                var colon = line.IndexOf(':');
                if (colon <= 0 || !headers.TryAdd(line[..colon].Trim().ToLowerInvariant(), line[(colon + 1)..].Trim()))
                {
                    return null;
                }
            }

            return (path, headers);
        }

        return null;
    }

    private async Task TalkAsync(WebSocket socket)
    {
        var buffer = new byte[MostText + 1];
        using var ending = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        var session = new RemoteSession(socket, ending.Token);

        // First the number, and nothing else.
        using (var wait = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
        {
            wait.CancelAfter(CodeWait);
            while (true)
            {
                if (await ReceiveAsync(socket, buffer, wait.Token).ConfigureAwait(false) is not { } first || Text(first, "type") != "code")
                {
                    socket.Abort();
                    return;
                }

                if (Volatile.Read(ref _phone) != 0)
                {
                    await session.SendAsync(new JsonObject { ["type"] = "busy" }).ConfigureAwait(false);
                    socket.Abort();
                    return;
                }

                var answer = code.Try(Text(first, "code"));
                if (answer == CodeAnswer.Right)
                {
                    break;
                }

                await session.SendAsync(new JsonObject { ["type"] = answer == CodeAnswer.Shut ? "shut" : "wrong" }).ConfigureAwait(false);
                await Task.Delay(500, _stop.Token).ConfigureAwait(false);
                if (answer == CodeAnswer.Shut)
                {
                    socket.Abort();
                    return;
                }
            }
        }

        if (Interlocked.CompareExchange(ref _phone, 1, 0) != 0)
        {
            socket.Abort();
            return;
        }

        try
        {
            await session.SendAsync(new JsonObject { ["type"] = "ok" }).ConfigureAwait(false);
            handler.Connected(session);
            var second = Environment.TickCount64;
            var count = 0;
            while (await ReceiveAsync(socket, buffer, _stop.Token).ConfigureAwait(false) is { } message)
            {
                var now = Environment.TickCount64;
                if (now - second >= 1000)
                {
                    (second, count) = (now, 0);
                }

                if (++count > MostMessagesASecond)
                {
                    log("The phone sent more than 250 messages in a second: closed");
                    break;
                }

                handler.Message(session, message);
            }
        }
        finally
        {
            ending.Cancel();
            handler.Gone(session);
            socket.Abort();
            Volatile.Write(ref _phone, 0);
        }
    }

    /// <summary>One whole text message as JSON; null at a close, and for bytes, too much, or not an object.</summary>
    private static async Task<JsonObject?> ReceiveAsync(WebSocket socket, byte[] buffer, CancellationToken token)
    {
        var length = 0;
        while (true)
        {
            var part = await socket.ReceiveAsync(buffer.AsMemory(length), token).ConfigureAwait(false);
            if (part.MessageType != WebSocketMessageType.Text)
            {
                return null;
            }

            length += part.Count;
            if (length > MostText)
            {
                return null;
            }

            if (!part.EndOfMessage)
            {
                continue;
            }

            try
            {
                return JsonNode.Parse(buffer.AsSpan(0, length)) as JsonObject;
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }

    public static string? Text(JsonObject message, string key)
    {
        try
        {
            return message[key] is JsonValue value && value.GetValueKind() == JsonValueKind.String ? (string?)value : null;
        }
        catch (ArgumentException)
        {
            return null; // one name twice
        }
    }

    /// <summary>A finite number in the message, held inside ±<paramref name="most"/>; 0 for anything else.</summary>
    public static double Number(JsonObject message, string key, double most)
    {
        try
        {
            return message[key] is JsonValue value && value.GetValueKind() == JsonValueKind.Number && value.TryGetValue<double>(out var number) && double.IsFinite(number)
                ? Math.Clamp(number, -most, most) : 0;
        }
        catch (ArgumentException)
        {
            return 0;
        }
    }
}
