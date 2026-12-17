using System.IO.Compression;
using System.Text;

namespace NetMonitor.Core.Discovery;

/// <summary>
/// Resolves MAC address prefixes to vendor names.
///
/// Fully offline: the IEEE MA-L (OUI) registry ships inside the assembly as a
/// gzipped CSV (<c>Data/oui.csv.gz</c>) and is inflated into a dictionary on
/// first use. No third-party API, no rate limits, and no MAC address ever
/// leaves the machine. Refresh the data file manually with
/// <c>tools\update-oui.ps1</c>.
/// </summary>
public sealed class OuiLookup
{
    /// <summary>Prefix length in characters ("b8:a2:5d").</summary>
    public const int PrefixLength = 8;

    private const string ResourceSuffix = "oui.csv.gz";

    /// <summary>Display cap, matching what the old API-backed lookup allowed.</summary>
    private const int MaxVendorLength = 80;

    private readonly object _loadLock = new();

    private Dictionary<string, string>? _table;

    /// <summary>
    /// The 3-byte OUI prefix as 6 upper-case hex digits ("B8A25D"), or empty when the
    /// input cannot be a MAC prefix. Accepts "aa:bb:cc:..", "aa-bb-cc-.." and bare hex.
    /// </summary>
    public static string PrefixOf(string mac)
    {
        if (string.IsNullOrWhiteSpace(mac))
        {
            return string.Empty;
        }

        var hex = new string(mac.Where(c => c is not (':' or '-' or '.'
            or ' ' or '\t')).ToArray()).ToUpperInvariant();

        if (hex.Length < 6 || hex.Any(c => !Uri.IsHexDigit(c)))
        {
            return string.Empty;
        }

        return hex[..6];
    }

    /// <summary>
    /// Resolves as many prefixes as possible from the embedded database.
    /// Never throws; unknown prefixes are simply absent from the result. The
    /// database is loaded once, off the calling thread, so the first scan does
    /// not stall the UI.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string>> PrefetchAsync(
        IReadOnlyCollection<string> macs,
        CancellationToken ct = default)
    {
        var table = await GetTableAsync().ConfigureAwait(false);

        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var mac in macs)
        {
            if (ct.IsCancellationRequested)
            {
                break;
            }

            var prefix = PrefixOf(mac);
            if (prefix.Length == 6 && table.TryGetValue(prefix, out var vendor))
            {
                result[prefix] = vendor;
            }
        }

        return result;
    }

    /// <summary>Number of entries in the embedded database (forces the load).</summary>
    internal async Task<int> EntryCountAsync()
    {
        var table = await GetTableAsync().ConfigureAwait(false);
        return table.Count;
    }

    private Task<Dictionary<string, string>> GetTableAsync()
    {
        var existing = _table;
        return existing is not null
            ? Task.FromResult(existing)
            : Task.Run(LoadTable);
    }

    private Dictionary<string, string> LoadTable()
    {
        lock (_loadLock)
        {
            if (_table is not null)
            {
                return _table;
            }

            var table = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                ParseEmbedded(table);
            }
            catch (InvalidDataException)
            {
                // Corrupt resource: run without vendors rather than fail a scan.
            }
            catch (IOException)
            {
                // Same.
            }

            _table = table;
            return table;
        }
    }

    private static void ParseEmbedded(Dictionary<string, string> table)
    {
        var assembly = typeof(OuiLookup).Assembly;
        var resource = assembly.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith(ResourceSuffix, StringComparison.OrdinalIgnoreCase));
        if (resource is null)
        {
            return;
        }

        using var stream = assembly.GetManifestResourceStream(resource)
            ?? throw new IOException($"Cannot open resource {resource}");
        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);

        // Registry,Assignment,Organization Name,Organization Address
        var header = reader.ReadLine();
        if (header is null
            || !header.StartsWith("Registry,Assignment,", StringComparison.Ordinal))
        {
            return; // Unexpected format: better no vendors than wrong ones.
        }

        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0)
            {
                continue;
            }

            var fields = SplitCsv(line);
            if (fields.Count < 3)
            {
                continue;
            }

            var assignment = fields[1].Trim();
            if (assignment.Length != 6 || assignment.Any(c => !Uri.IsHexDigit(c)))
            {
                // MA-M (7 hex) and MA-S (9 hex) rows fall out here; this app
                // looks up the 24-bit OUI exactly like the old APIs did.
                continue;
            }

            var vendor = fields[2].Trim();
            if (vendor.Length == 0)
            {
                continue;
            }

            table[assignment] = vendor.Length > MaxVendorLength
                ? vendor[..MaxVendorLength]
                : vendor;
        }
    }

    /// <summary>
    /// Minimal RFC-4180 field splitter: IEEE org names contain commas inside
    /// quotes ("LiComm Co., Ltd") and doubled quotes for literal ones.
    /// </summary>
    private static List<string> SplitCsv(string line)
    {
        var fields = new List<string>(4);
        var current = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"')
                    {
                        current.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    current.Append(c);
                }
            }
            else if (c == '"')
            {
                inQuotes = true;
            }
            else if (c == ',')
            {
                fields.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        fields.Add(current.ToString());
        return fields;
    }
}
