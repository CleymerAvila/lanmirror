using System.Globalization;
using System.Text.RegularExpressions;

namespace NetMonitor.Core.Localization;

/// <summary>
/// Display-boundary translation for the few user-facing strings that originate
/// in Core (device kinds, scan status, event codes).
///
/// Core itself stays English: heuristics compare against English values, the
/// SQLite history stores them, and the test suite asserts them. The UI layer
/// passes them through <see cref="T"/> right before display, which returns the
/// input unchanged unless Spanish is active.
/// </summary>
public static partial class CoreText
{
    /// <summary>True when the UI should display Spanish Core strings.</summary>
    public static bool Spanish { get; private set; }

    /// <summary>Called once at startup, before any window loads.</summary>
    public static void Init(bool spanish) => Spanish = spanish;

    /// <summary>
    /// English → Spanish for every fixed Core string; unknown input passes
    /// through (data such as hostnames and vendor names must never be mapped).
    /// </summary>
    private static readonly Dictionary<string, string> Map = new(StringComparer.Ordinal)
    {
        // Device kinds (DeviceEnricher.GuessKind + Device fallbacks).
        ["Router"] = "Router",
        ["Router / AP"] = "Router / AP",
        ["Printer"] = "Impresora",
        ["Smart TV / display"] = "Smart TV / pantalla",
        ["Windows PC"] = "PC con Windows",
        ["NAS"] = "NAS",
        ["Phone"] = "Teléfono",
        ["Tablet"] = "Tableta",
        ["Apple device"] = "Dispositivo Apple",
        ["Raspberry Pi"] = "Raspberry Pi",
        ["Unknown"] = "Desconocido",
        ["This PC"] = "Este PC",

        // DiscoveryService scan progress (fixed strings).
        ["Pinging hosts..."] = "Haciendo ping a los host...",
        ["No hosts answered."] = "Ningún host respondió.",

        // PacketSniffer unavailable reasons (shown in Devices and Settings).
        ["No capture devices found (Npcap not installed?)."] = "No se encontraron dispositivos de captura (¿Npcap no está instalado?).",
        ["No usable capture device."] = "No hay ningún dispositivo de captura utilizable.",

        // Locally-administered (randomized) MACs set this bit instead of carrying
        // a vendor OUI. Core keeps the English note; the UI localizes it.
        ["Private MAC"] = "MAC privada",

        // Event codes shown in History (event details are stored data and
        // pass through untouched, except the one phrase below).
        ["online"] = "en línea",
        ["offline"] = "fuera de línea",
        ["speedtest"] = "prueba de velocidad",
        ["unseen after scan"] = "no visto tras el escaneo",
    };

    /// <summary>
    /// DiscoveryService formats counts into its status messages, so those can
    /// not be a plain dictionary lookup: match the English shape, rebuild the
    /// Spanish sentence around the captured number.
    /// </summary>
    private static readonly (Regex Pattern, string Template)[] Formatted =
    [
        (ResolvingNames(), "Resolviendo nombres ({0} host)..."),
        (RetryingNames(), "Reintentando nombres de {0} host(s)..."),
        (DoneDevices(), "Listo: {0} dispositivo(s)."),
        (CaptureUnavailable(), "Captura de paquetes no disponible: {0}"),
    ];

    [GeneratedRegex(@"^Resolving names \((\d+) hosts\)\.\.\.$", RegexOptions.CultureInvariant)]
    private static partial Regex ResolvingNames();

    [GeneratedRegex(@"^Retrying names for (\d+) host\(s\)\.\.\.$", RegexOptions.CultureInvariant)]
    private static partial Regex RetryingNames();

    [GeneratedRegex(@"^Done: (\d+) device\(s\)\.$", RegexOptions.CultureInvariant)]
    private static partial Regex DoneDevices();

    [GeneratedRegex(@"^Packet capture unavailable: ([\s\S]+)$", RegexOptions.CultureInvariant)]
    private static partial Regex CaptureUnavailable();

    /// <summary>Translates one English Core string; no-op when Spanish is off.</summary>
    public static string T(string english)
    {
        if (!Spanish || string.IsNullOrEmpty(english))
        {
            return english;
        }

        if (Map.TryGetValue(english, out var spanish))
        {
            return spanish;
        }

        foreach (var (pattern, template) in Formatted)
        {
            var match = pattern.Match(english);
            if (match.Success)
            {
                return string.Format(CultureInfo.InvariantCulture, template, match.Groups[1].Value);
            }
        }

        return english;
    }

    /// <summary>Test hook: whether a fixed English phrase has a Spanish entry.</summary>
    internal static bool Contains(string english) => Map.ContainsKey(english);

    /// <summary>Test hook: every fixed English phrase in the map.</summary>
    internal static IEnumerable<string> Keys => Map.Keys;
}
