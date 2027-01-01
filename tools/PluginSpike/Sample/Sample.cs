using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using PluginSpike.Contract;

namespace PluginSpike.Sample;

/// <summary>Does what the trial asks, also what a plugin should not.</summary>
public sealed class SamplePlugin : IPlugin
{
    private static readonly List<byte[]> Kept = [];

    private IPluginHost? _host;
    private Timer? _timer;

    public void Start(IPluginHost host)
    {
        _host = host;
        if (host.StartText == "throw")
        {
            throw new InvalidOperationException("thrown in Start");
        }
    }

    public void Stop() => _host = null;

    public string Call(string what)
    {
        switch (what.Split(':')[0])
        {
            case "where":
                var own = typeof(SamplePlugin).Assembly;
                return $"{AssemblyLoadContext.GetLoadContext(own)?.Name}; contract from {AssemblyLoadContext.GetLoadContext(typeof(IPlugin).Assembly)?.Name}; file \"{Path.GetFileName(own.Location)}\"";
            case "package":
                var package = typeof(Microsoft.Extensions.Logging.ILogger).Assembly;
                return $"{package.GetName().Version} in {AssemblyLoadContext.GetLoadContext(package)?.Name}";
            case "native":
                return Marshal.PtrToStringUTF8(sqlite3_libversion()) ?? "?";
            case "bars-own":
                try
                {
                    return "LOADED " + Assembly.Load(what.Split(':')[1]).FullName;
                }
                catch (Exception ex)
                {
                    return "refused: " + ex.GetType().Name;
                }

            case "throw":
                throw new InvalidOperationException("thrown in a call");
            case "throw-later":
                _timer = new Timer(_ => throw new InvalidOperationException("thrown on a timer"), null, 300, Timeout.Infinite);
                return "soon";
            case "keep-timer":
                _timer = new Timer(_ => _host?.Show("tick", 0, null), null, 100, 100);
                return "ticking";
            case "hang":
                Thread.Sleep(Timeout.Infinite);
                return "never";
            case "exit":
                Environment.Exit(7);
                return "never";
            case "allocate":
                while (true)
                {
                    var some = new byte[1 << 20];
                    Array.Fill(some, (byte)1);
                    Kept.Add(some);
                }

            case "allocate-native":
                for (var megabytes = 0; ; megabytes++)
                {
                    unsafe
                    {
                        NativeMemory.Fill(NativeMemory.Alloc(1 << 20), 1 << 20, 1); // throws when Windows gives no more
                    }
                }

            case "overflow":
                return Deeper(0).ToString(System.Globalization.CultureInfo.InvariantCulture);
            case "start-child":
                using (var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--sleep") { UseShellExecute = false }))
                {
                    return child!.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

            case "flood":
                // flood:<updates a second>:<seconds>:<side of the picture, 0 for text only>
                var numbers = what.Split(':').Skip(1).Select(int.Parse).ToArray();
                var pixels = numbers[2] == 0 ? null : new byte[numbers[2] * numbers[2] * 4];
                var host = _host!;
                var watch = Stopwatch.StartNew();
                var sent = 0;
                for (; sent < numbers[0] * numbers[1]; sent++)
                {
                    pixels?.AsSpan(0, 4096).Fill((byte)sent);
                    host.Show($"{sent}", numbers[2], pixels);
                    var wait = ((sent + 1) * 1000.0 / numbers[0]) - watch.Elapsed.TotalMilliseconds;
                    if (wait > 1)
                    {
                        Thread.Sleep((int)wait);
                    }
                }

                return $"{sent} in {watch.ElapsedMilliseconds} ms";
            default:
                return "?";
        }
    }

    private static int Deeper(int depth) => depth < 0 ? 0 : Deeper(depth + 1) + 1;

    [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr sqlite3_libversion();
}
