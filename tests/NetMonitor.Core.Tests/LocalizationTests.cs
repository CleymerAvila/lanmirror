using System.Text.RegularExpressions;
using System.Xml.Linq;
using NetMonitor.Core.Localization;

namespace NetMonitor.Core.Tests;

/// <summary>
/// Guards for the English/Spanish resources: identical key sets, no blanks,
/// placeholder parity, and — most useful day to day — every x:Uid and every
/// L.Get/L.Format key used in the app actually exists in the resw files.
/// </summary>
public class ReswParityTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "NetMonitor.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repo root not found above test output.");
    }

    private static Dictionary<string, string> LoadResw(string language)
    {
        var path = Path.Combine(RepoRoot(), "src", "NetMonitor.App", "Strings", language, "Resources.resw");
        Assert.True(File.Exists(path), $"Missing resource file: {path}");

        var doc = XDocument.Load(path);
        return doc.Root!
            .Elements("data")
            .ToDictionary(
                e => (string)e.Attribute("name")!,
                e => e.Element("value")?.Value ?? string.Empty);
    }

    private static IEnumerable<string> AppSourceFiles(string pattern)
    {
        var appDir = Path.Combine(RepoRoot(), "src", "NetMonitor.App");
        return Directory.EnumerateFiles(appDir, pattern, SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void English_and_Spanish_have_identical_key_sets()
    {
        var en = LoadResw("en-US");
        var es = LoadResw("es");

        var missingInSpanish = en.Keys.Except(es.Keys).OrderBy(k => k).ToList();
        var missingInEnglish = es.Keys.Except(en.Keys).OrderBy(k => k).ToList();

        Assert.True(missingInSpanish.Count == 0, "Missing in es: " + string.Join(", ", missingInSpanish));
        Assert.True(missingInEnglish.Count == 0, "Missing in en-US: " + string.Join(", ", missingInEnglish));
    }

    [Fact]
    public void No_resource_value_is_empty()
    {
        foreach (var language in new[] { "en-US", "es" })
        {
            var entries = LoadResw(language);
            var empty = entries.Where(kv => string.IsNullOrWhiteSpace(kv.Value)).Select(kv => kv.Key).ToList();
            Assert.True(empty.Count == 0, $"Empty values in {language}: {string.Join(", ", empty)}");
        }
    }

    [Fact]
    public void Format_placeholders_match_between_languages()
    {
        var en = LoadResw("en-US");
        var es = LoadResw("es");
        var placeholder = new Regex(@"\{(\d+)");

        foreach (var (key, english) in en)
        {
            var expected = placeholder.Matches(english).Select(m => m.Groups[1].Value).OrderBy(x => x);
            var actual = placeholder.Matches(es[key]).Select(m => m.Groups[1].Value).OrderBy(x => x);
            Assert.True(expected.SequenceEqual(actual), $"Placeholder mismatch for '{key}': en='{english}' es='{es[key]}'");
        }
    }

    [Fact]
    public void Every_x_Uid_in_XAML_has_resource_entries()
    {
        var en = LoadResw("en-US");
        var uidPattern = new Regex("x:Uid=\"([A-Za-z0-9_]+)\"");
        var used = new HashSet<string>();

        foreach (var file in AppSourceFiles("*.xaml"))
        {
            var text = File.ReadAllText(file);
            foreach (Match match in uidPattern.Matches(text))
            {
                used.Add(match.Groups[1].Value);
            }
        }

        Assert.NotEmpty(used);

        var orphans = used
            .Where(uid => !en.Keys.Any(k => k.StartsWith(uid + ".", StringComparison.Ordinal)))
            .OrderBy(u => u)
            .ToList();

        Assert.True(orphans.Count == 0, "x:Uid without resources: " + string.Join(", ", orphans));
    }

    [Fact]
    public void Every_L_key_used_in_source_exists_in_resources()
    {
        var en = LoadResw("en-US");
        var keyPattern = new Regex(@"L\.(?:Get|Format)\(""([^""]+)""");
        var used = new HashSet<string>();

        foreach (var file in AppSourceFiles("*.cs"))
        {
            var text = File.ReadAllText(file);
            foreach (Match match in keyPattern.Matches(text))
            {
                used.Add(match.Groups[1].Value);
            }
        }

        Assert.NotEmpty(used);

        var missing = used.Where(key => !en.ContainsKey(key)).OrderBy(k => k).ToList();
        Assert.True(missing.Count == 0, "L key missing from resw: " + string.Join(", ", missing));
    }
}

/// <summary>CoreText is the display-boundary map for English strings from Core.</summary>
public class CoreTextTests
{
    private static readonly string[] DeviceKinds =
    [
        "Router",
        "Router / AP",
        "Printer",
        "Smart TV / display",
        "Windows PC",
        "NAS",
        "Phone",
        "Tablet",
        "Apple device",
        "Raspberry Pi",
        "Unknown",
        "This PC",
    ];

    [Fact]
    public void When_spanish_is_off_strings_pass_through_unchanged()
    {
        CoreText.Init(false);
        try
        {
            Assert.Equal("Phone", CoreText.T("Phone"));
            Assert.Equal("Pinging hosts...", CoreText.T("Pinging hosts..."));
            Assert.Equal("Resolving names (8 hosts)...", CoreText.T("Resolving names (8 hosts)..."));
        }
        finally
        {
            CoreText.Init(false);
        }
    }

    [Fact]
    public void Every_device_kind_has_a_spanish_entry()
    {
        CoreText.Init(true);
        try
        {
            var missing = DeviceKinds.Where(kind => !CoreText.Contains(kind)).ToList();
            Assert.True(missing.Count == 0, "Kinds without translation: " + string.Join(", ", missing));

            Assert.Equal("Teléfono", CoreText.T("Phone"));
            Assert.Equal("Este PC", CoreText.T("This PC"));
            Assert.Equal("Desconocido", CoreText.T("Unknown"));
        }
        finally
        {
            CoreText.Init(false);
        }
    }

    [Theory]
    [InlineData("Pinging hosts...", "Haciendo ping a los host...")]
    [InlineData("No hosts answered.", "Ningún host respondió.")]
    [InlineData("Resolving names (8 hosts)...", "Resolviendo nombres (8 host)...")]
    [InlineData("Retrying names for 5 host(s)...", "Reintentando nombres de 5 host(s)...")]
    [InlineData("Done: 7 device(s).", "Listo: 7 dispositivo(s).")]
    [InlineData("online", "en línea")]
    [InlineData("offline", "fuera de línea")]
    [InlineData("unseen after scan", "no visto tras el escaneo")]
    [InlineData("Private MAC", "MAC privada")]
    [InlineData("No capture devices found (Npcap not installed?).", "No se encontraron dispositivos de captura (¿Npcap no está instalado?).")]
    [InlineData("No usable capture device.", "No hay ningún dispositivo de captura utilizable.")]
    [InlineData("Packet capture unavailable: Npcap driver missing.", "Captura de paquetes no disponible: Npcap driver missing.")]
    public void Core_strings_translate_when_spanish_is_on(string english, string spanish)
    {
        CoreText.Init(true);
        try
        {
            Assert.Equal(spanish, CoreText.T(english));
        }
        finally
        {
            CoreText.Init(false);
        }
    }

    [Fact]
    public void Unknown_data_passes_through_untouched()
    {
        CoreText.Init(true);
        try
        {
            // Hostnames, vendors and other data must never be mapped.
            Assert.Equal("Casa de Juan", CoreText.T("Casa de Juan"));
            Assert.Equal("Samsung Electronics Co.,Ltd", CoreText.T("Samsung Electronics Co.,Ltd"));
            Assert.Equal("Router / AP", CoreText.T("Router / AP"));
            Assert.Equal(string.Empty, CoreText.T(string.Empty));
        }
        finally
        {
            CoreText.Init(false);
        }
    }
}
