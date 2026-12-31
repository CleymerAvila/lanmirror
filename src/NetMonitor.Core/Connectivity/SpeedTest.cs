using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using NetMonitor.Core.Demo;

namespace NetMonitor.Core.Connectivity;

/// <summary>Live speed-test progress: phase, instantaneous Mbps and bytes so far.</summary>
public readonly record struct SpeedProgress(string Phase, double Mbps, long BytesDone);

/// <summary>
/// How one phase ended. Only <see cref="Ok"/> means a real measurement exists;
/// everything else is a diagnosable failure the UI can translate.
/// </summary>
public enum SpeedPhaseStatus
{
    Ok,
    Timeout,     // no answer inside the deadline
    Blocked,     // 401 / 403
    RateLimited, // 429
    Payload,     // 400 / 413 - the server refused the size
    ServerError, // 5xx
    Network,     // no route, DNS or TLS failure
    Unknown,
}

/// <summary>Public backend that served a phase.</summary>
public enum SpeedProvider
{
    None,
    Cloudflare,
    Mlab,
}

/// <summary>Finished speed-test measurements. Zero Mbps means that phase produced nothing.</summary>
public sealed record SpeedTestResult(
    double DownMbps, double UpMbps, double PingMs, double JitterMs, double LossPercent)
{
    public SpeedPhaseStatus DownloadStatus { get; init; } = SpeedPhaseStatus.Ok;

    public SpeedPhaseStatus UploadStatus { get; init; } = SpeedPhaseStatus.Ok;

    public int DownloadHttpCode { get; init; }

    public int UploadHttpCode { get; init; }

    public SpeedProvider DownProvider { get; init; } = SpeedProvider.None;

    public SpeedProvider UpProvider { get; init; } = SpeedProvider.None;

    public bool DownloadOk => DownloadStatus == SpeedPhaseStatus.Ok && DownMbps > 0;

    public bool UploadOk => UploadStatus == SpeedPhaseStatus.Ok && UpMbps > 0;

    /// <summary>True when at least one phase produced a usable measurement.</summary>
    public bool AnyOk => DownloadOk || UploadOk;
}

/// <summary>Internal per-phase outcome: the number plus how it ended.</summary>
internal readonly record struct PhaseOutcome(
    double Mbps, SpeedPhaseStatus Status, int HttpCode, SpeedProvider Provider)
{
    public static PhaseOutcome Ok(double mbps, SpeedProvider provider)
        => new(mbps, SpeedPhaseStatus.Ok, 0, provider);

    public static PhaseOutcome Fail(SpeedPhaseStatus status, int httpCode, SpeedProvider provider)
        => new(0, status, httpCode, provider);
}

/// <summary>
/// One-click speed test: ICMP latency plus download and upload against public
/// backends. Cloudflare (speed.cloudflare.com/__down and /__up) goes first; when
/// it refuses, times out or rate-limits, the same phase retries on M-Lab's ndt7
/// servers so one blocked CDN does not mean a dead feature.
///
/// Payloads are adaptive: a 5 MB probe first, and the configured size only when
/// the link is demonstrably fast enough to finish it inside the deadline - a
/// fixed 25 MB on a slow uplink used to guarantee a timeout. Every request has
/// its own deadline, failures carry a status instead of a silent zero, and the
/// whole run never blocks longer than about a minute per phase.
/// </summary>
public static class SpeedTestService
{
    /// <summary>Honest, non-generic client identity (ndt7 asks for one too).</summary>
    private const string UserAgent = "LANMirror/1.0 (Windows; speed test)";

    private static readonly Uri CloudflareReferer = new("https://speed.cloudflare.com/");

    /// <summary>
    /// No client-wide timeout: each request carries its own deadline, so a slow
    /// link fails one phase instead of aborting the run.
    /// </summary>
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>Payload of the first, always-affordable measurement, in megabytes.</summary>
    private const int ProbeMb = 5;

    /// <summary>Below this, a follow-up request would only waste the user's data.</summary>
    private const double MinFastMbps = 20;

    /// <summary>Never spend more than this long on the follow-up request.</summary>
    private const double MaxFollowUpSeconds = 12;

    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(25);

    private static readonly TimeSpan FollowUpTimeout = TimeSpan.FromSeconds(30);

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

        // Upstream is capped at 25 MB: asking a home line for 100 MB of upload
        // is slow, expensive for the user, and unnecessary for an accurate number.
        var down = await MeasurePhaseAsync(
            isDownload: true, Math.Clamp(downloadMb, ProbeMb, 100), progress, ct).ConfigureAwait(false);
        var up = await MeasurePhaseAsync(
            isDownload: false, Math.Clamp(downloadMb, ProbeMb, 25), progress, ct).ConfigureAwait(false);

        return new SpeedTestResult(
            DownMbps: down.Mbps,
            UpMbps: up.Mbps,
            PingMs: ping.AvgMs,
            JitterMs: ping.JitterMs,
            LossPercent: ping.LossPercent)
        {
            DownloadStatus = down.Status,
            DownloadHttpCode = down.HttpCode,
            DownProvider = down.Provider,
            UploadStatus = up.Status,
            UploadHttpCode = up.HttpCode,
            UpProvider = up.Provider,
        };
    }

    /// <summary>
    /// Cloudflare first, M-Lab ndt7 as fallback. Reports the most informative
    /// outcome: an explicit refusal beats an unreachable second backend, and a
    /// working second backend beats a first one that failed.
    /// </summary>
    private static async Task<PhaseOutcome> MeasurePhaseAsync(
        bool isDownload,
        int targetMb,
        IProgress<SpeedProgress>? progress,
        CancellationToken ct)
    {
        var primary = isDownload
            ? await TryCloudflareDownloadAsync(targetMb, progress, ct).ConfigureAwait(false)
            : await TryCloudflareUploadAsync(targetMb, progress, ct).ConfigureAwait(false);

        // A cancelled run never reaches the second backend.
        if (primary.Status == SpeedPhaseStatus.Ok || ct.IsCancellationRequested)
        {
            return primary;
        }

        var fallback = isDownload
            ? await Ndt7Client.DownloadAsync(progress, ct).ConfigureAwait(false)
            : await Ndt7Client.UploadAsync(progress, ct).ConfigureAwait(false);

        return IsClearRefusal(primary.Status) ? primary
            : fallback.Status != SpeedPhaseStatus.Unknown ? fallback
            : primary;
    }

    private static bool IsClearRefusal(SpeedPhaseStatus status)
        => status is SpeedPhaseStatus.Blocked
            or SpeedPhaseStatus.RateLimited
            or SpeedPhaseStatus.Payload
            or SpeedPhaseStatus.ServerError;

    // ---------------------------------------------------------- Cloudflare ---

    private static async Task<PhaseOutcome> TryCloudflareDownloadAsync(
        int targetMb, IProgress<SpeedProgress>? progress, CancellationToken ct)
    {
        var probe = await CloudflareGetAsync(Math.Min(targetMb, ProbeMb), progress, ct)
            .ConfigureAwait(false);

        if (probe.Status != SpeedPhaseStatus.Ok || targetMb <= ProbeMb || probe.Mbps < MinFastMbps)
        {
            return probe;
        }

        var projected = (targetMb - ProbeMb) * 8d / probe.Mbps;
        if (projected > MaxFollowUpSeconds)
        {
            return probe; // slow link: the probe already is the measurement
        }

        var timeout = TimeSpan.FromSeconds(Math.Clamp(projected * 3, 10, FollowUpTimeout.TotalSeconds));
        var full = await CloudflareGetAsync(targetMb, progress, ct, timeout).ConfigureAwait(false);
        return full.Status == SpeedPhaseStatus.Ok ? full : probe;
    }

    private static async Task<PhaseOutcome> TryCloudflareUploadAsync(
        int targetMb, IProgress<SpeedProgress>? progress, CancellationToken ct)
    {
        var probe = await CloudflarePostAsync(Math.Min(targetMb, ProbeMb), progress, ct)
            .ConfigureAwait(false);

        if (probe.Status != SpeedPhaseStatus.Ok || targetMb <= ProbeMb || probe.Mbps < MinFastMbps)
        {
            return probe;
        }

        var projected = (targetMb - ProbeMb) * 8d / probe.Mbps;
        if (projected > MaxFollowUpSeconds)
        {
            return probe;
        }

        var timeout = TimeSpan.FromSeconds(Math.Clamp(projected * 3, 10, FollowUpTimeout.TotalSeconds));
        var full = await CloudflarePostAsync(targetMb, progress, ct, timeout).ConfigureAwait(false);
        return full.Status == SpeedPhaseStatus.Ok ? full : probe;
    }

    private static async Task<PhaseOutcome> CloudflareGetAsync(
        long mb,
        IProgress<SpeedProgress>? progress,
        CancellationToken ct,
        TimeSpan? timeout = null)
    {
        var url = $"https://speed.cloudflare.com/__down?bytes={mb * 1_000_000L}";
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout ?? ProbeTimeout);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            ApplyHeaders(request);

            using var response = await Http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return PhaseOutcome.Fail(
                    StatusFor(response.StatusCode), (int)response.StatusCode, SpeedProvider.Cloudflare);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
            var buffer = new byte[64 * 1024];
            long total = 0;
            var sw = Stopwatch.StartNew();

            int read;
            while ((read = await stream.ReadAsync(buffer, cts.Token).ConfigureAwait(false)) > 0)
            {
                total += read;
                ReportThrottled(progress, "download", total, sw);
            }

            sw.Stop();
            var mbps = ToMbps(total, sw.Elapsed);
            progress?.Report(new SpeedProgress("download", mbps, total));
            return PhaseOutcome.Ok(mbps, SpeedProvider.Cloudflare);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return PhaseOutcome.Fail(SpeedPhaseStatus.Timeout, 0, SpeedProvider.Cloudflare);
        }
        catch (HttpRequestException ex)
        {
            return FromHttpRequest(ex, SpeedProvider.Cloudflare);
        }
        catch (Exception)
        {
            // A reset mid-stream means the connection died, not that we mis-measured.
            return PhaseOutcome.Fail(SpeedPhaseStatus.Network, 0, SpeedProvider.Cloudflare);
        }
    }

    private static async Task<PhaseOutcome> CloudflarePostAsync(
        long mb,
        IProgress<SpeedProgress>? progress,
        CancellationToken ct,
        TimeSpan? timeout = null)
    {
        var bytes = mb * 1_000_000L;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout ?? ProbeTimeout);

        try
        {
            var content = new CountingContent(bytes, progress, phase: "upload");
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://speed.cloudflare.com/__up")
            {
                Content = content,
            };
            ApplyHeaders(request);

            // Cloudflare documents __up as a raw body; without a content type the
            // request looks malformed to stricter edges.
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

            using var response = await Http.SendAsync(request, cts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return PhaseOutcome.Fail(
                    StatusFor(response.StatusCode), (int)response.StatusCode, SpeedProvider.Cloudflare);
            }

            var elapsed = content.Elapsed;
            var mbps = elapsed > TimeSpan.Zero ? ToMbps(bytes, elapsed) : 0;
            return PhaseOutcome.Ok(mbps, SpeedProvider.Cloudflare);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return PhaseOutcome.Fail(SpeedPhaseStatus.Timeout, 0, SpeedProvider.Cloudflare);
        }
        catch (HttpRequestException ex)
        {
            return FromHttpRequest(ex, SpeedProvider.Cloudflare);
        }
        catch (Exception)
        {
            return PhaseOutcome.Fail(SpeedPhaseStatus.Network, 0, SpeedProvider.Cloudflare);
        }
    }

    private static void ApplyHeaders(HttpRequestMessage request)
    {
        // Identified, not disguised: the endpoints are third-party and the app
        // says what it is. The Referer matches the page the endpoints belong to.
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        request.Headers.Referrer = CloudflareReferer;
    }

    private static PhaseOutcome FromHttpRequest(HttpRequestException ex, SpeedProvider provider)
        => ex.StatusCode is { } code
            ? PhaseOutcome.Fail(StatusFor(code), (int)code, provider)
            : PhaseOutcome.Fail(SpeedPhaseStatus.Network, 0, provider);

    private static SpeedPhaseStatus StatusFor(HttpStatusCode code) => (int)code switch
    {
        401 or 403 => SpeedPhaseStatus.Blocked,
        429 => SpeedPhaseStatus.RateLimited,
        400 or 413 => SpeedPhaseStatus.Payload,
        >= 500 => SpeedPhaseStatus.ServerError,
        _ => SpeedPhaseStatus.Unknown,
    };

    // ------------------------------------------------------------- helpers ---

    /// <summary>Bytes + elapsed -&gt; megabits per second. Pure, for testing.</summary>
    public static double ToMbps(long bytes, TimeSpan elapsed)
        => bytes <= 0 || elapsed <= TimeSpan.Zero
            ? 0
            : bytes * 8d / elapsed.TotalSeconds / 1_000_000d;

    private static long _lastReportTicks;

    /// <summary>At most five progress reports per second, shared by both backends.</summary>
    internal static void ReportThrottled(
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
