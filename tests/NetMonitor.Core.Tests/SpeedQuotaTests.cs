using NetMonitor.Core.Connectivity;
using NetMonitor.Core.Demo;
using NetMonitor.Core.Storage;

namespace NetMonitor.Core.Tests;

/// <summary>
/// Guard rails around the speed test: the daily cap and cooldown rules, the
/// settings fields that carry their counters, and the status flags that decide
/// whether a phase counts as measured.
/// </summary>
public class SpeedQuotaTests
{
    private static DateTimeOffset Now => DateTimeOffset.Now;

    private static string Today => SpeedQuota.DayOf(Now);

    // ------------------------------------------------------------- cooldown ---

    [Fact]
    public void First_run_is_allowed()
        => Assert.Equal(
            SpeedQuota.Decision.Allowed,
            SpeedQuota.Check(Today, 0, lastRunEpoch: 0, 10, Now, out _));

    [Fact]
    public void Cooldown_blocks_shortly_after_a_run_then_allows()
    {
        var now = Now;
        var day = SpeedQuota.DayOf(now);
        var recent = now.AddSeconds(-10).ToUnixTimeSeconds();

        var decision = SpeedQuota.Check(day, 0, recent, 10, now, out var waitSeconds);

        Assert.Equal(SpeedQuota.Decision.Cooldown, decision);
        Assert.InRange(waitSeconds, 1, (int)SpeedQuota.Cooldown.TotalSeconds);

        // The same run, evaluated once the cooldown has elapsed: allowed again.
        var ranAt = now.AddSeconds(-(SpeedQuota.Cooldown.TotalSeconds + 1));
        Assert.Equal(
            SpeedQuota.Decision.Allowed,
            SpeedQuota.Check(day, 0, ranAt.ToUnixTimeSeconds(), 10, now, out _));
    }

    [Fact]
    public void Cooldown_applies_even_when_nothing_was_measured()
    {
        var now = Now;
        var day = SpeedQuota.DayOf(now);

        // A failed run still talked to the servers, so it must still cool down.
        Assert.Equal(
            SpeedQuota.Decision.Cooldown,
            SpeedQuota.Check(day, 0, now.ToUnixTimeSeconds(), 10, now, out _));
    }

    // ----------------------------------------------------------------- cap ---

    [Fact]
    public void Limit_reached_blocks_and_one_less_allows()
    {
        var now = Now;
        var day = SpeedQuota.DayOf(now);

        Assert.Equal(
            SpeedQuota.Decision.LimitReached,
            SpeedQuota.Check(day, 10, 0, 10, now, out _));
        Assert.Equal(
            SpeedQuota.Decision.Allowed,
            SpeedQuota.Check(day, 9, 0, 10, now, out _));
    }

    [Fact]
    public void Limit_below_one_is_treated_as_one()
    {
        var now = Now;
        var day = SpeedQuota.DayOf(now);

        Assert.Equal(SpeedQuota.Decision.Allowed, SpeedQuota.Check(day, 0, 0, 0, now, out _));
        Assert.Equal(SpeedQuota.Decision.LimitReached, SpeedQuota.Check(day, 1, 0, 0, now, out _));
    }

    [Fact]
    public void A_new_local_day_resets_the_counter()
    {
        var now = Now;
        var yesterday = SpeedQuota.DayOf(now.AddDays(-1));

        // A counter stamped with yesterday is stale: it must not block today.
        Assert.Equal(
            SpeedQuota.Decision.Allowed,
            SpeedQuota.Check(yesterday, 10, 0, 10, now, out _));

        // The same counters, stamped with today: the cap applies until midnight.
        Assert.Equal(
            SpeedQuota.Decision.LimitReached,
            SpeedQuota.Check(Today, 10, 0, 10, now, out _));
    }

    // ---------------------------------------------------------------- roll ---

    [Fact]
    public void Roll_keeps_the_same_day_and_resets_a_stale_one()
    {
        var now = Now;
        var today = SpeedQuota.DayOf(now);

        var (sameDay, sameUsed) = SpeedQuota.Roll(today, 4, now);
        Assert.Equal(today, sameDay);
        Assert.Equal(4, sameUsed);

        var (newDay, newUsed) = SpeedQuota.Roll(SpeedQuota.DayOf(now.AddDays(-1)), 4, now);
        Assert.Equal(today, newDay);
        Assert.Equal(0, newUsed);
    }

    [Fact]
    public void DayOf_is_a_local_calendar_date()
        => Assert.Matches(@"^\d{4}-\d{2}-\d{2}$", SpeedQuota.DayOf(Now));

    // ------------------------------------------------------------- settings ---

    [Fact]
    public void Quota_counters_survive_a_settings_round_trip()
    {
        var dir = Path.Combine(Path.GetTempPath(), "lm-quota-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        try
        {
            var path = Path.Combine(dir, "settings.json");
            var settings = new AppSettings
            {
                SpeedTestDailyLimit = 20,
                SpeedQuotaDate = "2026-12-31",
                SpeedQuotaUsed = 3,
                SpeedLastRunEpoch = 1_798_754_660,
            };
            settings.Save(path);

            var loaded = AppSettings.Load(path);
            Assert.Equal(20, loaded.SpeedTestDailyLimit);
            Assert.Equal("2026-12-31", loaded.SpeedQuotaDate);
            Assert.Equal(3, loaded.SpeedQuotaUsed);
            Assert.Equal(1_798_754_660, loaded.SpeedLastRunEpoch);
            Assert.Equal(SpeedQuota.DefaultDailyLimit, new AppSettings().SpeedTestDailyLimit);
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
                // Temp cleanup is best-effort.
            }
        }
    }

    // -------------------------------------------------------------- results ---

    [Fact]
    public void A_failed_phase_is_never_ok_even_when_a_status_is_default()
    {
        var result = new SpeedTestResult(0, 0, 12, 1, 0)
        {
            DownloadStatus = SpeedPhaseStatus.RateLimited,
            UploadStatus = SpeedPhaseStatus.Timeout,
        };

        Assert.False(result.DownloadOk);
        Assert.False(result.UploadOk);
        Assert.False(result.AnyOk);
    }

    [Fact]
    public void One_measured_phase_makes_the_run_worth_storing()
    {
        var result = new SpeedTestResult(42, 0, 12, 1, 0)
        {
            DownloadStatus = SpeedPhaseStatus.Ok,
            DownProvider = SpeedProvider.Cloudflare,
            UploadStatus = SpeedPhaseStatus.Network,
            UploadHttpCode = 0,
        };

        Assert.True(result.DownloadOk);
        Assert.False(result.UploadOk);
        Assert.True(result.AnyOk);
        Assert.Equal(SpeedProvider.Cloudflare, result.DownProvider);
        Assert.Equal(SpeedProvider.None, result.UpProvider);
    }

    [Fact]
    public void Demo_result_reports_a_provider_and_counts_as_measured()
    {
        Assert.True(DemoData.SpeedResult.AnyOk);
        Assert.Equal(SpeedProvider.Cloudflare, DemoData.SpeedResult.DownProvider);
        Assert.Equal(SpeedProvider.Cloudflare, DemoData.SpeedResult.UpProvider);
    }
}
