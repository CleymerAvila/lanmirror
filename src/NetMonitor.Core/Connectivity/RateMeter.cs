namespace NetMonitor.Core.Connectivity;

/// <summary>One smoothed throughput sample.</summary>
public readonly record struct RateSample(DateTime Utc, double DownBps, double UpBps);

/// <summary>
/// Converts cumulative interface byte counters into per-second rates.
/// Windows reports cumulative totals, so every update is a delta against the previous one;
/// smoothing keeps the dashboard readable without hiding real bursts.
/// </summary>
public sealed class RateMeter
{
    private const double Alpha = 0.35d;      // EWMA weight for the newest sample
    private const int MaxHistory = 120;      // ~2 minutes at one sample per second

    private readonly object _gate = new();
    private readonly List<RateSample> _history = new(MaxHistory);

    private long _lastRx = -1;
    private long _lastTx = -1;
    private DateTime _lastUtc;
    private double _downBps;
    private double _upBps;

    /// <summary>Ring of recent samples, oldest first, for charting.</summary>
    public IReadOnlyList<RateSample> History
    {
        get
        {
            lock (_gate)
            {
                return _history.ToArray();
            }
        }
    }

    public double CurrentDownBps
    {
        get
        {
            lock (_gate)
            {
                return _downBps;
            }
        }
    }

    public double CurrentUpBps
    {
        get
        {
            lock (_gate)
            {
                return _upBps;
            }
        }
    }

    /// <summary>
    /// Feed the latest cumulative counters. Returns the smoothed rates in bytes per second.
    /// The first call only establishes the baseline.
    /// </summary>
    public (double DownBps, double UpBps) Update(long rxBytes, long txBytes, DateTime? utcNow = null)
    {
        var now = utcNow ?? DateTime.UtcNow;

        lock (_gate)
        {
            if (_lastRx < 0)
            {
                _lastRx = rxBytes;
                _lastTx = txBytes;
                _lastUtc = now;
                return (0, 0);
            }

            var elapsed = (now - _lastUtc).TotalSeconds;
            if (elapsed <= 0.05)
            {
                // Same-instant update: keep the previous baseline rather than divide by ~0.
                return (_downBps, _upBps);
            }

            var downDelta = Math.Max(0, rxBytes - _lastRx);
            var upDelta = Math.Max(0, txBytes - _lastTx);

            // Counter reset (adapter rebind) or a wildly long gap: re-baseline.
            if (downDelta > rxBytes || upDelta > txBytes || elapsed > 30)
            {
                _lastRx = rxBytes;
                _lastTx = txBytes;
                _lastUtc = now;
                return (_downBps, _upBps);
            }

            var instantDown = downDelta / elapsed;
            var instantUp = upDelta / elapsed;

            _downBps = _downBps <= 0 ? instantDown : (_downBps * (1 - Alpha)) + (instantDown * Alpha);
            _upBps = _upBps <= 0 ? instantUp : (_upBps * (1 - Alpha)) + (instantUp * Alpha);

            _lastRx = rxBytes;
            _lastTx = txBytes;
            _lastUtc = now;

            _history.Add(new RateSample(now, _downBps, _upBps));
            if (_history.Count > MaxHistory)
            {
                _history.RemoveAt(0);
            }

            return (_downBps, _upBps);
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _lastRx = -1;
            _lastTx = -1;
            _downBps = 0;
            _upBps = 0;
            _history.Clear();
        }
    }
}

/// <summary>Byte-count formatting shared by the dashboard and history views.</summary>
public static class ByteFormatter
{
    public static string Rate(double bytesPerSecond)
    {
        if (bytesPerSecond <= 0)
        {
            return "0 B/s";
        }

        string[] units = ["B/s", "KB/s", "MB/s", "GB/s"];
        var value = bytesPerSecond;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{value:0} {units[unit]}" : $"{value:0.##} {units[unit]}";
    }

    public static string Bytes(double bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{value:0} {units[unit]}" : $"{value:0.##} {units[unit]}";
    }
}
