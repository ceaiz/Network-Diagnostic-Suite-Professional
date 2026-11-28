# User Manual — Network Diagnostic Suite Professional 3.0.0 (EN)

Version 3.0.0 is the final version. The diagnostic engine is the
proven 2.9.x engine; what changed is everything you see: the shell,
every chart, and the web dashboard were rebuilt on one shared chart
component with strict correctness rules.

## What the app does

- **Live monitoring** — latency, packet loss, jitter, DNS and HTTP
  response against your targets, with a stability score and gauge.
- **Multi-target monitoring** — watch several hosts at once; each
  target is one chart series, listed once in the legend.
- **Live Traffic Inspector** — packet capture per adapter with
  throughput, per-process traffic, protocol share and top
  destinations (with reverse-DNS/GeoIP enrichment).
- **Web dashboard** — the same live data in your browser (local
  network, token-protected), with the same charts and gauge.
- **History & reports** — past sessions, comparisons between
  sessions, weekly summaries and exports.
- **Tools** — ping/traceroute/DNS/port and related diagnostics.

## What's new in 3.0.0 (what you will notice)

- **Legends are exact.** Every series appears once. If you ever see
  a duplicated legend entry again, that is a bug — report it with a
  screenshot.
- **Lines stay inside their charts.** Smoothing can no longer push
  a line past the data's real range or out of the frame, and gaps
  in the data stay visibly broken instead of being bridged.
- **The gauge fits.** The stability/latency gauge arc is fully
  inside its frame at any window size, with the value centered.
- **Readable dark theme.** Secondary text was brightened and is
  verified by an automated contrast check (WCAG ≥ 4.5:1); you
  should not need to raise screen brightness to read it.
- **Labels never collide.** Chart axis labels rotate or step aside
  instead of printing over each other; the protocol donut moves
  labels apart or switches to a legend on small windows.
- **Dropdowns show names.** Session pickers show session names
  (previously some showed raw internal text).
- **Honest empty states.** With no samples yet, statistics show
  "—" instead of misleading numbers, and buttons enable/disable
  with the real monitoring state.

## Everyday use

1. **Monitoring:** open Monitoring, confirm the interval and
   targets, press Start. Pause/Resume/Stop follow the state.
2. **Live Traffic:** open Traffic Inspector, leave the adapter on
   **Auto (recommended)** — it picks the adapter that owns the
   default route (the right choice behind a VPN). Pick a specific
   adapter from the dropdown only if Auto chooses wrong; the status
   line always names the adapter and address actually in use.
   Run the app as administrator if capture cannot start (Npcap).
3. **Web dashboard:** enable it in Settings, open the shown local
   address in your browser (keep the token private). Start
   monitoring in the app to see live charts.
4. **Reports:** pick two sessions by name to compare; Weekly
   summary and Generate sit at the right of the Reports page.
5. **Themes:** switch Dark/Light in Settings; charts follow the
   theme immediately.

## Troubleshooting

- **No packets in Live Traffic:** check the status line — if it
  says no traffic is arriving on the selected adapter, switch to
  Auto or pick the VPN adapter explicitly; make sure Npcap is
  installed (WinPcap-compatible mode) and try running as
  administrator.
- **A chart looks wrong:** note the page, the chart and the time,
  and take a screenshot — in 3.0.0 every chart defect class from
  earlier versions has an automated regression test, so a new
  sighting is valuable evidence.
- **"Destination enrichment exceeded 10 s"** in the Diagnostics
  Log: reverse-DNS lookups for top destinations are timing out
  (common behind VPNs with slow resolvers). Traffic capture and
  charts are unaffected; the enrichment retries on the next tick.
  This message's disposition is a documented open item — see
  docs/LIMITATIONS.md (§3.5).
- **Diagnostics bundle:** when support asks for evidence, use the
  app's diagnostics export — it contains the pipeline counters the
  watchdog sees.

## Data & upgrades

Settings and the database carry over from 2.9.x unchanged (schema
v5; 3.0.0 performs no migration). Uninstalling keeps your data
unless you delete the app-data folder yourself.
