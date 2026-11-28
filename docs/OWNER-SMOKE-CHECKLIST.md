# Owner smoke checklist — v3.0.0 RC (FINAL version)

Run on the **installed v3.0.0 RC** (installed over your existing
installation — your settings and database carry over; that is also
the upgrade check). Every item is mandatory; one failure blocks
publication. The build side never marks this passed on your behalf.

Build identity (fill from the delivery message): merge commit
`________`, installer SHA-256 `________`, size `________` bytes.

## 4.1 Live Traffic with Windscribe VPN
- [ ] Windscribe connected; start Live Traffic (adapter = Auto).
- [ ] Packets appear within ~5 s; the adapter named in the status
      line is the actual default-route adapter, with the right IP.
- [ ] Counts increase continuously for a full 5 minutes.
- [ ] No watchdog stalls, no restarts, no give-up banner
      (Diagnostics Log → Traffic).

## 4.2 Legend integrity
- [ ] Live Traffic, Live Monitoring and Multi-target charts: every
      series appears in the legend **exactly once**; no doubled
      area fills.

## 4.3 Chart boundaries and smoothing
- [ ] No line ever draws outside its plot frame (watch the
      Throughput chart on spikes).
- [ ] Smoothing never exceeds the data's own range; gaps in the
      data stay visibly broken (no line bridges a gap).

## 4.4 Axis and protocol labels
- [ ] Top-destinations chart: every IP label is readable, none
      printed over another.
- [ ] Protocol-share donut: labels never overlap (small window
      included — it may switch to legend-only, which is correct).

## 4.5 Web dashboard (monitoring RUNNING)
- [ ] Open the dashboard, start monitoring in the app first.
- [ ] Latency, Packet loss, Jitter, DNS, HTTP and Multi-target
      charts all draw live data.
- [ ] Stability gauge: the whole arc is inside its frame and the
      value sits centered.

## 4.6 Reports
- [ ] Comparison-session dropdowns show session **names** — no
      `SessionRow { ... }` text anywhere.
- [ ] Weekly summary and Generate buttons fully visible, not
      clipped.

## 4.7 Dark theme readability
- [ ] Dark theme at your normal brightness: secondary/muted text
      is readable everywhere (the automated ≥ 4.5:1 contrast gate
      passed in CI; this is the on-screen confirmation).

## 4.8 Empty monitoring state
- [ ] Before starting: Availability / Avg latency / Stability show
      "—" (not 100.0% / 0).
- [ ] Start/Pause/Stop buttons enable and disable with the actual
      state (stopped → only Start; running → Pause/Stop).

## 4.9 Multi-target layout
- [ ] Name and Host columns fully visible at your usual window
      size and at a narrow size.

## Also record (for the closure report)
- [ ] Cold start: after a Windows restart, launch the app and note
      the Diagnostics Log line "main window ready in … ms".
- [ ] Warm start: close and relaunch; note the same line again.
- [ ] The Diagnostics Log's Traffic category: note whether the
      "Destination enrichment exceeded 10 s" warning appears, and
      roughly how often (this feeds the §3.5 disposition).

Verdict: PASS / FAIL (list failures with screenshots) — publication
happens only on an explicit full PASS from the owner.
