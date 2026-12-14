using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace PCLink.Server.Net;

internal static class TailscaleAddress
{
    /// <summary>The IPv4 address of the active Tailscale adapter, or null when Tailscale is not connected.</summary>
    public static IPAddress? Find()
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (!nic.Description.Contains("Tailscale", StringComparison.OrdinalIgnoreCase)
                && !nic.Name.Contains("Tailscale", StringComparison.OrdinalIgnoreCase)) continue;

            foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
            {
                if (unicast.Address.AddressFamily == AddressFamily.InterNetwork && IsTailscaleRange(unicast.Address))
                    return unicast.Address;
            }
        }
        return null;
    }

    /// <summary>Tailscale assigns IPv4 addresses from the CGNAT range 100.64.0.0/10.</summary>
    internal static bool IsTailscaleRange(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return bytes.Length == 4 && bytes[0] == 100 && (bytes[1] & 0xC0) == 64;
    }
}
