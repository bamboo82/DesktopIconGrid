using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using DesktopIconGrid.Plugin;

namespace TestPlugin;

/// <summary>Its tiles do at a click what their setting <c>do</c> says; <c>start.txt</c> in its data folder says what goes wrong at the start.</summary>
public sealed class Plugin : IBarPlugin, ITileFactory
{
    public IPluginHost Host { get; private set; } = null!;

    public IReadOnlyList<FormField> Form => [new TextField("do", $"Do ({Host.Language.Name})"), new SecretField("key", "Key")];

    public void Start(IPluginHost host)
    {
        Host = host;
        var file = Path.Combine(host.DataFolder, "start.txt");
        switch (File.Exists(file) ? File.ReadAllText(file) : "")
        {
            case "throw":
                throw new InvalidOperationException("thrown in Start");
            case "hang":
                Thread.Sleep(Timeout.Infinite);
                break;
            case "exit":
                Environment.Exit(9);
                break;
        }

        host.LookChanged += (_, _) => host.Log($"look: {host.Language.Name} {host.Theme.Background} {CultureInfo.CurrentUICulture.Name}");
    }

    public ITileFactory GetTiles(string kind) => this;

    public ITile Create(ITileSite site) => new Tile(this, site);

    public void Stop() => File.AppendAllText(Path.Combine(Host.DataFolder, "stopped.txt"), "stopped\n");
}

internal sealed class Tile : ITile
{
    private static readonly List<byte[]> Kept = [];

    private readonly Plugin _plugin;
    private readonly ITileSite _site;
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private Timer? _timer;

    public Tile(Plugin plugin, ITileSite site)
    {
        (_plugin, _site) = (plugin, site);
        SettingsChanged();
        site.SetMenu([new MenuEntry("one", "One"), new MenuEntry("grey", "Grey", IsEnabled: false)]);
    }

    private IPluginHost Host => _plugin.Host;

    public void SettingsChanged() => Say($"do {_site.Settings.GetValueOrDefault("DO")}");

    public void Wheel(int steps) => Say($"wheel {steps}");

    public void Dropped(IReadOnlyList<string> paths) => Say($"dropped {string.Join(' ', paths)}");

    public void DroppedText(string text) => Say($"text {text}");

    public void MenuChosen(string id) => Say($"menu {id}");

    public void Dispose() => Host.Log("disposed");

    public async void Clicked(ClickKeys keys)
    {
        var words = _site.Settings.GetValueOrDefault("do", "").Split(':');
        switch (words[0])
        {
            case "keys":
                Say($"{keys}");
                break;
            case "name":
                Say($"{_site.Name} {_site.PictureSize}");
                break;
            case "throw":
                throw new InvalidOperationException("thrown in a call");
            case "throw-later":
                _timer = new Timer(_ => throw new InvalidOperationException("thrown on a timer"), null, 50, Timeout.Infinite);
                break;
            case "hang":
                Thread.Sleep(Timeout.Infinite);
                break;
            case "exit":
                Environment.Exit(7);
                break;
            case "overflow":
                Say($"{Deeper(0)}");
                break;
            case "allocate":
                while (true)
                {
                    var some = new byte[1 << 20];
                    Array.Fill(some, (byte)1);
                    Kept.Add(some);
                }

            case "start-child":
                using (var child = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 120 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true }))
                {
                    Say($"child {child!.Id}");
                }

                break;
            case "await":
                await Task.Delay(20);
                Say($"same thread {_thread == Environment.CurrentManagedThreadId}");
                break;
            case "faces":
                for (var i = 1; i <= int.Parse(words[1], CultureInfo.InvariantCulture); i++)
                {
                    Say($"face {i}");
                }

                break;
            case "glyph":
                _site.Show(new TileFace { Glyph = "▶", Caption = "Below", Tone = TileTone.Warning });
                break;
            case "gauge":
                _site.Show(new TileFace { Gauge = 0.4, Text = words.ElementAtOrDefault(1), Caption = "Inside", Tone = TileTone.Critical, ToolTip = "1\n2\n3\n4\n5\n6\n7" });
                break;
            case "picture":
                var pixels = new byte[16 * 16 * 4];
                for (var i = 0; i < pixels.Length; i += 4)
                {
                    (pixels[i + 2], pixels[i + 3]) = (200, 255); // red
                }

                _site.Show(new TileFace { Picture = new TilePicture(16, 16, pixels), Text = "12:34", Caption = "Over" });
                break;
            case "flood":
                for (var (end, i) = (Environment.TickCount64 + int.Parse(words[1], CultureInfo.InvariantCulture), 0); Environment.TickCount64 < end; i++)
                {
                    Say($"flood {i}");
                }

                Say("over");
                break;
            case "long":
                Say(new string('x', 201));
                break;
            case "log":
                for (var i = 1; i <= int.Parse(words[1], CultureInfo.InvariantCulture); i++)
                {
                    Host.Log($"line {i}");
                }

                break;
            case "secret":
                var secret = await _site.GetSecretAsync(words[1]);
                Host.Log($"secret {secret}");
                Say($"secret of {secret?.Length}");
                break;
            case "bar":
                Say(string.Join(' ', (await Host.Bar.GetItemsAsync()).Select(item => $"{item.Name}={item.Kind}")));
                break;
            case "launch":
                Say($"launched {await Host.Bar.LaunchAsync(Guid.Parse(words[1]))}");
                break;
            case "open":
                try
                {
                    Say($"opened {await Host.OpenAsync(string.Join(':', words[1..]))}");
                }
                catch (ArgumentException ex)
                {
                    Say(ex.GetType().Name);
                }

                break;
            case "result":
                Say($"{Host.Bar.GetItemsAsync().Result.Count} item");
                break;
            case "notice":
                Host.Notify("Title", words[1]);
                break;
            case "where":
                var own = typeof(Tile).Assembly;
                Say($"{AssemblyLoadContext.GetLoadContext(own)?.Name}, {own.Location.Length > 0}, {AssemblyLoadContext.GetLoadContext(typeof(IBarPlugin).Assembly) == AssemblyLoadContext.Default}");
                break;
            case "load":
                try
                {
                    Say("LOADED " + Assembly.Load(words[1]).GetName().Name);
                }
                catch (Exception ex)
                {
                    Say("refused " + ex.GetType().Name);
                }

                break;
            case "assemblies":
                // In the host's own context too: what the process has loaded, whoever asked for it.
                await File.WriteAllLinesAsync(Path.Combine(Host.DataFolder, "assemblies.txt"), AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetName().Name!));
                Say("written");
                break;
            case "environment":
                await File.WriteAllLinesAsync(Path.Combine(Host.DataFolder, "environment.txt"), [Environment.CommandLine, Environment.CurrentDirectory, RuntimeInformation.FrameworkDescription]);
                Say("written");
                break;
        }
    }

    private void Say(string text) => _site.Show(new TileFace { Text = text });

    private static int Deeper(int depth) => depth < 0 ? 0 : Deeper(depth + 1) + 1;
}
