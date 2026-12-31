using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Windows.Media.Control;

namespace RemoteSpike;

/// <summary>Plan 55's spike: README.md says how to run it. <c>--check</c> runs without a phone and without listening on the network.</summary>
internal static class Program
{
    private const int Port = 47800;

    private static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RemoteSpike");

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        if (args is ["--check"])
        {
            return await CheckAsync() ? 0 : 1;
        }

        if (Native.IsElevatedHalf())
        {
            Console.WriteLine("這個程式不以系統管理員身分執行：請關閉它，再以一般方式開啟。");
            return 1;
        }

        var addresses = Addresses();
        if (addresses.Count == 0)
        {
            Console.WriteLine("這部電腦目前沒有區域網路位址。請連上和手機相同的 Wi-Fi 或網路。");
            return 1;
        }

        Console.WriteLine("RemoteSpike：手機遙控的試驗。執行期間，手機可以在輸入數字後移動這部電腦的滑鼠並輸入文字。");
        Console.WriteLine($"按 Enter 後，它會在這部電腦的區域網路位址上接聽連接埠 {Port}，直到您結束它。");
        Console.WriteLine("Windows 防火牆第一次會詢問：請只在家用（私人）網路允許。拒絕的話，手機會連不上。");
        Console.WriteLine("不想繼續，請直接關閉這個視窗。");
        Console.ReadLine();

        using var certificate = Certificate(addresses, out var made);
        var code = new PairCode(number => Console.WriteLine($"    在手機上輸入：{number[..3]} {number[3..]}（中間不用空格）"));
        var trial = new Trial(code);
        using (var server = new RemoteServer(certificate, addresses, Port, code, trial, Console.WriteLine))
        {
            try
            {
                server.Start();
            }
            catch (SocketException ex)
            {
                Console.WriteLine($"無法接聽連接埠 {Port}：{ex.SocketErrorCode}");
                return 1;
            }

            Console.WriteLine("在 Android 手機的 Chrome 開啟：");
            foreach (var address in addresses)
            {
                Console.WriteLine($"    https://{address}:{Port}");
            }

            Console.WriteLine($"Chrome 會警告憑證（{(made ? "這次新做的" : "和上次相同")}）：按「進階」，再按「繼續前往」。");
            var authority = Path.Combine(Folder, "RemoteSpike-ca.crt");
            File.WriteAllBytes(authority, certificate.Authority.RawData);
            Console.WriteLine("要讓 Chrome 不再警告，請把這台電腦的憑證裝到手機（手機頁面上有下載連結，也可以用傳輸線複製這個檔案）：");
            Console.WriteLine($"    {authority}");
            Console.WriteLine("手機：設定 > 安全性 > 加密與憑證 > 安裝憑證 > CA 憑證（名稱依手機而異）。裝好後，請核對手機上顯示的 SHA-256 指紋：");
            Console.WriteLine($"    {certificate.Fingerprint}");
            Console.WriteLine("指紋不同，就立刻從手機移除那個憑證。");
            code.Next();
            Console.WriteLine("做完後在這裡按 Enter 結束。");
            Console.ReadLine();
        }

        Console.WriteLine("---- 結果（可以整段貼上）----");
        Console.WriteLine($"R0 Windows {Environment.OSVersion.Version}; certificate {(made ? "new" : "kept")}; addresses {addresses.Count}; level {Native.OwnLevel()}");
        foreach (var line in trial.Lines)
        {
            Console.WriteLine(line);
        }

        Console.WriteLine("----");
        Console.WriteLine("按 Enter 關閉。");
        Console.ReadLine();
        return 0;
    }

    /// <summary>The private addresses of the networks this PC is on; those with a gateway when there are any, which leaves virtual switches out.</summary>
    private static List<IPAddress> Addresses()
    {
        var all = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .Select(n => n.GetIPProperties())
            .SelectMany(p => p.UnicastAddresses.Select(a => (a.Address, Gateway: p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))))
            .Where(a => RemoteServer.IsPrivate(a.Address))
            .ToList();
        return [.. (all.Any(a => a.Gateway) ? all.Where(a => a.Gateway) : all).Select(a => a.Address).Distinct()];
    }

    /// <summary>
    /// The same certificate at the next run while the addresses are the same, so the trial shows whether Chrome asks again. It is
    /// kept for this Windows user on this PC only (DPAPI), in %LOCALAPPDATA%\RemoteSpike.
    /// </summary>
    private static OwnCertificate Certificate(IReadOnlyList<IPAddress> addresses, out bool made)
    {
        var file = Path.Combine(Folder, "certificate.bin");
        made = false;
        try
        {
            var kept = OwnCertificate.Load(ProtectedData.Unprotect(File.ReadAllBytes(file), null, DataProtectionScope.CurrentUser));
            var names = kept.Server.Extensions.OfType<X509SubjectAlternativeNameExtension>().SelectMany(e => e.EnumerateIPAddresses()).ToHashSet();
            if (kept.Server.NotAfter > DateTime.Now.AddDays(1) && addresses.All(names.Contains))
            {
                return kept;
            }

            kept.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            // None yet, or not ours to read: a new one.
        }

        made = true;
        var bytes = OwnCertificate.Make(addresses);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser));
        return OwnCertificate.Load(bytes);
    }

    private static async Task<bool> CheckAsync()
    {
        var good = await ServerCheck.RunAsync();
        var size = Native.InputSize == (IntPtr.Size == 8 ? 40 : 28);
        Console.WriteLine($"{(size ? "ok  " : "FAIL")} INPUT is {Native.InputSize} bytes");
        var level = Native.OwnLevel().StartsWith("0x", StringComparison.Ordinal);
        Console.WriteLine($"{(level ? "ok  " : "FAIL")} own integrity level {Native.OwnLevel()}");

        // Only told: a build machine may have no desktop, sound or media service.
        Console.WriteLine($"info input desktop ours {Native.IsOnOurDesktop(out var name)} ({name}); elevated {Native.IsElevatedHalf()}; mute {Mute.Read()?.ToString() ?? "unknown"}");
        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            Console.WriteLine($"info media sessions {manager.GetSessions().Count}");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.WriteLine($"info media sessions not available: 0x{ex.HResult:X8}");
        }

        return good && size && level;
    }
}
