using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Sync.Direct;

namespace DesktopIconGrid.Core.Plugins.Hosting;

/// <summary>
/// One plugin's lines in the program's log, under a source of its own (<see cref="Category"/>), so the log window can show them alone.
/// What the plugin says is a stranger's text: one line each, through <see cref="DirectStory.Printable"/>, at most
/// <see cref="PerSecond"/> a second with the rest counted and said once, and without any secret it was given.
/// </summary>
internal sealed class PluginLog(string id, AppLog log, TimeProvider time)
{
    public const int PerSecond = 20;
    public const int MaxLine = 500;
    public const int MaxLast = 20;

    private readonly Lock _gate = new();
    private readonly Queue<string> _last = [];
    private readonly HashSet<string> _secrets = [];
    private long _second = time.GetTimestamp();
    private int _taken;
    private int _dropped;

    public string Category { get; } = CategoryOf(id);

    /// <summary>What the plugin, and the bar about it, said last; kept after it stopped.</summary>
    public IReadOnlyList<string> Last
    {
        get
        {
            lock (_gate)
            {
                return [.. _last];
            }
        }
    }

    public static string CategoryOf(string id) => "Plugin " + id;

    /// <summary>A secret the plugin was given: if it writes it down, the log does not.</summary>
    public void Hide(string secret)
    {
        if (secret.Length >= 4) // a shorter one is in many words, and hiding it would say what it is
        {
            lock (_gate)
            {
                _secrets.Add(secret);
            }
        }
    }

    /// <summary>The text without the secrets the plugin was given.</summary>
    public string Without(string text)
    {
        lock (_gate)
        {
            return _secrets.Aggregate(text, (rest, secret) => rest.Replace(secret, "•••", StringComparison.Ordinal));
        }
    }

    /// <summary>What the plugin said.</summary>
    public void Plugin(bool isProblem, string text)
    {
        lock (_gate)
        {
            foreach (var line in Without(text).Split('\n').Select(line => DirectStory.Printable(line, MaxLine)).Where(line => line.Length > 0))
            {
                EndSecond();
                if (_taken == PerSecond)
                {
                    _dropped++;
                    continue;
                }

                _taken++;
                Write(isProblem ? LogLevel.Warning : LogLevel.Info, line);
            }
        }
    }

    /// <summary>What the bar says about the plugin; not counted.</summary>
    public void Bar(string text, bool isProblem = false)
    {
        lock (_gate)
        {
            Write(isProblem ? LogLevel.Warning : LogLevel.Info, text);
        }
    }

    /// <summary>Says what was left out once its second is over, also when nothing follows.</summary>
    public void Flush()
    {
        lock (_gate)
        {
            EndSecond();
        }
    }

    private void EndSecond()
    {
        if (time.GetElapsedTime(_second) < TimeSpan.FromSeconds(1))
        {
            return;
        }

        _second = time.GetTimestamp();
        _taken = 0;
        if (_dropped > 0)
        {
            var dropped = _dropped;
            _dropped = 0;
            Write(LogLevel.Warning, $"{dropped} more line(s) in a second were left out");
        }
    }

    private void Write(LogLevel level, string line)
    {
        _last.Enqueue(line);
        while (_last.Count > MaxLast)
        {
            _last.Dequeue();
        }

        if (level == LogLevel.Warning)
        {
            log.Warning(Category, line);
        }
        else
        {
            log.Info(Category, line);
        }
    }
}
