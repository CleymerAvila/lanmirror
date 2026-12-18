namespace NetMonitor.Core.Demo;

/// <summary>
/// Demo mode: canned, entirely fictional network data, used to take the
/// Microsoft Store screenshots without ever exposing a real network (IPs,
/// MACs, SSID-adjacent names, DNS, public IP, hostnames, processes).
///
/// It is enabled only through the <c>LANMIRROR_DEMO=1</c> environment
/// variable - never through settings.json - so a normal run, and the package
/// shipped to the Store, can never switch it on by accident. While enabled,
/// the Core entry points that would read the live network or the internet
/// return <see cref="DemoData"/> instead, and the history store becomes an
/// empty in-memory database seeded with fictional history.
/// </summary>
public static class DemoMode
{
    /// <summary>Test hook: non-null forces the mode instead of reading the environment.</summary>
    private static bool? _override;

    /// <summary>True when mocked data must be shown instead of live data.</summary>
    public static bool Enabled => _override ?? ReadEnvironment();

    private static bool ReadEnvironment()
        => Environment.GetEnvironmentVariable("LANMIRROR_DEMO") is "1";

    /// <summary>Test hook: forces demo mode on (true), off (false), or back to the environment (null).</summary>
    internal static void Override(bool? enabled) => _override = enabled;
}
