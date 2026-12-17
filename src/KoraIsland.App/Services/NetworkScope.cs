using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace KoraIsland.App.Services;

internal sealed record DropAddress(IPAddress Address, string Adapter, bool Tailscale);

/// <summary>Private LAN and explicitly enabled Tailscale IPv4 addresses eligible for Drop listeners.</summary>
internal static class NetworkScope
{
    private static readonly string[] Tunnels = { "WireGuard", "Wintun", "TAP-Windows", "OpenVPN", "Surfshark", "NordLynx", "PPP" };
    public static IReadOnlyList<DropAddress> Eligible(bool allowTailscale)
    {
        var trusted = TrustedAdapters();
        var found = new List<DropAddress>();
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up || adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            bool tailscale = adapter.Name.Contains("Tailscale", StringComparison.OrdinalIgnoreCase) || adapter.Description.Contains("Tailscale", StringComparison.OrdinalIgnoreCase);
            if (!tailscale && (adapter.NetworkInterfaceType is NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp)) continue;
            if (!tailscale && Tunnels.Any(t => adapter.Name.Contains(t, StringComparison.OrdinalIgnoreCase) || adapter.Description.Contains(t, StringComparison.OrdinalIgnoreCase))) continue;
            if (!tailscale && (!Guid.TryParse(adapter.Id, out var adapterId) || !trusted.Contains(adapterId))) continue;
            foreach (var unicast in adapter.GetIPProperties().UnicastAddresses)
            {
                var address = unicast.Address;
                if (address.AddressFamily != AddressFamily.InterNetwork) continue;
                if (tailscale ? allowTailscale && InRange(address, 100, 64, 10) : IsLan(address)) found.Add(new(address, adapter.Name, tailscale));
            }
        }
        return found.OrderBy(a => a.Tailscale).ThenBy(a => a.Adapter, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static bool IsLan(IPAddress ip) => InRange(ip, 10, 0, 8) || InRange(ip, 172, 16, 12) || InRange(ip, 192, 168, 16);
    private static bool InRange(IPAddress ip, byte a, byte b, int prefix)
    {
        var bytes = ip.GetAddressBytes();
        uint value = ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
        uint network = ((uint)a << 24) | ((uint)b << 16), mask = uint.MaxValue << (32 - prefix);
        return (value & mask) == (network & mask);
    }
    private static HashSet<Guid> TrustedAdapters()
    {
        var trusted = new HashSet<Guid>();
        try
        {
            dynamic manager = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"))!)!;
            foreach (dynamic connection in manager.GetNetworkConnections())
            {
                int category = connection.GetNetwork().GetCategory(); // 0 public, 1 private, 2 domain authenticated
                if (category is 1 or 2) trusted.Add((Guid)connection.GetAdapterId());
            }
        }
        catch (Exception e) { AppLog.Write("Drop.NetworkList", e); }
        return trusted;
    }
}
