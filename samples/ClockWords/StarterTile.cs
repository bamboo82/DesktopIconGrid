using DesktopIconGrid.Plugin;

namespace ClockWords;

internal sealed class StarterTiles(IPluginHost host) : ITileFactory
{
    public IReadOnlyList<FormField> Form =>
    [
        new TextField("item", "Item of the bar") { Hint = "Its name as the bar has it." },
        new SecretField("code", "Code") { Hint = "With one, a click starts the item only while Ctrl is held." },
    ];

    public ITile Create(ITileSite site) => new StarterTile(host, site);
}

/// <summary>Starts an item of the bar at a click. Its settings decide what it does, so plugin.json says "acts".</summary>
internal sealed class StarterTile : ITile
{
    private readonly IPluginHost _host;
    private readonly ITileSite _site;

    public StarterTile(IPluginHost host, ITileSite site)
    {
        (_host, _site) = (host, site);
        SettingsChanged();
    }

    public void SettingsChanged() => _site.Show(new TileFace { Glyph = "▶", Caption = _site.Settings.GetValueOrDefault("item", "not set") });

    // async void is right here: what it throws goes into the plugin's log.
    public async void Clicked(ClickKeys keys)
    {
        if (await _site.GetSecretAsync("code") is not null && !keys.HasFlag(ClickKeys.Ctrl))
        {
            _site.Show(new TileFace { Glyph = "▶", Caption = "hold Ctrl", Tone = TileTone.Warning });
            return;
        }

        var name = _site.Settings.GetValueOrDefault("item");
        var item = (await _host.Bar.GetItemsAsync()).FirstOrDefault(item => item.Kind == BarEntryKind.Shortcut && item.Name == name);
        if (item is not null && await _host.Bar.LaunchAsync(item.Id))
        {
            _host.Notify("Started", item.Name);
            _site.Show(new TileFace { Glyph = "▶", Caption = item.Name, Tone = TileTone.Good });
        }
        else
        {
            _site.Show(new TileFace { Glyph = "▶", Caption = "no such item", Tone = TileTone.Critical });
        }
    }

    public void Dispose()
    {
    }
}
