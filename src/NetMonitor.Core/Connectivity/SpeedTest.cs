using System.Diagnostics;
using System.Net;
using NetMonitor.Core.Demo;

namespace NetMonitor.Core.Connectivity;

/// <summary>Live speed-test progress: phase, instantaneous Mbps and bytes so far.</summary>
public readonly record struct SpeedProgress(string Phase, double Mbps, long BytesDone);

/// <summary>Finished speed-test measurements. Zero means that phase failed.</summary>
public sealed record SpeedTestResult(
    double DownMbps, double UpMbps, double PingMs, double JitterMs, double LossPercent)
{
    public bool DownloadOk => DownMbps > 0;
    public bool UploadOk => UpMbps > 0;
}

/// <summary>
/// One-click speed test against Cloudflare's public endpoints
/// (speed.cloudflare.com/__down and /__up) plus an ICMP latency probe.
/// Every phase is independently fault-tolerant and time-capped, so this never
/// hangs longer than roughly one minute even on a dead connection.
/// </summary>
public static class SpeedTestService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>Runs ping, then download, then upload unless cancelled.</summary>
    public static async Task<SpeedTestResult> RunAsync(
        int downloadMb = 25,
        string pingTarget = "1.1.1.1",
        IProgress<SpeedProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (DemoMode.Enabled)
        {
            // Demo mode: a short fake run with progress, no bytes transferred.
            return await DemoData.SimulateSpeedAsync(progress, ct).ConfigureAwait(false);
        }

        var ping = await PingProbe.RunAsync(pingTarget, count: 4, timeoutMs: 1000, ct)
            .ConfigureAwait(false);

        var down = await MeasureDownloadAsync(downloadMb, progress, ct).ConfigureAwait(false);
        var up = await MeasureUploadAsync(downloadMb, progress, ct).ConfigureAwait(false);

        return new SpeedTestResult(
            DownMbps: down,
            UpMbps: up,
            PingMs: ping.AvgMs,
            JitterMs: ping.JitterMs,
            LossPercent: ping.LossPercent);
    }

    /// <summary>Downloads a fixed payload and reports the achieved throughput.</summary>
    public static async Task<double> MeasureDownloadAsync(
        int downloadMb = 25,
        IProgress<SpeedProgress>? progress = null,
        CancellationToken ct = default)
    {
        var bytes = Math.Clamp(downloadMb, 1, 100) * 1_000_000L;
        var url = $"https://speed.cloudflare.com/__down?bytes={bytes}";

        try
        {
            using var response = await Http
                .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var buffer = new byte[64 * 1024];
            long total = 0;
            var sw = Stopwatch.StartNew();

            int read;
            while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                total += read;
                ReportThrottled(progress, "download", total, sw);
            }

            sw.Stop();
            progress?.Report(new SpeedProgress("download", ToMbps(total, sw.Elapsed), total));
            return ToMbps(total, sw.Elapsed);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>Uploads a generated payload of similar size and reports throughput.</summary>
    public static async Task<double> MeasureUploadAsync(
        int uploadMb = 25,
        IProgress<SpeedProgress>? progress = null,
        CancellationToken ct = default)
    {
        var bytes = Math.Clamp(uploadMb, 1, 100) * 1_000_000L;

        try
        {
            var content = new CountingContent(bytes, progress, phase: "upload");
            using var response = await Http
                .PostAsync("https://speed.cloudflare.com/__up", content, ct)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var elapsed = content.Elapsed;
            return elapsed > TimeSpan.Zero ? ToMbps(bytes, elapsed) : 0;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>Bytes + elapsed -&gt; megabits per second. Pure, for testing.</summary>
    public static double ToMbps(long bytes, TimeSpan elapsed)
        => bytes <= 0 || elapsed <= TimeSpan.Zero
            ? 0
            : bytes * 8d / elapsed.TotalSeconds / 1_000_000d;

    private static long _lastReportTicks;

    private static void ReportThrottled(
        IProgress<SpeedProgress>? progress, string phase, long total, Stopwatch sw)
    {
        if (progress is null)
        {
            return;
        }

        var now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastReportTicks) < 200)
        {
            return;
        }

        Interlocked.Exchange(ref _lastReportTicks, now);
        progress.Report(new SpeedProgress(phase, ToMbps(total, sw.Elapsed), total));
    }

    /// <summary>Streams generated bytes while counting them, so upload progress is real.</summary>
    private sealed class CountingContent(
        long totalBytes, IProgress<SpeedProgress>? progress, string phase) : HttpContent
    {
        private readonly Stopwatch _watch = Stopwatch.StartNew();
        private long _sent;

        public TimeSpan Elapsed => _watch.Elapsed;

        protected override bool TryComputeLength(out long length)
        {
            length = totalBytes;
            return true;
        }

        protected override async Task SerializeToStreamAsync(
            Stream stream, TransportContext? context)
        {
            var buffer = new byte[64 * 1024];
            var filler = Random.Shared.Next(1, 250);
            buffer.AsSpan().Fill((byte)filler);

            while (_sent < totalBytes)
            {
                var chunk = (int)Math.Min(buffer.Length, totalBytes - _sent);
                await stream.WriteAsync(buffer.AsMemory(0, chunk)).ConfigureAwait(false);
                _sent += chunk;
                ReportThrottled(progress, phase, _sent, _watch);
            }

            _watch.Stop();
        }

        protected override void Dispose(bool disposing)
        {
            _watch.Stop();
            base.Dispose(disposing);
        }
    }
}
