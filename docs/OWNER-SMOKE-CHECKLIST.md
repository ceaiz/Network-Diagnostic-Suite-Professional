# Owner smoke checklist — v2.8.0 RC

About five minutes. Install the release candidate, then check each item in
order. Every item either works, or fails *visibly* — a blank, silent page is
always a bug. If anything fails, use "Copy diagnostics bundle" (item 9) and
send the result before anything else is changed.

1. Install the v2.8.0 RC **over your existing 2.7.0 installation** (do not
   uninstall first). The app must start normally with your settings and
   history intact.
2. Open **Live Traffic**, press **Start**, and confirm packets appear in the
   list within a few seconds and the charts move. If anything fails, an
   error banner must be visible at the top of the section — never a blank
   page.
3. Open **Tools** and run each tool's primary action once (Ping and DNS
   Lookup are enough for a quick pass). Every tool must produce output or a
   visible error — never silence.
4. Open **Multi-Target**, let it run a minute, then check the charts: the
   combined chart under the grid must draw your targets' latency history,
   and each grid row must show its small sparkline. This data comes from
   what the app saved to disk, so it must still be there after you leave
   the page and come back.
5. Open **Live Monitoring** and look at the gauge panel: it must open and
   draw with **no error popup**. (This is the old "Date axis must have a
   ITickGenerator generator" bug — any popup here means it is back.)
6. Open the **web dashboard** in a browser and go to the **Live Traffic**
   section: it must show live traffic (throughput chart, protocols,
   destinations) while capture is running on the desktop app. Also check
   the web **Live Monitoring** view: the multi-target grid must show the
   same history as the desktop.
7. On **Live Monitoring** (desktop), start monitoring and confirm the chart
   clock matches the Windows system clock.
8. Open **Settings → Multi-Target**, click into the targets grid, and type
   a new target. The typed value must be accepted on save (or rejected with
   a clear message if the host is invalid) — the cell must take your typing.
9. Open **System Status**: the section health rows (Live Traffic, Tools
   services, capture self-check) must read OK / Capturing / Stopped, and
   the **Copy diagnostics bundle** button must copy a readable report —
   paste it into any text editor to confirm.
