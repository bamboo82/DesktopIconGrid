using DesktopIconGrid.Plugin;

namespace ClockWords;

/// <summary>The class plugin.json names. It makes a factory for each of the two kinds of tile.</summary>
public sealed class ClockWordsPlugin : IBarPlugin
{
    private IPluginHost _host = null!;

    public void Start(IPluginHost host)
    {
        _host = host;
        host.Log($"Hello in {host.Language.Name}");
    }

    public ITileFactory GetTiles(string kind) => kind == "words" ? new WordsTiles(_host) : new StarterTiles(_host);

    public void Stop() => _host.Log("Goodbye");
}
