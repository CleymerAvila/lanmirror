using System.ComponentModel;
using NetMonitor.Core.Connectivity;

namespace NetMonitor.Core.Discovery;

/// <summary>
/// One host discovered on the local subnet.
///
/// Implements <see cref="INotifyPropertyChanged"/> because the per-device observed
/// traffic counters update while the list is on screen (step 5), and the rows must
/// refresh without rebuilding the whole collection.
/// </summary>
public sealed class Device : INotifyPropertyChanged
{
    private string _ip = string.Empty;
    private string _mac = string.Empty;
    private string _vendor = string.Empty;
    private string _hostname = string.Empty;
    private string _nameSource = string.Empty;
    private string _kind = string.Empty;
    private string _source = string.Empty;
    private DateTime _firstSeen;
    private DateTime _lastSeen;
    private long _observedBytes;
    private int _observedPackets;
    private readonly List<string> _services = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Ip
    {
        get => _ip;
        set => Set(ref _ip, value);
    }

    public string Mac
    {
        get => _mac;
        set
        {
            if (Set(ref _mac, value))
            {
                RaisePropertyChanged(nameof(MacLabel));
                RaisePropertyChanged(nameof(VendorLabel));
            }
        }
    }

    public string Vendor
    {
        get => _vendor;
        set
        {
            if (Set(ref _vendor, value))
            {
                RaisePropertyChanged(nameof(VendorLabel));
            }
        }
    }

    public string Hostname
    {
        get => _hostname;
        set
        {
            if (Set(ref _hostname, value))
            {
                RaisePropertyChanged(nameof(NameLabel));
                RaisePropertyChanged(nameof(DisplayName));
            }
        }
    }

    /// <summary>ssdp | llmnr | netbios | mdns | ptr</summary>
    public string NameSource
    {
        get => _nameSource;
        set
        {
            if (Set(ref _nameSource, value))
            {
                RaisePropertyChanged(nameof(NameLabel));
                RaisePropertyChanged(nameof(DisplayName));
            }
        }
    }

    /// <summary>Human type, e.g. "Router", "Smart TV / display".</summary>
    public string Kind
    {
        get => _kind;
        set
        {
            if (Set(ref _kind, value))
            {
                RaisePropertyChanged(nameof(KindLabel));
                RaisePropertyChanged(nameof(IsSelf));
            }
        }
    }

    /// <summary>How it was discovered: arp | ping | mdns | sniff.</summary>
    public string Source
    {
        get => _source;
        set => Set(ref _source, value);
    }

    public DateTime FirstSeen
    {
        get => _firstSeen;
        set => Set(ref _firstSeen, value);
    }

    public DateTime LastSeen
    {
        get => _lastSeen;
        set => Set(ref _lastSeen, value);
    }

    /// <summary>Bytes actually observed on the wire for this device (sniffing, step 5).</summary>
    public long ObservedBytes
    {
        get => _observedBytes;
        set
        {
            if (Set(ref _observedBytes, value))
            {
                RaisePropertyChanged(nameof(ObservedLabel));
            }
        }
    }

    public int ObservedPackets
    {
        get => _observedPackets;
        set => Set(ref _observedPackets, value);
    }

    public IReadOnlyList<string> Services => _services;

    public bool IsSelf => Kind == "This PC";

    public void AddService(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || _services.Contains(name))
        {
            return;
        }

        _services.Add(name);
        RaisePropertyChanged(nameof(Services));
        RaisePropertyChanged(nameof(ServicesLabel));
    }

    // --------------------------------------------------------- display labels ---

    /// <summary>Hostname with its source in brackets, e.g. "DESKTOP-AB [llmnr]".</summary>
    public string NameLabel
        => string.IsNullOrEmpty(Hostname)
            ? string.Empty
            : NameSource.Length > 0
                ? $"{Hostname} [{NameSource}]"
                : Hostname;

    /// <summary><see cref="NameLabel"/> with a placeholder when nothing is known.</summary>
    public string DisplayName => NameLabel.Length > 0 ? NameLabel : "—";

    public string KindLabel => Kind.Length > 0 ? Kind : "Unknown";

    /// <summary>
    /// Vendor name, or "Private MAC" when the MAC is locally administered
    /// (randomized), else a placeholder. The note wins over any stored vendor,
    /// because a randomized address matches no IEEE registry entry - a vendor
    /// kept from an earlier MAC at this IP is not evidence for this one. Core
    /// keeps the English note; the UI translates it at display time.
    /// </summary>
    public string VendorLabel
        => MacAddress.IsLocallyAdministered(Mac)
            ? "Private MAC"
            : Vendor.Length > 0 ? Vendor : "—";

    public string MacLabel => Mac.Length > 0 ? Mac : "—";

    public string ServicesLabel => _services.Count == 0 ? "—" : string.Join(", ", _services);

    public string LastSeenLabel
        => LastSeen == default ? "—" : LastSeen.ToLocalTime().ToString("HH:mm:ss");

    public string ObservedLabel => ObservedBytes > 0 ? ByteFormatter.Bytes(ObservedBytes) : "—";

    public DateTime? LastSeenLocal => LastSeen == default ? null : LastSeen.ToLocalTime();

    private bool Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        RaisePropertyChanged(name);
        return true;
    }

    private void RaisePropertyChanged(string? name)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
