# LANMirror (desktop)

A Windows 10 (1809+) / Windows 11 desktop app (WinUI 3 / C#) for
understanding your home network: internet connection info and every device on
the LAN. It is a full port of the Python `netmon` prototype in
`../net-monitor`, with packet sniffing added (where Npcap is installed) on top
of what the prototype could do.

The product name is **LANMirror** (Store name: *LANMirror - Local Network
Monitor*); the code base keeps the historical `NetMonitor.*` namespaces and
paths internally.

**Privacy & licensing:** [Privacy policy](https://cleymeravila.github.io/lanmirror/privacy)
· [Third-party notices](https://cleymeravila.github.io/lanmirror/third-party)
(source: [`PRIVACY.md`](PRIVACY.md), [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md)).
The source is visible for transparency but **not released under an open-source
license** — all rights reserved.

## Pages

- **Dashboard** — active adapter, IPv4/gateway/DNS/MAC, public IP, gateway
  latency/jitter/loss, live throughput chart, and processes ranked by active
  connections.
- **Devices** — full subnet scan: ping sweep + ARP merge, then SSDP (UPnP
  friendlyName), LLMNR, NetBIOS, mDNS, and reverse DNS **asked directly at the
  router**, whose DHCP table yields the names users and factories actually set
  (`TV de Sala`, `Redmi-A3`, `moto-g04s`); advertised services; OUI vendors
  from the **embedded IEEE database** (offline); heuristic device type. Naming
  has a retry pass and
  falls back to last-known history, because Wi-Fi multicast replies are lossy.
  Optional **observed-traffic sniffing** (Npcap) counts packets/bytes per
  device *and learns names passively* from mDNS/LLMNR/NetBIOS announcements.
- **History** — SQLite-backed known devices, online/offline events, traffic
  samples, sniffed activity and speed-test results, with range filter and CSV
  export (one file per table).
- **Speed test** — ping + download + upload against public backends:
  `speed.cloudflare.com` first, M-Lab's ndt7 servers as an automatic fallback
  (the page names whichever one answered). The payload adapts to the link (a
  5 MB probe first, the full size only when it fits the deadline), failures
  report their real cause — timeout, HTTP 403/429, no connection — instead of a
  bare "failed", runs that measured nothing are not stored, and every run is
  capped (10/day by default plus a 30 s cooldown, both configurable) so the
  client never earns a rate limit.
- **Settings** — theme (follow Windows / light / dark, applied instantly and
  remembered), language (System / English / Español, restart to apply),
  auto-scan, sniff-by-default, history retention, speed-test payload size and
  daily cap, Npcap availability check, database/settings paths.

## Honest limitations (by design)

- **Per-device bandwidth is not observable** from a non-gateway host on a
  switched network. The Devices page therefore shows *observed* traffic (only
  while sniffing, and only broadcast/multicast plus traffic to/from this PC),
  and labels it as such everywhere.
- **Per-process bandwidth** has no Windows API without ETW tracing, so the
  Dashboard ranks processes by *active connections* (IP Helper owner-PID
  tables) and says so.
- Device **type is a heuristic** from hostname/vendor/services; the evidence
  is shown next to it.
- Vendor names are the IEEE registry's official organization names (refreshed
  manually with `tools/update-oui.ps1`), which can be wordier than the
  shortened forms the old online APIs returned.

## Privacy — what leaves your machine

Vendor lookup is completely offline: the IEEE MA-L (OUI) database ships
**inside the executable** (`src/NetMonitor.Core/Data/oui.csv.gz`, ~40k
entries, refreshed with `tools/update-oui.ps1`), so MAC addresses never leave
the machine — no third-party API, no rate limits, no commercial-use terms.
OUI data © IEEE, from `standards-oui.ieee.org`.

The only outbound requests are:

| Request | To | Why |
|---|---|---|
| Public IP check | `api.ipify.org` | shows your public address (IP only — no geo or ISP data is requested) |
| Speed test | `speed.cloudflare.com`, falling back to M-Lab ndt7 (`locate.measurementlab.net`, then the nearest server) | download/upload measurement, only when you press Run |
| LAN traffic | your router and local devices | SSDP/DNS/LLMNR/mDNS naming, ARP/ping discovery |

There is no telemetry, no analytics and no account. Everything else stays on
the device.

## Data locations

| File | Purpose |
|---|---|
| `%LOCALAPPDATA%\NetMonitor\netmonitor.db` | SQLite history (fresh DB; the Python `netmon.db` is never reused) |
| `%LOCALAPPDATA%\NetMonitor\settings.json` | User preferences |

## Windows versions

Runs on **Windows 10 version 1809 (build 17763) and later, plus Windows 11**.
The floor is `TargetPlatformMinVersion` in `NetMonitor.App.csproj` (it matches
the Windows App SDK's own minimum); the `net10.0-windows10.0.26100.0` target
framework is only the compile-time API surface and does not restrict the
audience.

Windows 10 gets a desktop-acrylic backdrop instead of Windows 11's Mica
(chosen by build number at startup); everything else is identical.

Smoke-test checklist for a Windows 10 machine (a VM is fine):

1. App launches; title bar and sidebar show the LANMirror icon.
2. Dashboard: adapter info, ping and throughput chart update.
3. Settings → theme switches light/dark and persists across restart.
4. Devices → scan finds hosts; names *and* vendors fill in (offline OUI).
5. History → CSV export folder picker opens and writes files.
6. Speed test completes download + upload.
7. Optional: with Npcap installed, the sniff toggle works.

## Languages

The app ships in **English** and **Spanish** (neutral Spanish, not tied to a
region). By default it follows Windows' preferred UI language; **Settings →
Idioma** lets you force English or Español. The choice is saved immediately
and takes effect after a restart — the app offers a one-click restart.

- UI text lives in `src/NetMonitor.App/Strings/en-US/Resources.resw` (the
  default language; the folder name must stay `en-US`) and
  `Strings/es/Resources.resw`. XAML uses `x:Uid`; view models call
  `L.Get` / `L.Format`.
- A few user-facing strings originate in Core (device kinds, scan progress,
  packet-capture errors, history event codes). Core stays English; they are
  translated at the display boundary by `CoreText`
  (`src/NetMonitor.Core/Localization/CoreText.cs`).
- CSV export headers deliberately stay in English so scripts and spreadsheets
  remain stable.

To add a language: copy `Strings/en-US` to `Strings/<tag>`, translate the
values keeping keys and `{0}` placeholders identical, and extend the language
list in `App.xaml.cs` / `SettingsViewModel.cs` (plus `CoreText`, which today
maps English ↔ Spanish). The parity tests fail on missing keys, blank values,
mismatched placeholders, or keys used in code that have no resource entry.

## Build and run

Requires the .NET 10 SDK (Windows 10 or 11; the WinUI workload is only needed
for the Visual Studio designer — the app builds and runs without it).

```powershell
dotnet build NetMonitor.slnx
dotnet test tests\NetMonitor.Core.Tests\NetMonitor.Core.Tests.csproj
.\src\NetMonitor.App\bin\Debug\net10.0-windows10.0.26100.0\LANMirror.exe
```

Optional: install [Npcap](https://npcap.com/) to enable observed-traffic
sniffing on the Devices page. Without it, everything else works unchanged and
the sniff toggle explains why it is unavailable.

## Get the .exe (run without `dotnet`)

A ready-to-run, self-contained build is produced with one command — no .NET
runtime needs to be installed on the machine that runs it:

```powershell
dotnet publish src\NetMonitor.App\NetMonitor.App.csproj -c Release -r win-x64 --self-contained true -o publish
```

Then copy the whole `publish\` folder anywhere and double-click
**`publish\LANMirror.exe`**. (The folder must travel as a whole: the exe
loads its libraries from beside itself. First launch may ask Windows Firewall
for permission — choose *Allow* so discovery/sniffing can see the network.)

Windows will show a one-time SmartScreen notice for an unsigned app: choose
*More info* → *Run anyway*.

## Microsoft Store package (MSIX)

`tools\make-package.ps1` builds the Store-ready packages for **x64 and ARM64**
(self-contained .NET, Windows App SDK as a framework dependency):

```powershell
powershell -ExecutionPolicy Bypass -File tools\make-package.ps1 -CreateTestCert   # first run only
```

Output:

- `build\msix\NetMonitor.App_1.0.2.0_x64.msix` / `..._arm64.msix` — per-arch
  packages, signed with the local test certificate;
- `build\bundle\NetMonitor.App_1.0.2.0_x64_arm64.msixbundle` — multi-arch
  bundle (the upload artifact for Partner Center).

The first run creates a self-signed test certificate (`CN=LANMirror Test`) in
the current user's store; the pfx lands in `build\` (git-ignored). Partner
Center **re-signs** uploaded packages with the Store certificate, so before
uploading set the `Publisher` in `src\NetMonitor.App\Package.appxmanifest` to
the Publisher ID shown in Partner Center (Account → App identity). The
`Identity Name` (`ClavDev.LANMirror-LocalNetworkMonitor`) must be reserved there first.

To test-install a package locally, trust the test certificate machine-wide
once (elevated): `certutil -addstore Root <cer>`, then `Add-AppxPackage` with
the WASDK dependency from `AppPackages\...\Dependencies\`.

## Demo mode (Store screenshots)

Setting the environment variable `LANMIRROR_DEMO=1` switches the app to
canned, entirely fictional data: a made-up `192.168.1.0/24` LAN, public
addresses from the RFC 5737/3849 documentation ranges, synthetic traffic
counters, and an in-memory history database seeded with fake scans and speed
tests. It exists so the Microsoft Store screenshots never expose a real
network (IPs, MACs, hostnames, DNS, public IP, processes).

Demo mode is enabled **only** by that environment variable — never by
settings.json, and never by the shipped package — so a normal run cannot
switch it on by accident. While it is on, the app performs no network
activity at all: adapters are not enumerated, no packets are sent, no
capture device is opened, and the user's real `netmonitor.db` is untouched.

```powershell
$env:LANMIRROR_DEMO = "1"
.\src\NetMonitor.App\bin\Debug\net10.0-windows10.0.26100.0\LANMirror.exe
```

## Layout

- `src/NetMonitor.Core` — all logic, no UI dependencies: adapter inspection,
  discovery/naming/enrichment, connectivity (public IP, ping, speed test,
  rate metering), process connections, packet sniffing, SQLite storage.
- `src/NetMonitor.App` — WinUI 3 shell (NavigationView + pages) and MVVM
  view-models (CommunityToolkit.Mvvm).
- `tests/NetMonitor.Core.Tests` — xUnit tests for CIDR math, enrichment, the
  embedded IEEE OUI database, DNS packets, storage/CSV, sniff parsing, process
  tables, and localization resource parity (keys, placeholders, `CoreText`).
- `tools/` — data and asset generators: `update-oui.ps1` (refresh the IEEE
  vendor database), `makeicon.ps1` (regenerate the LANMirror icon set from
  `Assets/imported_assets/LANMirror-Master-1024.png`).
