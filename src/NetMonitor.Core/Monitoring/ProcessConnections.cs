using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using NetMonitor.Core.Demo;

namespace NetMonitor.Core.Monitoring;

/// <summary>One process ranked by its active network connections.</summary>
public sealed record ProcessNetworkInfo(
    int Pid, string Name, int ConnectionCount, IReadOnlyList<string> SampleRemotes)
{
    public string RemotesLabel => SampleRemotes.Count == 0 ? "—" : string.Join(", ", SampleRemotes);
}

/// <summary>
/// Ranks processes by active TCP/UDP connections, using the IP Helper API
/// (<c>GetExtendedTcpTable</c> / <c>GetExtendedUdpTable</c> with owner PIDs).
///
/// Honesty note: Windows exposes no per-process byte counters without ETW
/// tracing, so this reports connection counts and remote endpoints - the same
/// signal the Python prototype's <c>top_processes</c> used - rather than
/// pretending to measure per-process bandwidth. Interface totals come from the
/// adapter counters; per-device observed bytes come from packet sniffing.
/// </summary>
public static class ProcessConnections
{
    private const int AfInet = 2;
    private const int TcpTableOwnerPidAll = 5;  // TCP_TABLE_OWNER_PID_ALL
    private const int UdpTableOwnerPid = 1;     // UDP_TABLE_OWNER_PID
    private const int TcpStateListen = 2;       // MIB_TCP_STATE_LISTEN
    private const int TcpStateNone = 1;

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(
        [Out] byte[] table, ref int size, bool order, int addressFamily, int informationClass, int reserved);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedUdpTable(
        [Out] byte[] table, ref int size, bool order, int addressFamily, int informationClass, int reserved);

    // MIB_TCPROW_OWNER_PID: state, localAddr, localPort, remAddr, remPort, pid (all uint32, ports BE-packed)
    // MIB_UDPROW_OWNER_PID: localAddr, localPort, pid

    /// <summary>Processes with the most active (non-listening, connected) sockets.</summary>
    public static IReadOnlyList<ProcessNetworkInfo> GetTop(int limit = 8)
    {
        if (DemoMode.Enabled)
        {
            // Demo mode: canned ranking, the machine's real sockets are never read.
            return DemoData.Processes(limit);
        }

        var counts = new Dictionary<int, (int Conns, HashSet<string> Remotes)>();

        void Bump(int pid, string? remote)
        {
            if (pid <= 0)
            {
                return;
            }

            if (!counts.TryGetValue(pid, out var entry))
            {
                entry = (0, new HashSet<string>());
                counts[pid] = entry;
            }

            counts[pid] = (entry.Conns + 1, entry.Remotes);
            if (!string.IsNullOrEmpty(remote))
            {
                entry.Remotes.Add(remote);
            }
        }

        foreach (var (pid, remote) in ReadTcpRows())
        {
            Bump(pid, remote);
        }

        foreach (var (pid, _) in ReadUdpRows())
        {
            // UDP rows have no remote endpoint in the owner table; they still
            // count as an active socket for the process, just without a remote.
            Bump(pid, null);
        }

        var nameCache = new Dictionary<int, string>();
        return counts
            .Select(kv => new ProcessNetworkInfo(
                Pid: kv.Key,
                Name: ResolveName(kv.Key, nameCache),
                ConnectionCount: kv.Value.Conns,
                SampleRemotes: kv.Value.Remotes.Take(3).OrderBy(r => r, StringComparer.Ordinal).ToList()))
            .OrderByDescending(p => p.ConnectionCount)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Max(1, limit))
            .ToList();
    }

    private static string ResolveName(int pid, Dictionary<int, string> cache)
    {
        if (cache.TryGetValue(pid, out var cached))
        {
            return cached;
        }

        string name;
        try
        {
            using var process = Process.GetProcessById(pid);
            name = process.ProcessName;
        }
        catch (ArgumentException)
        {
            name = $"pid {pid}";
        }
        catch (InvalidOperationException)
        {
            name = $"pid {pid}";
        }

        cache[pid] = name;
        return name;
    }

    /// <summary>
    /// Fetches a whole IP Helper table into a managed buffer. The API needs a
    /// size probe first (ERROR_INSUFFICIENT_BUFFER), then a second call with a
    /// buffer of exactly that size; the table can grow between calls, so the
    /// second call is retried a few times on "insufficient buffer".
    /// </summary>
    private static byte[]? FetchTable(bool tcp)
    {
        var size = 0;
        var probe = new byte[0];
        var result = tcp
            ? GetExtendedTcpTable(probe, ref size, order: false, AfInet, TcpTableOwnerPidAll, 0)
            : GetExtendedUdpTable(probe, ref size, order: false, AfInet, UdpTableOwnerPid, 0);

        const uint errorInsufficientBuffer = 122;
        if (result != errorInsufficientBuffer && result != 0)
        {
            return null;
        }

        if (size <= 0)
        {
            return null;
        }

        for (var attempt = 0; attempt < 4; attempt++)
        {
            var buffer = new byte[size];
            var filled = size;
            result = tcp
                ? GetExtendedTcpTable(buffer, ref filled, order: false, AfInet, TcpTableOwnerPidAll, 0)
                : GetExtendedUdpTable(buffer, ref filled, order: false, AfInet, UdpTableOwnerPid, 0);

            if (result == 0)
            {
                return buffer;
            }

            if (result != errorInsufficientBuffer)
            {
                return null;
            }

            size = filled; // table grew: retry with the new size
        }

        return null;
    }

    private static IEnumerable<(int Pid, string? Remote)> ReadTcpRows()
    {
        var rows = new List<(int, string?)>();
        var buffer = FetchTable(tcp: true);
        if (buffer is null || buffer.Length < 4)
        {
            return rows;
        }

        var count = BitConverter.ToInt32(buffer, 0);
        var offset = 4;
        for (var i = 0; i < count && offset + 24 <= buffer.Length; i++, offset += 24)
        {
            var state = BitConverter.ToInt32(buffer, offset);
            var remoteAddr = BitConverter.ToInt32(buffer, offset + 12);
            var pid = BitConverter.ToInt32(buffer, offset + 20);

            if (state != TcpStateListen && state != TcpStateNone && pid > 0)
            {
                // Remote port is stored network-order in bytes 16-17 of the row.
                var port = (buffer[offset + 16] << 8) | buffer[offset + 17];
                var remote = port == 0 || remoteAddr == 0
                    ? null
                    : $"{FormatIpv4(remoteAddr)}:{port}";
                rows.Add((pid, remote));
            }
        }

        return rows;
    }

    private static IEnumerable<(int Pid, string? Remote)> ReadUdpRows()
    {
        var rows = new List<(int, string?)>();
        var buffer = FetchTable(tcp: false);
        if (buffer is null || buffer.Length < 4)
        {
            return rows;
        }

        var count = BitConverter.ToInt32(buffer, 0);
        var offset = 4;
        for (var i = 0; i < count && offset + 12 <= buffer.Length; i++, offset += 12)
        {
            var pid = BitConverter.ToInt32(buffer, offset + 8);
            if (pid > 0)
            {
                rows.Add((pid, null));
            }
        }

        return rows;
    }

    /// <summary>IPv4 address stored little-endian in the table rows.</summary>
    internal static string FormatIpv4(int littleEndianAddr)
    {
        var bytes = BitConverter.GetBytes(littleEndianAddr);
        return $"{bytes[0]}.{bytes[1]}.{bytes[2]}.{bytes[3]}";
    }
}
