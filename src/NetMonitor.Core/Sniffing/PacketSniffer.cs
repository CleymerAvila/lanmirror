using System.Net;
using NetMonitor.Core.Demo;
using NetMonitor.Core.Discovery;
using NetMonitor.Core.Naming;
using SharpPcap;
using SharpPcap.LibPcap;

namespace NetMonitor.Core.Sniffing;

/// <summary>
/// Optional passive packet counting via SharpPcap/Npcap.
///
/// Honesty note: on a switched network a host only observes broadcast/multicast
/// traffic plus traffic to/from itself, so the counters are <i>observed</i>
/// packets per remote IP - not each device's total bandwidth (that would require
/// being the gateway or using monitor mode). Naming-protocol payloads seen on
/// the wire (mDNS/LLMNR/NetBIOS) are additionally parsed to learn hostnames
/// passively - including from devices that never answer our active queries. Labels in the UI say so.
///
/// Requires Npcap; when it is missing every entry point degrades to
/// "unavailable" instead of throwing, mirroring the Python prototype.
/// </summary>
public sealed class PacketSniffer : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, (long Packets, long Bytes)> _counts =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _names =
        new(StringComparer.OrdinalIgnoreCase);

    private ICaptureDevice? _device;
    private IReadOnlyCollection<string> _localIps = Array.Empty<string>();
    private string? _cidr;
    private bool _running;

    /// <summary>Why sniffing is unavailable, when it is.</summary>
    public string? Error { get; private set; }

    public bool IsAvailable => Error is null;
    public bool IsRunning => _running;

    /// <summary>
    /// Finds a capture device: prefer the one owning <paramref name="preferredIpv4"/>,
    /// else the first device with an IPv4 address, else the first device at all.
    /// </summary>
    public static bool TryProbe(string? preferredIpv4, out string description, out string? error)
    {
        description = string.Empty;
        error = null;

        if (DemoMode.Enabled)
        {
            // Demo mode: claim a simulated capture device instead of probing Npcap.
            description = "Npcap (demo)";
            return true;
        }

        try
        {
            var devices = CaptureDeviceList.Instance;
            if (devices.Count == 0)
            {
                error = "No capture devices found (Npcap not installed?).";
                return false;
            }

            var chosen = PickDevice(devices, preferredIpv4);
            if (chosen is null)
            {
                error = "No usable capture device.";
                return false;
            }

            description = chosen.Description ?? chosen.Name;
            return true;
        }
        catch (PcapException ex)
        {
            error = $"Packet capture unavailable: {ex.Message}";
            return false;
        }
        catch (Exception ex)
        {
            error = $"Packet capture unavailable: {ex.Message}";
            return false;
        }
    }

    private static IEnumerable<string> DeviceIpv4Addresses(ILiveDevice device)
    {
        // ILiveDevice exposes no Addresses in SharpPcap 6.3; the concrete
        // LibPcapLiveDevice carries the interface address list.
        if (device is not LibPcapLiveDevice live)
        {
            yield break;
        }

        foreach (var address in live.Addresses)
        {
            var ip = address.Addr?.ipAddress;
            if (ip is not null && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            {
                yield return ip.ToString();
            }
        }
    }

    private static ICaptureDevice? PickDevice(
        CaptureDeviceList devices, string? preferredIpv4)
    {
        if (!string.IsNullOrEmpty(preferredIpv4))
        {
            foreach (var device in devices)
            {
                if (DeviceIpv4Addresses(device).Contains(preferredIpv4))
                {
                    return device;
                }
            }
        }

        foreach (var device in devices)
        {
            if (DeviceIpv4Addresses(device).Any())
            {
                return device;
            }
        }

        return devices.Count > 0 ? devices[0] : null;
    }

    /// <summary>Starts counting on the adapter that owns the preferred IPv4 address.</summary>
    public bool Start(string? preferredIpv4, IReadOnlyCollection<string> localIps, string? cidr)
    {
        Stop();

        if (DemoMode.Enabled)
        {
            // Demo mode: no real capture is opened; Snapshot() serves canned,
            // growing counters so the Observed column fills up.
            Error = null;
            DemoData.ResetSniff();
            _running = true;
            return true;
        }

        ICaptureDevice? device;
        try
        {
            var devices = CaptureDeviceList.Instance;
            if (devices.Count == 0)
            {
                Error = "No capture devices found (Npcap not installed?).";
                return false;
            }

            device = PickDevice(devices, preferredIpv4);
            if (device is null)
            {
                Error = "No usable capture device.";
                return false;
            }
        }
        catch (PcapException ex)
        {
            Error = $"Packet capture unavailable: {ex.Message}";
            return false;
        }
        catch (Exception ex)
        {
            Error = $"Packet capture unavailable: {ex.Message}";
            return false;
        }

        try
        {
            _localIps = localIps;
            _cidr = cidr;
            Error = null;

            device.OnPacketArrival += OnPacketArrival;
            // Not promiscuous: on a switched LAN promiscuous mode buys nothing extra.
            device.Open(DeviceModes.None, 1000);
            device.StartCapture();
            _device = device;
            _running = true;
            return true;
        }
        catch (PcapException ex)
        {
            Error = $"Packet capture unavailable: {ex.Message}";
            Cleanup(device);
            return false;
        }
        catch (Exception ex)
        {
            Error = $"Packet capture unavailable: {ex.Message}";
            Cleanup(device);
            return false;
        }
    }

    private void Cleanup(ICaptureDevice device)
    {
        try
        {
            device.OnPacketArrival -= OnPacketArrival;
        }
        catch
        {
            // Already gone.
        }

        try
        {
            device.Close();
        }
        catch
        {
            // Already gone.
        }
    }

    public void Stop()
    {
        var device = _device;
        _device = null;
        _running = false;

        if (device is null)
        {
            return;
        }

        try
        {
            device.StopCapture();
        }
        catch
        {
            // Closing below is what matters.
        }

        Cleanup(device);
    }

    private void OnPacketArrival(object sender, PacketCapture capture)
    {
        var data = capture.GetPacket()?.Data;
        if (data is null || data.Length == 0)
        {
            return;
        }

        var remote = CountRemote(data, _localIps, _cidr, out var length);
        if (remote is not null)
        {
            lock (_gate)
            {
                (long Packets, long Bytes) current = _counts.TryGetValue(remote, out var value)
                    ? value
                    : (0L, 0L);
                _counts[remote] = (current.Packets + 1, current.Bytes + length);
            }
        }

        // Passive name learning runs even for multicast announcements, which
        // CountRemote deliberately ignores for byte counting.
        foreach (var (ip, name) in TryExtractNames(data))
        {
            lock (_gate)
            {
                _names.TryAdd(ip, name);
            }
        }
    }

    /// <summary>Hostnames passively learned from naming traffic since <see cref="Reset"/>.</summary>
    public IReadOnlyDictionary<string, string> SnapshotNames()
    {
        lock (_gate)
        {
            return new Dictionary<string, string>(_names, StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>Cumulative observed counters per remote IP since <see cref="Reset"/>.</summary>
    public IReadOnlyDictionary<string, (long Packets, long Bytes)> Snapshot()
    {
        if (DemoMode.Enabled)
        {
            return DemoData.NextSniffSnapshot();
        }

        lock (_gate)
        {
            return new Dictionary<string, (long, long)>(_counts, StringComparer.OrdinalIgnoreCase);
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _counts.Clear();
            _names.Clear();
        }
    }

    /// <summary>
    /// Decides which remote IP a raw Ethernet frame should be attributed to:
    /// the non-local endpoint when exactly one side is remote and countable
    /// (in-subnet, unicast). Returns null for non-IPv4, broadcast/multicast,
    /// local-to-local and out-of-subnet frames. Pure and unit-testable.
    /// <paramref name="length"/> receives the frame length (the counted bytes).
    /// </summary>
    public static string? CountRemote(
        ReadOnlySpan<byte> frame, IReadOnlyCollection<string> localIps, string? cidr, out int length)
    {
        length = 0;

        if (!TryGetIpv4Header(frame, out _, out var src, out var dst))
        {
            return null;
        }

        string? remote = null;
        if (!IsLocal(src, localIps) && IsCountable(src, cidr))
        {
            remote = src;
        }
        else if (!IsLocal(dst, localIps) && IsCountable(dst, cidr))
        {
            remote = dst;
        }

        if (remote is null)
        {
            return null;
        }

        length = frame.Length;
        return remote;
    }

    /// <summary>
    /// Extracts IPv4 addresses passively learned from naming protocols in a raw
    /// Ethernet frame: mDNS/LLMNR DNS answers (PTR owner→hostname, A owner↔rdata)
    /// and NetBIOS NBSTAT responses (sender IP→machine name). This is what makes
    /// sniffing contribute names the active probes missed - devices announce
    /// themselves on the wire whether or not they answer our queries.
    /// Pure and unit-testable; returns ip → hostname.
    /// </summary>
    public static IReadOnlyDictionary<string, string> TryExtractNames(ReadOnlySpan<byte> frame)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (!TryGetIpv4Header(frame, out var ipOffset, out var src, out _))
        {
            return result;
        }

        if (frame[ipOffset + 9] != 17) // not UDP
        {
            return result;
        }

        var ihl = (frame[ipOffset] & 0x0F) * 4;
        var udpOffset = ipOffset + ihl;
        if (ihl < 20 || frame.Length < udpOffset + 8)
        {
            return result;
        }

        var sport = (frame[udpOffset] << 8) | frame[udpOffset + 1];
        var dport = (frame[udpOffset + 2] << 8) | frame[udpOffset + 3];
        var udpLength = (frame[udpOffset + 4] << 8) | frame[udpOffset + 5];
        var payloadLength = udpLength >= 8
            ? Math.Min(udpLength - 8, frame.Length - (udpOffset + 8))
            : frame.Length - (udpOffset + 8);
        if (payloadLength <= 0)
        {
            return result;
        }

        var payload = frame.Slice(udpOffset + 8, payloadLength).ToArray();

        if (sport == 137 || dport == 137)
        {
            var nbName = NameResolver.ParseNbstat(payload);
            if (!string.IsNullOrWhiteSpace(nbName))
            {
                result[src] = nbName;
            }

            return result;
        }

        if (sport is not (5353 or 5355) && dport is not (5353 or 5355))
        {
            return result;
        }

        if (!DnsPacket.TryParseAllRecords(payload, out _, out var records))
        {
            return result;
        }

        foreach (var record in records)
        {
            var ownerOffset = record.OwnerOffset;
            var owner = DnsPacket.ReadName(payload, ref ownerOffset);

            if (record.Type == 12) // PTR: owner is in-addr.arpa, rdata is the hostname
            {
                var ip = DnsPacket.IpFromReverseName(owner);
                if (ip.Length == 0)
                {
                    continue;
                }

                var rdataOffset = record.RdataOffset;
                var name = DnsPacket.CleanName(DnsPacket.ReadName(payload, ref rdataOffset));
                if (name.Length > 0 && !IPAddress.TryParse(name, out _))
                {
                    result.TryAdd(ip, name);
                }
            }
            else if (record.Type == 1 && record.RdataLength == 4) // A: owner is the hostname
            {
                var name = DnsPacket.CleanName(owner);
                if (name.Length == 0 || name.Contains("._", StringComparison.Ordinal))
                {
                    continue;
                }

                var ro = record.RdataOffset;
                var ip = $"{payload[ro]}.{payload[ro + 1]}.{payload[ro + 2]}.{payload[ro + 3]}";
                result.TryAdd(ip, name);
            }
        }

        return result;
    }

    /// <summary>Locates the IPv4 header in an Ethernet frame (VLAN-aware).</summary>
    private static bool TryGetIpv4Header(
        ReadOnlySpan<byte> frame, out int ipOffset, out string src, out string dst)
    {
        ipOffset = 14; // Ethernet header
        src = string.Empty;
        dst = string.Empty;

        if (frame.Length < ipOffset + 20)
        {
            return false;
        }

        var etherType = (frame[12] << 8) | frame[13];
        if (etherType == 0x8100) // VLAN tag: skip 4 bytes
        {
            ipOffset += 4;
            if (frame.Length < ipOffset + 20)
            {
                return false;
            }

            etherType = (frame[16] << 8) | frame[17];
        }

        if (etherType != 0x0800 || (frame[ipOffset] >> 4) != 4)
        {
            return false;
        }

        src = FormatIp(frame.Slice(ipOffset + 12, 4));
        dst = FormatIp(frame.Slice(ipOffset + 16, 4));
        return true;
    }

    private static bool IsLocal(string ip, IReadOnlyCollection<string> localIps)
        => localIps.Contains(ip, StringComparer.OrdinalIgnoreCase);

    private static bool IsCountable(string ip, string? cidr)
    {
        if (!IPAddress.TryParse(ip, out var addr) || addr.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
        {
            return false;
        }

        var first = addr.GetAddressBytes()[0];
        if (first == 0 || first >= 224)
        {
            return false; // unspecified / multicast / reserved
        }

        if (ip == "255.255.255.255")
        {
            return false;
        }

        return string.IsNullOrEmpty(cidr) || SubnetHelper.IsHostIn(cidr, ip);
    }

    private static string FormatIp(ReadOnlySpan<byte> bytes)
        => $"{bytes[0]}.{bytes[1]}.{bytes[2]}.{bytes[3]}";

    public void Dispose() => Stop();
}
