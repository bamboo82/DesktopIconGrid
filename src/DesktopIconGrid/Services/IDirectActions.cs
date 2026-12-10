using DesktopIconGrid.Core.Sync.Direct;

namespace DesktopIconGrid.Services;

/// <summary>What the Neighbors map needs of <see cref="DirectService"/> for 檢查連線, 立即重試 and a row's offline word (0.19.0 plan 47); tests give their own.</summary>
public interface IDirectActions
{
    /// <summary>A check began or ended; raised on the dispatcher's thread.</summary>
    event EventHandler? CheckingChanged;

    /// <summary>A check runs now: 檢查連線 is greyed.</summary>
    bool IsChecking { get; }

    /// <summary>What is known of a PC that is offline: the next try, or that this PC waits for its offer, and why.</summary>
    DirectStatus StatusOf(string id);

    /// <summary>立即重試 for these PCs.</summary>
    void RetryNow(IEnumerable<string> ids);

    /// <summary>檢查連線 for these PCs; false when nothing was checked (one runs, or each was checked in the last 10 s).</summary>
    Task<bool> CheckAsync(IEnumerable<string> ids);
}
