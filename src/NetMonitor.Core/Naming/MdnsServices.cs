using System.Net;
using System.Net.Sockets;
using System.Text;

namespace NetMonitor.Core.Naming;

/// <summary>
/// Unprivileged Bonjour service discovery: asks the whole subnet which services it
/// advertises (Google Cast, SMB shares, printers, AirPlay, ...) and turns PTR/SRV
/// answers into <see cref="ServiceInfo"/> records keyed by the device's IP.
///
/// The queries are multicast to 224.0.0.251:5353 and the listener must join that
/// group explicitly, otherwise the OS filters the replies out before we see them.
/// </summary>
public static class MdnsServices
{
    private static readonly IPAddress Group = IPAddress.Parse("224.0.0.251");
    private const int Port = 5353;

    private static readonly string[] Queries =
    {
        "_services._dns-sd._udp.local",
        "_googlecast._tcp.local",
        "_smb._tcp.local",
        "_raop._tcp.local",
        "_workstation._tcp.local",
        "_http._tcp.local",
        "_ipp._tcp.local",
        "_airplay._tcp.local",
    };

    /// <summary>Service/reverse discovery without a preferred outgoing interface.</summary>
    public static Task<MdnsResult> DiscoverAsync(
        IReadOnlyCollection<string> ips,
        CancellationToken ct = default)
        => DiscoverAsync(ips, localIpv4: null, ct);

    public static async Task<MdnsResult> DiscoverAsync(
        IReadOnlyCollection<string> ips,
        string? localIpv4,
        CancellationToken ct = default)
    {
        var services = new Dictionary<string, List<ServiceInfo>>(StringComparer.OrdinalIgnoreCase);
        var hostnames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        using var udp = OpenMdnsSocket(localIpv4);
        if (udp is null)
        {
            // No way to hear multicast replies on 5353: bail out cleanly.
            return new MdnsResult(services, hostnames);
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // NOTE: 2500 ms, not seconds - this was FromSeconds(2500) (41 minutes),
        // invisible while the bind always failed, fatal once it succeeded.
        deadline.CancelAfter(TimeSpan.FromMilliseconds(2500));

        var records = new List<SrvRecord>();

        var listen = ListenAsync(udp, deadline.Token, payload =>
        {
            var parsed = ParseAnswers(payload);
            if (parsed is null)
            {
                return;
            }

            lock (records)
            {
                records.Add(parsed);
            }

            // Reverse answers (RFC 6762 sec. 6) give the hostname directly: the owner
            // name is the in-addr.arpa query name, so no transaction-id bookkeeping is
            // needed to know which device is speaking.
            foreach (var (ip, hostname) in parsed.ReverseNames)
            {
                hostnames.TryAdd(ip, hostname);
            }
        });

        try
        {
            foreach (var query in Queries)
            {
                var bytes = DnsPacket.BuildQuery(0, query, qtype: 12);
                try
                {
                    udp.SendTo(bytes, new IPEndPoint(Group, Port));
                }
                catch (SocketException)
                {
                    // Unreachable group: keep trying the other queries.
                }

                await Task.Delay(180, ct).ConfigureAwait(false);
            }

            // "Who owns this IP?" for every candidate, so mDNS can contribute hostnames
            // for devices that announce nothing else (Apple kit, Chromecasts).
            // Sent twice, a few hundred ms apart: Wi-Fi multicast is lossy and
            // dozing devices only wake periodically (measured live: single
            // bursts succeed only probabilistically per device).
            for (var burst = 0; burst < 2; burst++)
            {
                foreach (var ip in ips)
                {
                    if (!IPAddress.TryParse(ip, out _))
                    {
                        continue;
                    }

                    var bytes = DnsPacket.BuildQuery(0, DnsPacket.ReverseName(ip), qtype: 12);
                    try
                    {
                        udp.SendTo(bytes, new IPEndPoint(IPAddress.Parse("224.0.0.251"), Port));
                    }
                    catch (SocketException)
                    {
                        // Ignore: the service queries already went out.
                    }
                }

                await Task.Delay(burst == 0 ? 350 : 400, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Collect whatever arrived.
        }

        try
        {
            await listen.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected when the deadline fires.
        }

        await BuildServicesAsync(records, services, hostnames);

        return new MdnsResult(services, hostnames);
    }

    /// <summary>One packet's worth of PTR/SRV/A records, kept raw until the end.</summary>
    private sealed record SrvRecord(
        List<string> ServiceTypes,
        List<string> Targets,
        Dictionary<string, string> Addresses,
        Dictionary<string, string> ReverseNames);

    /// <summary>
    /// Opens the mDNS listener socket.
    ///
    /// Two hard-won details:
    ///   * SO_REUSEADDR is set <i>before</i> binding. Browsers (Brave/Chrome) and
    ///     the Windows mDNS stack already hold UDP 5353 on typical desktops, and
    ///     without reuse our bind fails outright - which silently disabled all
    ///     mDNS naming (phones, Apple devices, TVs) while SSDP still worked.
    ///   * Group membership is joined on the primary interface specifically,
    ///     not "any": with a VirtualBox/VPN adapter present, Any can join the
    ///     wrong interface and every multicast reply is filtered away.
    /// Multicast replies are addressed to 224.0.0.251:5353, so the socket must
    /// be bound to 5353 to hear them; fallbacks degrade gracefully.
    /// </summary>
    private static Socket? OpenMdnsSocket(string? localIpv4)
    {
        var local = !string.IsNullOrEmpty(localIpv4) && IPAddress.TryParse(localIpv4, out var parsed)
            ? parsed
            : null;

        foreach (var bindAddress in BindCandidates(local))
        {
            var udp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            try
            {
                udp.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                if (bindAddress is not null)
                {
                    udp.SetSocketOption(
                        SocketOptionLevel.IP,
                        SocketOptionName.MulticastInterface,
                        bindAddress.GetAddressBytes());
                }

                udp.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 1);
                udp.Bind(new IPEndPoint(bindAddress ?? IPAddress.Any, Port));
                udp.SetSocketOption(
                    SocketOptionLevel.IP,
                    SocketOptionName.AddMembership,
                    new MulticastOption(Group, bindAddress ?? IPAddress.Any));
                return udp;
            }
            catch (SocketException)
            {
                udp.Dispose();
                // Try the next candidate.
            }
        }

        // Last resort: ephemeral port. Unicast/QU replies can still land here,
        // and service queries at least go out.
        try
        {
            var udp = OpenQuerySocketFallback(local);
            return udp;
        }
        catch (SocketException)
        {
            return null;
        }
    }

    private static IEnumerable<IPAddress?> BindCandidates(IPAddress? local)
    {
        if (local is not null)
        {
            yield return local;
        }

        yield return IPAddress.Any;
    }

    private static Socket OpenQuerySocketFallback(IPAddress? local)
    {
        var udp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        udp.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        if (local is not null)
        {
            udp.SetSocketOption(
                SocketOptionLevel.IP,
                SocketOptionName.MulticastInterface,
                local.GetAddressBytes());
            udp.Bind(new IPEndPoint(local, 0));
            udp.SetSocketOption(
                SocketOptionLevel.IP,
                SocketOptionName.AddMembership,
                new MulticastOption(Group, local));
        }
        else
        {
            udp.Bind(new IPEndPoint(IPAddress.Any, 0));
            udp.SetSocketOption(
                SocketOptionLevel.IP,
                SocketOptionName.AddMembership,
                new MulticastOption(Group, IPAddress.Any));
        }

        return udp;
    }

    /// <summary>
    /// Maps SRV targets to IPs and pairs them with the advertised service types.
    ///
    /// The A records that arrived in the same burst are used first because they are
    /// already in hand; the unicast resolver is only a fallback and is bounded,
    /// because a .local name normally has no public DNS entry.
    /// </summary>
    private static async Task BuildServicesAsync(
        List<SrvRecord> records,
        Dictionary<string, List<ServiceInfo>> services,
        Dictionary<string, string> hostnames)
    {
        List<SrvRecord> snapshot;
        lock (records)
        {
            snapshot = records.ToList();
        }

        if (snapshot.Count == 0)
        {
            return;
        }

        var addresses = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var record in snapshot)
        {
            foreach (var (host, ip) in record.Addresses)
            {
                if (!addresses.ContainsKey(host))
                {
                    addresses[host] = ip;
                }
            }
        }

        var missing = snapshot
            .SelectMany(r => r.Targets)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(t => !addresses.ContainsKey(t))
            .ToList();

        if (missing.Count > 0)
        {
            using var throttle = new SemaphoreSlim(4);
            await Task.WhenAll(missing.Select(async target =>
            {
                await throttle.WaitAsync().ConfigureAwait(false);
                try
                {
                    var ip = await ResolveHostAsync(target, TimeSpan.FromMilliseconds(1500))
                        .ConfigureAwait(false);
                    if (ip != null)
                    {
                        lock (addresses)
                        {
                            addresses[target] = ip;
                        }
                    }
                }
                catch
                {
                    // Unresolvable target: this record simply contributes nothing.
                }
                finally
                {
                    throttle.Release();
                }
            })).ConfigureAwait(false);
        }

        foreach (var record in snapshot)
        {
            foreach (var target in record.Targets)
            {
                if (!addresses.TryGetValue(target, out var ip))
                {
                    continue;
                }

                // An SRV target is the device's own hostname ("LivingRoom.local"):
                // it is a perfectly good display name when no reverse PTR answered.
                var targetName = DnsPacket.CleanName(target);
                if (targetName.Length > 0 && !hostnames.ContainsKey(ip))
                {
                    hostnames[ip] = targetName;
                }

                if (!services.TryGetValue(ip, out var existing))
                {
                    existing = new List<ServiceInfo>();
                    services[ip] = existing;
                }

                foreach (var type in record.ServiceTypes)
                {
                    var info = new ServiceInfo(type, type);
                    if (!existing.Contains(info))
                    {
                        existing.Add(info);
                    }
                }
            }
        }
    }

    /// <summary>Resolves a host to its IPv4 address, or null on failure/timeout.</summary>
    private static async Task<string?> ResolveHostAsync(string host, TimeSpan timeout)
    {
        var task = Dns.GetHostEntryAsync(host);
        var winner = await Task.WhenAny(task, Task.Delay(timeout)).ConfigureAwait(false);

        if (winner != task)
        {
            // Abandoned: observe the exception so it cannot surface later.
            _ = task.ContinueWith(
                t => _ = t.Exception,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
            return null;
        }

        try
        {
            var entries = await task.ConfigureAwait(false);
            return entries.AddressList
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                ?.ToString();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Extracts PTR record names, SRV targets and any A records in the same response.
    /// Nothing is resolved here: this runs inside the receive loop, where a blocking
    /// DNS call would stall packet processing.
    /// </summary>
    private static SrvRecord? ParseAnswers(byte[] payload)
    {
        if (payload.Length < 12)
        {
            return null;
        }

        var anCount = payload[6] << 8 | payload[7];
        var offset = 12;

        // Skip the question section (QDCOUNT lives in bytes 4-5).
        var questions = payload[4] << 8 | payload[5];
        for (var i = 0; i < questions && offset < payload.Length; i++)
        {
            DnsPacket.ReadName(payload, ref offset);
            offset += 4;
        }

        var ptrs = new List<string>();
        var targets = new List<string>();
        var addresses = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var reverseNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < anCount && offset + 10 <= payload.Length; i++)
        {
            var owner = DnsPacket.ReadName(payload, ref offset);
            if (offset + 10 > payload.Length)
            {
                break;
            }

            var type = payload[offset] << 8 | payload[offset + 1];
            var rdLength = payload[offset + 8] << 8 | payload[offset + 9];
            offset += 10;

            if (offset + rdLength > payload.Length)
            {
                break;
            }

            var rdataStart = offset;

            if (type == 12) // PTR
            {
                var rdataOffset = rdataStart;
                var target = DnsPacket.ReadName(payload, ref rdataOffset);

                if (owner.EndsWith(".in-addr.arpa", StringComparison.OrdinalIgnoreCase))
                {
                    // Reverse answer: owner is the query name, rdata is the hostname.
                    var ip = DnsPacket.IpFromReverseName(owner);
                    var hostname = DnsPacket.CleanName(target);
                    if (ip.Length > 0 && hostname.Length > 0)
                    {
                        reverseNames[ip] = hostname;
                    }
                }
                else if (target.Contains("._", StringComparison.Ordinal))
                {
                    ptrs.Add(target);
                }
            }
            else if (type == 33 && rdLength >= 6) // SRV
            {
                var rdataOffset = rdataStart + 6;
                var target = DnsPacket.ReadName(payload, ref rdataOffset);
                if (target.Length > 0)
                {
                    targets.Add(target);
                }
            }
            else if (type == 1 && rdLength == 4) // A
            {
                var ip = $"{payload[rdataStart]}.{payload[rdataStart + 1]}."
                         + $"{payload[rdataStart + 2]}.{payload[rdataStart + 3]}";
                if (owner.Length > 0)
                {
                    addresses[owner] = ip;
                }
            }

            offset = rdataStart + rdLength;
        }

        if (ptrs.Count == 0 && targets.Count == 0 && reverseNames.Count == 0)
        {
            return null;
        }

        return new SrvRecord(ptrs, targets, addresses, reverseNames);
    }

    private static async Task ListenAsync(
        Socket udp,
        CancellationToken ct,
        Action<byte[]> onPacket)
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
                onPacket(payload);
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
                // Transient receive error: back off instead of spinning.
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
