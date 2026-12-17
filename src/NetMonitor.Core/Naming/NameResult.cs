namespace NetMonitor.Core.Naming;

/// <summary>A name found for an IP plus the source that found it.</summary>
public sealed record NameResult(string Hostname, string Source)
{
    public static readonly NameResult Empty = new(string.Empty, string.Empty);
}

/// <summary>A service advertised by a device (Bonjour/UPnP style).</summary>
public sealed record ServiceInfo(string Name, string Type);

/// <summary>Everything one naming pass learned: hostnames plus advertised services.</summary>
public sealed record NameDiscovery(
    IReadOnlyDictionary<string, NameResult> Names,
    IReadOnlyDictionary<string, List<ServiceInfo>> Services);

/// <summary>What the mDNS pass learned: services and reverse-resolved hostnames.</summary>
public sealed record MdnsResult(
    IReadOnlyDictionary<string, List<ServiceInfo>> Services,
    IReadOnlyDictionary<string, string> Hostnames);
