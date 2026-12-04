using System.Globalization;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Sync;

namespace DesktopIconGrid.Core.SpecialIcons;

/// <summary>
/// The Computer icon (0.18.0 plan 42 WP3): one of the user's other PCs, added from the Neighbors map. It keeps the PC's
/// device id, which is what it stands for, and what was last seen of it (name, addresses, when its card was updated), so
/// it can say something when the card is gone or has not been read yet, and so that its caption can follow a renamed PC
/// until the user renames it. It syncs with the bar like any icon. What it
/// keeps is read as a card is read (<see cref="NeighborCards"/>' rules), since a synced bar may hold anything.
/// </summary>
public static class ComputerIcons
{
    /// <summary>The PC's device id, the icon's identity.</summary>
    public const string DeviceIdKey = "deviceId";

    /// <summary>The PC's name as last seen: the names table's original name.</summary>
    public const string NameKey = "deviceName";

    /// <summary>The PC's addresses as last seen, separated by spaces (an address has none).</summary>
    public const string AddressesKey = "addresses";

    /// <summary>When the PC's card was last updated, as last seen (UTC, round-trip format).</summary>
    public const string UpdatedKey = "updated";

    /// <summary>A new icon for the PC of <paramref name="card"/>, named as the PC is, with what the card says.</summary>
    public static SpecialIconItem Make(NeighborCard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        var icon = new SpecialIconItem { Kind = SpecialIconKinds.Computer, Name = card.Name, TextIcon = BuiltInTextIcons.Computer };
        icon.SetSetting(DeviceIdKey, card.Id.ToLowerInvariant());
        Keep(icon, card);
        return icon;
    }

    /// <summary>The PC the icon stands for, or <see langword="null"/> when it holds no device id.</summary>
    public static string? IdOf(SpecialIconItem icon)
    {
        ArgumentNullException.ThrowIfNull(icon);
        return string.Equals(icon.Kind, SpecialIconKinds.Computer, StringComparison.OrdinalIgnoreCase)
            && icon.GetSetting(DeviceIdKey) is { } id && FolderInbox.IsDeviceId(id)
                ? id.ToLowerInvariant()
                : null;
    }

    /// <summary>What the icon last saw of its PC, under the rules a card is read by; <see langword="null"/> without a device id.</summary>
    public static NeighborCard? LastSeen(SpecialIconItem icon)
    {
        if (IdOf(icon) is not { } id)
        {
            return null;
        }

        var addresses = (icon.GetSetting(AddressesKey) ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        DateTimeOffset? updated = DateTimeOffset.TryParse(icon.GetSetting(UpdatedKey), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when)
            ? when.ToUniversalTime()
            : null;
        return new NeighborCard(id, NeighborCards.NameFitToShow(icon.GetSetting(NameKey), id), NeighborCards.Clean(addresses), updated);
    }

    /// <summary>
    /// The icon follows its PC's card: the name it keeps, the addresses and the time, when any of them differs; and its
    /// caption while that is still the PC's name as the icon last saw it, as a Send to PC icon's does (one name for each
    /// PC, 0.14.0 A3; review 57 Q2). A caption the user changed stays. Returns whether anything changed; the bar keeps it
    /// with its next save.
    /// </summary>
    public static bool Follow(SpecialIconItem icon, NeighborCard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (IdOf(icon) is not { } id || !string.Equals(id, card.Id, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var seen = LastSeen(icon);
        if (card.SaysTheSameAs(seen) && card.Updated == seen?.Updated && string.Equals(icon.GetSetting(NameKey), card.Name, StringComparison.Ordinal))
        {
            return false;
        }

        if (seen is not null && string.Equals(icon.Name, seen.Name, StringComparison.Ordinal))
        {
            icon.Name = card.Name;
        }

        Keep(icon, card);
        return true;
    }

    private static void Keep(SpecialIconItem icon, NeighborCard card)
    {
        icon.SetSetting(NameKey, card.Name);
        icon.SetSetting(AddressesKey, card.Addresses.Count > 0 ? string.Join(' ', card.Addresses) : null);
        icon.SetSetting(UpdatedKey, card.Updated?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
    }
}
