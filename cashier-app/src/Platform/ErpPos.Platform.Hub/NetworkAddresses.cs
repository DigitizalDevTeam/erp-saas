using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace ErpPos.Platform.Hub;

/// <summary>Lists this PC's usable IPv4 LAN addresses (Wi-Fi and Ethernet) for the connection card.</summary>
public static class NetworkAddresses
{
    public static IReadOnlyList<string> LanIPv4()
    {
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                && n.NetworkInterfaceType is not NetworkInterfaceType.Loopback and not NetworkInterfaceType.Tunnel)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
            .Select(a => a.Address.ToString())
            .Where(ip => !ip.StartsWith("169.254.", StringComparison.Ordinal)) // no DHCP lease
            .Distinct()
            .ToList();
    }
}
