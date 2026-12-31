using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;

namespace RemoteSpike;

/// <summary>
/// The server against a client of our own on this computer, without a phone: CI runs it, so a build that cannot serve does
/// not reach the owner. No answer here says anything about Android.
/// </summary>
public static class ServerCheck
{
    public static async Task<bool> RunAsync()
    {
        var good = true;
        void Expect(string what, bool holds)
        {
            Console.WriteLine($"{(holds ? "ok  " : "FAIL")} {what}");
            good &= holds;
        }

        Expect("private addresses only", new[] { "10.0.0.1", "172.16.0.1", "172.31.9.9", "192.168.1.2", "169.254.3.4", "::ffff:192.168.1.2" }.All(a => RemoteServer.IsPrivate(IPAddress.Parse(a)))
            && !new[] { "8.8.8.8", "172.32.0.1", "172.15.0.1", "192.169.0.1", "0.0.0.0", "::1", "fe80::1" }.Any(a => RemoteServer.IsPrivate(IPAddress.Parse(a))));

        var shown = string.Empty;
        var code = new PairCode(value => shown = value);
        code.Next();
        var first = shown;
        var wrong = first == "000000" ? "000001" : "000000";
        for (var i = 0; i < PairCode.TriesEach; i++)
        {
            code.Try(wrong);
        }

        Expect("five wrong numbers make a new one", shown != first || code.Try(first) == CodeAnswer.Right);

        using var own = OwnCertificate.Load(OwnCertificate.Make([IPAddress.Loopback]));
        var certificate = own.Server;
        Expect("the authority's key is gone", !own.Authority.HasPrivateKey);
        using (var chain = new X509Chain())
        {
            // As a phone with the authority installed judges it.
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.Add(own.Authority);
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            Expect("the installed authority vouches for this PC's address only", chain.Build(certificate) && certificate.MatchesHostname("127.0.0.1") && !certificate.MatchesHostname("127.0.0.2"));
        }

        var port = FreePort();
        var handler = new Echo();
        code = new PairCode(value => shown = value);
        code.Next();
        using var server = new RemoteServer(own, [IPAddress.Loopback], port, code, handler, Console.WriteLine);
        server.Start();

        using var http = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            SslOptions = { RemoteCertificateValidationCallback = (_, given, _, _) => given is X509Certificate2 c && c.Thumbprint == certificate.Thumbprint },
        })
        { BaseAddress = new Uri($"https://127.0.0.1:{port}") };

        using (var page = await http.GetAsync("/"))
        {
            var policy = page.Headers.TryGetValues("Content-Security-Policy", out var values) ? string.Join(' ', values) : string.Empty;
            Expect("the page over TLS, with a strict policy", page.IsSuccessStatusCode && policy.Contains("default-src 'none'", StringComparison.Ordinal) && !policy.Contains("unsafe", StringComparison.Ordinal));
        }

        foreach (var path in new[] { "/page.js", "/page.css", "/sw.js", "/manifest.webmanifest", "/icon-192.png", "/icon-512.png" })
        {
            using var file = await http.GetAsync(path);
            Expect(path, file.IsSuccessStatusCode && (await file.Content.ReadAsByteArrayAsync()).Length > 50);
        }

        using (var file = await http.GetAsync("/ca.crt"))
        {
            Expect("the authority, without a key", (await file.Content.ReadAsByteArrayAsync()).AsSpan().SequenceEqual(own.Authority.RawData));
        }

        foreach (var path in new[] { "/index.html", "/../RemoteSpike.exe", "/page.js?x=1", "/favicon.ico" })
        {
            using var file = await http.GetAsync(path);
            Expect($"nothing at {path}", file.StatusCode == HttpStatusCode.NotFound);
        }

        using (var other = new HttpRequestMessage(HttpMethod.Get, "/") { Headers = { Host = $"evil.example:{port}" } })
        using (var answer = await http.SendAsync(other))
        {
            Expect("another host name is refused", answer.StatusCode == HttpStatusCode.MisdirectedRequest);
        }

        using (var post = await http.PostAsync("/", new StringContent("x")))
        {
            Expect("only GET", post.StatusCode == HttpStatusCode.BadRequest);
        }

        Expect("a socket from another page is refused", await OpenAsync(port, certificate, "https://evil.example") is null);

        using (var hasty = await OpenAsync(port, certificate))
        {
            await SendAsync(hasty!, new JsonObject { ["type"] = "tap" });
            Expect("nothing is taken before the number", await ReadAsync(hasty!) is null && handler.Seen == 0);
        }

        using (var phone = await OpenAsync(port, certificate))
        {
            await SendAsync(phone!, new JsonObject { ["type"] = "code", ["code"] = shown == "000000" ? "000001" : "000000" });
            Expect("a wrong number", (string?)(await ReadAsync(phone!))?["type"] == "wrong");
            await SendAsync(phone!, new JsonObject { ["type"] = "code", ["code"] = shown });
            Expect("the right number", (string?)(await ReadAsync(phone!))?["type"] == "ok");
            await SendAsync(phone!, new JsonObject { ["type"] = "ping", ["n"] = 7 });
            Expect("a message there and back", (int?)(await ReadAsync(phone!))?["n"] == 7);

            using var second = await OpenAsync(port, certificate);
            await SendAsync(second!, new JsonObject { ["type"] = "code", ["code"] = shown });
            Expect("one phone at a time", (string?)(await ReadAsync(second!))?["type"] == "busy");

            await SendAsync(phone!, new JsonObject { ["type"] = "text", ["text"] = new string('x', RemoteServer.MostText) });
            Expect("too long a message ends the connection", await ReadAsync(phone!) is null);
        }

        for (var i = 0; i < 50 && handler.Left == 0; i++)
        {
            await Task.Delay(100);
        }

        Expect("its end is noticed", handler.Left == 1);
        using (var late = await OpenAsync(port, certificate))
        {
            await SendAsync(late!, new JsonObject { ["type"] = "code", ["code"] = shown });
            Expect("a number works once", (string?)(await ReadAsync(late!))?["type"] != "ok");
        }

        return good;
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task<ClientWebSocket?> OpenAsync(int port, X509Certificate2 certificate, string? origin = null)
    {
        var socket = new ClientWebSocket();
        socket.Options.Proxy = null;
        socket.Options.RemoteCertificateValidationCallback = (_, given, _, _) => given is X509Certificate2 c && c.Thumbprint == certificate.Thumbprint;
        socket.Options.SetRequestHeader("Origin", origin ?? $"https://127.0.0.1:{port}");
        try
        {
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await socket.ConnectAsync(new Uri($"wss://127.0.0.1:{port}/ws"), wait.Token);
            return socket;
        }
        catch (WebSocketException)
        {
            socket.Dispose();
            return null;
        }
    }

    private static Task SendAsync(ClientWebSocket socket, JsonObject message) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(message.ToJsonString()), WebSocketMessageType.Text, true, CancellationToken.None);

    private static async Task<JsonObject?> ReadAsync(ClientWebSocket socket)
    {
        using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var buffer = new byte[8192];
        try
        {
            var part = await socket.ReceiveAsync(buffer, wait.Token);
            return part.MessageType == WebSocketMessageType.Text ? JsonNode.Parse(buffer.AsSpan(0, part.Count)) as JsonObject : null;
        }
        catch (Exception ex) when (ex is WebSocketException or IOException)
        {
            return null;
        }
    }

    private sealed class Echo : IRemoteHandler
    {
        public int Seen { get; private set; }

        public int Left { get; private set; }

        public void Connected(RemoteSession session)
        {
        }

        public void Message(RemoteSession session, JsonObject message)
        {
            Seen++;
            _ = session.SendAsync(new JsonObject { ["type"] = "pong", ["n"] = RemoteServer.Number(message, "n", 1000) });
        }

        public void Gone(RemoteSession session) => Left++;
    }
}
