using System.Runtime.Versioning;

// Core talks to iphlpapi (route/ARP tables) and the Windows ping stack, so the whole
// assembly is Windows-only. Marking it here silences CA1416 for callers inside this
// project and tells consumers (the WinUI app, the test project) what to expect.
[assembly: SupportedOSPlatform("windows")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("NetMonitor.Core.Tests")]
