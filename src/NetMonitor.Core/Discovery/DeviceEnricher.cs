using System.Text.RegularExpressions;
using NetMonitor.Core.Naming;

namespace NetMonitor.Core.Discovery;

/// <summary>
/// Turns raw discovery results into a presentable device: vendor from the OUI,
/// a human device type, and a name with its source.
/// </summary>
public static class DeviceEnricher
{
    /// <summary>
    /// Best-effort device type. This is a heuristic, so the UI must keep showing the
    /// evidence (vendor, hostname, services) next to it rather than presenting it as
    /// a fact.
    /// </summary>
    public static string GuessKind(
        string ip,
        string hostname,
        IReadOnlyList<string> services,
        string vendor,
        string gatewayIp)
    {
        var host = (hostname ?? string.Empty).ToLowerInvariant();
        var vendorLower = (vendor ?? string.Empty).ToLowerInvariant();
        var serviceText = string.Join(' ', services ?? Array.Empty<string>()).ToLowerInvariant();

        if (!string.IsNullOrEmpty(gatewayIp) && ip == gatewayIp)
        {
            return "Router";
        }

        if (host.Contains("printer") || serviceText.Contains("ipp") || serviceText.Contains("printer"))
        {
            return "Printer";
        }

        if (host.Contains("chromecast") || serviceText.Contains("googlecast") || serviceText.Contains("_airplay"))
        {
            return "Smart TV / display";
        }

        if (serviceText.Contains("_smb") || serviceText.Contains("_workstation"))
        {
            return "Windows PC";
        }

        if (host.Contains("tv") || host.Contains("roku") || host.Contains("fire"))
        {
            return "Smart TV / display";
        }

        if (host.Contains("nas") || host.Contains("synology") || host.Contains("diskstation"))
        {
            return "NAS";
        }

        // Android phones announce as "Android_A1B2C3" (mDNS) or "android-<hex>";
        // DHCP names carry the factory model instead: "moto-g04s", "Redmi-A3",
        // "Pixel-7a" (measured live on this LAN). Android TVs contain "tv".
        // The A-series pattern is Samsung's Galaxy numbering: "Cleymer-s-A03".
        if (host.Contains("iphone") || host.Contains("galaxy") || host.Contains("phone")
            || host.Contains("redmi") || host.Contains("moto-") || host.Contains("pixel")
            || Regex.IsMatch(host, @"(?:^|[-\s])a\d{2,3}$")
            || (host.Contains("android") && !host.Contains("tv")))
        {
            return "Phone";
        }

        if (host.Contains("tablet") || host.Contains("ipad"))
        {
            return "Tablet";
        }

        if (host.Contains("macbook") || host.Contains("imac") || host.Contains("mac") || host.Contains("apple"))
        {
            return "Apple device";
        }

        if (vendorLower.Contains("cisco")
            || vendorLower.Contains("ubiquiti")
            || vendorLower.Contains("tp-link")
            || vendorLower.Contains("netgear")
            || vendorLower.Contains("mikrotik")
            || vendorLower.Contains("asus")
            || vendorLower.Contains("d-link"))
        {
            return "Router / AP";
        }

        if (vendorLower.Contains("samsung") || vendorLower.Contains("lg electronics") || vendorLower.Contains("sony"))
        {
            return "Smart TV / display";
        }

        // Motorola Mobility is the phone division (Lenovo): its OUI on a LAN
        // client is a Moto phone, not network gear (measured live: "40DCOL").
        if (vendorLower.Contains("motorola"))
        {
            return "Phone";
        }

        if (vendorLower.Contains("raspberry"))
        {
            return "Raspberry Pi";
        }

        if (host.EndsWith('$'))
        {
            return "Windows PC";
        }

        return string.Empty;
    }

    /// <summary>Merges a naming result, services and a vendor into a device record.</summary>
    public static void Apply(
        Device device,
        NameResult? name,
        IReadOnlyList<ServiceInfo>? services,
        string vendor,
        string gatewayIp)
    {
        if (name != null && name.Hostname.Length > 0)
        {
            device.Hostname = name.Hostname;
            device.NameSource = name.Source;
        }

        if (services is { Count: > 0 })
        {
            foreach (var service in services)
            {
                device.AddService(service.Name);
            }
        }

        if (vendor.Length > 0 && device.Vendor.Length == 0)
        {
            device.Vendor = vendor;
        }

        if (device.Kind.Length == 0)
        {
            device.Kind = GuessKind(device.Ip, device.Hostname, device.Services, device.Vendor, gatewayIp);
        }
    }
}
