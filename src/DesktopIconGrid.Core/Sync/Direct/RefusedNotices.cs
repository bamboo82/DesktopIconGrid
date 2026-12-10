namespace DesktopIconGrid.Core.Sync.Direct;

/// <summary>
/// When a file or folder was refused because this PC does not take files now, whether to say so (0.20.0 plan 51 WP1):
/// at most once for each sending PC in <see cref="Every"/>. A batch of 20 files is 20 refusals and one notice; each
/// refusal keeps its own log line. Safe to call from the connections' threads.
/// </summary>
public sealed class RefusedNotices
{
    /// <summary>The least time between two notices for one sending PC.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(10);

    private readonly object _lock = new();
    private readonly Dictionary<string, DateTimeOffset> _told = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a refusal from <paramref name="senderId"/> at <paramref name="now"/> is said; when it is, the next one
    /// from that PC is said no sooner than <see cref="Every"/> later. A clock that went back says it again.
    /// </summary>
    public bool Tell(string senderId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(senderId);
        lock (_lock)
        {
            if (_told.TryGetValue(senderId, out var told) && now >= told && now - told < Every)
            {
                return false;
            }

            foreach (var gone in _told.Where(entry => now - entry.Value >= Every).Select(entry => entry.Key).ToList())
            {
                _told.Remove(gone); // only the PCs told within the last ten minutes are kept
            }

            _told[senderId] = now;
            return true;
        }
    }
}
