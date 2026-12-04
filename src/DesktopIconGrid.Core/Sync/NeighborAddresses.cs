using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace DesktopIconGrid.Core.Sync;

/// <summary>An address of one of this PC's network interfaces, with what the choice needs to know of it.</summary>
public sealed record AddressCandidate(IPAddress Address, bool InterfaceUp, bool Loopback, bool Tunnel, bool Temporary = false);

/// <summary>
/// The addresses this PC's card gives (0.18.0 plan 42 WP1): from interfaces that are up, not loopback and not tunnels;
/// IPv4 without 169.254 (link-local); IPv6 global and unique-local (fc00::/7) only, without link-local and temporary
/// (privacy) ones; IPv4 first; at most <see cref="NeighborCards.MaxAddresses"/>. Read from Windows only: nothing is
/// fetched from the web, so an address behind a router is the local one.
/// </summary>
public static class NeighborAddresses
{
    public static IReadOnlyList<string> Choose(IEnumerable<AddressCandidate> candidates)
    {
        var counted = candidates
            .Where(candidate => candidate.InterfaceUp && !candidate.Loopback && !candidate.Tunnel && !candidate.Temporary && Counts(candidate.Address))
            .Select(candidate => candidate.Address)
            .OrderBy(address => address.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
            .Select(address => address.ToString());
        return NeighborCards.Clean(counted);
    }

    /// <summary>Whether an address may be on a card, whatever interface it is on.</summary>
    public static bool Counts(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.IPv6None))
        {
            return false;
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();
            return !(bytes[0] == 169 && bytes[1] == 254) && bytes[0] != 0 && bytes[0] < 224; // not link-local, "this network", multicast or reserved
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6 || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast || address.IsIPv6Teredo)
        {
            return false;
        }

        var first = address.GetAddressBytes()[0];
        return (first & 0xE0) == 0x20 || (first & 0xFE) == 0xFC; // global unicast 2000::/3, unique local fc00::/7
    }

    /// <summary>This PC's addresses now; none when Windows cannot say.</summary>
    public static IReadOnlyList<string> OfThisPc()
    {
        try
        {
            var candidates = new List<AddressCandidate>();
            foreach (var network in NetworkInterface.GetAllNetworkInterfaces())
            {
                var up = network.OperationalStatus == OperationalStatus.Up;
                var loopback = network.NetworkInterfaceType == NetworkInterfaceType.Loopback;
                var tunnel = network.NetworkInterfaceType == NetworkInterfaceType.Tunnel;
                foreach (var unicast in network.GetIPProperties().UnicastAddresses)
                {
                    candidates.Add(new AddressCandidate(unicast.Address, up, loopback, tunnel, IsTemporary(unicast)));
                }
            }

            return Choose(candidates);
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException or InvalidOperationException)
        {
            return [];
        }
    }

    private static bool IsTemporary(UnicastIPAddressInformation unicast)
    {
        try
        {
            return unicast.Address.AddressFamily == AddressFamily.InterNetworkV6
                && OperatingSystem.IsWindows()
                && unicast.SuffixOrigin == SuffixOrigin.Random;
        }
        catch (PlatformNotSupportedException)
        {
            return false;
        }
    }
}
