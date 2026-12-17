using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace NetMonitor.Core.Discovery;

/// <summary>CIDR helpers and privilege detection.</summary>
public static class SubnetHelper
{
    /// <summary>Hard cap so a /8 cannot freeze the UI with 16M pings.</summary>
    public const int MaxHosts = 8192;

    public static bool TryParse(string cidr, out uint network, out int prefix, out uint count)
    {
        network = 0;
        prefix = 0;
        count = 0;

        var parts = cidr.Split('/');
        if (parts.Length != 2 || !IPAddress.TryParse(parts[0], out var addr))
        {
            return false;
        }

        if (!int.TryParse(parts[1], out prefix) || prefix is < 0 or > 32)
        {
            return false;
        }

        var bytes = addr.GetAddressBytes();
        if (BitConverter.IsLittleEndian)
        {
            Array.Reverse(bytes);
        }

        // Mask off the host bits: callers pass the adapter's own address
        // ("192.168.101.15/24"), and without this the network would be .15, so the
        // sweep would start at .16 and never see the gateway at .1.
        var raw = BitConverter.ToUInt32(bytes, 0);
        var mask = prefix == 0 ? 0u : uint.MaxValue << (32 - prefix);
        network = raw & mask;

        // 1u << 32 would wrap to 1 on a uint, so /0 is handled explicitly.
        count = prefix == 0 ? uint.MaxValue : 1u << (32 - prefix);
        return true;
    }

    public static string ToIp(uint value)
    {
        var bytes = BitConverter.GetBytes(value);
        if (BitConverter.IsLittleEndian)
        {
            Array.Reverse(bytes);
        }

        return $"{bytes[0]}.{bytes[1]}.{bytes[2]}.{bytes[3]}";
    }

    /// <summary>
    /// All usable host addresses in the subnet, capped at <see cref="MaxHosts"/>.
    ///
    /// /32 has no host addresses, /31 (RFC 3021) uses both addresses as hosts, and
    /// everything wider drops the network and broadcast addresses.
    /// </summary>
    public static IEnumerable<string> Hosts(string cidr)
    {
        if (!TryParse(cidr, out var network, out var prefix, out var count))
        {
            yield break;
        }

        // /32 (RFC 3021 point-to-point) has one address and no hosts to sweep;
        // /31 uses both of its addresses as hosts.
        if (prefix == 32)
        {
            yield break;
        }

        if (prefix == 31)
        {
            yield return ToIp(network);
            yield return ToIp(network + 1);
            yield break;
        }

        var hosts = Math.Min(count - 2, (ulong)MaxHosts);
        for (ulong i = 1; i <= hosts; i++)
        {
            yield return ToIp(network + (uint)i);
        }
    }

    public static string NetworkAddress(string cidr)
        => TryParse(cidr, out var network, out _, out _) ? ToIp(network) : string.Empty;

    public static string BroadcastAddress(string cidr)
        => TryParse(cidr, out var network, out var prefix, out var count)
            ? ToIp(prefix == 0 ? uint.MaxValue : network + count - 1)
            : string.Empty;

    /// <summary>True when <paramref name="ip"/> is a real host address inside <paramref name="cidr"/>.</summary>
    public static bool IsHostIn(string cidr, string ip)
    {
        if (!TryParse(cidr, out var network, out var prefix, out var count)
            || !IPAddress.TryParse(ip, out var addr))
        {
            return false;
        }

        var bytes = addr.GetAddressBytes();
        if (BitConverter.IsLittleEndian)
        {
            Array.Reverse(bytes);
        }

        var value = BitConverter.ToUInt32(bytes, 0);
        if (value < network)
        {
            return false;
        }

        var offset = value - network;
        if (offset >= count)
        {
            return false;
        }

        // /31 and /32 have no network or broadcast address to skip.
        if (prefix >= 31)
        {
            return true;
        }

        return offset != 0 && offset != count - 1;
    }

    /// <summary>
    /// True for addresses that must never be listed as a device: the unspecified
    /// address, the limited broadcast address, and anything in 224.0.0.0/4.
    /// Windows keeps multicast and broadcast entries in its neighbor table, and they
    /// would otherwise appear as phantom devices.
    /// </summary>
    public static bool IsListableHost(string ip)
    {
        if (!IPAddress.TryParse(ip, out var addr) || addr.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        var first = addr.GetAddressBytes()[0];
        return first != 0 && first < 224 && ip != "255.255.255.255";
    }

    /// <summary>True when the current process can run the active ARP sweep.</summary>
    public static bool IsAdmin()
    {
        try
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                return false;
            }

            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>The interface index Windows would use to reach the internet (0 if unknown).</summary>
    public static uint BestInterfaceIndex()
    {
        const uint probe = (8u << 0) | (8u << 8) | (8u << 16) | (8u << 24);
        try
        {
            return GetBestInterface(probe, out var index) == 0 ? index : 0;
        }
        catch
        {
            return 0;
        }
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetBestInterface(uint destAddr, out uint bestIfIndex);
}
