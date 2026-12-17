using NetMonitor.Core.Net;

namespace NetMonitor.Core.Tests;

public class AdapterInspectorTests
{
    [Fact]
    public void GetAll_returns_at_least_one_ipv4_adapter()
    {
        var adapters = AdapterInspector.GetAll();

        Assert.NotEmpty(adapters);
        Assert.All(adapters, a => Assert.False(string.IsNullOrWhiteSpace(a.Ipv4)));
    }

    [Fact]
    public void GetAll_marks_exactly_one_primary_when_a_default_route_exists()
    {
        var adapters = AdapterInspector.GetAll();
        var primaries = adapters.Where(a => a.IsPrimary).ToList();

        // A machine with no default route legitimately has none; with one, exactly one wins.
        Assert.True(primaries.Count <= 1, $"expected at most one primary, got {primaries.Count}");

        if (AdapterInspector.GetPrimaryIfIndex() is not null)
        {
            Assert.Single(primaries);
        }
    }

    [Fact]
    public void Primary_is_not_a_loopback_adapter()
    {
        var primary = AdapterInspector.GetPrimary();

        if (primary is not null)
        {
            Assert.False(primary.IsLoopback);
            Assert.False(string.IsNullOrEmpty(primary.Ipv4));
        }
    }

    [Theory]
    [InlineData("255.255.255.0", 24)]
    [InlineData("255.255.0.0", 16)]
    [InlineData("255.255.255.240", 28)]
    [InlineData("0.0.0.0", 0)]
    public void PrefixLength_is_computed_from_the_subnet_mask(string mask, int expected)
    {
        var adapter = new AdapterInfo(
            Name: "test",
            Description: "test",
            Id: "test",
            IfIndex: 1,
            Ipv4: "10.0.0.5",
            SubnetMask: mask,
            Gateway: "10.0.0.1",
            DnsServers: [],
            Mac: "00:11:22:33:44:55",
            LinkSpeedBps: 1_000_000_000,
            IsDhcpEnabled: true,
            IsUp: true,
            IsWireless: false,
            IsLoopback: false);

        Assert.Equal(expected, adapter.PrefixLength);
        Assert.Equal($"10.0.0.5/{expected}", adapter.Cidr);
    }

    [Fact]
    public void FormatMac_produces_colon_separated_lowercase()
    {
        var mac = System.Net.NetworkInformation.PhysicalAddress.Parse("AABBCCDDEEFF");
        Assert.Equal("aa:bb:cc:dd:ee:ff", AdapterInspector.FormatMac(mac));
    }

    [Theory]
    [InlineData(1_500_000, "1.5 Mbps")]
    [InlineData(144_400_000, "144.4 Mbps")]
    [InlineData(1_000_000_000, "1 Gbps")]
    [InlineData(0, "-")]
    public void LinkSpeedLabel_is_human_readable(long bps, string expected)
    {
        var adapter = new AdapterInfo(
            Name: "t",
            Description: "t",
            Id: "t",
            IfIndex: 1,
            Ipv4: "10.0.0.5",
            SubnetMask: "255.255.255.0",
            Gateway: "10.0.0.1",
            DnsServers: [],
            Mac: "00:11:22:33:44:55",
            LinkSpeedBps: bps,
            IsDhcpEnabled: true,
            IsUp: true,
            IsWireless: false,
            IsLoopback: false);

        Assert.Equal(expected, adapter.LinkSpeedLabel);
    }
}
