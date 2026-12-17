using NetMonitor.Core.Discovery;
using NetMonitor.Core.Naming;

namespace NetMonitor.Core.Tests;

public class DiscoveryTests
{
    // ------------------------------------------------------------ CIDR math ----

    [Fact]
    public void Hosts_skips_the_network_and_broadcast_addresses()
    {
        var hosts = SubnetHelper.Hosts("192.168.1.0/24").ToList();

        Assert.Equal(254, hosts.Count);
        Assert.Equal("192.168.1.1", hosts[0]);
        Assert.Equal("192.168.1.254", hosts[^1]);
        Assert.DoesNotContain("192.168.1.0", hosts);
        Assert.DoesNotContain("192.168.1.255", hosts);
    }

    [Fact]
    public void Hosts_is_empty_for_a_slash32()
    {
        // Regression: count-2 underflowed here and produced 4 billion hosts.
        Assert.Empty(SubnetHelper.Hosts("10.0.0.5/32"));
    }

    [Fact]
    public void Hosts_returns_both_addresses_for_a_slash31()
    {
        Assert.Equal(
            new[] { "10.0.0.0", "10.0.0.1" },
            SubnetHelper.Hosts("10.0.0.0/31"));
    }

    [Fact]
    public void Hosts_caps_the_sweep_so_a_slash8_cannot_freeze_the_app()
    {
        Assert.Equal(SubnetHelper.MaxHosts, SubnetHelper.Hosts("10.0.0.0/8").Count());
    }

    [Fact]
    public void Hosts_handles_a_slash0_prefix()
    {
        Assert.Equal(SubnetHelper.MaxHosts, SubnetHelper.Hosts("0.0.0.0/0").Count());
    }

    [Fact]
    public void Hosts_masks_the_host_bits_of_a_non_canonical_cidr()
    {
        // Regression: callers pass the adapter's own address ("192.168.101.15/24").
        // Without masking, the network became .15, so the sweep started at .16 and
        // the gateway at .1 was never seen.
        var hosts = SubnetHelper.Hosts("192.168.101.15/24").ToList();

        Assert.Equal(254, hosts.Count);
        Assert.Equal("192.168.101.1", hosts[0]);
        Assert.Equal("192.168.101.254", hosts[^1]);
        Assert.DoesNotContain("192.168.102.1", hosts);
    }

    [Fact]
    public void IsHostIn_works_when_the_cidr_still_carries_the_host_address()
    {
        Assert.True(SubnetHelper.IsHostIn("192.168.101.15/24", "192.168.101.1"));
        Assert.True(SubnetHelper.IsHostIn("192.168.101.15/24", "192.168.101.15"));
        Assert.False(SubnetHelper.IsHostIn("192.168.101.15/24", "192.168.102.1"));
    }

    [Theory]
    [InlineData("192.168.1.0/24", "192.168.1.255")]
    [InlineData("10.0.0.0/30", "10.0.0.3")]
    public void BroadcastAddress_is_the_last_address(string cidr, string expected)
    {
        Assert.Equal(expected, SubnetHelper.BroadcastAddress(cidr));
    }

    [Theory]
    [InlineData("192.168.1.0/24", "192.168.1.20", true)]
    [InlineData("192.168.1.0/24", "192.168.1.0", false)]   // network address
    [InlineData("192.168.1.0/24", "192.168.1.255", false)] // broadcast
    [InlineData("192.168.1.0/24", "192.168.2.20", false)]  // other subnet
    [InlineData("192.168.1.0/24", "not-an-ip", false)]
    public void IsHostIn_distinguishes_hosts_from_special_addresses(
        string cidr, string ip, bool expected)
    {
        Assert.Equal(expected, SubnetHelper.IsHostIn(cidr, ip));
    }

    [Theory]
    [InlineData("192.168.1.5", true)]
    [InlineData("224.0.0.251", false)]      // mDNS
    [InlineData("239.255.255.250", false)]  // SSDP
    [InlineData("255.255.255.255", false)]  // limited broadcast
    [InlineData("0.0.0.0", false)]
    [InlineData("fe80::1", false)]          // not IPv4
    public void IsListableHost_rejects_multicast_and_broadcast_entries(string ip, bool expected)
    {
        Assert.Equal(expected, SubnetHelper.IsListableHost(ip));
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("192.168.1.0")]
    [InlineData("192.168.1.0/33")]
    [InlineData("192.168.1.0/-1")]
    [InlineData("")]
    public void TryParse_rejects_malformed_cidr(string cidr)
    {
        Assert.False(SubnetHelper.TryParse(cidr, out _, out _, out _));
    }

    // ---------------------------------------------------------- name labels ----

    [Theory]
    [InlineData("DESKTOP-AB", "llmnr", "DESKTOP-AB [llmnr]")]
    [InlineData("DESKTOP-AB", "", "DESKTOP-AB")]
    public void NameLabel_shows_the_source_when_it_adds_information(
        string hostname, string source, string expected)
    {
        var device = new Device { Hostname = hostname, NameSource = source };
        Assert.Equal(expected, device.NameLabel);
    }

    [Fact]
    public void NameLabel_is_empty_when_there_is_no_hostname()
    {
        Assert.Equal(string.Empty, new Device().NameLabel);
    }

    // -------------------------------------------------------- device typing ----

    [Fact]
    public void GuessKind_calls_the_gateway_a_router()
    {
        var kind = DeviceEnricher.GuessKind(
            ip: "192.168.1.1",
            hostname: "anything",
            services: [],
            vendor: "",
            gatewayIp: "192.168.1.1");

        Assert.Equal("Router", kind);
    }

    [Fact]
    public void GuessKind_uses_an_advertised_print_service()
    {
        var kind = DeviceEnricher.GuessKind(
            ip: "192.168.1.50",
            hostname: "BRW1234",
            services: ["_ipp._tcp.local"],
            vendor: "",
            gatewayIp: "192.168.1.1");

        Assert.Equal("Printer", kind);
    }

    [Fact]
    public void GuessKind_uses_an_smb_service_for_a_windows_pc()
    {
        var kind = DeviceEnricher.GuessKind(
            ip: "192.168.1.20",
            hostname: "unknown",
            services: ["_smb._tcp.local"],
            vendor: "",
            gatewayIp: "192.168.1.1");

        Assert.Equal("Windows PC", kind);
    }

    [Fact]
    public void GuessKind_falls_back_to_the_vendor_for_network_gear()
    {
        var kind = DeviceEnricher.GuessKind(
            ip: "192.168.1.10",
            hostname: "",
            services: [],
            vendor: "TP-Link Technologies",
            gatewayIp: "192.168.1.1");

        Assert.Equal("Router / AP", kind);
    }

    [Theory]
    [InlineData("Android_AQ83WV1J", "Phone")]      // Android phones' mDNS names
    [InlineData("android-3fa9c1", "Phone")]
    [InlineData("moto-g04s", "Phone")]             // factory DHCP model names
    [InlineData("Redmi-A3", "Phone")]
    [InlineData("Pixel-8", "Phone")]
    [InlineData("Cleymer-s-A03", "Phone")]         // Galaxy A-series DHCP name
    [InlineData("AndroidTV", "Smart TV / display")]
    [InlineData("androidtv-living", "Smart TV / display")]
    public void GuessKind_distinguishes_android_phones_from_android_tvs(string hostname, string expected)
    {
        var kind = DeviceEnricher.GuessKind(
            ip: "192.168.1.42",
            hostname: hostname,
            services: [],
            vendor: "",
            gatewayIp: "192.168.1.1");

        Assert.Equal(expected, kind);
    }

    [Fact]
    public void GuessKind_treats_a_motorola_vendor_client_as_a_phone()
    {
        // Measured live: a Moto phone with an opaque hostname ("40DCOL") can
        // only be typed from its OUI - Motorola Mobility is the phone division.
        var kind = DeviceEnricher.GuessKind(
            ip: "192.168.1.19",
            hostname: "40DCOL",
            services: ["upnp"],
            vendor: "Motorola Mobility LLC, a Lenovo Company",
            gatewayIp: "192.168.1.1");

        Assert.Equal("Phone", kind);
    }

    [Fact]
    public void GuessKind_returns_empty_when_there_is_no_evidence()
    {
        // The UI must be able to say "Unknown" rather than invent a type.
        var kind = DeviceEnricher.GuessKind(
            ip: "192.168.1.77",
            hostname: "x7",
            services: [],
            vendor: "Some Random Corp",
            gatewayIp: "192.168.1.1");

        Assert.Equal(string.Empty, kind);
    }

    // ----------------------------------------------------------- enrichment ----

    [Fact]
    public void Apply_sets_the_hostname_its_source_and_unions_services()
    {
        var device = new Device { Ip = "192.168.1.9" };

        DeviceEnricher.Apply(
            device,
            new NameResult("LivingRoomTV", "ssdp"),
            [new ServiceInfo("_googlecast._tcp.local", "_googlecast._tcp.local")],
            vendor: "Samsung",
            gatewayIp: "192.168.1.1");

        Assert.Equal("LivingRoomTV", device.Hostname);
        Assert.Equal("ssdp", device.NameSource);
        Assert.Equal("Samsung", device.Vendor);
        Assert.Contains("_googlecast._tcp.local", device.Services);
        Assert.Equal("Smart TV / display", device.Kind);
    }

    [Fact]
    public void Apply_does_not_overwrite_a_kind_that_is_already_set()
    {
        var device = new Device { Ip = "192.168.1.9", Kind = "This PC" };

        DeviceEnricher.Apply(device, null, null, vendor: "", gatewayIp: "192.168.1.1");

        Assert.Equal("This PC", device.Kind);
    }

    [Fact]
    public void Apply_leaves_the_device_usable_when_nothing_is_known()
    {
        var device = new Device { Ip = "192.168.1.9" };

        DeviceEnricher.Apply(device, null, null, vendor: "", gatewayIp: "192.168.1.1");

        Assert.Equal("192.168.1.9", device.Ip);
        Assert.Equal(string.Empty, device.Hostname);
        Assert.Empty(device.Services);
    }

    // ------------------------------------------------------------- OUI keys ----

    [Theory]
    [InlineData("0c:79:55:f1:d3:22", "0C7955")]
    [InlineData("0C-79-55-F1-D3-22", "0C7955")]
    [InlineData("0c7955f1d322", "0C7955")]
    public void PrefixOf_normalizes_separators_and_case(string mac, string expected)
    {
        Assert.Equal(expected, OuiLookup.PrefixOf(mac));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("zz:zz:zz")]
    [InlineData("0c:79")]
    public void PrefixOf_rejects_input_that_cannot_be_a_prefix(string mac)
    {
        Assert.Equal(string.Empty, OuiLookup.PrefixOf(mac));
    }

    // ------------------------------------------- embedded IEEE database ----

    [Fact]
    public async Task Oui_database_is_embedded_and_substantial()
    {
        var count = await new OuiLookup().EntryCountAsync();

        // A missing or corrupt resource would silently make every vendor miss.
        Assert.True(count >= 30000, $"only {count} OUI entries loaded");
    }

    [Theory]
    [InlineData("b8:a2:5d:11:22:33", "Motorola Mobility LLC, a Lenovo Company")]
    [InlineData("24:C6:13:00:00:01", "Samsung Electronics Co.,Ltd")]
    [InlineData("80:f7:a6:aa:bb:cc", "Shenzhen C-Data Technology Co., Ltd.")]
    [InlineData("0c-79-55-aa-bb-cc", "Hui Zhou Gaoshengda Technology Co.,LTD")]
    public async Task Prefetch_resolves_real_manufacturers_offline(string mac, string expected)
    {
        var vendors = await new OuiLookup().PrefetchAsync([mac]);

        Assert.True(
            vendors.TryGetValue(OuiLookup.PrefixOf(mac), out var vendor),
            $"no vendor for {mac}");
        Assert.Equal(expected, vendor);
    }

    [Fact]
    public async Task Prefetch_omits_prefixes_that_are_not_in_the_registry()
    {
        var vendors = await new OuiLookup().PrefetchAsync(["de:ca:fb:00:00:01"]);

        Assert.Empty(vendors);
    }

    [Fact]
    public async Task Prefetch_tolerates_junk_input_and_a_cancelled_token()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        var vendors = await new OuiLookup().PrefetchAsync(
            ["", "  ", "zz:zz:zz", "0c:79", null!], cancelled.Token);

        Assert.Empty(vendors);
    }

    [Theory]
    [InlineData("ASUSTek Computer Inc", "Router / AP")]
    [InlineData("Mikrotikls", "Router / AP")] // IEEE's spelling has no hyphen
    [InlineData("Samsung Electronics Co.,Ltd", "Smart TV / display")]
    [InlineData("LG Electronics", "Smart TV / display")]
    public void GuessKind_recognizes_ieee_org_names(string vendor, string expected)
    {
        var kind = DeviceEnricher.GuessKind(
            ip: "192.168.1.30",
            hostname: "",
            services: [],
            vendor: vendor,
            gatewayIp: "192.168.1.1");

        Assert.Equal(expected, kind);
    }

    // --------------------------------------------------------------- mDNS ------

    [Fact]
    public void Mdns_query_encodes_the_label_sequence_and_terminator()
    {
        var query = DnsPacket.BuildQuery(0x00, "_googlecast._tcp.local", qtype: 12);

        // 12-byte header + length-prefixed labels ("_googlecast", "_tcp", "local")
        // + root terminator + type/class.
        Assert.Equal(40, query.Length);
        Assert.Equal(11, query[12]);           // length of "_googlecast"
        Assert.Equal("_", ((char)query[13]).ToString());
        Assert.Equal(0, query[^5]);            // root label terminator
        Assert.Equal(0x00, query[^4]);         // type = PTR
        Assert.Equal(0x0C, query[^3]);
        Assert.Equal(0x00, query[^2]);         // class = IN
        Assert.Equal(0x01, query[^1]);
    }

    [Fact]
    public void Priority_lists_strongest_source_first()
    {
        Assert.Equal(new[] { "ssdp", "llmnr", "netbios", "mdns", "ptr" }, NameResolver.Priority);
    }

    [Theory]
    [InlineData("192.168.1.5", true)]
    [InlineData("DESKTOP-ABCD", false)]
    [InlineData("", true)]
    public void IsPrivateOrLocalHost_flags_addresses_and_blank_names(string name, bool expected)
    {
        Assert.Equal(expected, NameResolver.IsPrivateOrLocalHost(name));
    }

    [Theory]
    [InlineData("V2436.bbrouter", "V2436")]         // measured live: the TV's DHCP name
    [InlineData("RTKGW.bbrouter", "RTKGW")]
    [InlineData("living-room.lan", "living-room")]
    [InlineData("printer.local", "printer")]
    [InlineData("android-3fa9c1", "android-3fa9c1")] // no suffix: untouched
    [InlineData("host.example.com", "host.example.com")] // real domain: kept
    [InlineData(".leadingdot", ".leadingdot")]
    public void StripRouterDomain_removes_only_router_suffixes(string input, string expected)
    {
        Assert.Equal(expected, NameResolver.StripRouterDomain(input));
    }

    // ---------------------------------------------------- live integration ----

    [Fact]
    public async Task Sweep_finds_the_loopback_host()
    {
        // Hermetic: 127.0.0.0/8 is loopback on Windows, so the host always answers
        // and the test needs no real network.
        var devices = await new PingSweep().SweepAsync("127.0.0.1/31");

        Assert.Contains(devices, d => d.Ip == "127.0.0.1");
        Assert.All(devices, d => Assert.Equal("ping", d.Source));
    }

    [Fact]
    public void ArpCache_returns_only_well_formed_addresses()
    {
        var table = ArpCache.Read();

        foreach (var (ip, mac) in table)
        {
            Assert.True(System.Net.IPAddress.TryParse(ip, out _), $"bad ip '{ip}'");
            Assert.Matches(@"^[0-9a-f]{2}(:[0-9a-f]{2}){5}$", mac);
        }
    }

    [Fact]
    public void Arp_merge_never_introduces_multicast_or_foreign_subnets()
    {
        var primary = NetMonitor.Core.Net.AdapterInspector.GetPrimary();
        if (primary is null || string.IsNullOrEmpty(primary.Cidr))
        {
            return; // No IPv4 route: nothing to merge.
        }

        var devices = new Dictionary<string, Device>(StringComparer.OrdinalIgnoreCase);
        PingSweep.MergeArpCache(devices, primary.Cidr);

        // Regression: without this filter the Windows neighbour table contributed
        // 224.0.0.251 (mDNS) and 239.255.255.250 (SSDP) as if they were devices.
        foreach (var ip in devices.Keys)
        {
            Assert.True(SubnetHelper.IsListableHost(ip), $"'{ip}' is not listable");
            Assert.True(SubnetHelper.IsHostIn(primary.Cidr, ip), $"'{ip}' is outside {primary.Cidr}");
        }
    }

    [Fact]
    public async Task Sweep_never_returns_the_local_host_as_a_device()
    {
        var primary = NetMonitor.Core.Net.AdapterInspector.GetPrimary();
        if (primary is null || string.IsNullOrEmpty(primary.Ipv4))
        {
            return; // No IPv4 route: nothing to exclude.
        }

        var devices = await new PingSweep().SweepAsync(
            primary.Cidr, new[] { primary.Ipv4 });

        Assert.DoesNotContain(devices, d => d.Ip == primary.Ipv4);
    }
}

/// <summary>"Private MAC" note for devices whose empty vendor is explained by a randomized MAC.</summary>
public class PrivateMacLabelTests
{
    [Theory]
    [InlineData("8a:9c:32:92:47:a2", true)]   // locally administered (randomized)
    [InlineData("36:39:b7:f0:c5:4d", true)]
    [InlineData("02-11-22-33-44-55", true)]
    [InlineData("021122334455", true)]
    [InlineData("80:f7:a6:23:e1:a8", false)]  // globally assigned (vendor OUI)
    [InlineData("d8:93:d4:57:e7:ec", false)]
    [InlineData("", false)]
    [InlineData("not-a-mac", false)]
    public void IsLocallyAdministered_reads_bit_1_of_the_first_octet(string mac, bool expected)
    {
        Assert.Equal(expected, MacAddress.IsLocallyAdministered(mac));
    }

    [Fact]
    public void Device_with_private_mac_says_so_instead_of_a_vendor()
    {
        // A stale vendor kept from an earlier MAC at this IP must not override the note.
        var device = new Device { Ip = "192.168.1.50", Mac = "8a:9c:32:92:47:a2", Vendor = "ACME" };
        Assert.Equal("Private MAC", device.VendorLabel);

        // A globally assigned MAC missing from the registry stays unknown...
        device.Mac = "80:f7:a6:23:e1:a8";
        device.Vendor = string.Empty;
        Assert.Equal("—", device.VendorLabel);

        // ...and a real registry hit still shows the manufacturer.
        device.Vendor = "ACME";
        Assert.Equal("ACME", device.VendorLabel);
    }

    [Fact]
    public void Changing_the_mac_refreshes_the_vendor_label()
    {
        var device = new Device { Mac = "80:f7:a6:23:e1:a8" };
        var raised = new List<string?>();
        device.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        device.Mac = "8a:9c:32:92:47:a2";

        Assert.Contains(nameof(Device.VendorLabel), raised);
        Assert.Equal("Private MAC", device.VendorLabel);
    }
}
