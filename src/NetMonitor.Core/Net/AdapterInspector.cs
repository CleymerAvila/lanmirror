using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using NetMonitor.Core.Demo;

namespace NetMonitor.Core.Net;

/// <summary>Snapshot of one local network adapter, flattened for display and logging.</summary>
public sealed record AdapterInfo(
    string Name,
    string Description,
    string Id,
    int IfIndex,
    string Ipv4,
    string SubnetMask,
    string Gateway,
    IReadOnlyList<string> DnsServers,
    string Mac,
    long LinkSpeedBps,
    bool IsDhcpEnabled,
    bool IsUp,
    bool IsWireless,
    bool IsLoopback)
{
    /// <summary>True when this adapter is the one Windows would use to reach the internet.</summary>
    public bool IsPrimary { get; init; }

    /// <summary>CIDR prefix length derived from the subnet mask, e.g. /24.</summary>
    public int PrefixLength
    {
        get
        {
            if (!System.Net.IPAddress.TryParse(SubnetMask, out var mask))
            {
                return 0;
            }

            var bytes = mask.GetAddressBytes();
            var bits = 0;
            foreach (var b in bytes)
            {
                bits += System.Numerics.BitOperations.PopCount(b);
            }

            return bits;
        }
    }

    /// <summary>e.g. "192.168.101.15/24". Unparseable masks fall back to a bare address.</summary>
    public string Cidr
        => System.Net.IPAddress.TryParse(SubnetMask, out _)
            ? $"{Ipv4}/{PrefixLength}"
            : Ipv4;

    /// <summary>Human link speed, e.g. "144.4 Mbps".</summary>
    public string LinkSpeedLabel => FormatRate(LinkSpeedBps);

    public static string FormatRate(double bitsPerSecond)
    {
        const double kb = 1000d, mb = 1000d * 1000, gb = 1000d * 1000 * 1000;
        if (bitsPerSecond <= 0)
        {
            return "-";
        }

        if (bitsPerSecond < kb)
        {
            return $"{bitsPerSecond:0} bps";
        }

        if (bitsPerSecond < mb)
        {
            return $"{bitsPerSecond / kb:0.#} Kbps";
        }

        if (bitsPerSecond < gb)
        {
            return $"{bitsPerSecond / mb:0.#} Mbps";
        }

        return $"{bitsPerSecond / gb:0.##} Gbps";
    }
}

/// <summary>
/// Enumerates local adapters and decides which one carries internet traffic.
/// Primary selection uses the Windows routing table (GetBestInterface), which is what
/// stopped the VirtualBox host-only adapter from winning in the Python prototype.
/// </summary>
public static class AdapterInspector
{
    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetBestInterface(uint destAddr, out uint bestIfIndex);

    /// <summary>All IPv4-capable adapters, primary first.</summary>
    public static IReadOnlyList<AdapterInfo> GetAll()
    {
        if (DemoMode.Enabled)
        {
            // Demo mode: never enumerate the machine's real adapters.
            return DemoData.Adapters();
        }

        var bestIndex = GetPrimaryIfIndex();

        var result = new List<AdapterInfo>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            var info = Describe(nic, bestIndex);
            if (info is null)
            {
                continue;
            }

            result.Add(info);
        }

        // Primary first, then by name for a stable order.
        return result
            .OrderByDescending(a => a.IsPrimary)
            .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>The adapter that would be used to reach the internet, or null.</summary>
    public static AdapterInfo? GetPrimary()
    {
        return GetAll().FirstOrDefault(a => a.IsPrimary);
    }

    /// <summary>Interface index Windows would use for outbound internet traffic.</summary>
    public static uint? GetPrimaryIfIndex()
    {
        // 8.8.8.8 in network byte order: first octet in the least-significant byte.
        const uint probe = (8u << 0) | (8u << 8) | (8u << 16) | (8u << 24);
        try
        {
            return GetBestInterface(probe, out var index) == 0 ? index : null;
        }
        catch (DllNotFoundException)
        {
            return null;
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
    }

    private static AdapterInfo? Describe(NetworkInterface nic, uint? bestIndex)
    {
        IPInterfaceProperties props;
        IPv4InterfaceProperties v4;
        UnicastIPAddressInformation? unicast;
        string gateway;
        List<string> dns;
        try
        {
            props = nic.GetIPProperties();

            // WAN miniports, tunnel adapters and some virtual NICs have no IPv4 properties
            // at all and throw rather than returning null.
            v4 = props.GetIPv4Properties()
                ?? throw new NetworkInformationException();

            unicast = props.UnicastAddresses
                .FirstOrDefault(u => u.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);

            gateway = props.GatewayAddresses
                .FirstOrDefault(g => g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                ?.Address?.ToString() ?? string.Empty;

            dns = props.DnsAddresses
                .Where(d => d.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                .Select(d => d.ToString())
                .ToList();
        }
        catch (NetworkInformationException)
        {
            return null; // Adapter vanished mid-enumeration, or has no usable IPv4 stack.
        }

        if (unicast is null)
        {
            return null;
        }

        var isUp = nic.OperationalStatus == OperationalStatus.Up;
        var isLoopback = nic.NetworkInterfaceType == NetworkInterfaceType.Loopback;
        var isWireless = nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211
                         || IsWirelessDescription(nic.Description);

        // Skip adapters with no address and no chance of mattering, but keep down adapters
        // that still hold an address: the dashboard should explain a dropped link.
        if (!isUp && string.IsNullOrEmpty(unicast.Address.ToString()))
        {
            return null;
        }

        var isPrimary = bestIndex is uint idx && idx == (uint)v4.Index;

        // Speed and MAC are not available on every adapter (WAN miniports throw).
        string mac;
        long speed;
        try
        {
            mac = FormatMac(nic.GetPhysicalAddress());
            speed = nic.Speed;
        }
        catch (NetworkInformationException)
        {
            mac = string.Empty;
            speed = 0;
        }

        return new AdapterInfo(
            Name: nic.Name,
            Description: nic.Description,
            Id: nic.Id,
            IfIndex: v4.Index,
            Ipv4: unicast.Address.ToString(),
            SubnetMask: unicast.IPv4Mask?.ToString() ?? "255.255.255.0",
            Gateway: gateway,
            DnsServers: dns,
            Mac: mac,
            LinkSpeedBps: speed,
            IsDhcpEnabled: v4.IsDhcpEnabled,
            IsUp: isUp,
            IsWireless: isWireless,
            IsLoopback: isLoopback)
        {
            IsPrimary = isPrimary,
        };
    }

    private static bool IsWirelessDescription(string description)
    {
        if (string.IsNullOrWhiteSpace(description))
        {
            return false;
        }

        return description.Contains("Wi-Fi", StringComparison.OrdinalIgnoreCase)
               || description.Contains("Wireless", StringComparison.OrdinalIgnoreCase)
               || description.Contains("802.11", StringComparison.OrdinalIgnoreCase)
               || description.Contains("WLAN", StringComparison.OrdinalIgnoreCase);
    }

    public static string FormatMac(PhysicalAddress address)
    {
        var bytes = address.GetAddressBytes();
        if (bytes.Length == 0)
        {
            return string.Empty;
        }

        return string.Join(":", bytes.Select(b => b.ToString("x2")));
    }
}
