using NetMonitor.Core.Demo;
using NetMonitor.Core.Naming;

namespace NetMonitor.Core.Discovery;

/// <summary>
/// One full discovery pass: ping sweep -&gt; name resolution -&gt; advertised services
/// -&gt; OUI vendor -&gt; device-type guess.
///
/// Every stage reports progress through <paramref name="status"/> so the UI can show
/// what it is doing instead of appearing frozen, and every stage is individually
/// fault-tolerant: a stage that fails leaves its fields empty rather than failing the
/// whole scan.
/// </summary>
public sealed class DiscoveryService
{
    private readonly OuiLookup _oui = new();

    public async Task<List<Device>> DiscoverAsync(
        string cidr,
        IReadOnlyCollection<string> exclude,
        string gatewayIp,
        IProgress<string>? status = null,
        CancellationToken ct = default)
    {
        if (DemoMode.Enabled)
        {
            // Demo mode: the fictional LAN, with just enough delay that the
            // progress messages behave like a real scan.
            status?.Report("Pinging hosts...");
            await Task.Delay(700, ct).ConfigureAwait(false);
            var demo = DemoData.NewDevices();
            status?.Report($"Done: {demo.Count} device(s).");
            return demo;
        }

        var devices = new List<Device>();

        status?.Report("Pinging hosts...");
        var swept = await new PingSweep()
            .SweepAsync(cidr, exclude, null, ct)
            .ConfigureAwait(false);

        devices.AddRange(swept);

        if (devices.Count == 0)
        {
            status?.Report("No hosts answered.");
            return devices;
        }

        var ips = devices.Select(d => d.Ip).ToList();

        status?.Report($"Resolving names ({ips.Count} hosts)...");

        // The two network passes only need the sweep result, so they run alongside
        // each other. Vendors are deliberately NOT in this critical path: they come
        // from the embedded IEEE database (first load inflates ~40k entries) and are
        // filled in afterwards by FillVendorsAsync.
        //
        // The CIDR's address part is this PC's address on the scanned subnet:
        // naming sockets bind to it so multicast query/reply traffic stays on the
        // right interface even with VPN/VirtualBox adapters present.
        var localIpv4 = cidr.Split('/')[0];

        // Naming queries go out as Wi-Fi multicast, which is lossy: responders
        // (dozing phones, cheap router UPnP stacks) answer only some bursts.
        // Measured live, identical passes alternately succeed and miss per
        // device, so unnamed hosts get one retry pass after a short pause.
        // The UI additionally falls back to last-known names from history.
        var targets = ips;
        for (var pass = 0; pass < 2; pass++)
        {
            ct.ThrowIfCancellationRequested();

            var namesTask = SafeStage(() => NameResolver.DiscoverAsync(targets, localIpv4, ct), ct);
            var mdnsTask = SafeStage(() => MdnsServices.DiscoverAsync(targets, localIpv4, ct), ct);

            await Task.WhenAll(namesTask, mdnsTask).ConfigureAwait(false);

            var names = namesTask.Result;
            var mdns = mdnsTask.Result;

            foreach (var device in devices)
            {
                ct.ThrowIfCancellationRequested();

                NameResult? name = null;
                if (names?.Names.TryGetValue(device.Ip, out var nameHit) == true)
                {
                    name = nameHit;
                }
                else if (mdns?.Hostnames.TryGetValue(device.Ip, out var mdnsHost) == true)
                {
                    name = new NameResult(mdnsHost, "mdns");
                }

                var services = new List<ServiceInfo>();
                if (names?.Services.TryGetValue(device.Ip, out var fromSsdp) == true)
                {
                    services.AddRange(fromSsdp);
                }

                if (mdns?.Services.TryGetValue(device.Ip, out var fromMdns) == true)
                {
                    services.AddRange(fromMdns);
                }

                DeviceEnricher.Apply(device, name, services, vendor: string.Empty, gatewayIp);
            }

            targets = devices
                .Where(d => d.Hostname.Length == 0)
                .Select(d => d.Ip)
                .ToList();

            if (targets.Count == 0 || pass == 1)
            {
                break;
            }

            status?.Report($"Retrying names for {targets.Count} host(s)...");
            await Task.Delay(1500, ct).ConfigureAwait(false);
        }

        status?.Report($"Done: {devices.Count} device(s).");
        return devices;
    }

    /// <summary>
    /// Fills the vendor column in the background and re-guesses the device type that
    /// depends on it.
    ///
    /// This runs after the device list is already on screen: the first lookup inflates
    /// the embedded IEEE OUI database (~40k entries), so making it part of the scan
    /// would add a visible delay for no benefit. <see cref="Device"/> raises change
    /// notifications, so rows update live.
    /// </summary>
    public async Task FillVendorsAsync(
        IReadOnlyList<Device> devices,
        string gatewayIp,
        CancellationToken ct = default)
    {
        if (DemoMode.Enabled)
        {
            // Demo devices ship with their final vendors (or none, for the
            // Private MAC row); the IEEE database is never loaded.
            return;
        }

        var macs = devices
            .Where(d => d.Mac.Length > 0 && d.Vendor.Length == 0)
            .Select(d => d.Mac)
            .ToList();

        if (macs.Count == 0)
        {
            return;
        }

        IReadOnlyDictionary<string, string> vendors;
        try
        {
            // No ConfigureAwait(false): callers on a UI thread rely on resuming
            // there, because the loop below mutates ObservableObject properties.
            vendors = await _oui.PrefetchAsync(macs, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return; // Unreadable database: keep the devices without vendors.
        }

        foreach (var device in devices)
        {
            if (device.Vendor.Length > 0 || device.Mac.Length == 0)
            {
                continue;
            }

            if (!vendors.TryGetValue(OuiLookup.PrefixOf(device.Mac), out var vendor)
                || vendor.Length == 0)
            {
                continue;
            }

            device.Vendor = vendor;

            if (device.Kind.Length == 0)
            {
                device.Kind = DeviceEnricher.GuessKind(
                    device.Ip, device.Hostname, device.Services, device.Vendor, gatewayIp);
            }
        }
    }

    /// <summary>
    /// Runs one best-effort stage: a stage that throws yields null so the scan still
    /// returns devices, while an actual cancellation still propagates.
    /// </summary>
    private static async Task<T?> SafeStage<T>(Func<Task<T>> factory, CancellationToken ct)
        where T : class
    {
        try
        {
            return await factory().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
        catch
        {
            return null;
        }
    }
}
