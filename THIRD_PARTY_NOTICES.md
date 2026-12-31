---
permalink: /third-party/
---
# Third-Party Notices — LANMirror

This document lists every third-party component, data source, and network
service LANMirror uses or references, with license/usage terms verified in
December 2026. The short version: **everything used commercially has been
checked, and nothing is redistributed in a way its license forbids.**

## Network services the app talks to

| Service | Used for | When | Terms (verified) |
|---|---|---|---|
| [ipify](https://www.ipify.org) — `api.ipify.org` | Public IP display | Automatically on Dashboard | Free, unlimited use ("millions of requests per minute"), open source, **no visitor information ever logged**. No commercial-use restriction. |
| [Cloudflare Speed Test](https://speed.cloudflare.com) — `speed.cloudflare.com` | Download/upload/latency measurement | Only when the user presses **Run** | Measurement endpoints are openly documented; Cloudflare states it is *increasing third-party use* of the Network Quality API. Cloudflare collects anonymized results (IP truncated to /24) for Internet-quality research and never sells them. Disclosed in [PRIVACY.md](PRIVACY.md). |
| [Measurement Lab](https://www.measurementlab.net) — `locate.measurementlab.net` + the nearest ndt7 server | Fallback download/upload measurement (ndt7 over WebSocket) when Cloudflare refuses, times out or rate-limits | Only when the user presses **Run** and the first backend failed | M-Lab is an open platform that explicitly welcomes third-party clients, commercial and closed source included, under its [Acceptable Use Policy](https://www.measurementlab.net/aup) — which requires **user consent**, given in [PRIVACY.md](PRIVACY.md). Discovery uses the documented [Locate API v2](https://www.measurementlab.net/develop/locate-v2). Every measurement joins M-Lab's public dataset, released under [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/). |
| Local network (router, LAN devices) | Discovery/naming: ARP, ping, SSDP, LLMNR, NetBIOS, mDNS, DNS | During scans on the Devices page | Standard local-network protocols; traffic never leaves the LAN (beyond your configured DNS resolver). |

The app makes **no other outbound requests**. No telemetry, no analytics,
no crash-reporting services.

## Optional third-party software (not bundled)

| Component | Relationship | Terms (verified) |
|---|---|---|
| [Npcap](https://npcap.com) | **Detected only.** LANMirror checks whether Npcap is installed so the sniff toggle can explain itself. The user installs Npcap separately from npcap.com if they want packet sniffing. **LANMirror never bundles, installs, or redistributes Npcap.** | Npcap Free License: use on up to 5 systems, **no redistribution** (exceptions: use alongside Nmap/Wireshark/Defender for Identity). Redistribution would require a paid Npcap OEM license — which is exactly why LANMirror does *not* redistribute it. Detection alone does not require a license. |

## Embedded data files

| Data | Source | Terms (verified) |
|---|---|---|
| `src/NetMonitor.Core/Data/oui.csv.gz` (vendor lookup, ~40k entries) | IEEE public OUI listing, `standards-oui.ieee.org` | **IEEE does not assert copyright** in the OUI public listing and does not restrict its redistribution (documented in Debian/Ubuntu `ieee-data` copyright). IEEE encourages obtaining it directly from them and keeping it current — done via `tools/update-oui.ps1`. Attribution: OUI data © IEEE, from standards-oui.ieee.org. |

## Build-time dependencies (shipped with the app)

| Component | License |
|---|---|
| [.NET SDK / runtime](https://github.com/dotnet/runtime) | MIT |
| [Windows App SDK](https://github.com/microsoft/WindowsAppSDK) (WinUI 3) | MIT |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | MIT |
| xUnit (tests only, not shipped) | Apache-2.0 |

The self-contained publish bundle includes the .NET runtime (MIT-licensed);
this is permitted by its license.

## Data source refresh

- OUI vendor database: `tools/update-oui.ps1` (manual refresh from IEEE)
- Brand icon set: `tools/makeicon.ps1` (generated from the project's own
  master artwork in `src/NetMonitor.App/Assets/imported_assets/`)

## Summary of commercial-use status

- **ipify**: free, unlimited, commercial use fine ✅
- **Cloudflare speed test**: third-party use supported; results collection
  disclosed in the privacy policy ✅
- **M-Lab ndt7**: third-party clients explicitly allowed (AUP requires user
  consent, which the privacy policy gives); measurements are CC0 open data ✅
- **Npcap**: no license issue because it is never redistributed —
  detection only ✅
- **IEEE OUI**: public domain, redistribution unrestricted ✅
- **.NET / WinUI / CommunityToolkit**: MIT, redistribution allowed ✅
