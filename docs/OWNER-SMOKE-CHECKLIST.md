# Owner smoke checklist — v2.9.1

About five minutes. This hotfix answers the four defects in your
2.9.0 smoke report — check exactly those four things. Every item
either works, or fails *visibly* — a blank, silent page is always a
bug. If anything fails, use "Copy diagnostics bundle" (System Status)
and send the result before anything else is changed; for item 1, also
note that the watchdog now auto-saves a bundle into Exports when it
gives up.

1. Install v2.9.1 **over your existing 2.9.0 installation** (do not
   uninstall first). The app must start normally with your settings
   and history intact.
2. **Live Traffic grows continuously for 5+ minutes with zero watchdog give-ups**
   — open Live Traffic, press Start, and watch: the packet count keeps
   growing the whole time. (If a stall ever does happen, the watchdog
   rebuilds the pipeline by itself and the Diagnostics Log shows the
   stage counters — send the bundle.)
3. **Web dashboard charts draw the live series**
   — with monitoring running, open the web dashboard: the Latency,
   Packet loss and Stability charts draw the live data, not just the
   stat cards.
4. **The gauge renders as a proper arc**
   — on the web dashboard, the Stability gauge is a complete arc
   inside its frame (not two edge slivers).
5. **Monitoring page shows no overlapping/clipped panels**
   — open Live Monitoring and System Status: the title does not touch
   the Interval field or buttons, the chart toolbar is fully visible,
   the bottom gauge chart can be scrolled into view, the right-hand
   panels are complete, and on System Status the "Capture service
   construction (self-check)" label does not collide with its OK
   value.
