using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Sync.Direct;

namespace DesktopIconGrid.Core.Plugins.Hosting;

/// <summary>
/// One plugin's lines, a source of their own (<see cref="Category"/>) in the log window. What the plugin says is a stranger's text: one
/// line each, through <see cref="DirectStory.Printable"/>, with <see cref="Mark"/> before it, which no line of the bar's has; without
/// any secret it was given; at most <see cref="PerSecond"/> a second and <see cref="PerHour"/> an hour. It goes into a log and a file of
/// the plugin's own, so that however much it says, the bar's own story stays. What the bar says about it is in both.
/// </summary>
internal sealed class PluginLog(string id, AppLog log, TimeProvider time)
{
    public const string Mark = "plugin> ";
    public const int PerSecond = 20;
    public const int PerHour = 3000;
    public const int MaxLine = 500;
    public const int MaxLast = 20;
    public const long MaxFileBytes = 1 << 20;

    private const int MaxOwnLine = 2500; // a path and an address of 2048 fit
    private const int InMemory = 500;

    private readonly Lock _gate = new();
    private readonly Queue<string> _last = [];
    private readonly HashSet<string> _secrets = [];
    private AppLog? _own;
    private long _second = time.GetTimestamp();
    private long _hour = time.GetTimestamp();
    private int _taken;
    private int _dropped;
    private int _takenThisHour;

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
    /// <param name="leftOut">The lines its host left out before this one by the same limit.</param>
    public void Plugin(bool isProblem, string text, int leftOut = 0)
    {
        lock (_gate)
        {
            EndSecond();
            _dropped += leftOut;
            foreach (var line in Without(text).Split('\n').Select(line => DirectStory.Printable(line, MaxLine)).Where(line => line.Length > 0))
            {
                Count(isProblem ? LogLevel.Warning : LogLevel.Info, Mark + line);
            }
        }
    }

    /// <summary>What the bar says about something the plugin may do as often as it likes: counted as its own lines, and not in the bar's log.</summary>
    public void About(string text)
    {
        lock (_gate)
        {
            EndSecond();
            Count(LogLevel.Warning, DirectStory.Printable(Without(text), MaxLine));
        }
    }

    /// <summary>What the bar says about the plugin; not counted, and in the bar's own log too.</summary>
    public void Bar(string text, bool isProblem = false)
    {
        lock (_gate)
        {
            var line = DirectStory.Printable(Without(text), MaxOwnLine);
            var level = isProblem ? LogLevel.Warning : LogLevel.Info;
            Remember(line);
            log.Add(level, Category, line);
            Own.AddToFile(level, Category, line); // the log window shows it once, from the bar's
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

    private AppLog Own
    {
        get
        {
            if (_own is null)
            {
                _own = new AppLog(InMemory);
                if (log.FilePath is { } file)
                {
                    try
                    {
                        _own.AttachFile(Path.Combine(Path.GetDirectoryName(file)!, "plugins", id, "plugin.log"), MaxFileBytes);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        log.Warning(Category, $"Its log has no file: {ex.Message}");
                    }
                }

                log.AddBeside(_own);
            }

            return _own;
        }
    }

    private void EndSecond()
    {
        if (time.GetElapsedTime(_hour) >= TimeSpan.FromHours(1))
        {
            _hour = time.GetTimestamp();
            _takenThisHour = 0;
        }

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

    private void Count(LogLevel level, string line)
    {
        if (_taken == PerSecond)
        {
            _dropped++;
            return;
        }

        _taken++;
        Write(level, line);
    }

    private void Write(LogLevel level, string line)
    {
        Remember(line); // also over the hour's limit: a plugin's last words are wanted when it fails
        if (_takenThisHour == PerHour)
        {
            return;
        }

        Own.Add(level, Category, line);
        if (++_takenThisHour == PerHour)
        {
            Bar($"It wrote {PerHour} lines within an hour; what it writes in the rest of that hour is left out", isProblem: true);
        }
    }

    private void Remember(string line)
    {
        _last.Enqueue(line);
        while (_last.Count > MaxLast)
        {
            _last.Dequeue();
        }
    }
}
