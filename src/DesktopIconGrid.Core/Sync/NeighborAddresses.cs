using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace DesktopIconGrid.Core.Sync;

/// <summary>An address of one of this PC's network interfaces, with what the choice needs to know of it.</summary>
/// <param name="HasGateway">The interface has a default gateway: an address other PCs are likely to reach, unlike a virtual
/// adapter's (Hyper-V, WSL, Docker), which has none.</param>
public sealed record AddressCandidate(IPAddress Address, bool InterfaceUp, bool Loopback, bool Tunnel, bool Temporary = false, bool HasGateway = false);

/// <summary>
/// The addresses this PC's card gives (0.18.0 plan 42 WP1): from interfaces that are up, not loopback and not tunnels;
/// IPv4 without 169.254 (link-local); IPv6 global and unique-local (fc00::/7) only, without link-local and temporary
/// (privacy) ones; IPv4 first, and within each, interfaces with a gateway before those without (review 56 N4), Windows'
/// order otherwise; at most <see cref="NeighborCards.MaxAddresses"/> after that ordering. Read from Windows only: nothing is
/// fetched from the web, so an address behind a router is the local one.
/// </summary>
public static class NeighborAddresses
{
    public static IReadOnlyList<string> Choose(IEnumerable<AddressCandidate> candidates)
    {
        var counted = candidates
            .Where(candidate => candidate.InterfaceUp && !candidate.Loopback && !candidate.Tunnel && !candidate.Temporary && Counts(candidate.Address))
            .OrderBy(candidate => candidate.Address.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
            .ThenBy(candidate => candidate.HasGateway ? 0 : 1) // stable: Windows' order within each
            .Select(candidate => candidate.Address.ToString());
        return NeighborCards.Clean(counted);
    }

    /// <summary>Whether an address may be on a card, whatever interface it is on.</summary>
    public static bool Counts(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
        {
            return false; // ::ffff:10.0.0.1 is dropped, not rewritten (review 56 N3)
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
                var properties = network.GetIPProperties();
                var gateway = properties.GatewayAddresses.Any(g => g.Address is { } a && !a.Equals(IPAddress.Any) && !a.Equals(IPAddress.IPv6Any));
                foreach (var unicast in properties.UnicastAddresses)
                {
                    candidates.Add(new AddressCandidate(unicast.Address, up, loopback, tunnel, IsTemporary(unicast), gateway));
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
