using DesktopIconGrid.Plugin;

namespace ClockWords;

internal sealed class StarterTiles(IPluginHost host) : ITileFactory
{
    public IReadOnlyList<FormField> Form =>
    [
        new TextField("item", Strings.Of("Item")) { Hint = Strings.Of("ItemHint") },
        new SecretField("code", Strings.Of("Code")) { Hint = Strings.Of("CodeHint") },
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

    public void SettingsChanged() => _site.Show(new TileFace { Glyph = "▶", Caption = _site.Settings.GetValueOrDefault("item", Strings.Of("NotSet")) });

    // async void is right here: what it throws goes into the plugin's log.
    public async void Clicked(ClickKeys keys)
    {
        if (await _site.GetSecretAsync("code") is not null && !keys.HasFlag(ClickKeys.Ctrl))
        {
            _site.Show(new TileFace { Glyph = "▶", Caption = Strings.Of("HoldCtrl"), Tone = TileTone.Warning });
            return;
        }

        var name = _site.Settings.GetValueOrDefault("item");
        var item = (await _host.Bar.GetItemsAsync()).FirstOrDefault(item => item.Kind == BarEntryKind.Shortcut && item.Name == name);
        if (item is not null && await _host.Bar.LaunchAsync(item.Id))
        {
            _host.Notify(Strings.Of("Started"), item.Name);
            _site.Show(new TileFace { Glyph = "▶", Caption = item.Name, Tone = TileTone.Good });
        }
        else
        {
            _site.Show(new TileFace { Glyph = "▶", Caption = Strings.Of("NoItem"), Tone = TileTone.Critical });
        }
    }

    public void Dispose()
    {
    }
}
