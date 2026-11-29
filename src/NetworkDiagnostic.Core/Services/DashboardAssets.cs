namespace NetworkDiagnostic.Core.Services;

/// <summary>
/// Embedded assets for the local web dashboard: a single-page app served from memory.
/// v2.3.0: moved from the GUI project to Core so the headless Windows Service
/// host serves the exact same SPA as the desktop app (previously it could only
/// serve a minimal status page because the assets lived in the GUI assembly).
/// It never reloads the page — live data arrives over Server-Sent Events and is rendered
/// into canvas charts. The visual language mirrors the WPF dark theme.
///
/// v1.7.0: nav/brand icons are inline SVG (the old icon-font glyphs rendered as
/// empty boxes on Android and other non-Windows browsers); charts have hover tooltips and
/// a 10 min / 1 h / 6 h window selector; Live Monitoring can start/stop the engine via
/// POST /api/monitoring/start|stop; a banner shows when the SSE feed drops.
/// </summary>
public static class DashboardAssets
{
    public const string Html = """
<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<meta name="theme-color" content="#10161F">
<link rel="manifest" href="/manifest.webmanifest">
<link rel="icon" type="image/png" href="/icon.png">
<link rel="apple-touch-icon" href="/icon.png">
<title>Network Diagnostic Suite Professional</title>
<style>
/* v2.8.0 (Part D): these tokens ARE Core's ChartPalette values (the single
   design-language source the desktop ScottPlot charts consume via
   PlotTheme) — GuiAssetTests pins the literals so the two cannot drift. */
:root{
  --window:#10161F; --sidebar:#0B1017; --card:#172130; --card-border:#263449;
  --text:#E7EEF7; --text2:#A9BCD2; --accent:#3E93DD; --accent2:#5CA9EC;
  --good:#37B26C; --warn:#D9A13B; --bad:#D95757; --info:#5B9BD5; --input:#131C29;
  --grid:#223046;
}
/* Light theme (v2.8.0): the same ChartPalette light tokens the desktop
   charts use, applied when the OS/browser prefers light. */
@media (prefers-color-scheme: light){
  :root{
    --window:#F4F7FB; --sidebar:#E8EEF5; --card:#FFFFFF; --card-border:#D5DEE9;
    --text:#17293C; --text2:#5C6C82; --input:#EDF2F8; --grid:#E0E7EF;
  }
  .nav button:hover{background:#DCE6F0} .nav button.active{background:#CFE0F0}
  .seg button.active{background:#CFE0F0}
  .chart-tip{background:#FFFFFF}
  th{background:#EDF2F8} th,td{border-bottom-color:#E0E7EF}
  .list .row{border-bottom-color:#E0E7EF}
}
*{box-sizing:border-box; margin:0; padding:0}
body{background:var(--window); color:var(--text); font:14px/1.5 "Segoe UI",system-ui,sans-serif;}
.app{display:flex; min-height:100vh;}
.sidebar{width:228px; background:var(--sidebar); padding:18px 12px; display:flex; flex-direction:column; gap:4px;}
.brand{display:flex; align-items:center; gap:10px; padding:6px 10px 16px;}
.brand .dot{width:34px;height:34px;border-radius:10px;background:linear-gradient(135deg,var(--accent),#7EC3F5);display:flex;align-items:center;justify-content:center;flex:none}
.brand .dot svg{width:20px;height:20px;stroke:#fff}
.brand h1{font-size:12.5px; letter-spacing:.06em; font-weight:600}
.nav{display:flex; flex-direction:column; gap:2px;}
.nav button{all:unset; cursor:pointer; display:flex; align-items:center; gap:11px; padding:9px 11px; border-radius:8px; color:var(--text2); font-size:13.5px; white-space:nowrap;}
.nav button:hover{background:#16202E; color:var(--text)}
.nav button.active{background:#1B2C41; color:var(--text)}
.nav button:focus-visible{outline:2px solid var(--accent2); outline-offset:1px}
.nav .icon{color:var(--accent); display:inline-flex; flex:none}
.nav .icon svg{width:17px; height:17px}
.conn{margin-top:auto; font-size:11.5px; color:var(--text2); padding:10px; border-top:1px solid var(--card-border); display:flex; gap:8px; align-items:center;}
.conn .lamp{width:9px;height:9px;border-radius:50%;background:var(--bad); flex:none}
.conn .lamp.on{background:var(--good); box-shadow:0 0 8px var(--good)}
main{flex:1; padding:20px 24px 40px; max-width:1280px; min-width:0;}
.view{display:none;} .view.active{display:block;}
h2{font-size:19px; margin-bottom:14px;}
.cards{display:grid; grid-template-columns:repeat(auto-fit,minmax(150px,1fr)); gap:12px; margin-bottom:18px;}
.card{background:var(--card); border:1px solid var(--card-border); border-radius:12px; padding:14px 16px;}
.card .k{font-size:11px; letter-spacing:.08em; color:var(--text2); text-transform:uppercase;}
.card .v{font-size:23px; font-weight:700; margin-top:5px;}
.card .v.good{color:var(--good)} .card .v.warn{color:var(--warn)} .card .v.bad{color:var(--bad)}
.chart{background:var(--card); border:1px solid var(--card-border); border-radius:12px; padding:14px 16px; margin-bottom:14px;}
.chart h3{font-size:13.5px; color:var(--text2); font-weight:600; margin-bottom:8px;}
.chart canvas{width:100%; height:170px; display:block; touch-action:manipulation}
.chart-tip{position:fixed; z-index:50; pointer-events:none; background:#0D141D; border:1px solid var(--card-border); border-radius:8px; padding:7px 10px; font-size:12px; box-shadow:0 6px 18px rgba(0,0,0,.5); max-width:260px}
.chart-tip[hidden]{display:none}
.chart-tip .tt-t{color:var(--text2); font-size:11px}
.chart-tip .tt-v{font-weight:700; margin-top:2px}
.list{background:var(--card); border:1px solid var(--card-border); border-radius:12px; padding:6px 4px; max-height:340px; overflow:auto;}
.list .row{padding:9px 12px; border-bottom:1px solid #1F2B3C; font-size:12.5px;}
.list .row:last-child{border-bottom:0}
.list .row .meta{color:var(--text2); font-size:11.5px;}
.badge{display:inline-block; padding:1px 8px; border-radius:5px; font-size:10.5px; font-weight:700; color:#fff; margin-right:8px}
.badge.Critical{background:var(--bad)} .badge.Warning{background:var(--warn)} .badge.Informational{background:var(--info)} .badge.Good{background:var(--good)}
table{width:100%; border-collapse:collapse; background:var(--card); border-radius:12px; overflow:hidden; font-size:12.5px}
th,td{padding:8px 12px; text-align:left; border-bottom:1px solid #1F2B3C; overflow-wrap:anywhere}
th{color:var(--text2); font-size:11px; text-transform:uppercase; letter-spacing:.06em; background:#141D2A}
tr.sel td{background:#1B2C41}
.table-scroll{overflow-x:auto; border-radius:12px}
.table-scroll table{min-width:560px}
a{color:var(--accent2); text-decoration:none} a:hover{text-decoration:underline}
.muted{color:var(--text2)}
.toolbar{display:flex; gap:10px; align-items:center; margin-bottom:14px; flex-wrap:wrap}
.toolbar .hint{font-size:12px; color:var(--text2)}
.btn{all:unset; cursor:pointer; padding:8px 16px; border-radius:8px; font-size:13px; font-weight:600; text-align:center; box-sizing:border-box}
.btn-primary{background:var(--accent); color:#fff}
.btn-primary:hover{background:#2F7FC4}
.btn-danger{background:#8C2F2F; color:#fff}
.btn-danger:hover{background:#A63A3A}
.btn:disabled{opacity:.45; cursor:not-allowed}
.btn:focus-visible{outline:2px solid var(--accent2); outline-offset:2px}
.ctl-error{background:#3A1D22; border:1px solid #7A3038; color:#F2A9B0; border-radius:8px; padding:9px 12px; font-size:12.5px; margin-bottom:14px}
.ctl-error[hidden]{display:none}
.seg{display:inline-flex; background:var(--input); border:1px solid var(--card-border); border-radius:8px; overflow:hidden}
.seg button{all:unset; cursor:pointer; padding:6px 12px; font-size:12.5px; color:var(--text2)}
.seg button:hover{color:var(--text)}
.seg button.active{background:#1B2C41; color:var(--text); font-weight:600}
.seg button:focus-visible{outline:2px solid var(--accent2); outline-offset:-2px}
.sse-banner{display:flex; gap:10px; align-items:center; background:#3A2A12; border:1px solid #7A5A1E; color:#F5D9A0; border-radius:10px; padding:10px 12px; margin-bottom:14px; font-size:13px; flex-wrap:wrap}
.sse-banner[hidden]{display:none}
.sse-banner .btn{background:#7A5A1E; color:#fff; padding:5px 12px; font-size:12px}
.spark{display:inline-block; vertical-align:middle}
.heat-legend{display:flex; gap:6px; align-items:center; font-size:11px; color:var(--text2); margin-top:6px}
.heat-legend .sw{width:14px; height:10px; border-radius:2px; display:inline-block}
@media (max-width:880px){
  .app{flex-direction:column}
  .sidebar{width:100%; flex-direction:row; align-items:center; overflow-x:auto; padding:10px}
  .brand{padding:0 10px 0 0} .brand h1{display:none}
  .nav{flex-direction:row;} .conn{display:none}
  main{padding:14px}
  .cards{grid-template-columns:repeat(2,1fr)}
  .chart canvas{height:150px}
  .toolbar .btn{flex:1}
  .sse-banner{font-size:12.5px}
}
@media (max-width:560px){
  main{padding:12px}
  h2{font-size:17px}
  .cards{gap:8px}
  .card{padding:11px 12px} .card .v{font-size:19px}
  .chart{padding:11px 12px} .chart canvas{height:140px}
  .nav button{font-size:12.5px; padding:8px 9px; gap:7px}
  .brand .dot{width:30px; height:30px}
}
</style>
</head>
<body>
<div class="app">
  <aside class="sidebar">
    <div class="brand"><div class="dot"><svg viewBox="0 0 24 24" fill="none" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M3 12h4l3-8 4 16 3-8h4"/></svg></div><h1>NETWORK DIAGNOSTIC SUITE</h1></div>
    <nav class="nav" id="nav">
      <button data-view="dashboard" class="active"><span class="icon"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><rect x="3" y="3" width="7" height="9" rx="1"/><rect x="14" y="3" width="7" height="5" rx="1"/><rect x="14" y="12" width="7" height="9" rx="1"/><rect x="3" y="16" width="7" height="5" rx="1"/></svg></span>Dashboard</button>
      <button data-view="monitoring"><span class="icon"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M3 12h4l3-8 4 16 3-8h4"/></svg></span>Live Monitoring</button>
      <button data-view="traffic"><span class="icon"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M4 17V7M9 17V4M14 17v-8M19 17V6"/><path d="M2 20h20"/></svg></span>Live Traffic</button>
      <button data-view="about"><span class="icon"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><circle cx="12" cy="12" r="9"/><path d="M12 11v5M12 8h.01"/></svg></span>About</button>
    </nav>
    <div class="conn"><span class="lamp" id="lamp"></span><span id="connText" aria-live="polite">connecting…</span></div>
  </aside>
  <main>
    <div class="sse-banner" id="sseBanner" hidden><span id="sseBannerText">Connection to the live feed was lost — retrying automatically…</span><button class="btn" id="sseRetry" type="button">Retry now</button></div>
    <div class="ctl-error" id="chartError" role="alert" hidden></div>
    <section class="view active" id="view-dashboard">
      <h2>Dashboard</h2>
      <div class="cards" id="statCards"></div>
      <div class="toolbar"><span class="hint">Window:</span><div class="seg" role="group" aria-label="Chart time window"><button type="button" data-mins="1">1m</button><button type="button" data-mins="5" class="active">5m</button><button type="button" data-mins="60">1h</button><button type="button" data-mins="1440">24h</button></div><span class="hint window-note"></span></div>
      <div class="chart"><h3>Internet latency (ms)</h3><canvas id="c-lat"></canvas></div>
      <div class="chart"><h3>Packet loss (%)</h3><canvas id="c-loss"></canvas></div>
      <div class="chart"><h3>Stability score</h3><canvas id="c-gauge" style="height:190px"></canvas></div>
    </section>
    <section class="view" id="view-monitoring">
      <h2>Live monitoring <span class="muted" id="monState" style="font-size:13px"></span></h2>
      <div class="toolbar">
        <button class="btn btn-primary" id="btnStart" type="button">Start monitoring</button>
        <button class="btn btn-danger" id="btnStop" type="button">Stop monitoring</button>
      </div>
      <div class="ctl-error" id="monCtlError" role="alert" hidden></div>
      <div class="card" style="margin-top:14px">
        <h3 style="margin-top:0">Quick tools</h3>
        <div class="toolbar">
          <select id="toolKind" aria-label="Quick tool">
            <option value="ping">Ping</option>
            <option value="dns">DNS lookup</option>
            <option value="http">HTTP check</option>
          </select>
          <input id="toolTarget" type="text" placeholder="Target (host, name or URL)" style="min-width:220px"/>
          <button class="btn" id="btnToolRun" type="button">Run</button>
        </div>
        <pre id="toolResult" class="muted" style="white-space:pre-wrap;font-size:12.5px" hidden></pre>
      </div>
      <div class="toolbar"><span class="hint">Window:</span><div class="seg" role="group" aria-label="Chart time window"><button type="button" data-mins="1">1m</button><button type="button" data-mins="5" class="active">5m</button><button type="button" data-mins="60">1h</button><button type="button" data-mins="1440">24h</button></div><span class="hint window-note"></span></div>
      <div class="chart"><h3>Internet latency (ms)</h3><canvas id="c-lat2"></canvas></div>
      <div class="chart"><h3>Packet loss (%)</h3><canvas id="c-loss2"></canvas></div>
      <div class="chart"><h3>Jitter (ms)</h3><canvas id="c-jit"></canvas></div>
      <div class="chart"><h3>DNS response (ms)</h3><canvas id="c-dns"></canvas></div>
      <div class="chart"><h3>HTTP response (HEAD) (ms)</h3><canvas id="c-http"></canvas></div>
      <h2 style="margin-top:20px">Multi-Target</h2>
      <div class="table-scroll"><table id="mtTable"><thead><tr><th>Target</th><th>Host</th><th>Status</th><th>Latency</th><th>Trend</th><th>Last checked</th></tr></thead><tbody></tbody></table></div>
      <div class="chart" style="margin-top:14px"><h3>Multi-target latency (ms)</h3><canvas id="c-mt"></canvas></div>
      <h2 style="margin-top:20px">Events</h2>
      <div class="list" id="eventList"></div>
    </section>
    <section class="view" id="view-traffic">
      <h2>Live Traffic</h2>
      <div class="muted" id="trafficNote" style="margin-bottom:12px"></div>
      <div class="chart"><h3>Throughput (bytes/s)</h3><canvas id="c-tput"></canvas></div>
      <div class="chart"><h3>Protocol share (bytes)</h3><canvas id="c-proto" style="height:190px"></canvas></div>
      <div class="chart"><h3>Top destinations (bytes)</h3><canvas id="c-dest" style="height:190px"></canvas></div>
      <div class="chart"><h3>Traffic by destination country (bytes)</h3><canvas id="c-country" style="height:190px"></canvas></div>
      <div class="chart"><h3>Traffic heatmap (bytes by hour of day)</h3><canvas id="c-heat" style="height:190px"></canvas><div class="heat-legend"><span>low</span><span class="sw" style="background:#1D4E6B"></span><span class="sw" style="background:#2E7D9E"></span><span class="sw" style="background:#37B26C"></span><span class="sw" style="background:#D9A13B"></span><span class="sw" style="background:#D95757"></span><span>high</span></div></div>
    </section>
    <section class="view" id="view-about">
      <h2>About</h2>
      <div class="card" style="margin-bottom:14px">
        <div style="font-size:20px;font-weight:700">Network Diagnostic Suite Professional</div>
        <div class="muted" id="aboutVersion" style="margin-top:4px"></div>
        <div style="margin-top:12px">Developed by: <b>Amir Reza Jafari</b></div>
        <div style="margin-top:6px">Official GitHub: <a id="aboutGithub" href="https://github.com/ceaiz/NetworkDiagnosticSuiteProfessional" target="_blank" rel="noopener">github.com/ceaiz/NetworkDiagnosticSuiteProfessional</a></div>
      </div>
      <div class="card muted" style="font-size:12.5px">
        Local web dashboard of the Windows application. All measurements come from the live
        monitoring engine; data updates arrive over Server-Sent Events without page reloads.
      </div>
    </section>
  </main>
</div>
<div class="chart-tip" id="chartTip" hidden></div>
<script>
"use strict";
const $ = id => document.getElementById(id);
// i18n (v1.8.0): T maps English source strings to translations and is injected
// by the server for non-English dashboard languages (DashboardAssets.ForLanguage).
// In the default English page T is empty, so t()/tf() return the source string.
const T = /*__I18N__*/{};
const t = k => T[k] || k;
const tf = (k, ...a) => { let s = t(k); a.forEach((v, i) => { s = s.split("{" + i + "}").join(String(v)); }); return s; };
// Message translator (v1.9.0) for server-produced event messages: exact t()
// lookup first, then template patterns whose dictionary keys carry {0}/{1}
// placeholders (measured numbers in messages can never match a key verbatim).
const tm = msg => {
  if(!msg) return msg;
  if(msg.endsWith(" Still ongoing.")) return tm(msg.slice(0, -15)) + t(" Still ongoing.");
  const exact = T[msg];
  if(exact) return exact;
  for(const k of Object.keys(T)){
    if(!k.includes("{0}")) continue;
    const parts = k.split(/\{(\d+)\}/);
    let pat = "^";
    const order = [];
    for(let i = 0; i < parts.length; i++){
      if(i % 2 === 0) pat += parts[i].replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
      else { pat += "(.+?)"; order.push(parseInt(parts[i], 10)); }
    }
    const m = msg.match(new RegExp(pat + "$"));
    if(m){
      let s = T[k];
      order.forEach((n, i) => { s = s.split("{" + n + "}").join(m[i + 1]); });
      return s;
    }
  }
  return msg;
};
// Access token passthrough: the app opens this page with ?t=..., and every API/SSE call
// must carry the same token (EventSource cannot send headers, so the query string is used).
const TOKEN = new URLSearchParams(location.search).get("t") || "";
const api = p => p + (TOKEN ? (p.includes("?") ? "&" : "?") + "t=" + encodeURIComponent(TOKEN) : "");
let lastSnap = null;
let lastMessageAt = 0;
let es = null;
// Chart window in minutes (v2.8.0 item 13: the same 1m / 5m / 1h / 24h
// ranges as the desktop charts). The server sends the whole series buffer
// (up to 6,000 samples, i.e. ~100 min at a 1 s interval, ~8 h at the
// default 5 s interval); the selector only ever shows what actually
// arrived, and the note under it says how much that is.
let windowMinutes = 5;
const MAX_KEEP_SECONDS = 24 * 3600 + 300; // keep a little more than the longest window
let trafficPoll = null;
document.querySelectorAll("#nav button").forEach(b => b.addEventListener("click", () => {
  document.querySelectorAll("#nav button").forEach(x => x.classList.remove("active"));
  document.querySelectorAll(".view").forEach(v => v.classList.remove("active"));
  b.classList.add("active"); $("view-" + b.dataset.view).classList.add("active");
  // v2.9.0 (Part 0, item 4): while the Live Traffic view is open, poll
  // /api/traffic every 2 s as a belt-and-braces feed — the section must
  // show live packets even if an SSE frame is missed, throttled or the
  // stream stalls; the SSE snapshot path remains the primary feed.
  if (trafficPoll) { clearInterval(trafficPoll); trafficPoll = null; }
  if (b.dataset.view === "traffic") {
    const pollTraffic = async () => {
      try {
        const res = await fetch(api("/api/traffic"));
        if (res.ok) renderTraffic({ traffic: await res.json() });
      } catch (err) { /* the SSE banner already covers connectivity */ }
    };
    pollTraffic();
    trafficPoll = setInterval(pollTraffic, 2000);
  }
  // v2.9.2 (Bug 3): a view that was hidden has 0-size canvases, so its
  // charts could not paint while hidden; redraw from the last snapshot
  // the moment the view becomes visible instead of waiting for the
  // next SSE frame.
  if(lastSnap) render(lastSnap);
}));
// v2.9.2 (Bug 3): redraw on canvas resize and when the tab becomes
// visible again — the pre-2.9.2 page sized each canvas once at draw
// time and never reacted to size/visibility changes, so a chart first
// drawn at 0 size stayed blank until the next frame happened to land.
if("ResizeObserver" in window){
  const ro = new ResizeObserver(() => { if(lastSnap) render(lastSnap); });
  document.querySelectorAll("canvas").forEach(c => ro.observe(c));
}
document.addEventListener("visibilitychange", () => {
  if(!document.hidden && lastSnap) render(lastSnap);
});
document.querySelectorAll(".seg button").forEach(b => b.addEventListener("click", () => {
  windowMinutes = parseInt(b.dataset.mins, 10) || 10;
  document.querySelectorAll(".seg button").forEach(x => x.classList.toggle("active", x.dataset.mins === b.dataset.mins));
  if (lastSnap) render(lastSnap);
}));

// --- v2.9.2 (Bug 3): chart failures are VISIBLE, never swallowed --------
// Up to 2.9.1 a render exception died inside the SSE handler's empty
// catch: the stat cards (drawn first) stayed live while every chart
// silently stayed blank — the owner's exact report, twice. Now every
// chart draw is isolated: one chart's failure is logged to the console
// AND shown in the page's chart-error bar, and the remaining charts
// still draw.
let chartErrorRaised = false;
function chartError(err){
  chartErrorRaised = true;
  console.error("Dashboard chart error:", err);
  const el = $("chartError");
  if(el){
    el.hidden = false;
    el.textContent = t("A chart could not be drawn: ") + (err && err.message ? err.message : String(err));
  }
}
function safeDraw(fn){ try { fn(); } catch(err) { chartError(err); } }
function canvasUsable(canvas){ return !!canvas && canvas.clientWidth > 0 && canvas.clientHeight > 0; }

// --- Charts: draw + nearest-point hover tooltip ---------------------------------
// Geometry of the last draw per canvas, so mousemove can find the nearest sample
// without redrawing from scratch. X/Y match draw() exactly (left gutter 30, right 10).
const chartGeom = {};
const chartArgs = {};
// --- v2.8.0 (Part D/E): the shared design language, web side ---------------
// PAL / HEAT are Core ChartPalette's series + heat-ramp values (pinned by
// GuiAssetTests against the C# source, so desktop and web cannot drift).
// The drawing algorithms mirror ChartSeriesMath: bucket min/avg/max
// banding, threshold crossings, sparkline normalization — and, since
// v3.0.0, all line smoothing/segmentation comes from the shared
// ChartPanel model (CP.emit / CP.segments below).
const PAL = ["#5B9BD5", "#D95757", "#37B26C", "#D9A13B", "#9B6FD0", "#4EC9D4"];
const HEAT = ["#172130", "#1D4E6B", "#2E7D9E", "#37B26C", "#D9A13B", "#D95757"];
const cssVar = n => getComputedStyle(document.documentElement).getPropertyValue(n).trim();
function bucketBand(points, buckets){
  if(points.length <= buckets) return points.map(p => ({ t: p.t, min: p.v, avg: p.v, max: p.v }));
  const t0 = points[0].t, span = (points[points.length-1].t - t0) || 1, out = [];
  let i = 0;
  for(let b = 0; b < buckets && i < points.length; b++){
    const end = t0 + span * (b + 1) / buckets;
    let min = Infinity, max = -Infinity, sum = 0, n = 0;
    while(i < points.length && (b === buckets - 1 || points[i].t < end)){
      const v = points[i].v; if(v < min) min = v; if(v > max) max = v; sum += v; n++; i++;
    }
    if(n) out.push({ t: t0 + span * b / buckets, min, avg: sum / n, max });
  }
  return out;
}
function crossings(points, threshold){
  const out = []; let above = false;
  for(const p of points){ const a = p.v >= threshold; if(a && !above) out.push(p.t); above = a; }
  return out;
}
function fmtBytes(v){ if(v >= 1e9) return (v/1e9).toFixed(1) + " GB"; if(v >= 1e6) return (v/1e6).toFixed(1) + " MB"; if(v >= 1e3) return (v/1e3).toFixed(1) + " KB"; return v.toFixed(0) + " B"; }
function setupCanvas(canvas){
  const dpr = window.devicePixelRatio || 1;
  const w = canvas.clientWidth, h = canvas.clientHeight;
  if(canvas.width !== w*dpr || canvas.height !== h*dpr){ canvas.width = w*dpr; canvas.height = h*dpr; }
  const ctx = canvas.getContext("2d");
  ctx.setTransform(dpr,0,0,dpr,0,0);
  ctx.clearRect(0,0,w,h);
  ctx.font = "10px system-ui";
  return { ctx, w, h };
}
// Multi-series chart (item 12/17): smoothed lines, a true linear-gradient
// fill under the first series, dashed threshold line, event markers, and a
// unified crosshair tooltip (showTipMulti) listing EVERY series' value at
// the anchor timestamp. Null values break the line (gaps = unreachable).
const multiGeom = {};
function drawMulti(canvas, seriesList, opts){
  if(!canvasUsable(canvas)) return;
  opts = opts || {};
  // v3.0.0: series identity comes from the shared model — duplicate
  // ids (labels) render once, in first-seen order.
  seriesList = CP.dedupe(seriesList.map(sx => ({ ...sx, id: sx.id ?? sx.label })));
  chartArgs[canvas.id] = { multi: seriesList, opts };
  const { ctx, w, h } = setupCanvas(canvas);
  ctx.fillStyle = cssVar("--text2"); ctx.strokeStyle = cssVar("--grid"); ctx.lineWidth = 1;
  for(let g=0; g<5; g++){ const y = h*(g/4)+0.5; ctx.beginPath(); ctx.moveTo(30,y); ctx.lineTo(w-6,y); ctx.stroke(); }
  const all = [];
  for(const s of seriesList) for(const p of s.points) if(p.v != null) all.push(p);
  if(!all.length){ ctx.fillStyle = cssVar("--text2"); ctx.fillText(t("no samples yet"), 36, h/2); multiGeom[canvas.id] = null; return; }
  let max = 0, t0 = Infinity, t1 = -Infinity;
  for(const p of all){ if(p.v > max) max = p.v; if(p.t < t0) t0 = p.t; if(p.t > t1) t1 = p.t; }
  if(opts.threshold != null) max = Math.max(max, opts.threshold * 1.1);
  max = max * 1.15 || 1; t1 = Math.max(t1, t0 + 1);
  const X = t => 30 + (w-40)*(t-t0)/(t1-t0);
  const Y = v => h-14 - (h-24)*(v/max);
  multiGeom[canvas.id] = { seriesList, t0, t1, max, w, h, X, Y };
  ctx.fillStyle = cssVar("--text2");
  for(let g=0; g<5; g++){ const v = max - (max/4)*g; ctx.fillText(v >= 100 ? v.toFixed(0) : v.toFixed(1), 2, h*(g/4)+10); }
  if(opts.threshold != null){
    ctx.save(); ctx.strokeStyle = "#D95757"; ctx.setLineDash([6,4]); ctx.lineWidth = 1.2;
    ctx.beginPath(); ctx.moveTo(30, Y(opts.threshold)); ctx.lineTo(w-6, Y(opts.threshold)); ctx.stroke(); ctx.restore();
  }
  if(opts.markers) for(const mt of opts.markers){
    if(mt < t0 || mt > t1) continue;
    ctx.save(); ctx.strokeStyle = "#D9A13B99"; ctx.setLineDash([4,3]); ctx.lineWidth = 1;
    ctx.beginPath(); ctx.moveTo(X(mt), 6); ctx.lineTo(X(mt), h-14); ctx.stroke(); ctx.restore();
  }
  seriesList.forEach((s, si) => {
    const color = s.color || PAL[si % PAL.length];
    if(si === 0){
      const grad = ctx.createLinearGradient(0,0,0,h);
      grad.addColorStop(0, color + "40"); grad.addColorStop(1, color + "05");
      ctx.fillStyle = grad; cpFill(ctx, s.points, X, Y, h - 14);
    }
    ctx.strokeStyle = color; ctx.lineWidth = 1.7; cpStroke(ctx, s.points, X, Y);
  });
  ctx.font = "11px system-ui";
  let lx = 36;
  seriesList.forEach((s, si) => {
    const color = s.color || PAL[si % PAL.length];
    ctx.fillStyle = color; ctx.fillRect(lx, 6, 14, 3);
    ctx.fillStyle = cssVar("--text2"); ctx.fillText(s.label, lx + 18, 11);
    lx += 18 + ctx.measureText(s.label).width + 14;
  });
}
function showTipMulti(canvas, clientX, clientY){
  const g = multiGeom[canvas.id];
  const tip = $("chartTip");
  if(!g){ tip.hidden = true; return; }
  const rect = canvas.getBoundingClientRect();
  const mx = clientX - rect.left;
  let bestT = null, bestDx = Infinity;
  for(const s of g.seriesList) for(const p of s.points){
    if(p.v == null) continue;
    const dx = Math.abs(g.X(p.t) - mx); if(dx < bestDx){ bestDx = dx; bestT = p.t; }
  }
  if(bestT == null || bestDx > 40){ tip.hidden = true; return; }
  let html = '<div class="tt-t">' + fmtWhen(bestT) + '</div>';
  g.seriesList.forEach((s, si) => {
    let best = null, bd = Infinity;
    for(const p of s.points){ if(p.v == null) continue; const d = Math.abs(p.t - bestT); if(d < bd){ bd = d; best = p; } }
    const color = s.color || PAL[si % PAL.length];
    html += '<div class="tt-v" style="color:' + color + '">' + esc(s.label) + ": " + (best ? best.v.toFixed(best.v >= 100 ? 0 : 1) : "—") + '</div>';
  });
  tip.innerHTML = html; tip.hidden = false;
  const tw = tip.offsetWidth, th = tip.offsetHeight;
  tip.style.left = Math.max(8, Math.min(clientX + 14, window.innerWidth - tw - 8)) + "px";
  tip.style.top = Math.max(8, Math.min(clientY + 14, window.innerHeight - th - 8)) + "px";
}
// ── ChartPanel shared model (v3.0.0) ─────────────────────────────
// The web half of the shared chart contract: the same rules the C#
// ChartPanelModel enforces on the desktop — series identity by id
// (first wins), gap segmentation at 3× the median interval,
// smoothing clamped to the segment's own data range, and gauge
// geometry whose stroked bounding box is inside the frame BY
// CONSTRUCTION. Contract fixtures run against both implementations.
const CP = {
  dedupe(series){
    const seen = new Set(), out = [];
    for(const s of series){ if(seen.has(s.id)) continue; seen.add(s.id); out.push(s); }
    return out;
  },
  segments(points){
    const intervals = []; let lastX = null;
    for(const p of points){ if(p.y === null || p.y === undefined) continue; if(lastX !== null && p.x - lastX > 0) intervals.push(p.x - lastX); lastX = p.x; }
    intervals.sort((a, b) => a - b);
    const median = intervals.length === 0 ? 0 : (intervals.length % 2 === 1 ? intervals[(intervals.length - 1) / 2] : (intervals[intervals.length / 2 - 1] + intervals[intervals.length / 2]) / 2);
    const gap = median > 0 ? median * 3 : Infinity;
    const runs = []; let cur = [];
    for(const p of points){
      if(p.y === null || p.y === undefined){ if(cur.length){ runs.push(cur); cur = []; } continue; }
      if(cur.length && p.x - cur[cur.length - 1].x > gap){ runs.push(cur); cur = []; }
      cur.push({ x: p.x, y: p.y });
    }
    if(cur.length) runs.push(cur);
    return runs;
  },
  shouldSmooth(run){
    if(run.length < 4) return false;
    const iv = [];
    for(let i = 1; i < run.length; i++){ const dx = run[i].x - run[i - 1].x; if(dx <= 0) return false; iv.push(dx); }
    const mean = iv.reduce((a, b) => a + b, 0) / iv.length;
    if(mean <= 0) return false;
    const cv = Math.sqrt(iv.reduce((a, d) => a + (d - mean) * (d - mean), 0) / iv.length) / mean;
    return cv <= 0.25;
  },
  emit(run, smooth){
    if(run.length === 0) return [];
    let lo = Infinity, hi = -Infinity;
    for(const p of run){ if(p.y < lo) lo = p.y; if(p.y > hi) hi = p.y; }
    const clamp = y => Math.max(lo, Math.min(hi, y));
    if(!smooth || run.length < 2) return run.map(p => ({ x: p.x, y: clamp(p.y) }));
    const out = [];
    for(let i = 0; i < run.length - 1; i++){
      const p1 = run[i], p2 = run[i + 1], p0 = i > 0 ? run[i - 1] : p1, p3 = i + 2 < run.length ? run[i + 2] : p2;
      for(let s = 0; s < 8; s++){
        const t = s / 8, t2 = t * t, t3 = t2 * t;
        const y = 0.5 * (2 * p1.y + (-p0.y + p2.y) * t + (2 * p0.y - 5 * p1.y + 4 * p2.y - p3.y) * t2 + (-p0.y + 3 * p1.y - 3 * p2.y + p3.y) * t3);
        out.push({ x: p1.x + (p2.x - p1.x) * t, y: clamp(y) });
      }
    }
    out.push({ x: run[run.length - 1].x, y: clamp(run[run.length - 1].y) });
    return out;
  },
  gauge(w, h, lw){
    // Mirror of C# GaugeModel.Compute: r is bounded by the stroked
    // diameter (width) and by top + endpoint drop + stroke (height);
    // the box is centred, so it is inside the frame by construction.
    const stroke = Math.max(0, lw);
    const drop = 0.7071067811865476;
    const r = Math.max(0, Math.min((w - stroke) / 2, (h - stroke) / (1 + drop)) - 0.5);
    const cx = w / 2;
    const boxH = r * (1 + drop) + stroke;
    const boxY = Math.max(0, (h - boxH) / 2);
    const cy = boxY + stroke / 2 + r;
    return { cx, cy, r, box: { x: cx - r - stroke / 2, y: boxY, w: 2 * r + stroke, h: boxH } };
  },
};
// CP-driven path drawing (v3.0.0): every web line chart strokes the
// shared model's emitted points — segments split on nulls AND on
// >3×-median time gaps, smoothing is CP.emit (Catmull-Rom clamped to
// the segment's own data range). No other smoothing exists on this
// page (the midpoint-quadratic smoothPath was retired with it).
function cpRuns(points){
  return CP.segments(points.map(p => ({ x: p.t, y: p.v })));
}
function cpStroke(ctx, points, X, Y){
  for(const run of cpRuns(points)){
    const pts = CP.emit(run, CP.shouldSmooth(run));
    if(pts.length === 1){
      ctx.fillStyle = ctx.strokeStyle;
      ctx.beginPath(); ctx.arc(X(pts[0].x), Y(pts[0].y), 2.5, 0, 7); ctx.fill();
      continue;
    }
    ctx.beginPath();
    pts.forEach((p, i) => i ? ctx.lineTo(X(p.x), Y(p.y)) : ctx.moveTo(X(p.x), Y(p.y)));
    ctx.stroke();
  }
}
function cpFill(ctx, points, X, Y, baseY){
  for(const run of cpRuns(points)){
    const pts = CP.emit(run, CP.shouldSmooth(run));
    if(pts.length < 2) continue;
    ctx.beginPath();
    pts.forEach((p, i) => i ? ctx.lineTo(X(p.x), Y(p.y)) : ctx.moveTo(X(p.x), Y(p.y)));
    ctx.lineTo(X(pts[pts.length - 1].x), baseY); ctx.lineTo(X(pts[0].x), baseY); ctx.closePath();
    ctx.fill();
  }
}
// Arc gauge (item 11): 270° zones + centre digital readout, same zone
// fractions as the desktop gauge (ChartPalette 0.60 / 0.85).
function gaugeGeometry(w, h, lw){
  // v3.0.0: geometry comes from the shared ChartPanel model (CP.gauge,
  // the exact mirror of C# GaugeModel.Compute). The 2.9.1 formula it
  // replaces fit the frame arithmetically but centred the arc by a
  // fixed +10 offset; the model's box is centred and stroke-inclusive
  // at every size, pinned by WebGaugeGeometryTests + ChartPanelModelTests.
  return CP.gauge(w, h, lw);
}
function drawGauge(canvas, value, max, label, invert){
  if(!canvasUsable(canvas)) return;
  const { ctx, w, h } = setupCanvas(canvas);
  const { cx, cy, r } = gaugeGeometry(w, h, 17);
  const frac = Math.max(0, Math.min(1, value / (max || 1)));
  const a0 = Math.PI * 0.75, sweep = Math.PI * 1.5;
  const zone = f => { const z = invert ? 1 - f : f; return z < 0.6 ? "#37B26C" : z < 0.85 ? "#D9A13B" : "#D95757"; };
  const bounds = [0, 0.6, 0.85, 1];
  for(let z = 0; z < 3; z++){
    ctx.beginPath(); ctx.arc(cx, cy, r, a0 + sweep * bounds[z], a0 + sweep * bounds[z+1]);
    ctx.strokeStyle = zone((bounds[z] + bounds[z+1]) / 2) + "4D"; ctx.lineWidth = 17; ctx.stroke();
  }
  if(frac > 0.003){ ctx.beginPath(); ctx.arc(cx, cy, r, a0, a0 + sweep * frac); ctx.strokeStyle = zone(frac); ctx.lineWidth = 17; ctx.stroke(); }
  ctx.fillStyle = cssVar("--text"); ctx.textAlign = "center";
  ctx.font = "700 30px system-ui"; ctx.fillText(value >= 100 ? value.toFixed(0) : value.toFixed(1), cx, cy + 4);
  ctx.font = "12px system-ui"; ctx.fillStyle = cssVar("--text2"); ctx.fillText(label, cx, cy + 24);
  ctx.textAlign = "left";
}
function drawBars(canvas, items){
  if(!canvasUsable(canvas)) return;
  const { ctx, w, h } = setupCanvas(canvas);
  ctx.font = "11px system-ui";
  if(!items.length){ ctx.fillStyle = cssVar("--text2"); ctx.fillText(t("no data yet"), 6, 20); return; }
  const max = Math.max(...items.map(i => i.value)) || 1;
  const rowH = Math.min(24, (h - 8) / items.length), labelW = Math.min(180, w * 0.34);
  items.forEach((it, i) => {
    const y = 6 + i * rowH;
    ctx.fillStyle = cssVar("--text2");
    const label = it.label.length > 26 ? it.label.slice(0, 25) + "…" : it.label;
    ctx.fillText(label, 2, y + rowH * 0.68);
    const bw = Math.max(2, (w - labelW - 76) * (it.value / max));
    ctx.fillStyle = PAL[i % PAL.length] + "CC";
    ctx.fillRect(labelW, y + 3, bw, rowH - 8);
    ctx.fillStyle = cssVar("--text");
    ctx.fillText(fmtBytes(it.value), labelW + bw + 6, y + rowH * 0.68);
  });
}
function drawDonut(canvas, items){
  if(!canvasUsable(canvas)) return;
  const { ctx, w, h } = setupCanvas(canvas);
  ctx.font = "11px system-ui";
  const total = items.reduce((a, i) => a + i.value, 0);
  if(!total){ ctx.fillStyle = cssVar("--text2"); ctx.fillText(t("no data yet"), 6, 20); return; }
  const cx = h/2, cy = h/2, r = h/2 - 12;
  let a = -Math.PI/2;
  items.forEach((it, i) => {
    const sw = (it.value / total) * Math.PI * 2;
    ctx.beginPath(); ctx.arc(cx, cy, r, a, a + sw); ctx.arc(cx, cy, r * 0.55, a + sw, a, true); ctx.closePath();
    ctx.fillStyle = PAL[i % PAL.length] + "D9"; ctx.fill(); a += sw;
  });
  let ly = 18;
  items.forEach((it, i) => {
    ctx.fillStyle = PAL[i % PAL.length]; ctx.fillRect(h + 6, ly - 8, 10, 10);
    ctx.fillStyle = cssVar("--text");
    ctx.fillText(it.label + " — " + fmtBytes(it.value) + " (" + (it.value / total * 100).toFixed(1) + "%)", h + 22, ly);
    ly += 17;
  });
}
// Heatmap (item 16): rows = day labels, columns = hour of day, cell colour
// from the shared HEAT ramp by intensity fraction.
function drawHeat(canvas, labels, values){
  if(!canvasUsable(canvas)) return;
  const { ctx, w, h } = setupCanvas(canvas);
  if(!labels.length){ ctx.fillStyle = cssVar("--text2"); ctx.fillText(t("no data yet"), 6, 20); return; }
  let max = 0; for(const row of values) for(const v of row) if(v > max) max = v;
  max = max || 1;
  const labelW = 46, top = 4, bottom = 16;
  const cw = (w - labelW - 4) / 24, chh = (h - top - bottom) / labels.length;
  labels.forEach((lab, r) => {
    ctx.fillStyle = cssVar("--text2"); ctx.fillText(lab, 2, top + chh * (r + 0.65));
    for(let c = 0; c < 24; c++){
      const v = (values[r][c] || 0) / max;
      ctx.fillStyle = HEAT[Math.min(HEAT.length - 1, Math.floor(v * HEAT.length))];
      ctx.fillRect(labelW + c * cw + 0.5, top + r * chh + 0.5, Math.max(1, cw - 1), Math.max(1, chh - 1));
    }
  });
  ctx.fillStyle = cssVar("--text2");
  for(let c = 0; c < 24; c += 3) ctx.fillText(String(c).padStart(2, "0"), labelW + c * cw, h - 4);
}
// Sparkline (item 17): the grid rows' trend, normalized like
// ChartSeriesMath.Sparkline into a 64x18 box, as inline SVG.
function sparkSvg(points, color){
  const pts = points.filter(p => p[1] != null);
  if(pts.length < 2) return '<span class="muted">—</span>';
  let min = Infinity, max = -Infinity;
  for(const p of pts){ if(p[1] < min) min = p[1]; if(p[1] > max) max = p[1]; }
  const span = (max - min) || 1;
  const coords = pts.map((p, i) => (i * 64 / (pts.length - 1)).toFixed(1) + "," + (16 - (p[1] - min) / span * 13).toFixed(1)).join(" ");
  return '<svg class="spark" width="64" height="18" viewBox="0 0 64 18"><polyline points="' + coords + '" fill="none" stroke="' + color + '" stroke-width="1.4"/></svg>';
}
function draw(canvas, points, color, area, fixedMax, opts, hl){
  if(!canvasUsable(canvas)) return;
  opts = opts || {};
  chartArgs[canvas.id] = { points, color, area, fixedMax, opts };
  const dpr = window.devicePixelRatio || 1;
  const w = canvas.clientWidth, h = canvas.clientHeight;
  if(canvas.width !== w*dpr || canvas.height !== h*dpr){ canvas.width = w*dpr; canvas.height = h*dpr; }
  const ctx = canvas.getContext("2d");
  ctx.setTransform(dpr,0,0,dpr,0,0);
  ctx.clearRect(0,0,w,h);
  ctx.font = "10px system-ui"; ctx.fillStyle = cssVar("--text2"); ctx.strokeStyle = cssVar("--grid"); ctx.lineWidth = 1;
  for(let g=0; g<5; g++){ const y = h*(g/4)+0.5; ctx.beginPath(); ctx.moveTo(30,y); ctx.lineTo(w-6,y); ctx.stroke(); }
  if(points.length === 0){
    ctx.fillStyle = cssVar("--text2");
    ctx.fillText("no samples yet — press Start above (Live Monitoring) or in the Windows app", 36, h/2);
    chartGeom[canvas.id] = null;
    return;
  }
  const vals = points.map(p=>p.v);
  if(opts.band) for(const b of opts.band) vals.push(b.max);
  if(opts.threshold != null) vals.push(opts.threshold * 1.05);
  let max = fixedMax || Math.max(...vals)*1.15 || 1; const min = 0;
  const t0 = points[0].t, t1 = Math.max(points[points.length-1].t, t0+1);
  const X = t => 30 + (w-40)*(t-t0)/(t1-t0);
  const Y = v => h-14 - (h-24)*((v-min)/(max-min));
  chartGeom[canvas.id] = { points, t0, t1, max, min, w, h, X, Y };
  ctx.fillStyle = cssVar("--text2");
  for(let g=0; g<5; g++){ const v = max - (max/4)*g; ctx.fillText(v >= 100 ? v.toFixed(0) : v.toFixed(1), 2, h*(g/4)+10); }
  // v2.8.0 (items 9/14/15): min/max band behind, true gradient fill under
  // the smoothed line, dashed threshold line, event markers.
  if(opts.band && opts.band.length > 1){
    ctx.beginPath();
    opts.band.forEach((b,i)=> i ? ctx.lineTo(X(b.t), Y(b.max)) : ctx.moveTo(X(b.t), Y(b.max)));
    for(let i = opts.band.length-1; i >= 0; i--) ctx.lineTo(X(opts.band[i].t), Y(opts.band[i].min));
    ctx.closePath(); ctx.fillStyle = color + "2E"; ctx.fill();
  }
  if(area && points.length > 1){
    const grad = ctx.createLinearGradient(0, 0, 0, h);
    grad.addColorStop(0, color + "59"); grad.addColorStop(1, color + "05");
    ctx.fillStyle = grad; cpFill(ctx, points, X, Y, h - 14);
  }
  if(opts.threshold != null){
    ctx.save(); ctx.strokeStyle = "#D95757"; ctx.lineWidth = 1.2; ctx.setLineDash([6,4]);
    ctx.beginPath(); ctx.moveTo(30, Y(opts.threshold)); ctx.lineTo(w-6, Y(opts.threshold)); ctx.stroke(); ctx.restore();
  }
  if(opts.markers) for(const mt of opts.markers){
    if(mt < t0 || mt > t1) continue;
    ctx.save(); ctx.strokeStyle = "#D9A13B99"; ctx.lineWidth = 1; ctx.setLineDash([4,3]);
    ctx.beginPath(); ctx.moveTo(X(mt), 6); ctx.lineTo(X(mt), h-14); ctx.stroke(); ctx.restore();
  }
  ctx.strokeStyle = color; ctx.lineWidth = 1.8; cpStroke(ctx, points, X, Y);
  const last = [...points].reverse().find(p => p.v != null);
  if(last){ ctx.fillStyle = color; ctx.beginPath(); ctx.arc(X(last.t), Y(last.v), 3, 0, 7); ctx.fill(); }
  if(hl){
    ctx.save();
    ctx.strokeStyle = cssVar("--text"); ctx.lineWidth = 1; ctx.setLineDash([4,3]);
    ctx.beginPath(); ctx.moveTo(X(hl.t), 6); ctx.lineTo(X(hl.t), h-14); ctx.stroke();
    ctx.restore();
    ctx.fillStyle = color; ctx.beginPath(); ctx.arc(X(hl.t), Y(hl.v), 4.5, 0, 7); ctx.fill();
    ctx.strokeStyle = "#fff"; ctx.lineWidth = 1.5; ctx.beginPath(); ctx.arc(X(hl.t), Y(hl.v), 4.5, 0, 7); ctx.stroke();
  }
}
function fmtTime(ts){ const d = new Date(ts*1000); return d.toTimeString().slice(0,8); }
function fmtWhen(ts){
  const d = new Date(ts*1000);
  return d.toDateString() === new Date().toDateString()
    ? fmtTime(ts)
    : d.toLocaleDateString() + " " + fmtTime(ts);
}
function hideTip(canvas){
  $("chartTip").hidden = true;
  if(canvas && canvas._hl){ canvas._hl = null; const a = chartArgs[canvas.id]; if(a) draw(canvas, a.points, a.color, a.area, a.fixedMax, a.opts, null); }
}
function showTipFor(canvas, clientX, clientY){
  const g = chartGeom[canvas.id];
  if(!g || !g.points.length){ hideTip(canvas); return; }
  const rect = canvas.getBoundingClientRect();
  const mx = clientX - rect.left;
  let best = null, bestDx = Infinity;
  for(const p of g.points){ const dx = Math.abs(g.X(p.t) - mx); if(dx < bestDx){ bestDx = dx; best = p; } }
  if(!best || bestDx > 40){ hideTip(canvas); return; }
  const a = chartArgs[canvas.id] || {};
  const tip = $("chartTip");
  tip.innerHTML = '<div class="tt-t">' + (a.opts.label || t("Value")) + " · " + fmtWhen(best.t) + '</div>' +
    '<div class="tt-v">' + best.v.toFixed(best.v >= 100 ? 0 : 1) + (a.opts.unit || "") + "</div>";
  tip.hidden = false;
  const tw = tip.offsetWidth, th = tip.offsetHeight;
  tip.style.left = Math.max(8, Math.min(clientX + 14, window.innerWidth - tw - 8)) + "px";
  tip.style.top = Math.max(8, Math.min(clientY + 14, window.innerHeight - th - 8)) + "px";
  if(!canvas._hl || canvas._hl.t !== best.t){
    canvas._hl = best;
    draw(canvas, a.points, a.color, a.area, a.fixedMax, a.opts, best);
  }
}
["c-lat","c-loss","c-lat2","c-loss2","c-jit","c-dns","c-http"].forEach(id => {
  const c = $(id);
  if(!c) return;
  c.addEventListener("mousemove", e => showTipFor(c, e.clientX, e.clientY));
  c.addEventListener("mouseleave", () => hideTip(c));
  c.addEventListener("touchstart", e => { if(e.touches.length) showTipFor(c, e.touches[0].clientX, e.touches[0].clientY); }, { passive: true });
  c.addEventListener("touchmove", e => { if(e.touches.length) showTipFor(c, e.touches[0].clientX, e.touches[0].clientY); }, { passive: true });
  c.addEventListener("touchend", () => hideTip(c));
});
["c-mt","c-tput"].forEach(id => {
  const c = $(id);
  if(!c) return;
  c.addEventListener("mousemove", e => showTipMulti(c, e.clientX, e.clientY));
  c.addEventListener("mouseleave", () => { $("chartTip").hidden = true; });
  c.addEventListener("touchstart", e => { if(e.touches.length) showTipMulti(c, e.touches[0].clientX, e.touches[0].clientY); }, { passive: true });
  c.addEventListener("touchmove", e => { if(e.touches.length) showTipMulti(c, e.touches[0].clientX, e.touches[0].clientY); }, { passive: true });
  c.addEventListener("touchend", () => { $("chartTip").hidden = true; });
});

const hist = { lat:[], loss:[], jit:[], dns:[], http:[] };
function push(series, t, v, cap){
  const arr = hist[series]; arr.push({t, v});
  while(arr.length > cap) arr.shift();
}
function windowAnchor(points){
  // v2.9.1 (Item 2): the window is anchored to the DATA, not only to
  // the viewing device's wall clock. Samples are stamped on the
  // monitoring host; when the viewer's clock runs behind the sample
  // clock (clock skew, a phone set to the wrong time, a VM), the old
  // "now − window" cut dropped EVERY point — the charts drew nothing
  // while the stat cards, computed from the same snapshot, stayed
  // alive (the owner's empty-chart report, reproduced exactly with
  // samples stamped 2 h ahead of the viewer). Anchoring the window's
  // end at the newest sample keeps the most recent window of data
  // visible whatever the viewer's clock says. While monitoring runs,
  // the newest sample IS ~now, so live behaviour is unchanged; when
  // monitoring has stopped, the charts show the last window of data
  // (and the window note says how old it is) instead of going blank.
  let newest = 0;
  for(const p of points) if(p.t > newest) newest = p.t;
  return newest > 0 ? newest : Date.now()/1000;
}
function windowed(points){
  const cut = windowAnchor(points) - windowMinutes*60;
  return points.filter(p => p.t >= cut);
}
function fmtSpan(seconds){
  if(seconds < 3600) return tf("{0} min", Math.max(1, Math.round(seconds/60)));
  const h = Math.floor(seconds/3600), m = Math.round((seconds % 3600)/60);
  return m ? tf("{0} h {1} min", h, m) : tf("{0} h", h);
}
function updateWindowNote(){
  let first = Infinity, last = -Infinity, total = 0, inWindow = 0;
  for(const k of ["lat","loss","jit","dns","http"]){
    const a = hist[k]; total += a.length;
    if(a.length){ first = Math.min(first, a[0].t); last = Math.max(last, a[a.length-1].t); }
    inWindow += windowed(a).length;
  }
  // v2.9.1 (Item 2): the note must describe what is actually on the
  // charts. The old text claimed "Showing all available data (1 min)"
  // while the selected window was 5m and the charts were empty, and
  // rendered the 24 h retention as "24 h 5 min". Now: a stale series
  // says how old its newest sample is, a young series says all of it
  // is shown, and a full window names the selected window and the
  // true in-window sample count.
  const age = total === 0 ? 0 : Math.max(0, (Date.now()/1000) - last);
  const shown = total === 0 ? 0 : Math.min(last - first, windowMinutes*60);
  const note = total === 0 ? t("No samples yet.")
    : age > 90
      ? tf("Last sample {0} ago — showing the most recent {1} of data.", fmtSpan(age), fmtSpan(shown))
      : (last - first) < windowMinutes*60 - 60
        ? tf("Showing all available data ({0}).", fmtSpan(last - first))
        : tf("Showing last {0} ({1} samples in window).", fmtSpan(windowMinutes*60), inWindow);
  document.querySelectorAll(".window-note").forEach(n => n.textContent = note);
}

function stateColor(state){ return state==="Running" ? "good" : state==="Paused" ? "warn" : "bad"; }

// --- Monitoring start/stop (POST /api/monitoring/start|stop, same token as /api/*) ---
function syncCtlButtons(){
  const state = lastSnap && lastSnap.monitoring ? lastSnap.monitoring.state : "";
  const running = state === "Running" || state === "Paused";
  $("btnStart").disabled = running;
  $("btnStop").disabled = !running;
  // v2.9.2 (Bug 3): the state is shown ONCE, in the section heading —
  // a second "· Running" hint next to the Start/Stop buttons duplicated it.
  $("monState").textContent = state ? "· " + t(state) : "";
}
async function controlMonitoring(action){
  const err = $("monCtlError");
  err.hidden = true; err.textContent = "";
  $("btnStart").disabled = true; $("btnStop").disabled = true;
  try{
    const res = await fetch(api("/api/monitoring/" + action), { method: "POST" });
    let data = {};
    try { data = await res.json(); } catch(e) { /* non-JSON error body */ }
    if(!res.ok || data.ok === false)
      throw new Error(data.error || tf("Request failed (HTTP {0})", res.status));
    try { render(await (await fetch(api("/api/snapshot"))).json()); }
    catch(e) { /* the next SSE frame will refresh the state */ }
  } catch(e){
    err.textContent = tf(action === "start" ? "Could not start monitoring: {0}" : "Could not stop monitoring: {0}", e.message);
    err.hidden = false;
  } finally {
    syncCtlButtons();
  }
}
$("btnStart").addEventListener("click", () => controlMonitoring("start"));
$("btnStop").addEventListener("click", () => controlMonitoring("stop"));

// --- Quick tools (POST /api/tools/run, same token as /api/*) -------------------
async function runTool(){
  const out = $("toolResult");
  const target = $("toolTarget").value.trim();
  out.hidden = false;
  if(!target){ out.textContent = t("Enter a target first."); return; }
  out.textContent = t("Running…");
  try{
    const res = await fetch(api("/api/tools/run"), { method: "POST", headers: {"Content-Type": "application/json"}, body: JSON.stringify({ tool: $("toolKind").value, target }) });
    let data = {};
    try { data = await res.json(); } catch(e) { /* non-JSON error body (e.g. plain-text 401) */ }
    if(!res.ok || data.ok === false) throw new Error(data.error || tf("Request failed (HTTP {0})", res.status));
    out.textContent = JSON.stringify(data.result, null, 2);
  } catch(e){ out.textContent = tf("Probe failed: {0}", e.message); }
}
$("btnToolRun").addEventListener("click", runTool);

function render(snap){
  lastSnap = snap;
  lastMessageAt = Date.now();
  chartErrorRaised = false;
  if(snap.series){
    for(const k of ["lat","loss","jit","dns","http"])
      if(Array.isArray(snap.series[k])) hist[k] = snap.series[k].map(p => ({t: p[0], v: p[1]}));
  }
  // v2.9.2 (Bug 5): with zero samples the cards showed "Availability
  // 100.0%" and "Stability 0/100" — scores for data that does not
  // exist. They show "—" until the first sample, like the desktop page.
  const hasSamples = snap.monitoring.sampleCount > 0;
  const cards = [
    [t("State"), t(snap.monitoring.state), snap.monitoring.state==="Running"?"good":snap.monitoring.state==="Paused"?"warn":"bad"],
    [t("Samples"), snap.monitoring.sampleCount, ""],
    [t("Availability"), hasSamples ? snap.monitoring.availabilityPercent.toFixed(1)+"%" : "—", !hasSamples?"":snap.monitoring.availabilityPercent>=97?"good":snap.monitoring.availabilityPercent>=90?"warn":"bad"],
    [t("Avg latency"), hasSamples ? snap.monitoring.avgLatencyMs.toFixed(1)+" ms" : "—", !hasSamples?"":snap.monitoring.avgLatencyMs<=150?"good":snap.monitoring.avgLatencyMs<=400?"warn":"bad"],
    [t("Stability"), hasSamples ? snap.monitoring.stabilityScore.toFixed(0)+"/100" : "—", !hasSamples?"":snap.monitoring.stabilityScore>=75?"good":snap.monitoring.stabilityScore>=50?"warn":"bad"],
    [t("Public IP"), snap.about.publicIp || "—", ""],
  ];
  $("statCards").innerHTML = cards.map(c =>
    '<div class="card"><div class="k">'+c[0]+'</div><div class="v '+c[2]+'">'+c[1]+'</div></div>').join("");
  syncCtlButtons();
  // Retain up to the longest window; the selector below only displays windowMinutes of it.
  // v2.9.1 (Item 2): retention is anchored to the data too (see
  // windowAnchor) — a viewer clock more than a day behind the sample
  // clock must not prune the whole history on arrival.
  let newestT = 0;
  for(const key of ["lat","loss","jit","dns","http"]){ const a = hist[key]; if(a.length) newestT = Math.max(newestT, a[a.length-1].t); }
  const keepCut = (newestT > 0 ? newestT : Date.now()/1000) - MAX_KEEP_SECONDS;
  for(const key of ["lat","loss","jit","dns","http"]) while(hist[key].length && hist[key][0].t < keepCut) hist[key].shift();
  updateWindowNote();
  const lat = windowed(hist.lat), loss = windowed(hist.loss), jit = windowed(hist.jit),
        dns = windowed(hist.dns), http = windowed(hist.http);
  // v2.8.0 (items 14/15): latency renders as the min/avg/max BAND (bucketed
  // client-side from the raw samples, mirroring ChartSeriesMath.BucketBand)
  // with the warning threshold line and disconnect markers (loss = 100%
  // crossings) — the same treatment as the desktop latency chart.
  const latBand = bucketBand(lat, 60);
  const latAvg = latBand.map(b => ({ t: b.t, v: b.avg }));
  const latThreshold = (snap.targets && snap.targets.latencyWarningMs) || 150;
  const latOpts = { label: t("Internet latency"), unit: " ms", band: latBand, threshold: latThreshold, markers: crossings(loss, 100) };
  // v2.9.2 (Bug 3): every chart draws inside its own safeDraw — one
  // chart's failure can no longer blank the others or die silently.
  safeDraw(() => draw($("c-lat"), latAvg, "#5B9BD5", true, null, latOpts));
  safeDraw(() => draw($("c-loss"), loss, "#D9A13B", true, 100, { label: t("Packet loss"), unit: " %" }));
  safeDraw(() => draw($("c-lat2"), latAvg, "#5B9BD5", true, null, latOpts));
  safeDraw(() => draw($("c-loss2"), loss, "#D9A13B", true, 100, { label: t("Packet loss"), unit: " %" }));
  safeDraw(() => draw($("c-jit"), jit, "#37B26C", false, null, { label: t("Jitter"), unit: " ms" }));
  safeDraw(() => draw($("c-dns"), dns, "#9B6FD0", false, null, { label: t("DNS response"), unit: " ms" }));
  safeDraw(() => draw($("c-http"), http, "#4EC9D4", false, null, { label: t("HTTP response (HEAD)"), unit: " ms" }));
  // v2.8.0 (item 11): stability as the arc gauge (higher-is-better zones).
  safeDraw(() => drawGauge($("c-gauge"), snap.monitoring.stabilityScore, 100, t("Stability"), true));
  safeDraw(() => renderTargets(snap));
  safeDraw(() => renderTraffic(snap));
  $("eventList").innerHTML = snap.events.length
    ? snap.events.map(e => '<div class="row"><span class="badge '+e.severity+'">'+t(e.severity)+'</span>'+
        esc(tm(e.message))+'<div class="meta">'+fmtTime(e.time)+' · '+t(e.category)+'</div></div>').join("")
    : '<div class="row muted">' + t("No events yet.") + '</div>';
  // A fully clean pass clears a chart error raised by an earlier frame.
  if(!chartErrorRaised){ const el = $("chartError"); if(el) el.hidden = true; }
}

// --- v2.8.0 (items 6/17 + Part E): Multi-Target section ----------------------
// Data: snap.targets — live status rows from the app PLUS the PERSISTED
// per-target latency history (the sample store's chart query, also served
// at GET /api/multi-targets). Unreachable probes are null points: gaps in
// the overlay and disconnect markers, exactly like the desktop charts.
function renderTargets(snap){
  if(!snap.targets) return;
  const tg = snap.targets;
  // v2.9.1 (Item 2): data-anchored window, same rule as windowed().
  let tgNewest = 0;
  (tg.series || []).forEach(s => { if(s.points.length) tgNewest = Math.max(tgNewest, s.points[s.points.length-1][0]); });
  const cut = (tgNewest > 0 ? tgNewest : Date.now()/1000) - windowMinutes*60;
  const byHost = {};
  (tg.series || []).forEach(s => { byHost[s.host] = s; });
  const tbody = $("mtTable").querySelector("tbody");
  tbody.innerHTML = (tg.targets || []).length
    ? tg.targets.map((r, i) => {
        const s = byHost[r.host];
        const spark = s ? sparkSvg(s.points.filter(p => p[0] >= cut), PAL[i % PAL.length]) : "—";
        return '<tr><td>' + esc(r.name) + '</td><td>' + esc(r.host) + '</td><td>' + esc(t(r.status)) + '</td><td>' +
          esc(r.latency) + '</td><td>' + spark + '</td><td>' + esc(r.lastChecked) + '</td></tr>';
      }).join("")
    : '<tr><td colspan="6" class="muted">' + t("No multi-target data yet.") + '</td></tr>';
  const overlay = (tg.series || []).map((s, i) => ({
    label: s.name, color: PAL[i % PAL.length],
    points: s.points.filter(p => p[0] >= cut).map(p => ({ t: p[0], v: p[1] }))
  }));
  const mtMarkers = [];
  (tg.series || []).forEach(s => s.points.forEach(p => { if(p[1] == null && p[0] >= cut) mtMarkers.push(p[0]); }));
  drawMulti($("c-mt"), overlay, { threshold: tg.latencyWarningMs, markers: mtMarkers.slice(0, 50) });
}

// --- v2.8.0 (Part E): Live Traffic section ----------------------------------
// Data: snap.traffic (also served at GET /api/traffic) — the Inspector's
// throughput series, protocol share, top destinations, GeoIP country
// rollup and hour-of-day heatmap, with the full Part D chart set.
function renderTraffic(snap){
  if(!snap.traffic){
    $("trafficNote").textContent = t("Live Traffic data is not available from this host.");
    return;
  }
  const tr = snap.traffic;
  $("trafficNote").textContent = tr.running ? "" : t("Capture is not running — start Live Traffic in the Windows app.");
  const tin = (tr.series.tin || []).map(p => ({ t: p[0], v: p[1] }));
  const tout = (tr.series.tout || []).map(p => ({ t: p[0], v: p[1] }));
  drawMulti($("c-tput"), [
    { label: t("Inbound"), points: windowed(tin) },
    { label: t("Outbound"), points: windowed(tout) }
  ], {});
  drawDonut($("c-proto"), tr.protocols || []);
  drawBars($("c-dest"), tr.destinations || []);
  drawBars($("c-country"), tr.countries || []);
  if(tr.heat) drawHeat($("c-heat"), tr.heat.labels || [], tr.heat.values || []);
}

// --- SSE connection + visible reconnecting/error state ---------------------------
function setBanner(show, text){
  const b = $("sseBanner");
  if(show){ b.hidden = false; if(text) $("sseBannerText").textContent = text; }
  else b.hidden = true;
}
function connect(){
  if(es){ try { es.close(); } catch(e) { /* already closed */ } }
  es = new EventSource(api("/events"));
  es.onopen = () => {
    $("lamp").classList.add("on");
    $("connText").textContent = t("live — SSE connected");
    setBanner(false);
    lastMessageAt = Date.now();
  };
  es.onerror = () => {
    $("lamp").classList.remove("on");
    $("connText").textContent = t("reconnecting…");
    setBanner(true, "Connection to the live feed was lost — retrying automatically…");
  };
  es.onmessage = ev => {
    // v2.9.0: the stall watchdog measures time since the last FRAME —
    // it previously only ever saw the connect time, so a healthy stream
    // older than 20 s was flagged "stalled" while data was flowing.
    lastMessageAt = Date.now();
    // v2.9.2 (Bug 3): a malformed frame or a render failure is logged
    // and surfaced in the chart-error bar — never swallowed silently
    // (the empty catch here is what made two releases' worth of blank
    // charts undiagnosable from the user's side).
    try { render(JSON.parse(ev.data)); }
    catch(err) { console.error("Dashboard frame error:", err); chartError(err); }
  };
}
$("sseRetry").addEventListener("click", () => {
  setBanner(true, "Reconnecting…");
  connect();
});
// EventSource retries on its own, but a stalled stream (open socket, no frames) would
// otherwise look live forever — flag it after 20 s without a frame.
setInterval(() => {
  if(!es || !lastMessageAt) return;
  const silent = (Date.now() - lastMessageAt)/1000;
  if(silent > 20){
    $("lamp").classList.remove("on");
    $("connText").textContent = t("connection stalled — retrying…");
    setBanner(true, tf("No live data for {0} s — the feed may have stalled. Retrying automatically…", Math.round(silent)));
  }
}, 5000);

// HTML escaping for server-supplied strings rendered into the page (event feed).
function esc(s){ return String(s == null ? "" : s).replace(/&/g,"&amp;").replace(/</g,"&lt;").replace(/>/g,"&gt;").replace(/"/g,"&quot;"); }

async function bootstrap(){
  try{
    const res = await fetch(api("/api/snapshot"));
    const snap = await res.json();
    $("aboutVersion").textContent = tf("Version {0} · {1}", snap.about.version, snap.about.runtime);
    render(snap);
  } catch(err){ console.error("Dashboard bootstrap error:", err); }
}
bootstrap();
connect();
window.addEventListener("resize", ()=>{ if(lastSnap) render(lastSnap); });
</script>
<script>
if ("serviceWorker" in navigator) { navigator.serviceWorker.register("/sw.js").catch(() => {}); }
</script>
</body>
</html>
""";

    /// <summary>PWA web app manifest (v2.1.0), served at /manifest.webmanifest.</summary>
    public const string Manifest = """
{
  "name": "Network Diagnostic Suite Professional",
  "short_name": "NetDiag",
  "start_url": "/",
  "scope": "/",
  "display": "standalone",
  "background_color": "#10161F",
  "theme_color": "#10161F",
  "icons": [
    { "src": "/icon.png", "sizes": "192x192", "type": "image/png", "purpose": "any" }
  ]
}
""";

    /// <summary>
    /// Service worker (v2.1.0; cache name bumped to v3 in v2.3.0), served at /sw.js: caches the app shell (the page
    /// itself and the icon) so the installed PWA opens instantly; API and event
    /// traffic is never cached — live data must always come from the network.
    /// </summary>
    public const string ServiceWorker = """
const CACHE = "netdiag-shell-v3";
self.addEventListener("install", e => {
  e.waitUntil(caches.open(CACHE).then(c => c.addAll(["/", "/icon.png"])).then(() => self.skipWaiting()));
});
self.addEventListener("activate", e => {
  e.waitUntil(caches.keys().then(names => Promise.all(
    names.filter(name => name !== CACHE).map(name => caches.delete(name))
  )).then(() => self.clients.claim()));
});
self.addEventListener("fetch", e => {
  const url = new URL(e.request.url);
  if (url.pathname.startsWith("/api/") || url.pathname === "/events") return;
  e.respondWith(fetch(e.request).then(r => {
    const copy = r.clone();
    caches.open(CACHE).then(c => c.put(e.request, copy)).catch(() => {});
    return r;
  }).catch(() => caches.match(e.request)));
});
""";

    /// <summary>
    /// The PWA icon (v2.1.0): a 192×192 PNG of the radar mark (concentric cyan
    /// rings with a glowing centre node on dark navy, matching the app icon),
    /// embedded as base64 so the dashboard stays a zero-file deployment.
    /// </summary>
    public static byte[] IconPng { get; } = Convert.FromBase64String(IconPngBase64);

    private const string IconPngBase64 = "iVBORw0KGgoAAAANSUhEUgAAAMAAAADACAIAAADdvvtQAAAHuElEQVR42u2dsXEcMQxFKY5Sh47cgV2CK1DoMlSRy3CoClyCq1ATDjRzoxlp7vaW+B8f4P+hfdolwEcsSGKXD1++fR+WdVbTLrAMkGWALANkGSDLMkCWAbIMkGWALMsAWQbIMkCWAbIsA2QZIMsAWQbIssYY49EueNPX3y/3/snr85P99rBhSesJVkzV7gBBodkZps4ApUCzG0wNAZLipj1JrQASR6clRh0AKsRNP5JqAxSIzomOzL27AcpEB9Rhmq0yQDGdRO6eKu3cCKC6i8WNl7nLAHRXH8h6v4cVxQDq5/ROFqkDdNzX5TLQHqbpAtQYnU5migJ00K1t1nPr2qsI0BFvttybrGi4FkDbolPXCUIA3XTcVrVaVbwx7S9N3bRXZAtZIgKJ0CO4PKM/rvIBuu4jnIPCR3BWU3MZSgaI7xpC5Oc3O5GhTICYTmlQVK/JUBpAV9wR6AuRTJNjUQpDOQARvCBY50owjc9QAkBo+3d4K0OHITZAUMuZFaXp1asiDFEBwtl8rjvTky2c1TSGeADp0AN1Lrkx6QzlA7Rip3JpH61tCMfKAZRIT/piP6GdiQxNtbEYeM3X5yeFLdiDzcjyknoECn9Il64ZwjU+KxmaieNyN3oOti19RikUgWKfzZ1qhkC28JOhmeijbekZ9HoxXDI0BX13r/0iyXJ4cl3ihWgUQIGxVLmcCj2cAhkCBaFpeszQiqS/Ey1brxh+69fnpyu3/vr7RXaoxM/CosIPbWFD6qtQgVZzZmT1vlSvVnF2uU5Iw66HIkEF50CE8BPSSNC+AbrZgpmQ4mEr0MIP9Phev8UVGwWDU2QOFBJ+QPSUeysjyg/oTKjMcU+nDSZEHcStt/tGIjT8rNAT3nPMBWJNr4rOwsLjBOjjX+9/fPAW4Qs5OitDWICiZrYgdNabd7nCzTu+/eDeO4bM6qFLA1MkeNB2Py6XjR3BuLJD3Gw8hCpgEp0SY49UfeAaduTizY6+m4Q+o4UfkZqhcIaUg9CURT6WHnLNUHitD9+f+Y+wrMmXzpoK4b7pa9NT0wDZrftAQ0ReqF3swZnb/SH8ydITztDiRRDeUNzKUNg702RIcH+jzF5YlbynUN/nA7QYgaWWHxMZSp+Nr/z5VBtqu31QvLp7Cz/CaoUfdBDaLgcSmf+3SYayEJxSLSbP/0sEVA6Cp/05OwWAKvlTJy89io+2rPDz6++/j//45+cPtFsWy6j5aD62GZchvvuUm4//u07SYpGXzutjbRcSw+k598v2qgcQaOTdywSIoXKTgyYRaPH5dY6GRYZ6LJnOwIFS1CMrHBR9ln3aU+eCX0IEkoJvnYAshgIh2OgRFuugqL6PZWjrr3NUTIDccifRlgEqmP00yKYNkGWALANkGSDLMkCWAbIMUA3FVoeha80MkGWAVFW3wL7BqwHFAIrdPIp67sQ+v2ptkKkcOJc1Ftf7Piv7EamKmQ0gSCSgaO4cCF+TJHqR3XMcLNLT493IegCBovS9NIBiT7kKIU/jzzCx7arPR2kddZD+XuaFDPSbqfrv5koDpP9eZkqMqfhpJdKJhSVS6U3aqXJiYe5HRvp9yCz30zan/Tn1/dUsCDX7stbsN2SVGar4WT42QG3mFy0DWLh7JyIG0KJurSCECz+JHTE9Uj1D7JYDRX39X6fP0Gd4dwOIPBsXZwh9mkfu/H/SWg8N+LIMBdKjOf/Pf4Q1PpWt8Vl6cID4B4jcPGKSidHN2/HDD8j8qTAIombjIicmh5/9Kzv/xz7CNM+3hoaiIxfXPA09GSCpJcEjjQnH6OAFTzhKOfwMdD1QSJHXiYu8/f5mj15+cLqR6AUL8qGqcgDd2+uxph6/4PufIRKp8MeWzubrw5dv39EP2pDFVkKQUJtpa/qTl0SLpIGvz09Z43Xl1lX2ziIjEHrQrI8bWq/g2ikVfka5c+MXCSBEo/VboPfOFKfx4bNxqKdAGKHp1Fl+FJ2FMZcG3vtxPaoppHpNcqBY9mO3kwL7j39rzfCjHoGuL+QgjgjNSjL4Q0U6iabtS/SoEw2nh/nux8QFDzPUnp6hc+DcIkMVMQqvGRrNDpyLRV6k1oc2isje05qF4SIqqGRCLQDHOgfqkKnsx3O+qPhqM2dolYxAA7M2Xy4UQRucuPvBiECgfYP1LFUkWc71UoEIhHtCR73Dmv6MRjiBY28+QINepAH1LLkx6Vv3PICGXqFPoItTGqBQ+EEFCG0zc189fQ9fpGyIDRDBcvEVRbSN5FQvASCO/YIYEUzjr1zkAETzgghGHItS1r3SABrcIhjN96xl3VUDoCFcc6jDjTI9+QAluiacpKym5u7Y5AM06LUNIUiJNCl9v08CoBKesk8+lcqLhc3qxfYZUSoR6Dgl7UNRLSdoAbQ5RhUNVwRopL7gZ3s7ADS2OTusupm6ALXHqIdp6gAN7bJDW1QAoE5O7zcYygA0NL5uuVvLWwF0ujNSuqRKO7cDaLF7oJ2k2SoDhOqwxc7LvbsBUsSIr+proR0AqkhSmzX0VgCVwKjZLl5DgDRJ6lpE0BmgdJh2KILbBSAaTLtVTu4IUBRVG1bZGiArWNMusAyQZYAsA2QZIMsyQJYBsgyQZYAsywBZBsgyQJYBsiwDZBkgywBZbfQf2oQ6YM7xyVEAAAAASUVORK5CYII=";

    /// <summary>
    /// Returns the dashboard page in the requested language ("en" default, "fa"
    /// for the Persian RTL variant added in v1.8.0). The Persian page is derived
    /// from the English one: static markup is translated, the document switches
    /// to RTL with a small CSS override block, and the translation dictionary is
    /// injected into the page's i18n table (the T constant) so the script's
    /// dynamic strings are translated by its t()/tf() helpers. Strings the
    /// dictionary does not cover fall back to English.
    /// </summary>
    public static string ForLanguage(string? language) =>
        string.Equals(language, "fa", StringComparison.OrdinalIgnoreCase) ? FaHtml.Value : Html;

    private static readonly Lazy<string> FaHtml = new(BuildFa);

    private const string FaCss = """
        /* --- fa (RTL) overrides, injected by DashboardAssets.ForLanguage --- */
        body{font-family:Tahoma,"Segoe UI",system-ui,sans-serif}
        th,td{text-align:right}
        .badge{margin-right:0;margin-left:8px}
        .brand h1,.card .k,th{letter-spacing:0}
        """;

    private const string FaDictionary = """
        {
          "Value": "مقدار",
          "State": "وضعیت",
          "Samples": "نمونه‌ها",
          "Availability": "دسترس‌پذیری",
          "Avg latency": "میانگین تأخیر",
          "Stability": "پایداری",
          "Public IP": "IP عمومی",
          "Internet latency": "تأخیر اینترنت",
          "Packet loss": "از دست رفتن بسته",
          "Jitter": "جیتر",
          "DNS response": "پاسخ DNS",
          "HTTP response (HEAD)": "پاسخ HTTP (HEAD)",
          "No samples yet.": "هنوز نمونه‌ای ثبت نشده است.",
          "{0} min": "{0} دقیقه",
          "{0} h": "{0} ساعت",
          "{0} h {1} min": "{0} ساعت و {1} دقیقه",
          "Showing all available data ({0}) — the server only keeps the last {1} of samples.": "نمایش همهٔ داده‌های موجود ({0}) — سرور فقط {1} آخر نمونه‌ها را نگه می‌دارد.",
          "Showing last {0} ({1} samples in window).": "نمایش {0} آخر ({1} نمونه در بازه).",
          "Could not start monitoring: {0}": "شروع پایش ممکن نشد: {0}",
          "Could not stop monitoring: {0}": "توقف پایش ممکن نشد: {0}",
          "Request failed (HTTP {0})": "درخواست ناموفق بود (HTTP {0})",
          "live — SSE connected": "زنده — اتصال SSE برقرار است",
          "reconnecting…": "در حال اتصال مجدد…",
          "connection stalled — retrying…": "اتصال متوقف شده — تلاش مجدد…",
          "No live data for {0} s — the feed may have stalled. Retrying automatically…": "{0} ثانیه است دادهٔ زنده‌ای نرسیده — ممکن است فید متوقف شده باشد. تلاش خودکار برای اتصال مجدد…",
          "No events yet.": "هنوز رویدادی ثبت نشده است.",
          "Version {0} · {1}": "نسخهٔ {0} · {1}",
          "online": "آنلاین",
          "offline": "آفلاین",
          "Device": "دستگاه",
          "IP": "IP",
          "Type": "نوع",
          "Status": "وضعیت",
          "Latency": "تأخیر",
          "Running": "در حال اجرا",
          "Paused": "متوقف موقت",
          "Stopped": "متوقف",
          "Unavailable": "در دسترس نیست",
          "Local": "این دستگاه",
          "Gateway": "گیت‌وی",
          "Host": "میزبان",
          "Informational": "اطلاعاتی",
          "Warning": "هشدار",
          "Critical": "بحرانی",
          "Connectivity": "اتصال",
          "PacketLoss": "از دست رفتن بسته",
          "Dns": "DNS",
          "Gateway became unreachable.": "گیت‌وی از دسترس خارج شد.",
          "Gateway connectivity restored.": "اتصال گیت‌وی برقرار شد.",
          "Internet connectivity lost.": "اتصال اینترنت قطع شد.",
          "Internet connectivity restored.": "اتصال اینترنت برقرار شد.",
          "Latency {0} ms crossed the {1} ms threshold.": "تأخیر {0} میلی‌ثانیه از آستانهٔ {1} میلی‌ثانیه عبور کرد.",
          "Packet loss {0}% crossed the {1}% threshold.": "از دست رفتن بسته {0}٪ از آستانهٔ {1}٪ عبور کرد.",
          "Jitter {0} ms crossed the {1} ms threshold.": "جیتر {0} میلی‌ثانیه از آستانهٔ {1} میلی‌ثانیه عبور کرد.",
          "DNS probe failed while Internet reachability was confirmed.": "پروب DNS ناموفق بود، درحالی‌که اینترنت در دسترس است.",
          "Gateway is unreachable.": "گیت‌وی در دسترس نیست.",
          "Internet connectivity is down.": "اتصال اینترنت قطع است.",
          "Latency {0} ms is above the {1} ms threshold.": "تأخیر {0} میلی‌ثانیه بالاتر از آستانهٔ {1} میلی‌ثانیه است.",
          "Packet loss {0}% is above the {1}% threshold.": "از دست رفتن بسته {0}٪ بالاتر از آستانهٔ {1}٪ است.",
          "Jitter {0} ms is above the {1} ms threshold.": "جیتر {0} میلی‌ثانیه بالاتر از آستانهٔ {1} میلی‌ثانیه است.",
          " Still ongoing.": " — همچنان ادامه دارد",
          "Enter a target first.": "ابتدا یک هدف وارد کنید.",
          "Running…": "در حال اجرا…",
          "Probe failed: {0}": "پروب ناموفق بود: {0}",
          "Inbound": "ورودی",
          "Outbound": "خروجی",
          "no data yet": "هنوز داده‌ای نیست",
          "no samples yet": "هنوز نمونه‌ای نیست",
          "A chart could not be drawn: ": "یک نمودار رسم نشد: ",
          "No multi-target data yet.": "هنوز دادهٔ چندهدفه‌ای ثبت نشده است.",
          "Capture is not running — start Live Traffic in the Windows app.": "ضبط ترافیک در حال اجرا نیست — ترافیک زنده را در برنامهٔ ویندوز شروع کنید.",
          "Live Traffic data is not available from this host.": "دادهٔ ترافیک زنده از این میزبان در دسترس نیست.",
          "Ok": "سالم",
          "Unknown": "نامشخص",
          "Down": "قطع"
        }
        """;

    private static string BuildFa()
    {
        var html = Html;
        html = html.Replace("<html lang=\"en\">", "<html lang=\"fa\" dir=\"rtl\">");
        html = html.Replace("<title>Network Diagnostic Suite Professional</title>",
            "<title>داشبورد وب — مجموعهٔ عیب‌یابی شبکه</title>");
        html = html.Replace("</style>", FaCss + "\n</style>");
        html = html.Replace("<h1>NETWORK DIAGNOSTIC SUITE</h1>", "<h1>مجموعهٔ عیب‌یابی شبکه</h1>");
        html = html.Replace(">Dashboard</button>", ">داشبورد</button>");
        html = html.Replace(">Live Monitoring</button>", ">پایش زنده</button>");
        html = html.Replace(">Live Traffic</button>", ">ترافیک زنده</button>");
        html = html.Replace("<h2>Live Traffic</h2>", "<h2>ترافیک زنده</h2>");
        html = html.Replace("<h2>Multi-Target</h2>", "<h2>چندهدفه</h2>");
        html = html.Replace("<h3>Stability score</h3>", "<h3>امتیاز پایداری</h3>");
        html = html.Replace("<h3>Multi-target latency (ms)</h3>", "<h3>تأخیر چندهدفه (میلی‌ثانیه)</h3>");
        html = html.Replace("<h3>Throughput (bytes/s)</h3>", "<h3>توان عملیاتی (بایت/ثانیه)</h3>");
        html = html.Replace("<h3>Protocol share (bytes)</h3>", "<h3>سهم پروتکل‌ها (بایت)</h3>");
        html = html.Replace("<h3>Traffic by destination country (bytes)</h3>", "<h3>ترافیک بر اساس کشور مقصد (بایت)</h3>");
        html = html.Replace("<h3>Traffic heatmap (bytes by hour of day)</h3>", "<h3>نقشهٔ حرارتی ترافیک (بایت بر اساس ساعت روز)</h3>");
        html = html.Replace("<th>Target</th>", "<th>هدف</th>");
        html = html.Replace("<th>Host</th>", "<th>میزبان</th>");
        html = html.Replace("<th>Trend</th>", "<th>روند</th>");
        html = html.Replace("<th>Last checked</th>", "<th>آخرین بررسی</th>");
        html = html.Replace("<h2>About</h2>", "<h2>درباره</h2>");
        html = html.Replace("Developed by: ", "توسعه‌دهنده: ");
        html = html.Replace("Official GitHub: ", "گیت‌هاب رسمی: ");
        html = html.Replace("Local web dashboard of the Windows application. All measurements come from the live",
            "داشبورد وب محلی برنامهٔ ویندوز. همهٔ اندازه‌گیری‌ها از موتور پایش زنده می‌آیند؛");
        html = html.Replace("monitoring engine; data updates arrive over Server-Sent Events without page reloads.",
            "داده‌ها بدون بارگذاری مجدد صفحه و از طریق Server-Sent Events به‌روز می‌شوند.");
        html = html.Replace("/*__I18N__*/{}", FaDictionary);
        return html;
    }
}

