using System.Diagnostics;
using System.Net.WebSockets;
using System.Text.Json;

namespace NetMonitor.Core.Connectivity;

/// <summary>
/// Fallback speed test over M-Lab's ndt7 servers. The nearest server is
/// discovered per run from locate.measurementlab.net (no key, no account), and
/// the measurement itself is a plain WebSocket exchange of binary frames for a
/// fixed window - so a single CDN refusing us does not mean a dead feature.
/// Results are computed client-side from the bytes actually moved, exactly like
/// the Cloudflare path, and reported through the same progress channel.
/// </summary>
internal static class Ndt7Client
{
    private const string LocateUrl = "https://locate.measurementlab.net/v2/nearest/ndt/ndt7";
    private const string SubProtocol = "net.measurementlab.ndt.v7";
    private const string UserAgent = "LANMirror/1.0 (Windows; speed test)";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };

    /// <summary>How long each direction is measured for.</summary>
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(8);

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(12);

    public static Task<PhaseOutcome> DownloadAsync(
        IProgress<SpeedProgress>? progress, CancellationToken ct)
        => RunAsync(isDownload: true, progress, ct);

    public static Task<PhaseOutcome> UploadAsync(
        IProgress<SpeedProgress>? progress, CancellationToken ct)
        => RunAsync(isDownload: false, progress, ct);

    private static async Task<PhaseOutcome> RunAsync(
        bool isDownload, IProgress<SpeedProgress>? progress, CancellationToken ct)
    {
        var phase = isDownload ? "download" : "upload";
        var url = await LocateAsync(isDownload, ct).ConfigureAwait(false);
        if (url is null)
        {
            return PhaseOutcome.Fail(SpeedPhaseStatus.Network, 0, SpeedProvider.Mlab);
        }

        using var ws = new ClientWebSocket();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(ConnectTimeout + Window + TimeSpan.FromSeconds(10));

        try
        {
            await ConnectAsync(ws, url, cts.Token).ConfigureAwait(false);
            return isDownload
                ? await MeasureDownloadAsync(ws, progress, cts.Token).ConfigureAwait(false)
                : await MeasureUploadAsync(ws, progress, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return PhaseOutcome.Fail(SpeedPhaseStatus.Timeout, 0, SpeedProvider.Mlab);
        }
        catch (WebSocketException)
        {
            return PhaseOutcome.Fail(SpeedPhaseStatus.Network, 0, SpeedProvider.Mlab);
        }
        catch (HttpRequestException)
        {
            return PhaseOutcome.Fail(SpeedPhaseStatus.Network, 0, SpeedProvider.Mlab);
        }
        catch (Exception)
        {
            return PhaseOutcome.Fail(SpeedPhaseStatus.Unknown, 0, SpeedProvider.Mlab);
        }
    }

    private static async Task<PhaseOutcome> MeasureDownloadAsync(
        ClientWebSocket ws, IProgress<SpeedProgress>? progress, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        long total = 0;
        var sw = Stopwatch.StartNew();
        TimeSpan? first = null;

        while (sw.Elapsed < Window && ws.State == WebSocketState.Open)
        {
            var received = await ws
                .ReceiveAsync(new ArraySegment<byte>(buffer), ct)
                .ConfigureAwait(false);

            if (received.MessageType == WebSocketMessageType.Close)
            {
                break;
            }

            if (received.MessageType != WebSocketMessageType.Binary)
            {
                continue; // the server's own measurement messages
            }

            first ??= sw.Elapsed;
            total += received.Count;
            ReportThrottled(progress, "download", total, sw);
        }

        sw.Stop();

        // Throughput runs from the first byte received to the last one, so the
        // handshake and time-to-first-byte never flatter the result.
        var elapsed = first is { } start ? sw.Elapsed - start : TimeSpan.Zero;
        var mbps = ToMbps(total, elapsed);
        progress?.Report(new SpeedProgress("download", mbps, total));
        await CloseAsync(ws).ConfigureAwait(false);

        return mbps > 0
            ? PhaseOutcome.Ok(mbps, SpeedProvider.Mlab)
            : PhaseOutcome.Fail(SpeedPhaseStatus.Timeout, 0, SpeedProvider.Mlab);
    }

    private static async Task<PhaseOutcome> MeasureUploadAsync(
        ClientWebSocket ws, IProgress<SpeedProgress>? progress, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        Random.Shared.NextBytes(buffer); // incompressible, so the link is really used
        long sent = 0;
        var sw = Stopwatch.StartNew();

        try
        {
            while (sw.Elapsed < Window && ws.State == WebSocketState.Open)
            {
                await ws
                    .SendAsync(new ArraySegment<byte>(buffer), WebSocketMessageType.Binary, true, ct)
                    .ConfigureAwait(false);

                sent += buffer.Length;
                ReportThrottled(progress, "upload", sent, sw);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Window or server deadline reached: the bytes already pushed are a
            // valid measurement, so keep them instead of discarding the phase.
        }
        catch (WebSocketException)
        {
            // The server closing mid-upload is normal ndt7 behaviour; same logic.
        }

        sw.Stop();
        var mbps = ToMbps(sent, sw.Elapsed);
        progress?.Report(new SpeedProgress("upload", mbps, sent));

        await DrainAsync(ws).ConfigureAwait(false);
        await CloseAsync(ws).ConfigureAwait(false);

        return mbps > 0
            ? PhaseOutcome.Ok(mbps, SpeedProvider.Mlab)
            : PhaseOutcome.Fail(SpeedPhaseStatus.Timeout, 0, SpeedProvider.Mlab);
    }

    /// <summary>Asks locate for the nearest server and picks its URL.</summary>
    private static async Task<string?> LocateAsync(bool isDownload, CancellationToken ct)
    {
        var preferred = isDownload ? "wss:///ndt/v7/download" : "wss:///ndt/v7/upload";
        var plain = isDownload ? "ws:///ndt/v7/download" : "ws:///ndt/v7/upload";

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(8));
            var json = await Http.GetStringAsync(LocateUrl, cts.Token).ConfigureAwait(false);

            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("results", out var results))
            {
                return null;
            }

            foreach (var item in results.EnumerateArray())
            {
                if (!item.TryGetProperty("urls", out var urls))
                {
                    continue;
                }

                // Prefer the encrypted URL; the cleartext one carries a token in
                // the query string, so it is only used when there is no choice.
                if (urls.TryGetProperty(preferred, out var value) && value.GetString() is { Length: > 0 } url)
                {
                    return url;
                }

                if (urls.TryGetProperty(plain, out value) && value.GetString() is { Length: > 0 } url2)
                {
                    return url2;
                }
            }

            return null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static async Task ConnectAsync(ClientWebSocket ws, string url, CancellationToken ct)
    {
        ws.Options.AddSubProtocol(SubProtocol);

        try
        {
            // ndt7 asks for a meaningful User-Agent; not every runtime exposes it.
            ws.Options.SetRequestHeader("User-Agent", UserAgent);
        }
        catch (Exception)
        {
            // Cosmetic only - the measurement does not depend on it.
        }

        await ws.ConnectAsync(new Uri(url), ct).ConfigureAwait(false);
    }

    /// <summary>Reads whatever the server still has to say, briefly.</summary>
    private static async Task DrainAsync(ClientWebSocket ws)
    {
        var buffer = new byte[8 * 1024];
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));

        try
        {
            while (ws.State == WebSocketState.Open)
            {
                var received = await ws
                    .ReceiveAsync(new ArraySegment<byte>(buffer), cts.Token)
                    .ConfigureAwait(false);

                if (received.MessageType == WebSocketMessageType.Close)
                {
                    break;
                }
            }
        }
        catch (Exception)
        {
            // Nothing left to read, or the deadline hit: closing is next anyway.
        }
    }

    private static async Task CloseAsync(ClientWebSocket ws)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await ws
                .CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "done", cts.Token)
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Best effort; disposing the socket releases the connection either way.
        }
    }

    private static double ToMbps(long bytes, TimeSpan elapsed)
        => SpeedTestService.ToMbps(bytes, elapsed);

    private static void ReportThrottled(
        IProgress<SpeedProgress>? progress, string phase, long total, Stopwatch sw)
        => SpeedTestService.ReportThrottled(progress, phase, total, sw);
}
