---
permalink: /privacy/
---
# Privacy Policy — LANMirror

**Last updated:** December 2026

LANMirror ("the app") is a local network monitor for Windows. This policy
explains, in plain language, exactly what the app stores, what leaves your
machine, and what never happens. If anything here is unclear, please email
me (see [Contact](#contact)) — transparency is the point of this document.

## Short version

- Everything the app stores stays **on your computer**.
- There is **no telemetry, no analytics, no accounts, no crash uploads**.
- The app makes outbound network requests to **exactly four destinations**
  (one of them only as a speed-test fallback), described in detail below.
- Your data is never sold, shared, or transmitted to the app author.

## What is stored on your device

| Where | What |
|---|---|
| `%LOCALAPPDATA%\NetMonitor\netmonitor.db` | History: devices you have seen, online/offline events, observed traffic samples, speed-test results (SQLite) |
| `%LOCALAPPDATA%\NetMonitor\settings.json` | Preferences: theme, language, scan/sniff options, retention |
| `%TEMP%\netmonitor_crash.log` | Local error log, written only if the app crashes; never uploaded anywhere |
| CSV files you export | Written only to the folder you pick in the History page |

You can delete all of it at any time by deleting those files — the app works
fine with a fresh start. Uninstalling the app does not delete these files;
delete them manually if you want a complete removal.

## What leaves your machine (exactly four things)

### 1. Public IP lookup — `api.ipify.org`

- **When:** automatically, to show your public IP on the Dashboard.
- **What is sent:** an HTTPS request containing only your IP address (the
  request itself reveals your IP to ipify, which is the whole point).
- **What is requested:** your public IP, nothing else — no geolocation, no
  ISP data, no identifiers.
- **ipify's own policy:** the service is open source and states that no
  visitor information is ever logged.

### 2. Speed test — `speed.cloudflare.com`, with M-Lab as fallback

- **When:** only when you press **Run** on the Speed test page. Never
  automatically, never in the background.
- **What is sent:** download/upload measurement requests to Cloudflare's
  speed-test endpoints, plus latency probes to 1.1.1.1. The page always names
  the backend that answered ("Provider: …").
- **What Cloudflare receives:** your IP address (Cloudflare truncates it to
  /24 for IPv4 and /48 for IPv6) and the measurement results. Cloudflare
  collects anonymized results for aggregated Internet-quality research and
  states it never sells this data. See
  [Cloudflare's speed test about page](https://speed.cloudflare.com/about).
- **Fallback:** if Cloudflare refuses the request, times out or rate-limits,
  the same measurement runs against M-Lab's ndt7 servers instead. The app asks
  `locate.measurementlab.net` for the nearest server, then measures over it.
  **What M-Lab receives:** your IP address, the measurement result, and a
  session access token that identifies the test as coming from this app. M-Lab
  is an open research platform, so that measurement becomes part of its
  **public dataset**, released under [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/)
  and published to BigQuery/Cloud Storage within about a day. M-Lab explicitly
  supports third-party clients (including closed-source ones) and requires
  user consent — this sentence is that consent. See M-Lab's
  [FAQ](https://www.measurementlab.net/frequently-asked-questions) and
  [Acceptable Use Policy](https://www.measurementlab.net/aup).
- **How often:** at most 10 measured runs per calendar day (changeable in
  Settings) with a 30-second cooldown between runs, so repeated clicks cannot
  hammer either service. The counters live only in your local `settings.json`,
  and a run that measured nothing does not consume the daily cap.

### 3. Local network traffic — your own LAN

- **When:** device discovery and naming (active scans and, optionally,
  passive sniffing while you are on the Devices page).
- **What is sent:** ARP/ping probes, SSDP (UPnP), LLMNR, NetBIOS, mDNS and
  DNS queries **to your router and devices on your local network only**.
- **Where they go:** your router's DHCP table, local device name services,
  and your configured DNS resolver — never to the app author.

That is the complete list. The app contains no other code that opens an
outbound connection.

## What the app never does

- No telemetry, analytics, crash reporting, or usage statistics
- No accounts, login, or identity of any kind
- No advertising IDs, trackers, fingerprints, or cookies
- No collection of the contents of your network traffic (sniffing counts
  packets/bytes and reads local name announcements — not payloads)
- No selling, sharing, or transmission of your data to third parties
  (including the author)

## Optional component: Npcap

Packet sniffing requires [Npcap](https://npcap.com/), a third-party packet
capture library. **LANMirror does not bundle, install, or redistribute
Npcap.** If you want sniffing, you install Npcap yourself from npcap.com,
under its own license terms. Without Npcap, every other feature of the app
works unchanged. LANMirror only *checks whether Npcap is present*.

## Embedded data: IEEE OUI vendor database

The app embeds a vendor lookup table derived from the IEEE public OUI
listing (`standards-oui.ieee.org`). IEEE does not assert copyright over this
listing or restrict its redistribution. It is used only to display vendor
names for MAC addresses on your own screen; nothing is sent anywhere.

## Children's privacy

The app is a general-purpose network tool and is not directed at children.
Since it collects no personal data at all, no additional protections apply.

## Changes to this policy

If the app's behavior ever changes (for example, a new outbound service),
this document will be updated **before** the change ships, and the
"Last updated" date will be revised. The policy in the repository is the
authoritative, current version.

## Contact

Questions, concerns, or requests about privacy:

**Email:** clavdeveloper@gmail.com

— Cleymer Avila, author of LANMirror
