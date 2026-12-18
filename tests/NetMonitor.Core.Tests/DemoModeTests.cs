using NetMonitor.Core.Connectivity;
using NetMonitor.Core.Demo;
using NetMonitor.Core.Discovery;
using NetMonitor.Core.Localization;
using NetMonitor.Core.Monitoring;
using NetMonitor.Core.Net;
using NetMonitor.Core.Sniffing;
using NetMonitor.Core.Storage;

namespace NetMonitor.Core.Tests;

/// <summary>
/// Demo mode (<c>LANMIRROR_DEMO=1</c>) exists so the Microsoft Store
/// screenshots can be taken without exposing any real network data. The tests
/// force it through the internal override and always restore the
/// environment-based default.
/// </summary>
public class DemoModeTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "netmon-demo-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        DemoMode.Override(null);
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    [Fact]
    public void Demo_mode_is_off_unless_the_environment_variable_says_otherwise()
    {
        // The gate runs without the variable; a developer who set it can still run the suite.
        if (Environment.GetEnvironmentVariable("LANMIRROR_DEMO") is null)
        {
            Assert.False(DemoMode.Enabled);
        }
    }

    [Fact]
    public void Demo_seed_fills_fictional_history_in_the_last_day()
    {
        using var store = new NetMonitorStore(Path.Combine(_dir, "demo.db"));
        DemoData.Seed(store);

        var devices = store.GetDevices();
        Assert.Equal(10, devices.Count);
        Assert.Contains(devices, d => d.Ip == "192.168.1.23" && d.VendorLabel == "Private MAC");
        Assert.Contains(devices, d => d.Kind == "This PC");

        var since = DateTimeOffset.UtcNow.AddHours(-24).ToUnixTimeSeconds() - 60;
        Assert.NotEmpty(store.GetEvents(since, limit: 500));
        Assert.True(store.GetTraffic(since).Count >= 100, "expected ~145 traffic samples");
        Assert.Equal(4, store.GetSpeedTests(since).Count);
        Assert.NotEmpty(store.GetActivityTotals(since));
    }

    [Fact]
    public async Task Demo_guards_serve_canned_instead_of_live_data()
    {
        DemoMode.Override(true);
        try
        {
            var primary = Assert.Single(AdapterInspector.GetAll());
            Assert.Equal(DemoData.SelfIp, primary.Ipv4);
            Assert.True(primary.IsPrimary);

            var publicIp = await PublicIp.GetAsync();
            Assert.Equal("203.0.113.42", publicIp!.Ip);

            var ping = await PingProbe.RunAsync(DemoData.GatewayIp, count: 3);
            Assert.True(ping.AnyReceived);
            Assert.True(ping.AvgMs < 10);

            var processes = ProcessConnections.GetTop(limit: 4);
            Assert.Equal(4, processes.Count);
            Assert.All(processes, p => Assert.True(p.ConnectionCount > 0));

            var found = await new DiscoveryService()
                .DiscoverAsync("192.168.1.42/24", [], DemoData.GatewayIp);
            Assert.Equal(10, found.Count);
            Assert.Contains(found, d => d.VendorLabel == "Private MAC");

            var speed = await SpeedTestService.RunAsync(downloadMb: 25);
            Assert.True(speed.DownloadOk);
            Assert.True(speed.UploadOk);

            using var sniffer = new PacketSniffer();
            Assert.True(sniffer.Start(DemoData.SelfIp, [DemoData.SelfIp], "192.168.1.42/24"));
            Assert.NotEmpty(sniffer.Snapshot());
            sniffer.Stop();
        }
        finally
        {
            DemoMode.Override(null);
        }
    }

    [Fact]
    public void Demo_counters_only_ever_grow()
    {
        var (rx1, tx1) = DemoData.NextCounters();
        var (rx2, tx2) = DemoData.NextCounters();
        Assert.True(rx2 > rx1);
        Assert.True(tx2 > tx1);

        var first = DemoData.NextSniffSnapshot();
        var second = DemoData.NextSniffSnapshot();
        Assert.NotEmpty(second);
        foreach (var (ip, counts) in second)
        {
            Assert.True(first.TryGetValue(ip, out var before));
            Assert.True(counts.Packets > before.Packets);
            Assert.True(counts.Bytes > before.Bytes);
        }
    }

    [Fact]
    public void Demo_device_kinds_all_have_a_spanish_translation()
    {
        CoreText.Init(true);
        try
        {
            foreach (var device in DemoData.NewDevices())
            {
                Assert.True(
                    CoreText.Contains(device.KindLabel),
                    $"demo kind '{device.KindLabel}' would not localize");
            }
        }
        finally
        {
            CoreText.Init(false);
        }
    }
}
