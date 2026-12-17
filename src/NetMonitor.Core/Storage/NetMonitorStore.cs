using System.Globalization;
using Microsoft.Data.Sqlite;
using NetMonitor.Core.Discovery;

namespace NetMonitor.Core.Storage;

/// <summary>One inventory row: a device as last seen.</summary>
public sealed record DeviceRecord(
    string Ip, string Mac, string Vendor, string Hostname, string NameSource,
    string Services, string Kind, double FirstSeenEpoch, double LastSeenEpoch)
{
    public string LastSeenLabel
        => LastSeenEpoch <= 0 ? "—" : DateTimeOffset.FromUnixTimeSeconds((long)LastSeenEpoch).LocalDateTime.ToString("yyyy-MM-dd HH:mm");

    public string DisplayName => Hostname.Length > 0 ? Hostname : "—";
    /// <summary>Same rule as <see cref="Device.VendorLabel"/> for stored history rows.</summary>
    public string VendorLabel
        => MacAddress.IsLocallyAdministered(Mac)
            ? "Private MAC"
            : Vendor.Length > 0 ? Vendor : "—";
    public string KindLabel => Kind.Length > 0 ? Kind : "Unknown";
    public string ServicesLabel => Services.Length > 0 ? Services : "—";
}

/// <summary>One online/offline/activity event.</summary>
public sealed record EventRecord(double TsEpoch, string Ip, string Event, string Detail)
{
    public string TimeLabel => DateTimeOffset.FromUnixTimeSeconds((long)TsEpoch).LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss");
}

/// <summary>One per-interval traffic sample (bytes moved during that interval).</summary>
public sealed record TrafficRecord(double TsEpoch, string Interface, long BytesSent, long BytesReceived)
{
    public string TimeLabel => DateTimeOffset.FromUnixTimeSeconds((long)TsEpoch).LocalDateTime.ToString("HH:mm:ss");
}

/// <summary>Observed-traffic totals for one IP over a window.</summary>
public sealed record ActivityTotal(string Ip, long Packets, long Bytes);

/// <summary>One stored speed-test result.</summary>
public sealed record SpeedTestRecord(double TsEpoch, double DownMbps, double UpMbps, double PingMs, double JitterMs, double LossPercent)
{
    public string TimeLabel => DateTimeOffset.FromUnixTimeSeconds((long)TsEpoch).LocalDateTime.ToString("yyyy-MM-dd HH:mm");
    public string DownLabel => $"{DownMbps:0.#} Mbps";
    public string UpLabel => $"{UpMbps:0.#} Mbps";
}

/// <summary>
/// SQLite history store, ported from the Python prototype's schema
/// (devices / events / traffic / activity) plus a speed_tests table.
/// The database is always the app's own fresh file under
/// <c>%LOCALAPPDATA%\NetMonitor\netmonitor.db</c> - never the Python prototype's.
/// Timestamps are Unix-epoch seconds (REAL), matching the prototype's exports.
///
/// All access is serialized through one lock and one connection (WAL mode), so
/// dashboard, scan and sniffer threads can share an instance safely.
/// </summary>
public sealed class NetMonitorStore : IDisposable
{
    private const string Schema = """
        CREATE TABLE IF NOT EXISTS devices (
            ip          TEXT PRIMARY KEY,
            mac         TEXT DEFAULT '',
            vendor      TEXT DEFAULT '',
            hostname    TEXT DEFAULT '',
            name_source TEXT DEFAULT '',
            services    TEXT DEFAULT '',
            kind        TEXT DEFAULT '',
            first_seen  REAL NOT NULL,
            last_seen   REAL NOT NULL
        );
        CREATE TABLE IF NOT EXISTS events (
            ts     REAL NOT NULL,
            ip     TEXT NOT NULL,
            event  TEXT NOT NULL,
            detail TEXT DEFAULT ''
        );
        CREATE INDEX IF NOT EXISTS idx_events_ts ON events(ts);
        CREATE TABLE IF NOT EXISTS traffic (
            ts          REAL NOT NULL,
            iface       TEXT NOT NULL,
            bytes_sent  INTEGER NOT NULL,
            bytes_recv  INTEGER NOT NULL
        );
        CREATE INDEX IF NOT EXISTS idx_traffic_ts ON traffic(ts);
        CREATE TABLE IF NOT EXISTS activity (
            ts      REAL NOT NULL,
            ip      TEXT NOT NULL,
            packets INTEGER NOT NULL,
            bytes   INTEGER NOT NULL
        );
        CREATE INDEX IF NOT EXISTS idx_activity_ts ON activity(ts);
        CREATE TABLE IF NOT EXISTS speed_tests (
            ts         REAL NOT NULL,
            down_mbps  REAL NOT NULL,
            up_mbps    REAL NOT NULL,
            ping_ms    REAL NOT NULL,
            jitter_ms  REAL NOT NULL,
            loss_pct   REAL NOT NULL
        );
        CREATE INDEX IF NOT EXISTS idx_speed_tests_ts ON speed_tests(ts);
        """;

    private readonly object _lock = new();
    private readonly SqliteConnection _conn;

    public string Path { get; }

    public static string DefaultPath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NetMonitor", "netmonitor.db");

    public NetMonitorStore(string? path = null)
    {
        Path = path ?? DefaultPath;
        var directory = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _conn = new SqliteConnection($"Data Source={Path}");
        _conn.Open();

        using (var pragma = _conn.CreateCommand())
        {
            pragma.CommandText = "PRAGMA journal_mode=WAL;";
            pragma.ExecuteNonQuery();
        }

        using var cmd = _conn.CreateCommand();
        cmd.CommandText = Schema;
        cmd.ExecuteNonQuery();
    }

    private static double NowEpoch() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    private int Execute(string sql, params (string Name, object Value)[] parameters)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = sql;
            foreach (var (name, value) in parameters)
            {
                cmd.Parameters.AddWithValue(name, value);
            }

            return cmd.ExecuteNonQuery();
        }
    }

    // -- devices -------------------------------------------------------------

    /// <summary>Inserts or refreshes a device, never blanking previously known fields.</summary>
    public void UpsertDevice(Device device)
    {
        var now = device.LastSeen == default ? DateTime.UtcNow : device.LastSeen;
        var epoch = new DateTimeOffset(now).ToUnixTimeSeconds();
        var first = device.FirstSeen == default ? epoch
            : new DateTimeOffset(device.FirstSeen).ToUnixTimeSeconds();

        Execute("""
            INSERT INTO devices(ip, mac, vendor, hostname, name_source, services, kind, first_seen, last_seen)
            VALUES($ip,$mac,$vendor,$hostname,$name_source,$services,$kind,$first,$last)
            ON CONFLICT(ip) DO UPDATE SET
              mac         = CASE WHEN excluded.mac         != '' THEN excluded.mac         ELSE devices.mac END,
              vendor      = CASE WHEN excluded.vendor      != '' THEN excluded.vendor      ELSE devices.vendor END,
              hostname    = CASE WHEN excluded.hostname    != '' THEN excluded.hostname    ELSE devices.hostname END,
              name_source = CASE WHEN excluded.name_source != '' THEN excluded.name_source ELSE devices.name_source END,
              services    = CASE WHEN excluded.services    != '' THEN excluded.services    ELSE devices.services END,
              kind        = CASE WHEN excluded.kind        != '' THEN excluded.kind        ELSE devices.kind END,
              last_seen   = MAX(excluded.last_seen, devices.last_seen)
            """,
            ("$ip", device.Ip),
            ("$mac", device.Mac),
            ("$vendor", device.Vendor),
            ("$hostname", device.Hostname),
            ("$name_source", device.NameSource),
            ("$services", string.Join(",", device.Services)),
            ("$kind", device.Kind),
            ("$first", (double)first),
            ("$last", (double)epoch));
    }

    public IReadOnlySet<string> KnownIps()
    {
        lock (_lock)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT ip FROM devices";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                result.Add(reader.GetString(0));
            }

            return result;
        }
    }

    public IReadOnlyList<DeviceRecord> GetDevices(double sinceEpoch = 0)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                SELECT ip, mac, vendor, hostname, name_source, services, kind, first_seen, last_seen
                FROM devices WHERE last_seen >= $since AND mac != 'ff:ff:ff:ff:ff:ff' ORDER BY ip
                """;
            cmd.Parameters.AddWithValue("$since", sinceEpoch);
            using var reader = cmd.ExecuteReader();
            var rows = new List<DeviceRecord>();
            while (reader.Read())
            {
                rows.Add(new DeviceRecord(
                    reader.GetString(0), reader.GetString(1), reader.GetString(2),
                    reader.GetString(3), reader.GetString(4), reader.GetString(5),
                    reader.GetString(6), reader.GetDouble(7), reader.GetDouble(8)));
            }

            return rows;
        }
    }

    // -- events / samples ------------------------------------------------------

    public void AddEvent(string ip, string evt, string detail = "", double? tsEpoch = null)
        => Execute("INSERT INTO events(ts, ip, event, detail) VALUES($ts,$ip,$e,$d)",
            ("$ts", tsEpoch ?? NowEpoch()), ("$ip", ip), ("$e", evt), ("$d", detail));

    public IReadOnlyList<EventRecord> GetEvents(double sinceEpoch = 0, int limit = 200)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT ts, ip, event, detail FROM events WHERE ts >= $since ORDER BY ts DESC LIMIT $limit";
            cmd.Parameters.AddWithValue("$since", sinceEpoch);
            cmd.Parameters.AddWithValue("$limit", limit);
            using var reader = cmd.ExecuteReader();
            var rows = new List<EventRecord>();
            while (reader.Read())
            {
                rows.Add(new EventRecord(reader.GetDouble(0), reader.GetString(1), reader.GetString(2), reader.GetString(3)));
            }

            return rows;
        }
    }

    /// <summary>Records one interval's traffic deltas (bytes sent/received during that interval).</summary>
    public void AddTraffic(string iface, long sentDelta, long recvDelta, double? tsEpoch = null)
        => Execute("INSERT INTO traffic(ts, iface, bytes_sent, bytes_recv) VALUES($ts,$iface,$s,$r)",
            ("$ts", tsEpoch ?? NowEpoch()), ("$iface", iface), ("$s", sentDelta), ("$r", recvDelta));

    public IReadOnlyList<TrafficRecord> GetTraffic(double sinceEpoch = 0)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT ts, iface, bytes_sent, bytes_recv FROM traffic WHERE ts >= $since ORDER BY ts";
            cmd.Parameters.AddWithValue("$since", sinceEpoch);
            using var reader = cmd.ExecuteReader();
            var rows = new List<TrafficRecord>();
            while (reader.Read())
            {
                rows.Add(new TrafficRecord(reader.GetDouble(0), reader.GetString(1), reader.GetInt64(2), reader.GetInt64(3)));
            }

            return rows;
        }
    }

    public void AddActivity(string ip, long packets, long bytes, double? tsEpoch = null)
        => Execute("INSERT INTO activity(ts, ip, packets, bytes) VALUES($ts,$ip,$p,$b)",
            ("$ts", tsEpoch ?? NowEpoch()), ("$ip", ip), ("$p", packets), ("$b", bytes));

    public IReadOnlyList<ActivityTotal> GetActivityTotals(double sinceEpoch = 0)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                SELECT ip, SUM(packets) AS packets, SUM(bytes) AS bytes
                FROM activity WHERE ts >= $since GROUP BY ip ORDER BY bytes DESC
                """;
            cmd.Parameters.AddWithValue("$since", sinceEpoch);
            using var reader = cmd.ExecuteReader();
            var rows = new List<ActivityTotal>();
            while (reader.Read())
            {
                rows.Add(new ActivityTotal(reader.GetString(0), reader.GetInt64(1), reader.GetInt64(2)));
            }

            return rows;
        }
    }

    public void AddSpeedTest(SpeedTestRecord result)
        => Execute("INSERT INTO speed_tests(ts, down_mbps, up_mbps, ping_ms, jitter_ms, loss_pct) VALUES($ts,$d,$u,$p,$j,$l)",
            ("$ts", result.TsEpoch), ("$d", result.DownMbps), ("$u", result.UpMbps),
            ("$p", result.PingMs), ("$j", result.JitterMs), ("$l", result.LossPercent));

    public IReadOnlyList<SpeedTestRecord> GetSpeedTests(double sinceEpoch = 0, int limit = 50)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT ts, down_mbps, up_mbps, ping_ms, jitter_ms, loss_pct FROM speed_tests WHERE ts >= $since ORDER BY ts DESC LIMIT $limit";
            cmd.Parameters.AddWithValue("$since", sinceEpoch);
            cmd.Parameters.AddWithValue("$limit", limit);
            using var reader = cmd.ExecuteReader();
            var rows = new List<SpeedTestRecord>();
            while (reader.Read())
            {
                rows.Add(new SpeedTestRecord(reader.GetDouble(0), reader.GetDouble(1), reader.GetDouble(2), reader.GetDouble(3), reader.GetDouble(4), reader.GetDouble(5)));
            }

            return rows;
        }
    }

    // -- maintenance / export --------------------------------------------------

    /// <summary>Deletes timestamped rows older than the retention window. Devices are kept.</summary>
    public void PruneOlderThan(TimeSpan maxAge)
    {
        var cutoff = DateTimeOffset.UtcNow.Subtract(maxAge).ToUnixTimeSeconds();
        Execute("DELETE FROM events WHERE ts < $c", ("$c", (double)cutoff));
        Execute("DELETE FROM traffic WHERE ts < $c", ("$c", (double)cutoff));
        Execute("DELETE FROM activity WHERE ts < $c", ("$c", (double)cutoff));
        Execute("DELETE FROM speed_tests WHERE ts < $c", ("$c", (double)cutoff));
    }

    /// <summary>Writes one CSV per non-empty table; returns the files written.</summary>
    public IReadOnlyList<string> ExportCsv(string outDir, double sinceEpoch = 0)
    {
        Directory.CreateDirectory(outDir);
        var written = new List<string>();

        var tables = new[]
        {
            ("devices", "SELECT ip, mac, vendor, hostname, name_source, services, kind, first_seen, last_seen FROM devices ORDER BY ip"),
            ("events", "SELECT ts, ip, event, detail FROM events WHERE ts >= @since ORDER BY ts"),
            ("traffic", "SELECT ts, iface, bytes_sent, bytes_recv FROM traffic WHERE ts >= @since ORDER BY ts"),
            ("activity", "SELECT ts, ip, packets, bytes FROM activity WHERE ts >= @since ORDER BY ts"),
            ("speed_tests", "SELECT ts, down_mbps, up_mbps, ping_ms, jitter_ms, loss_pct FROM speed_tests WHERE ts >= @since ORDER BY ts"),
        };

        foreach (var (name, sql) in tables)
        {
            List<string[]> rows;
            lock (_lock)
            {
                using var cmd = _conn.CreateCommand();
                cmd.CommandText = sql.Replace("@since", "$since");
                cmd.Parameters.AddWithValue("$since", sinceEpoch);
                using var reader = cmd.ExecuteReader();
                rows = new List<string[]>();
                while (reader.Read())
                {
                    var values = new string[reader.FieldCount];
                    for (var i = 0; i < reader.FieldCount; i++)
                    {
                        values[i] = reader.IsDBNull(i)
                            ? string.Empty
                            : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture) ?? string.Empty;
                    }

                    rows.Add(values);
                }
            }

            if (rows.Count == 0)
            {
                continue;
            }

            // Column names from a header probe, to keep the CSV self-describing.
            var headers = GetHeaders(name);
            var target = System.IO.Path.Combine(outDir, $"{name}.csv");
            using var writer = new StreamWriter(target, append: false);
            writer.WriteLine(string.Join(",", headers.Select(CsvEscape)));
            foreach (var row in rows)
            {
                writer.WriteLine(string.Join(",", row.Select(CsvEscape)));
            }

            written.Add(target);
        }

        return written;
    }

    private string[] GetHeaders(string table) => table switch
    {
        "devices" => ["ip", "mac", "vendor", "hostname", "name_source", "services", "kind", "first_seen", "last_seen"],
        "events" => ["ts", "ip", "event", "detail"],
        "traffic" => ["ts", "iface", "bytes_sent", "bytes_recv"],
        "activity" => ["ts", "ip", "packets", "bytes"],
        "speed_tests" => ["ts", "down_mbps", "up_mbps", "ping_ms", "jitter_ms", "loss_pct"],
        _ => [],
    };

    private static string CsvEscape(string value)
    {
        if (value.Contains(',') || value.Contains('"') || value.Contains('\n'))
        {
            return $"\"{value.Replace("\"", "\"\"")}\"";
        }

        return value;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _conn.Dispose();
        }
    }
}
