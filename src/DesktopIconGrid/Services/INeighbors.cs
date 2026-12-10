using DesktopIconGrid.Core.Sync;

namespace DesktopIconGrid.Services;

/// <summary>What the Neighbors map (0.18.0 plan 42 WP2) needs of <see cref="NeighborService"/>; tests give their own.</summary>
public interface INeighbors
{
    /// <summary>The other PCs' cards changed; raised on the dispatcher's thread.</summary>
    event EventHandler? CardsChanged;

    /// <summary>The other PCs' cards as last read, by name.</summary>
    IReadOnlyList<NeighborCard> Cards { get; }

    /// <summary>Whether a sync folder or a Google Drive sign-in is set up.</summary>
    bool HasPlace { get; }

    /// <summary>The cards have been read once since the start (or found to have no place): what is not among them is not in Neighbors.</summary>
    bool HasRead { get; }

    /// <summary>This PC's card as it would be written now.</summary>
    Task<NeighborCard> ThisPcAsync();

    /// <summary>The card of <paramref name="id"/> as it is in the sync place now (0.19.0 plan 47's check); none when not there.</summary>
    Task<NeighborCard?> CardInPlaceAsync(string id);

    /// <summary>Reads the cards again; done when that look ended.</summary>
    Task RefreshAsync();

    /// <summary>Removes a PC from the map and deletes its card from the sync place; false when the card could not be deleted.</summary>
    Task<bool> RemoveAsync(string id);

    /// <summary>The PC <paramref name="id"/>'s direct connection is open and its hello passed (0.19.0 plan 44 WP3).</summary>
    bool IsOnline(string? id);

    /// <summary>A PC came online or went offline, or the direct connection went on or off; raised on the dispatcher's thread.</summary>
    event EventHandler? OnlineChanged;

    /// <summary>The direct connection is on and works (WP6): only then do the map and the icons say online or offline.</summary>
    bool DirectIsOn { get; }
}
