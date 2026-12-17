using NetMonitor.Core.Connectivity;

namespace NetMonitor.Core.Tests;

public class RateMeterTests
{
    [Fact]
    public void First_update_only_establishes_a_baseline()
    {
        var meter = new RateMeter();

        var (down, up) = meter.Update(1_000_000, 500_000);

        Assert.Equal(0, down);
        Assert.Equal(0, up);
    }

    [Fact]
    public void Deltas_are_converted_to_bytes_per_second()
    {
        var meter = new RateMeter();
        var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        meter.Update(0, 0, t0);
        var (down, up) = meter.Update(2048, 1024, t0.AddSeconds(1));

        Assert.Equal(2048, down, precision: 3);
        Assert.Equal(1024, up, precision: 3);
    }

    [Fact]
    public void Smoothing_never_produces_a_negative_rate_after_a_counter_reset()
    {
        var meter = new RateMeter();
        var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        meter.Update(10_000_000, 10_000_000, t0);
        meter.Update(1_000_000, 1_000_000, t0.AddSeconds(1)); // counter went backwards

        Assert.True(meter.CurrentDownBps >= 0);
        Assert.True(meter.CurrentUpBps >= 0);
    }

    [Fact]
    public void History_is_bounded()
    {
        var meter = new RateMeter();
        var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        for (var i = 0; i <= 500; i++)
        {
            meter.Update(i * 1000L, i * 500L, t0.AddSeconds(i));
        }

        Assert.True(meter.History.Count <= 120, $"history grew to {meter.History.Count}");
        Assert.NotEmpty(meter.History);
    }

    [Fact]
    public void Identical_timestamps_do_not_divide_by_zero()
    {
        var meter = new RateMeter();
        var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        meter.Update(1000, 1000, t0);
        var (down, _) = meter.Update(2000, 2000, t0);

        Assert.Equal(0, down);
    }

    [Theory]
    [InlineData(0, "0 B/s")]
    [InlineData(512, "512 B/s")]
    [InlineData(2048, "2 KB/s")]
    [InlineData(5_242_880, "5 MB/s")]
    public void ByteFormatter_rates(double value, string expected)
    {
        Assert.Equal(expected, ByteFormatter.Rate(value));
    }
}
