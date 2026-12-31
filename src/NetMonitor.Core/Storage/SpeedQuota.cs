using System.Globalization;

namespace NetMonitor.Core.Storage;

/// <summary>
/// Client-side guard rails for the speed test: a daily cap on runs that
/// actually measured something, plus a short cooldown after every run. The
/// public backends rate-limit per IP, and clicking Run over and over is exactly
/// how a client earns a 429 - so these rules protect the user's address as much
/// as the servers. The rules are pure functions; the counters themselves live in
/// <see cref="AppSettings"/> and are reset at local midnight.
/// </summary>
public static class SpeedQuota
{
    /// <summary>Default number of measured runs per calendar day.</summary>
    public const int DefaultDailyLimit = 10;

    /// <summary>Minimum gap between two runs, whatever their outcome.</summary>
    public static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(30);

    /// <summary>Why a run may or may not start right now.</summary>
    public enum Decision
    {
        Allowed,
        Cooldown,
        LimitReached,
    }

    /// <summary>Local calendar day as "yyyy-MM-dd"; the counter resets on change.</summary>
    public static string DayOf(DateTimeOffset now)
        => now.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// Whether a run may start. <paramref name="waitSeconds"/> is how long to
    /// wait when the answer is <see cref="Decision.Cooldown"/>.
    /// </summary>
    public static Decision Check(
        string day,
        int used,
        long lastRunEpoch,
        int limit,
        DateTimeOffset now,
        out int waitSeconds)
    {
        waitSeconds = 0;

        var cap = Math.Max(1, limit);
        var usedToday = day == DayOf(now) ? Math.Max(0, used) : 0;
        if (usedToday >= cap)
        {
            return Decision.LimitReached;
        }

        if (lastRunEpoch > 0)
        {
            var wait = Cooldown - (now - DateTimeOffset.FromUnixTimeSeconds(lastRunEpoch));
            if (wait > TimeSpan.Zero)
            {
                waitSeconds = (int)Math.Ceiling(wait.TotalSeconds);
                return Decision.Cooldown;
            }
        }

        return Decision.Allowed;
    }

    /// <summary>
    /// Rolls the day over when needed and returns the counters a run should
    /// start from. Whether the run consumes quota is the caller's decision.
    /// </summary>
    public static (string Day, int Used) Roll(string day, int used, DateTimeOffset now)
    {
        var today = DayOf(now);
        return day == today ? (today, Math.Max(0, used)) : (today, 0);
    }
}
