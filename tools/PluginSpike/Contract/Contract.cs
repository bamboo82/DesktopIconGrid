namespace PluginSpike.Contract;

/// <summary>A plugin of the trial: started once, then asked with plain words.</summary>
public interface IPlugin
{
    void Start(IPluginHost host);

    string Call(string what);

    void Stop();
}

public interface IPluginHost
{
    /// <summary>What the start is to do wrong, or nothing.</summary>
    string StartText { get; }

    /// <summary>Shows a face on the tile; <paramref name="pixels"/> are <paramref name="side"/> × <paramref name="side"/> raw BGRA, or none.</summary>
    void Show(string text, int side, byte[]? pixels);
}
