using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace NetMonitor.Core.Discovery;

/// <summary>
/// Discovers live hosts on the local subnet by pinging every address and then
/// reading the ARP cache for MAC addresses.
///
/// This mirrors the Python prototype's unprivileged path: it needs no Npcap and no
/// administrator rights, because the OS fills the neighbor table for us. The
/// privileged alternative (raw ARP broadcast) is documented in ArpSweep.cs.
/// </summary>
public sealed class PingSweep
{
    private const int TimeoutMs = 400;
    private const int BatchSize = 64;

    /// <summary>
    /// Pings every host address in <paramref name="cidr"/> and returns the ones that
    /// answer, with MAC/vendor data merged from the ARP cache.
    /// </summary>
    /// <param name="cidr">Subnet in CIDR form, e.g. "192.168.101.15/24".</param>
    /// <param name="exclude">Addresses to skip (typically this machine's own IPs).</param>
    /// <param name="progress">Called with the count of hosts checked so far.</param>
    /// <param name="ct">Cancels mid-sweep; already-answered hosts are still returned.</param>
    public async Task<List<Device>> SweepAsync(
        string cidr,
        IReadOnlyCollection<string>? exclude = null,
        IProgress<int>? progress = null,
        CancellationToken ct = default)
    {
        var found = new ConcurrentDictionary<string, Device>(StringComparer.OrdinalIgnoreCase);

        if (!TryParseHosts(cidr, out var hosts))
        {
            return new List<Device>();
        }

        var excluded = exclude is { Count: > 0 }
            ? new HashSet<string>(exclude, StringComparer.OrdinalIgnoreCase)
            : null;

        // Drop this machine's own addresses: they are always "alive" and would
        // otherwise appear as a phantom device.
        var pending = hosts.Where(h => excluded?.Contains(h) != true).ToList();
        var done = 0;

        using var semaphore = new SemaphoreSlim(BatchSize);

        var tasks = new List<Task>(pending.Count);
        foreach (var ip in pending)
        {
            await semaphore.WaitAsync(ct).ConfigureAwait(false);

            tasks.Add(Task.Run(async () =>
            {
                try
                {
                    if (await IsAliveAsync(ip, ct).ConfigureAwait(false))
                    {
                        found[ip] = new Device
                        {
                            Ip = ip,
                            Source = "ping",
                            FirstSeen = DateTime.UtcNow,
                            LastSeen = DateTime.UtcNow,
                        };
                    }
                }
                catch (OperationCanceledException)
                {
                    // Shutting down; ignore.
                }
                catch
                {
                    // A single host failing must never abort the sweep.
                }
                finally
                {
                    semaphore.Release();
                    var current = Interlocked.Increment(ref done);
                    if (current % 32 == 0)
                    {
                        progress?.Report(current);
                    }
                }
            }, CancellationToken.None));
        }

        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Cancellation is normal; return whatever answered before it.
        }

        progress?.Report(pending.Count);

        MergeArpCache(found, cidr, excluded);

        return found.Values.OrderBy(d => ParseIp(d.Ip)).ToList();
    }

    /// <summary>
    /// Merges the OS ARP table so live hosts gain MAC addresses.
    ///
    /// Windows keeps multicast and broadcast entries in that table (224.0.0.251,
    /// 239.255.255.250, ...), and it also lists neighbours of other interfaces, so
    /// entries are filtered to the subnet being swept.
    /// </summary>
    public static void MergeArpCache(
        IDictionary<string, Device> devices,
        string cidr,
        ICollection<string>? exclude = null)
    {
        IReadOnlyDictionary<string, string> table;
        try
        {
            table = ArpCache.Read();
        }
        catch
        {
            return; // Unreachable table: keep the IP-only results.
        }

        foreach (var (ip, mac) in table)
        {
            if (exclude?.Contains(ip) == true
                || !SubnetHelper.IsListableHost(ip)
                || !SubnetHelper.IsHostIn(cidr, ip))
            {
                continue;
            }

            if (devices.TryGetValue(ip, out var existing))
            {
                if (existing.Mac.Length == 0)
                {
                    existing.Mac = mac;
                }
            }
            else
            {
                // A neighbor with a MAC is a device even if it never answered a ping.
                devices[ip] = new Device
                {
                    Ip = ip,
                    Mac = mac,
                    Source = "arp",
                    FirstSeen = DateTime.UtcNow,
                    LastSeen = DateTime.UtcNow,
                };
            }
        }
    }

    private static async Task<bool> IsAliveAsync(string ip, CancellationToken ct)
    {
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(ip, TimeoutMs).ConfigureAwait(false);
            return reply.Status == IPStatus.Success;
        }
        catch (PingException)
        {
            return false;
        }
        catch (SocketException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Enumerates the host addresses of a subnet, capped at <see cref="MaxHosts"/>.</summary>
    public static bool TryParseHosts(string cidr, out List<string> hosts)
    {
        hosts = SubnetHelper.Hosts(cidr).ToList();
        return hosts.Count > 0;
    }

    private static long ParseIp(string ip)
    {
        var parts = ip.Split('.');
        if (parts.Length != 4)
        {
            return long.MaxValue;
        }

        long value = 0;
        foreach (var part in parts)
        {
            value = (value << 8) | (long.TryParse(part, out var n) ? (uint)n : 0);
        }

        return value;
    }
}
