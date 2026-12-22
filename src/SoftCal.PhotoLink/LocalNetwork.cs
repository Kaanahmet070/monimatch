using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace SoftCal.PhotoLink;

/// <summary>An address of this PC that a phone on the same home network can reach.</summary>
public sealed record LocalAddress(IPAddress Address, string Adapter);

public static class LocalNetwork
{
    /// <summary>The PC's private IPv4 addresses on adapters that lead to a router (virtual switches and unplugged
    /// adapters have none), wired and wireless before others.</summary>
    public static IReadOnlyList<LocalAddress> Addresses() =>
        [.. NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not NetworkInterfaceType.Loopback and not NetworkInterfaceType.Tunnel)
            .Select(n => (Adapter: n, Properties: n.GetIPProperties()))
            .Where(n => n.Properties.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
            .OrderBy(n => n.Adapter.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 ? 0 : 1)
            .SelectMany(n => n.Properties.UnicastAddresses.Where(a => IsPrivate(a.Address)).Select(a => new LocalAddress(a.Address, n.Adapter.Name)))];

    /// <summary>Whether this is a private IPv4 address (10/8, 172.16/12, 192.168/16).</summary>
    public static bool IsPrivate(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        var b = address.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and < 32) || (b[0] == 192 && b[1] == 168);
    }
}
