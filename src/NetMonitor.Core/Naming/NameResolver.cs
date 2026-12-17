using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace NetMonitor.Core.Naming;

/// <summary>
/// Unprivileged name discovery over plain UDP sockets - no Npcap, no administrator
/// rights:
///
///   ssdp     SSDP/UPnP M-SEARCH  -&gt; friendlyName from the device description XML
///   llmnr    LLMNR reverse query  -&gt; Windows machine name (Win10/11)
///   netbios  NetBIOS NBSTAT      -&gt; Windows machine name / workgroup
///   ptr      reverse DNS (PTR)   -&gt; the router's DHCP names (e.g. "V2436")
///
/// mDNS is handled by <see cref="MdnsServices"/>: exactly one socket can own port
/// 5353, so that socket answers both the service and the reverse questions.
///
/// Two details here are hard-won:
///
///   * LLMNR is queried directly instead of through <c>Dns.GetHostEntry</c>. The
///     Windows resolver tries unicast DNS first and only falls back to LLMNR after
///     that fails, which measured at 6-27 s per address on this network - far too
///     slow to sit in a scan.
///   * The SSDP search targets are re-sent while collecting: UDP replies get lost and
///     a single burst makes discovery noticeably flaky.
///
/// Every source runs with a hard deadline so a silent network can never stall a scan,
/// and results merge by priority (first source in <see cref="Priority"/> wins).
/// </summary>
public static class NameResolver
{
    /// <summary>Strongest first.</summary>
    public static readonly string[] Priority = { "ssdp", "llmnr", "netbios", "mdns", "ptr" };

    private const int SsdpPort = 1900;
    private const int LlmnrPort = 5355;
    private const int NetbiosPort = 137;

    private static readonly TimeSpan SsdpCollect = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan SsdpFetchBudget = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan ReverseTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan PtrTimeout = TimeSpan.FromMilliseconds(1800);
    private static readonly TimeSpan HttpTimeout = TimeSpan.FromMilliseconds(1200);

    private static readonly HttpClient Http = new() { Timeout = HttpTimeout };

    private static readonly string[] SsdpSts =
    {
        "upnp:rootdevice",
        "ssdp:all",
        "urn:schemas-upnp-org:device:InternetGatewayDevice:1",
        "urn:schemas-upnp-org:device:MediaRenderer:1",
        "urn:schemas-upnp-org:device:MediaServer:1",
        "urn:schemas-upnp-org:device:Basic:1",
        "urn:schemas-upnp-org:device:Printer:1",
    };

    private static readonly Regex LocationRegex =
        new(@"^LOCATION:\s*(\S+)", RegexOptions.IgnoreCase | RegexOptions.Multiline);

    private static readonly Regex StRegex =
        new(@"^ST:\s*(\S+)", RegexOptions.IgnoreCase | RegexOptions.Multiline);

    /// <summary>Resolves names without a preferred outgoing interface.</summary>
    public static Task<NameDiscovery> DiscoverAsync(
        IReadOnlyCollection<string> ips,
        CancellationToken ct = default)
        => DiscoverAsync(ips, localIpv4: null, ct);

    /// <summary>
    /// Resolves names and services for the given addresses. Never throws and never
    /// blocks indefinitely: each source has a hard deadline.
    /// <paramref name="localIpv4"/> is the primary adapter's address: every query
    /// socket binds to it and joins its multicast groups on that interface, exactly
    /// like the Python prototype - with several adapters present (VPN, VirtualBox
    /// host-only), binding Any lets the OS send multicast out of the wrong adapter
    /// and replies are silently lost.
    /// </summary>
    public static async Task<NameDiscovery> DiscoverAsync(
        IReadOnlyCollection<string> ips,
        string? localIpv4,
        CancellationToken ct = default)
    {
        var merged = new Dictionary<string, NameResult>(StringComparer.OrdinalIgnoreCase);
        var services = new Dictionary<string, List<ServiceInfo>>(StringComparer.OrdinalIgnoreCase);
        var candidates = ips.Where(ip => IPAddress.TryParse(ip, out _)).Distinct().ToList();

        if (candidates.Count == 0)
        {
            return new NameDiscovery(merged, services);
        }

        // One shared deadline for the whole pass. The sources run concurrently, so the
        // cost is the slowest source rather than the sum of all four - running them one
        // after another turned a 3 s scan into a 12 s one.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(7));
        var token = deadline.Token;

        var ssdp = SafeAsync(() => SsdpAsync(candidates, services, localIpv4, token));
        var llmnr = SafeAsync(() => LlmnrAsync(candidates, localIpv4, token));
        var netbios = SafeAsync(() => NetbiosAsync(candidates, localIpv4, token));
        var ptr = SafeAsync(() => PtrAsync(candidates, localIpv4, token));

        var results = await Task.WhenAll(ssdp, llmnr, netbios, ptr).ConfigureAwait(false);

        // A cancelled caller gets an exception; hitting our own deadline does not.
        ct.ThrowIfCancellationRequested();

        foreach (var stage in results)
        {
            MergeInto(merged, stage);
        }

        return new NameDiscovery(merged, services);
    }

    /// <summary>Convenience wrapper for callers that only want hostnames.</summary>
    public static async Task<IReadOnlyDictionary<string, NameResult>> ResolveAsync(
        IReadOnlyCollection<string> ips, CancellationToken ct = default)
        => (await DiscoverAsync(ips, ct).ConfigureAwait(false)).Names;

    /// <summary>Hosts an IP string that must not be treated as a display name.</summary>
    public static bool IsPrivateOrLocalHost(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return true;
        }

        return IPAddress.TryParse(name, out _) || name.Contains('.');
    }

    /// <summary>
    /// Opens a UDP query socket bound to the LAN interface, with multicast sent
    /// out of - and group membership joined on - that same interface. This mirrors
    /// the Python prototype's <c>_open_query_socket(local_ip=...)</c>: without it
    /// the OS may pick a VPN/VirtualBox adapter for multicast and replies vanish.
    /// </summary>
    internal static Socket OpenQuerySocket(string? localIpv4, int port, string? group)
    {
        var udp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        udp.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);

        if (!string.IsNullOrEmpty(localIpv4) && IPAddress.TryParse(localIpv4, out var local))
        {
            udp.SetSocketOption(
                SocketOptionLevel.IP,
                SocketOptionName.MulticastInterface,
                local.GetAddressBytes());
            udp.Bind(new IPEndPoint(local, port));
            if (group != null)
            {
                udp.SetSocketOption(
                    SocketOptionLevel.IP,
                    SocketOptionName.AddMembership,
                    new MulticastOption(IPAddress.Parse(group), local));
            }
        }
        else
        {
            udp.Bind(new IPEndPoint(IPAddress.Any, port));
            if (group != null)
            {
                udp.SetSocketOption(
                    SocketOptionLevel.IP,
                    SocketOptionName.AddMembership,
                    new MulticastOption(IPAddress.Parse(group), IPAddress.Any));
            }
        }

        return udp;
    }

    /// <summary>Keeps the strongest source: SSDP beats LLMNR beats NetBIOS ...</summary>
    private static void MergeInto(
        Dictionary<string, NameResult> merged,
        IReadOnlyDictionary<string, NameResult>? source)
    {
        if (source == null)
        {
            return;
        }

        foreach (var (ip, result) in source)
        {
            if (result.Hostname.Length == 0)
            {
                continue;
            }

            if (!merged.TryGetValue(ip, out var current)
                || Rank(result.Source) < Rank(current.Source))
            {
                merged[ip] = result;
            }
        }
    }

    private static int Rank(string source)
    {
        var index = Array.IndexOf(Priority, source);
        return index < 0 ? Priority.Length : index;
    }

    private static async Task<IReadOnlyDictionary<string, NameResult>?> SafeAsync(
        Func<Task<IReadOnlyDictionary<string, NameResult>>> factory)
    {
        try
        {
            return await factory().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch
        {
            // A source that fails outright must not take down the others.
            return null;
        }
    }

    // ---------------------------------------------------------------- SSDP ----

    private static async Task<IReadOnlyDictionary<string, NameResult>> SsdpAsync(
        IReadOnlyList<string> ips,
        Dictionary<string, List<ServiceInfo>> services,
        string? localIpv4,
        CancellationToken ct)
    {
        var names = new Dictionary<string, NameResult>(StringComparer.OrdinalIgnoreCase);
        var locations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        using var udp = OpenQuerySocket(localIpv4, 0, "239.255.255.250");
        try
        {
            udp.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 4);
        }
        catch (SocketException)
        {
            // Non-fatal: sending still works with the default TTL.
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(SsdpCollect);

        var listen = ListenAsync(udp, deadline.Token, (payload, from) =>
        {
            var text = Encoding.ASCII.GetString(payload);
            var location = LocationRegex.Match(text);
            if (!location.Success)
            {
                return;
            }

            var ip = from.Address.ToString();
            locations.TryAdd(ip, location.Groups[1].Value);

            var st = StRegex.Match(text);
            if (st.Success)
            {
                AddService(services, ip, ServiceLabel(st.Groups[1].Value));
            }
            else
            {
                AddService(services, ip, "upnp");
            }
        });

        try
        {
            var sendDeadline = DateTime.UtcNow + TimeSpan.FromMilliseconds(900);

            // Multicast: reaches every device that honours group membership.
            while (DateTime.UtcNow < sendDeadline)
            {
                foreach (var st in SsdpSts)
                {
                    try
                    {
                        udp.SendTo(
                            Encoding.ASCII.GetBytes(BuildSearch(st)),
                            new IPEndPoint(IPAddress.Parse("239.255.255.250"), SsdpPort));
                    }
                    catch (SocketException)
                    {
                        // No route to the group: the unicast pass below still runs.
                    }
                }

                await Task.Delay(250, ct).ConfigureAwait(false);
            }

            // Unicast: catches appliances that ignore multicast but still answer a
            // direct query on their own 1900/udp port.
            foreach (var ip in ips)
            {
                foreach (var st in SsdpSts)
                {
                    try
                    {
                        udp.SendTo(
                            Encoding.ASCII.GetBytes(BuildSearch(st)),
                            new IPEndPoint(IPAddress.Parse(ip), SsdpPort));
                    }
                    catch (SocketException)
                    {
                        continue;
                    }

                    await Task.Delay(15, ct).ConfigureAwait(false);
                }
            }

            // Keep collecting until the deadline so late replies are not dropped.
            await Task.Delay(700, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Fall through and collect whatever arrived.
        }

        try
        {
            await listen.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected when the deadline fires.
        }

        await FetchDescriptionsAsync(locations, names, services, ct).ConfigureAwait(false);
        return names;
    }

    /// <summary>
    /// Downloads each device's description XML and turns it into a name
    /// (friendlyName, falling back to modelName then manufacturer) plus a concrete
    /// service type. Bounded by <see cref="SsdpFetchBudget"/> so a device that accepts
    /// connections but never answers cannot stall the scan.
    /// </summary>
    private static async Task FetchDescriptionsAsync(
        IReadOnlyDictionary<string, string> locations,
        Dictionary<string, NameResult> names,
        Dictionary<string, List<ServiceInfo>> services,
        CancellationToken ct)
    {
        if (locations.Count == 0)
        {
            return;
        }

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(SsdpFetchBudget);

        var tasks = locations.Take(40).Select(async entry =>
        {
            var (ip, url) = entry;
            try
            {
                using var response = await Http
                    .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, budget.Token)
                    .ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    return;
                }

                var xml = await response.Content.ReadAsStringAsync(budget.Token)
                    .ConfigureAwait(false);

                var name = XmlField(xml, "friendlyName")
                           ?? XmlField(xml, "modelName")
                           ?? XmlField(xml, "manufacturer");
                if (string.IsNullOrWhiteSpace(name))
                {
                    return;
                }

                lock (names)
                {
                    if (!names.ContainsKey(ip))
                    {
                        names[ip] = new NameResult(name, "ssdp");
                    }
                }

                var deviceType = XmlField(xml, "deviceType");
                if (!string.IsNullOrWhiteSpace(deviceType))
                {
                    var label = ServiceLabel(deviceType);
                    lock (services)
                    {
                        if (!services.TryGetValue(ip, out var list) || list.Count == 0)
                        {
                            AddService(services, ip, label);
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Budget exhausted.
            }
            catch
            {
                // A device that never completes its description simply has no name.
            }
        });

        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected when the budget fires.
        }
    }

    private static string? XmlField(string xml, string tag)
    {
        var pattern = $@"<{tag}[^>]*>\s*(?<value>[^<]+?)\s*</{tag}>";
        var found = Regex.Match(xml, pattern, RegexOptions.IgnoreCase);
        return found.Success ? found.Groups["value"].Value.Trim() : null;
    }

    /// <summary>Turns a UPnP urn or ST into a short, readable service label.</summary>
    private static string ServiceLabel(string raw)
    {
        var value = raw.Trim();
        if (value.StartsWith("urn:schemas-upnp-org:device:", StringComparison.OrdinalIgnoreCase))
        {
            var tail = value["urn:schemas-upnp-org:device:".Length..];
            var colon = tail.IndexOf(':');
            return colon > 0 ? tail[..colon] : tail;
        }

        return value switch
        {
            "upnp:rootdevice" => "upnp",
            "ssdp:all" => "upnp",
            _ => value,
        };
    }

    private static void AddService(
        Dictionary<string, List<ServiceInfo>> services, string ip, string label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return;
        }

        lock (services)
        {
            if (!services.TryGetValue(ip, out var list))
            {
                list = new List<ServiceInfo>();
                services[ip] = list;
            }

            var info = new ServiceInfo(label, label);
            if (!list.Contains(info))
            {
                list.Add(info);
            }
        }
    }

    private static string BuildSearch(string st)
        => "M-SEARCH * HTTP/1.1\r\n"
           + "HOST: 239.255.255.250:1900\r\n"
           + "MAN: \"ssdp:discover\"\r\n"
           + "MX: 1\r\n"
           + $"ST: {st}\r\n"
           + "USER-AGENT: NetMonitor/1.0\r\n\r\n";

    // --------------------------------------------------------------- LLMNR ----

    private static Task<IReadOnlyDictionary<string, NameResult>> LlmnrAsync(
        IReadOnlyList<string> ips, string? localIpv4, CancellationToken ct)
        => ReverseQueryAsync(
            ips,
            group: "224.0.0.252",
            port: LlmnrPort,
            timeout: ReverseTimeout,
            source: "llmnr",
            localIpv4: localIpv4,
            ct: ct);

    /// <summary>
    /// Sends reverse (in-addr.arpa) PTR queries to a multicast resolver group and
    /// collects the answers, keyed by transaction id.
    ///
    /// This is a direct protocol query on purpose: going through
    /// <c>Dns.GetHostEntry</c> costs 6-27 s per address on a typical LAN because the
    /// OS resolver waits for unicast DNS to fail before trying LLMNR at all.
    /// </summary>
    private static async Task<IReadOnlyDictionary<string, NameResult>> ReverseQueryAsync(
        IReadOnlyList<string> ips,
        string group,
        int port,
        TimeSpan timeout,
        string source,
        string? localIpv4,
        CancellationToken ct)
    {
        var found = new Dictionary<string, NameResult>(StringComparer.OrdinalIgnoreCase);
        if (ips.Count == 0)
        {
            return found;
        }

        Socket udp;
        try
        {
            udp = OpenQuerySocket(localIpv4, 0, group);
        }
        catch (SocketException)
        {
            return found;
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);

        var pending = new Dictionary<ushort, string>();
        var listen = ListenAsync(udp, deadline.Token, (payload, _) =>
        {
            if (!DnsPacket.TryParseAnswers(payload, out var id, out var answers))
            {
                return;
            }

            if (!pending.TryGetValue(id, out var ip))
            {
                return;
            }

            foreach (var answer in answers)
            {
                var name = AnswerName(payload, answer);
                if (name.Length == 0)
                {
                    continue;
                }

                lock (found)
                {
                    found.TryAdd(ip, new NameResult(name, source));
                }

                return;
            }
        });

        try
        {
            var id = (ushort)1;
            foreach (var ip in ips)
            {
                var query = DnsPacket.BuildQuery(id, DnsPacket.ReverseName(ip), qtype: 12);
                try
                {
                    udp.SendTo(query, new IPEndPoint(IPAddress.Parse(group), port));
                    pending[id] = ip;
                }
                catch (SocketException)
                {
                    // Unreachable group: skip this address.
                }

                id++;
            }

            await Task.Delay(300, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Collect what arrived.
        }

        try
        {
            await listen.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected.
        }

        return found;
    }

    /// <summary>Pulls a usable name out of a PTR or A answer; empty when there is none.</summary>
    private static string AnswerName(byte[] payload, DnsAnswer answer)
    {
        if (answer.Type == 12) // PTR: the name is the rdata
        {
            var offset = answer.RdataOffset;
            return DnsPacket.CleanName(DnsPacket.ReadName(payload, ref offset));
        }

        if (answer.Type == 1) // A: the name is the record's owner
        {
            var offset = answer.OwnerOffset;
            return DnsPacket.CleanName(DnsPacket.ReadName(payload, ref offset));
        }

        return string.Empty;
    }

    /// <summary>
    /// Skips a NetBIOS-encoded name: a 0x20 length byte followed by 32 encoded
    /// bytes and NO root terminator (unlike DNS names). Reading it as DNS would
    /// swallow the following type byte as a terminator and misalign the rest.
    /// Compression pointers and plain DNS names fall through to ReadName.
    /// </summary>
    private static void SkipNetbiosName(byte[] payload, ref int offset)
    {
        if (offset < payload.Length && payload[offset] == 0x20 && offset + 33 <= payload.Length)
        {
            offset += 33;
            return;
        }

        DnsPacket.ReadName(payload, ref offset);
    }

    // ------------------------------------------------------------- NetBIOS ----

    private static async Task<IReadOnlyDictionary<string, NameResult>> NetbiosAsync(
        IReadOnlyList<string> ips, string? localIpv4, CancellationToken ct)
    {
        var found = new Dictionary<string, NameResult>(StringComparer.OrdinalIgnoreCase);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(3));

        using var udp = OpenQuerySocket(localIpv4, 0, group: null);

        var listen = ListenAsync(udp, cts.Token, (payload, from) =>
        {
            var name = ParseNbstat(payload);
            if (name != null)
            {
                lock (found)
                {
                    found[from.Address.ToString()] = new NameResult(name, "netbios");
                }
            }
        });

        try
        {
            var query = BuildNbstatQuery();
            var started = DateTime.UtcNow;
            var sendDeadline = started + TimeSpan.FromMilliseconds(1200);

            foreach (var ip in ips)
            {
                if (DateTime.UtcNow > sendDeadline || cts.IsCancellationRequested)
                {
                    break;
                }

                try
                {
                    udp.SendTo(query, new IPEndPoint(IPAddress.Parse(ip), NetbiosPort));
                }
                catch (SocketException)
                {
                    continue;
                }

                // A short pause lets the reply land before the next query, which
                // keeps a slow device from eating the whole budget.
                await Task.Delay(25, ct).ConfigureAwait(false);
            }

            var remaining = 3000 - (DateTime.UtcNow - started).TotalMilliseconds;
            if (remaining > 0)
            {
                await Task.Delay((int)remaining, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Fall through and collect what arrived.
        }

        try
        {
            await listen.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected on shutdown.
        }

        return found;
    }

    /// <summary>NBSTAT: a NetBIOS "remote adapter status" query.</summary>
    private static byte[] BuildNbstatQuery()
    {
        var name = "*".PadRight(15, ' ');
        var encoded = new byte[34];

        for (var i = 0; i < 16; i++)
        {
            var c = (char)(i < 15 ? name[i] : ' ');
            encoded[i * 2] = (byte)('A' + ((c >> 4) & 0x0F));
            encoded[i * 2 + 1] = (byte)('A' + (c & 0x0F));
        }

        var header = new byte[]
        {
            0x00, 0x00, // transaction id
            0x00, 0x10, // flags: query
            0x00, 0x01, // 1 question
            0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
            0x20,       // name length
        };

        var tail = new byte[]
        {
            0x00, 0x21, // NBSTAT
            0x00, 0x01, // IN
        };

        var query = new byte[header.Length + encoded.Length + tail.Length];
        Buffer.BlockCopy(header, 0, query, 0, header.Length);
        Buffer.BlockCopy(encoded, 0, query, header.Length, encoded.Length);
        Buffer.BlockCopy(tail, 0, query, header.Length + encoded.Length, tail.Length);
        return query;
    }

    /// <summary>
    /// Parses an NBSTAT reply (port of the Python prototype's parser): skips the
    /// question section properly, reads the answer RR, then prefers the entry with
    /// suffix 0x00 that is not a group name - the machine name itself.
    /// Internal so the packet sniffer can reuse it for passively observed replies.
    /// </summary>
    internal static string? ParseNbstat(byte[] payload)
    {
        if (payload.Length < 12)
        {
            return null;
        }

        var flags = (payload[2] << 8) | payload[3];
        var questionCount = (payload[4] << 8) | payload[5];
        var answerCount = (payload[6] << 8) | payload[7];
        if ((flags & 0x8000) == 0 || answerCount < 1)
        {
            return null;
        }

        var offset = 12;
        for (var i = 0; i < questionCount && offset < payload.Length; i++)
        {
            SkipNetbiosName(payload, ref offset);
            offset += 4;
        }

        // Answer owner name, then type/class/ttl/rdlength.
        SkipNetbiosName(payload, ref offset);
        if (offset + 10 > payload.Length)
        {
            return null;
        }

        var rdLength = (payload[offset + 8] << 8) | payload[offset + 9];
        offset += 10;
        if (offset + rdLength > payload.Length || rdLength < 1)
        {
            return null;
        }

        var count = Math.Min(payload[offset], (rdLength - 1) / 18);
        string? fallback = null;

        for (var i = 0; i < count; i++)
        {
            var baseOffset = offset + 1 + i * 18;
            if (baseOffset + 18 > payload.Length)
            {
                break;
            }

            var raw = Encoding.ASCII.GetString(payload, baseOffset, 15).Trim();
            var suffix = payload[baseOffset + 15];
            var groupFlags = (payload[baseOffset + 16] << 8) | payload[baseOffset + 17];
            var isGroup = (groupFlags & 0x0008) != 0;

            if (raw.Length == 0 || raw.StartsWith('<') || raw.StartsWith('*'))
            {
                continue;
            }

            if (suffix == 0x00 && !isGroup)
            {
                return raw;
            }

            if (!isGroup && fallback is null)
            {
                fallback = raw;
            }
        }

        return fallback;
    }

    // ----------------------------------------------------------------- PTR ----

    private static async Task<IReadOnlyDictionary<string, NameResult>> PtrAsync(
        IReadOnlyList<string> ips, string? localIpv4, CancellationToken ct)
    {
        var found = new Dictionary<string, NameResult>(StringComparer.OrdinalIgnoreCase);
        var servers = LanDnsServers();
        if (servers.Count == 0 || ips.Count == 0)
        {
            return found;
        }

        Socket udp;
        try
        {
            udp = OpenQuerySocket(localIpv4, 0, group: null);
        }
        catch (SocketException)
        {
            return found;
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(PtrTimeout);

        var pending = new Dictionary<ushort, string>();
        var listen = ListenAsync(udp, deadline.Token, (payload, _) =>
        {
            if (!DnsPacket.TryParseAnswers(payload, out var id, out var answers))
            {
                return;
            }

            if (!pending.TryGetValue(id, out var ip))
            {
                return;
            }

            foreach (var answer in answers)
            {
                var name = StripRouterDomain(AnswerName(payload, answer));
                if (name.Length == 0)
                {
                    continue;
                }

                lock (found)
                {
                    found.TryAdd(ip, new NameResult(name, "ptr"));
                }

                return;
            }
        });

        try
        {
            var id = (ushort)9000;
            foreach (var ip in ips)
            {
                foreach (var server in servers)
                {
                    var query = DnsPacket.BuildQuery(id, DnsPacket.ReverseName(ip), qtype: 12);
                    try
                    {
                        udp.SendTo(query, new IPEndPoint(IPAddress.Parse(server), 53));
                        pending[id] = ip;
                        id++;
                    }
                    catch (SocketException)
                    {
                        // Unreachable server: the other servers still get the query.
                    }
                }
            }

            await Task.Delay(400, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Collect what arrived.
        }

        try
        {
            await listen.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected.
        }

        udp.Dispose();
        return found;
    }

    /// <summary>
    /// DNS servers worth asking for reverse names: every adapter's gateway (a
    /// router's DNS answers from its DHCP lease table - measured live, the TV
    /// answers "V2436.bbrouter") and its configured servers, deduplicated,
    /// loopback excluded, gateways first.
    ///
    /// <c>Dns.GetHostEntryAsync</c> was tried first and is useless for this: for a
    /// private address it asks the *public* configured DNS, which has never heard
    /// of it, and only gives up after the OS resolver timeout (6-27 s measured).
    /// </summary>
    private static List<string> LanDnsServers()
    {
        var list = new List<string>();

        void Add(string? server)
        {
            if (string.IsNullOrWhiteSpace(server)
                || !IPAddress.TryParse(server, out var addr)
                || addr.AddressFamily != AddressFamily.InterNetwork
                || IPAddress.IsLoopback(addr)
                || list.Contains(server, StringComparer.OrdinalIgnoreCase))
            {
                return;
            }

            list.Add(server);
        }

        try
        {
            foreach (var adapter in Net.AdapterInspector.GetAll())
            {
                Add(adapter.Gateway);
            }

            foreach (var adapter in Net.AdapterInspector.GetAll())
            {
                foreach (var dns in adapter.DnsServers)
                {
                    Add(dns);
                }
            }
        }
        catch
        {
            // Adapter enumeration failing must not lose the servers found so far.
        }

        return list;
    }

    /// <summary>
    /// Strips router-appended search domains from DHCP names, so
    /// "V2436.bbrouter" displays as "V2436". Only obvious router suffixes go:
    /// a longer real domain is kept intact.
    /// </summary>
    internal static string StripRouterDomain(string name)
    {
        var dot = name.IndexOf('.');
        if (dot <= 0)
        {
            return name;
        }

        var suffix = name[(dot + 1)..];
        var strip = suffix.Contains("router", StringComparison.OrdinalIgnoreCase)
                    || suffix.Contains("gateway", StringComparison.OrdinalIgnoreCase)
                    || suffix.Equals("lan", StringComparison.OrdinalIgnoreCase)
                    || suffix.Equals("local", StringComparison.OrdinalIgnoreCase)
                    || suffix.Equals("home", StringComparison.OrdinalIgnoreCase)
                    || suffix.Equals("internal", StringComparison.OrdinalIgnoreCase);

        return strip ? name[..dot] : name;
    }

    // ------------------------------------------------------------- plumbing ----

    /// <summary>
    /// Reads datagrams until <paramref name="ct"/> fires, invoking
    /// <paramref name="onPacket"/> for each one. Cancellation ends the loop without
    /// throwing at the call site.
    /// </summary>
    private static async Task ListenAsync(
        Socket udp,
        CancellationToken ct,
        Action<byte[], IPEndPoint> onPacket)
    {
        var buffer = new byte[4096];

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var result = await udp.ReceiveFromAsync(
                    buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), ct)
                    .ConfigureAwait(false);

                if (result.ReceivedBytes <= 0)
                {
                    continue;
                }

                var payload = new byte[result.ReceivedBytes];
                Array.Copy(buffer, payload, payload.Length);

                if (result.RemoteEndPoint is IPEndPoint from)
                {
                    onPacket(payload, from);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                // A transient receive error (often an ICMP port-unreachable from a
                // device that does not run SSDP) must not abort the listener, but it
                // must not spin either: back off before the next receive.
                try
                {
                    await Task.Delay(10, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }
}
