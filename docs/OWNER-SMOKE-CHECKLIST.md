# Owner smoke checklist — v2.9.2

About five minutes. This hotfix answers the five defects in your
2.9.1 RC smoke report — check exactly those things. Every failure
mode now fails *visibly*: a blank, silent page is always a bug. If
anything fails, use "Copy diagnostics bundle" (System Status) and
send the result before anything else is changed.

1. Install v2.9.2 **over your existing 2.9.1 installation** (do not
   uninstall first). The app must start normally with your settings
   and history intact.
2. **Live Traffic behind the VPN** — with the VPN ON: Live Traffic
   shows packets within ~5 s of Start and keeps growing for a full
   5 minutes — zero watchdog give-ups. The Inspector shows the
   selected adapter's name + IP, and the adapter dropdown lists the
   candidates. (If no adapter carries traffic, the page must say so
   in words — "No packets seen on <adapter>…" — not spin silently.)
3. **Web dashboard charts draw the live series** — with monitoring
   running, open the web dashboard: the Latency / Packet loss /
   Stability charts draw the live data; the gauge renders as a
   correct arc. (If a chart ever cannot draw, a visible error bar
   says why — send a screenshot of it.)
4. **Monitoring page layout** — no overlapping or cut-off panels;
   the Multi-target grid's Name and Host columns are visible.
5. **Desktop Multi-target latency chart** — no smoothing loops or
   overshoot below 0; no line drawn across long gaps.
