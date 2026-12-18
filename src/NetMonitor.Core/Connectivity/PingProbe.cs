using System.Net.NetworkInformation;
using NetMonitor.Core.Demo;

namespace NetMonitor.Core.Connectivity;

/// <summary>Latency, jitter and packet-loss summary for one probe target.</summary>
public sealed record PingStats(
    string Host,
    int Sent,
    int Received,
    double AvgMs,
    double MinMs,
    double MaxMs,
    double JitterMs,
    double LossPercent)
{
    public bool AnyReceived => Received > 0;

    public string Summary
        => AnyReceived
            ? $"{AvgMs:0.0} ms avg, {JitterMs:0.0} ms jitter, {LossPercent:0.#}% loss"
            : "no reply";

    public static PingStats Empty(string host) => new(host, 0, 0, 0, 0, 0, 0, 100);
}

/// <summary>
/// Round-trip probes used for the Dashboard's ping/jitter/loss readout.
/// Jitter is the mean absolute difference between consecutive round trips.
/// </summary>
public static class PingProbe
{
    private static readonly byte[] Payload = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();

    public static async Task<PingStats> RunAsync(
        string host,
        int count = 5,
        int timeoutMs = 1000,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return PingStats.Empty(host ?? string.Empty);
        }

        if (DemoMode.Enabled)
        {
            // Demo mode: canned latency, no packets are sent.
            return DemoData.Ping(host, count);
        }

        var rtts = new List<double>(count);
        var sent = 0;

        using var ping = new Ping();
        for (var i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            sent++;

            try
            {
                var reply = await ping
                    .SendPingAsync(host, timeoutMs, Payload, new PingOptions())
                    .ConfigureAwait(false);

                if (reply.Status == IPStatus.Success)
                {
                    rtts.Add(reply.RoundtripTime);
                }
            }
            catch (PingException)
            {
                // Counted as a loss below.
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (i < count - 1)
            {
                try
                {
                    await Task.Delay(200, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        if (rtts.Count == 0)
        {
            return new PingStats(host, sent, 0, 0, 0, 0, 0, sent > 0 ? 100 : 0);
        }

        var avg = rtts.Average();
        var jitter = 0d;
        for (var i = 1; i < rtts.Count; i++)
        {
            jitter += Math.Abs(rtts[i] - rtts[i - 1]);
        }

        jitter = rtts.Count > 1 ? jitter / (rtts.Count - 1) : 0;

        return new PingStats(
            Host: host,
            Sent: sent,
            Received: rtts.Count,
            AvgMs: avg,
            MinMs: rtts.Min(),
            MaxMs: rtts.Max(),
            JitterMs: jitter,
            LossPercent: (sent - rtts.Count) * 100d / sent);
    }
}
