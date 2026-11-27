# Owner smoke checklist — v2.9.0 RC

About ten minutes. Install the release candidate, then check each item in
order. Every item either works, or fails *visibly* — a blank, silent page
is always a bug. If anything fails, use "Copy diagnostics bundle"
(System Status) and send the result before anything else is changed.

1. Install the v2.9.0 RC **over your existing 2.8.0 installation** (do not
   uninstall first). The app must start normally with your settings and
   history intact.
2. Open **Live Traffic**, press **Start**, and watch it for a while:
   **live data flows continuously for 5+ minutes with no stall and no
   restart**. (If a stall ever does happen, the watchdog restarts the
   pipeline by itself and System Status shows the watchdog event — note
   it and report it.)
3. With Live Traffic still running, open **Live Monitoring** and start
   monitoring too, then open **Tools** and run a tool:
   **several sections running together stay responsive** — no
   multi-second freezes when switching between them.
4. Go back to **Live Monitoring**:
   **leaving and returning to Monitoring does not reset the charts** —
   the charts keep their type, range and data, with no jump/reset while
   they settle.
5. Open the **web dashboard** in a browser and go to the **Live Traffic**
   section: **web dashboard traffic section shows live packets** while
   capture runs on the desktop app (throughput chart, protocols and
   destinations updating).
6. Open **Multi-Target** (desktop), let it run a minute, leave the page
   and come back: **multi-target charts render persisted data** — the
   overlay chart and the per-row sparklines draw the history the app
   saved to disk, not just the live window.
7. Open **Tools** and run each tool's primary action once:
   **every tool runs** and produces output or a visible error — never
   silence.
8. On **Live Monitoring** (desktop), confirm
   **clock matches the system clock** — the chart axis time agrees with
   the Windows clock.
9. In **Live Monitoring**, try the new layout: switch the chart size
   presets (Compact / Comfortable / Large), drag a chart splitter, sort
   the targets grid by latency, and switch the events list to oldest
   first. Leave and return: your layout and sort choices are still
   applied.
10. In **Live Traffic**, set a filter (e.g. a protocol), then use
    **Save filtered (pcapng)** and re-open the file with **Open pcapng**:
    it must contain only the filtered packets. Select a conversation and
    use **Save flow (pcapng)** — the file holds just that conversation.
11. Open **Reports** and press **Weekly summary**: a weekly smart summary
    file is generated and listed. (It also generates by itself when a
    week has passed since the last one.)
12. Open **System Status**: the section health rows must read OK /
    Capturing / Stopped, the **watchdog health** row must show "no stall
    recorded this session" (or the last watchdog event, if item 2 noted
    one), and **Copy diagnostics bundle** must copy a readable report.
