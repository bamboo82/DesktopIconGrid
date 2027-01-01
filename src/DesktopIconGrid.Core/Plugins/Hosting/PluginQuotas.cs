namespace DesktopIconGrid.Core.Plugins.Hosting;

/// <summary>
/// How often a plugin may ask the bar for something. The host keeps to them, so that an author sees why in the plugin's log, and the
/// bar counts again by itself. Whoever goes over <see cref="Budget"/> is no host of ours any more and is ended.
/// </summary>
internal sealed class PluginQuotas(TimeProvider time)
{
    public const int NoticesAMinute = 5;
    public const int LaunchesAMinute = 10;
    public const int OpensAMinute = 10;
    public const int ReadsAMinute = 30;
    public const int SecretsAMinute = 120;

    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    public Quota Notices { get; } = new(time, NoticesAMinute, Minute);

    public Quota Launches { get; } = new(time, LaunchesAMinute, Minute);

    public Quota Opens { get; } = new(time, OpensAMinute, Minute);

    public Quota Reads { get; } = new(time, ReadsAMinute, Minute);

    public Quota Secrets { get; } = new(time, SecretsAMinute, Minute);
}

/// <summary>
/// What may come from one host: so much a second, over five seconds, more with each tile it has. A tile of an honest host shows at most
/// four faces a second, each of 256 KB at most, and as many menus.
/// </summary>
internal sealed class Budget(TimeProvider time)
{
    private const double Seconds = 5;

    private double _messages;
    private double _bytes;
    private long _at = time.GetTimestamp();

    /// <summary>False when it is too much.</summary>
    public bool Take(int bytes, int tiles)
    {
        var (mostMessages, mostBytes) = (100.0 + (16 * tiles), (4.0 + (2 * tiles)) * (1 << 20));
        var now = time.GetTimestamp();
        var passed = time.GetElapsedTime(_at, now).TotalSeconds;
        _at = now;
        _messages = Math.Max(0, _messages - (passed * mostMessages)) + 1;
        _bytes = Math.Max(0, _bytes - (passed * mostBytes)) + bytes;
        return _messages <= mostMessages * Seconds && _bytes <= mostBytes * Seconds;
    }
}
