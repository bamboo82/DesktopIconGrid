namespace DesktopIconGrid.Core.Launching;

/// <summary>
/// How often the bar looks again whether its shortcuts' targets are on this PC when it comes into use (0.17.1 plan 43
/// WP2): on activation or when it comes out of auto-hide, at most once every <see cref="Interval"/>. A layout that
/// arrives, a repair, an edit or a drive change Windows reports checks at once and starts the interval again, since it
/// has just looked.
/// </summary>
public sealed class MissingRecheck
{
    /// <summary>The shortest time between two checks that come from the bar being used.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);

    private DateTimeOffset? _last;

    /// <summary>
    /// True, and the time noted, when the bar's use at <paramref name="now"/> may check again: the first time, or
    /// <see cref="Interval"/> or more after the last check. A clock that went back counts as the interval passed.
    /// </summary>
    public bool TryStart(DateTimeOffset now)
    {
        if (_last is { } last && now >= last && now - last < Interval)
        {
            return false;
        }

        _last = now;
        return true;
    }

    /// <summary>A check made for another reason at <paramref name="now"/>: the bar's next use waits the interval from here.</summary>
    public void Checked(DateTimeOffset now) => _last = now;
}
