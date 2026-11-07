# Known limitations

Honest, verifiable limitations — the application never claims more than it measures.

## Platform

- The GUI runs on **Windows 10/11 only** (WPF). Non-Windows machines can build and run the test
  suite, and all non-GUI projects (`net10.0`) are cross-platform.
- Wi-Fi details come from `netsh wlan show interfaces`; localized Windows output or missing fields
  are reported as "Not Available".

## Diagnostics

- **ICMP failure is not proof of unreachability.** Firewalls commonly drop ICMP; ping/LAN/MTU
  results state this explicitly.
- **Traceroute gaps are common.** Routers that drop ICMP time-exceeded appear as timeout hops;
  the analytics engine phrases route findings cautiously (confidence ≤ 50-70%).
- **Path-MTU estimation** is ICMP-DF based and inconclusive when ICMP is filtered; it is not a
  substitute for packet capture or router PMTUD telemetry.
- **IPv6 traceroute** works where the local stack and path support ICMPv6 TTL expiry; some IPv6
  paths return no expiry messages at all.
- **DNS benchmark** compares the four resolvers configured in Settings (default: System,
  Cloudflare, Google, Quad9). Cached results are not isolated (no per-query cache flush), so
  "System" is often faster on repeat runs.
- **Bandwidth test** uses `speed.cloudflare.com`; enterprise networks may block it. Transfer size
  is capped (1-100 MB per direction) and disclosed before running.
- **Port scan** is TCP-connect based: firewalls that drop instead of reject produce `Timeout`
  rather than a definitive `Closed`.
- **LAN discovery** shows vendor names as unavailable (no OUI database is bundled) and scans at
  most the local /24 by design.

## Monitoring

- A paused monitor loop does not collect; availability windows during pause are simply absent.
- Latency/loss/jitter alerts fire on threshold **crossing** only, so a sustained breach raises one
  alert (by design; check the timeline for the outage window).

## Reports and charts

- PDF generation uses QuestPDF's Community license — verify your usage complies with its terms.
- Chart PNGs embedded in PDF/HTML are rendered headlessly; interactive chart export (PNG/SVG) uses
  ScottPlot's exporters. SVG export depends on the chart contents and may be unsupported for some
  plots; the button surfaces the error instead of failing silently.
- The Comparison report compares aggregate statistics of the two most recent sessions.

## Verification boundary

- This source tree was **compiled and unit/integration/performance-tested on Linux with the
  .NET 10 SDK** (35/35 tests passing at packaging time). The WPF runtime behaviors — window
  launch, theme switching, chart rendering on screen — require a Windows machine and were
  verified only by compilation and code review. Run `scripts\Build-And-Run.bat` on Windows first.
