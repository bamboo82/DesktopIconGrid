using System.Globalization;
using DesktopIconGrid.Plugin;

namespace ClockWords;

internal sealed class WordsTiles(IPluginHost host) : ITileFactory
{
    // One field of each kind but the secret, which the other tile has.
    public IReadOnlyList<FormField> Form =>
    [
        new ChoiceField("style", Strings.Of("Style"), [new("words", Strings.Of("Words")), new("digits", Strings.Of("Digits"))], "words"),
        new NumberField("offset", Strings.Of("Offset"), 0, -12, 14) { Hint = Strings.Of("OffsetHint") },
        new TextField("caption", Strings.Of("Caption")),
        new TickField("gauge", Strings.Of("Gauge")),
        new ColorField("dot", Strings.Of("Dot"), "#4CC2FF") { Hint = Strings.Of("DotHint") },
    ];

    public ITile Create(ITileSite site) => new WordsTile(host, site);
}

/// <summary>Shows the time and draws it again each minute.</summary>
internal sealed class WordsTile : ITile
{
    private readonly IPluginHost _host;
    private readonly ITileSite _site;
    private readonly CancellationTokenSource _gone = new();

    public WordsTile(IPluginHost host, ITileSite site)
    {
        _host = host;
        _site = site;
        host.LookChanged += OnLookChanged;
        SetMenu();
        _ = RunAsync();
    }

    public void SettingsChanged() => Show();

    public void MenuChosen(string id) => _host.Notify(Strings.Of("TheTime"), Words(Now));

    public void Dispose()
    {
        _host.LookChanged -= OnLookChanged;
        _gone.Cancel();
    }

    // Perhaps another language: everything that has a text is made again. The bar asks for the form by itself.
    private void OnLookChanged(object? sender, EventArgs e)
    {
        SetMenu();
        Show();
    }

    private void SetMenu() => _site.SetMenu([new MenuEntry("say", Strings.Of("SayIt"))]);

    private DateTime Now => DateTime.Now.AddHours(double.Parse(_site.Settings.GetValueOrDefault("offset", "0"), CultureInfo.InvariantCulture));

    // Begun on the plugin's thread, so it goes on there after each wait: no lock is needed anywhere.
    private async Task RunAsync()
    {
        try
        {
            while (true)
            {
                Show();
                await Task.Delay(TimeSpan.FromSeconds(60 - DateTime.Now.Second), _gone.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // The tile left the bar.
        }
    }

    private void Show()
    {
        var now = Now;
        var isDigits = _site.Settings.GetValueOrDefault("style") == "digits";
        _site.Show(new TileFace
        {
            Text = isDigits ? now.ToString("HH:mm", CultureInfo.InvariantCulture) : Words(now),
            Caption = _site.Settings.GetValueOrDefault("caption"),
            Gauge = _site.Settings.GetValueOrDefault("gauge") == "true" ? now.Minute / 60.0 : null,
            Picture = isDigits ? Dot(_site.Settings.GetValueOrDefault("dot", "#4CC2FF"), _site.PictureSize) : null,
            ToolTip = $"{_site.Name}\n{now.ToString("f", _host.Language)}",
        });
    }

    private static string Words(DateTime time) => time.Minute switch
    {
        < 8 => Strings.Of("Oclock", Hour(time.Hour)),
        < 23 => Strings.Of("Quarter", Hour(time.Hour)),
        < 38 => Strings.Of("Half", Hour(time.Hour)),
        < 53 => Strings.Of("QuarterTo", Hour(time.Hour + 1)),
        _ => Strings.Of("Oclock", Hour(time.Hour + 1)),
    };

    private static string Hour(int hour) => Strings.Of("Hours").Split(',')[hour % 12];

    private static TilePicture Dot(string color, int side)
    {
        var radius = side / 2.0;
        var rgb = int.Parse(color.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var pixels = new byte[side * side * 4];
        for (var i = 0; i < side * side; i++)
        {
            var (x, y) = ((i % side) + 0.5 - radius, (i / side) + 0.5 - radius);
            if ((x * x) + (y * y) <= radius * radius)
            {
                pixels[i * 4] = (byte)rgb;
                pixels[(i * 4) + 1] = (byte)(rgb >> 8);
                pixels[(i * 4) + 2] = (byte)(rgb >> 16);
                pixels[(i * 4) + 3] = 255;
            }
        }

        return new TilePicture(side, side, pixels);
    }
}
