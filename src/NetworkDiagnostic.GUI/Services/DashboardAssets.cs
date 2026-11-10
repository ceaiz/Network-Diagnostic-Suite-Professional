namespace NetworkDiagnostic.GUI.Services;

/// <summary>
/// Embedded assets for the local web dashboard: a single-page app served from memory.
/// It never reloads the page — live data arrives over Server-Sent Events and is rendered
/// into canvas charts. The visual language mirrors the WPF dark theme.
///
/// v1.7.0: nav/brand icons are inline SVG (the old icon-font glyphs rendered as
/// empty boxes on Android and other non-Windows browsers); charts have hover tooltips and
/// a 10 min / 1 h / 6 h window selector; the topology view has a live SVG map with status
/// colors plus the table as a detail view; Live Monitoring can start/stop the engine via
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
<title>Network Diagnostic Suite Professional</title>
<style>
:root{
  --window:#10161F; --sidebar:#0B1017; --card:#172130; --card-border:#263449;
  --text:#E7EEF7; --text2:#93A5BC; --accent:#3E93DD; --accent2:#5CA9EC;
  --good:#37B26C; --warn:#D9A13B; --bad:#D95757; --info:#5B9BD5; --input:#131C29;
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
.dot-node{display:inline-block;width:10px;height:10px;border-radius:50%;margin-right:7px}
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
.topo-legend{display:flex; gap:14px; flex-wrap:wrap; font-size:12px; color:var(--text2); margin-bottom:8px}
.topo-legend .sw{display:inline-block; width:10px; height:10px; border-radius:50%; margin-right:5px; vertical-align:-1px}
.topo-legend .sw.line{width:18px; height:0; border-top:2px solid #5B9BD5; border-radius:0; vertical-align:3px}
.topo-legend .sw.line.dashed{border-top-style:dashed; border-top-color:#8A93A6}
.topo-detail{font-size:12.5px; margin-top:10px; padding:10px 12px; background:#131C29; border:1px solid var(--card-border); border-radius:8px; white-space:pre-line}
.tnode{cursor:pointer}
.tnode:focus{outline:none}
.tnode:focus-visible circle, .tnode.sel circle{stroke:#fff; stroke-width:2.5}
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
      <button data-view="topology"><span class="icon"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><circle cx="6" cy="6" r="3"/><circle cx="18" cy="6" r="3"/><circle cx="12" cy="18" r="3"/><path d="M8.5 7.5l2.5 7.5M15.5 7.5l-2.5 7.5M9 6h6"/></svg></span>Topology</button>
      <button data-view="about"><span class="icon"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><circle cx="12" cy="12" r="9"/><path d="M12 11v5M12 8h.01"/></svg></span>About</button>
    </nav>
    <div class="conn"><span class="lamp" id="lamp"></span><span id="connText" aria-live="polite">connecting…</span></div>
  </aside>
  <main>
    <div class="sse-banner" id="sseBanner" hidden><span id="sseBannerText">Connection to the live feed was lost — retrying automatically…</span><button class="btn" id="sseRetry" type="button">Retry now</button></div>
    <section class="view active" id="view-dashboard">
      <h2>Dashboard</h2>
      <div class="cards" id="statCards"></div>
      <div class="toolbar"><span class="hint">Window:</span><div class="seg" role="group" aria-label="Chart time window"><button type="button" data-mins="10" class="active">10 min</button><button type="button" data-mins="60">1 h</button><button type="button" data-mins="360">6 h</button></div><span class="hint window-note"></span></div>
      <div class="chart"><h3>Internet latency (ms)</h3><canvas id="c-lat"></canvas></div>
      <div class="chart"><h3>Packet loss (%)</h3><canvas id="c-loss"></canvas></div>
    </section>
    <section class="view" id="view-monitoring">
      <h2>Live monitoring <span class="muted" id="monState" style="font-size:13px"></span></h2>
      <div class="toolbar">
        <button class="btn btn-primary" id="btnStart" type="button">Start monitoring</button>
        <button class="btn btn-danger" id="btnStop" type="button">Stop monitoring</button>
        <span class="hint" id="monCtlState"></span>
      </div>
      <div class="ctl-error" id="monCtlError" role="alert" hidden></div>
      <div class="toolbar"><span class="hint">Window:</span><div class="seg" role="group" aria-label="Chart time window"><button type="button" data-mins="10" class="active">10 min</button><button type="button" data-mins="60">1 h</button><button type="button" data-mins="360">6 h</button></div><span class="hint window-note"></span></div>
      <div class="chart"><h3>Internet latency (ms)</h3><canvas id="c-lat2"></canvas></div>
      <div class="chart"><h3>Packet loss (%)</h3><canvas id="c-loss2"></canvas></div>
      <div class="chart"><h3>Jitter (ms)</h3><canvas id="c-jit"></canvas></div>
      <div class="chart"><h3>DNS response (ms)</h3><canvas id="c-dns"></canvas></div>
      <div class="chart"><h3>HTTP response (ms)</h3><canvas id="c-http"></canvas></div>
      <h2 style="margin-top:20px">Events</h2>
      <div class="list" id="eventList"></div>
    </section>
    <section class="view" id="view-topology">
      <h2>Topology</h2>
      <p class="hint muted" style="margin-bottom:10px">Discovered devices, refreshed automatically. Run a discovery in the Windows app to populate the map.</p>
      <div class="chart"><h3>Network map</h3>
        <div class="topo-legend"><span><span class="sw" style="background:#2E9E5C"></span>This device</span><span><span class="sw" style="background:#E07B39"></span>Gateway</span><span><span class="sw" style="background:#37B26C"></span>Online</span><span><span class="sw" style="background:#6B7688"></span>Offline</span><span><span class="sw line"></span>Verified link</span><span><span class="sw line dashed"></span>Unverified link</span></div>
        <div id="topoMap"></div>
        <div class="topo-detail muted" id="topoDetail">Select a device on the map to see its details.</div>
      </div>
      <div class="table-scroll" id="topoTable"></div>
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
// Access token passthrough: the app opens this page with ?t=..., and every API/SSE call
// must carry the same token (EventSource cannot send headers, so the query string is used).
const TOKEN = new URLSearchParams(location.search).get("t") || "";
const api = p => p + (TOKEN ? (p.includes("?") ? "&" : "?") + "t=" + encodeURIComponent(TOKEN) : "");
let lastSnap = null;
let lastMessageAt = 0;
let es = null;
// Chart window in minutes. The server sends the whole series buffer (up to 6,000 samples,
// i.e. ~100 min at a 1 s interval, ~8 h at the default 5 s interval); the selector only
// ever shows what actually arrived, and the note under it says how much that is.
let windowMinutes = 10;
const MAX_KEEP_SECONDS = 6 * 3600 + 300; // keep a little more than the longest window
document.querySelectorAll("#nav button").forEach(b => b.addEventListener("click", () => {
  document.querySelectorAll("#nav button").forEach(x => x.classList.remove("active"));
  document.querySelectorAll(".view").forEach(v => v.classList.remove("active"));
  b.classList.add("active"); $("view-" + b.dataset.view).classList.add("active");
  if (b.dataset.view === "topology") loadTopology();
}));
document.querySelectorAll(".seg button").forEach(b => b.addEventListener("click", () => {
  windowMinutes = parseInt(b.dataset.mins, 10) || 10;
  document.querySelectorAll(".seg button").forEach(x => x.classList.toggle("active", x.dataset.mins === b.dataset.mins));
  if (lastSnap) render(lastSnap);
}));

// --- Charts: draw + nearest-point hover tooltip ---------------------------------
// Geometry of the last draw per canvas, so mousemove can find the nearest sample
// without redrawing from scratch. X/Y match draw() exactly (left gutter 30, right 10).
const chartGeom = {};
const chartArgs = {};
function draw(canvas, points, color, area, fixedMax, opts, hl){
  if(!canvas) return;
  opts = opts || {};
  chartArgs[canvas.id] = { points, color, area, fixedMax, opts };
  const dpr = window.devicePixelRatio || 1;
  const w = canvas.clientWidth, h = canvas.clientHeight;
  if(canvas.width !== w*dpr || canvas.height !== h*dpr){ canvas.width = w*dpr; canvas.height = h*dpr; }
  const ctx = canvas.getContext("2d");
  ctx.setTransform(dpr,0,0,dpr,0,0);
  ctx.clearRect(0,0,w,h);
  ctx.font = "10px system-ui"; ctx.fillStyle = "#5C6C82"; ctx.strokeStyle = "#223046"; ctx.lineWidth = 1;
  for(let g=0; g<5; g++){ const y = h*(g/4)+0.5; ctx.beginPath(); ctx.moveTo(30,y); ctx.lineTo(w-6,y); ctx.stroke(); }
  if(points.length === 0){
    ctx.fillStyle="#5C6C82";
    ctx.fillText("no samples yet — press Start above (Live Monitoring) or in the Windows app", 36, h/2);
    chartGeom[canvas.id] = null;
    return;
  }
  const vals = points.map(p=>p.v);
  let max = fixedMax || Math.max(...vals)*1.15 || 1; const min = 0;
  const t0 = points[0].t, t1 = Math.max(points[points.length-1].t, t0+1);
  const X = t => 30 + (w-40)*(t-t0)/(t1-t0);
  const Y = v => h-14 - (h-24)*((v-min)/(max-min));
  chartGeom[canvas.id] = { points, t0, t1, max, min, w, h, X, Y };
  ctx.fillStyle="#5C6C82";
  for(let g=0; g<5; g++){ const v = max - (max/4)*g; ctx.fillText(v >= 100 ? v.toFixed(0) : v.toFixed(1), 2, h*(g/4)+10); }
  if(area && points.length > 1){
    ctx.beginPath(); ctx.moveTo(X(points[0].t), Y(points[0].v));
    for(const p of points) ctx.lineTo(X(p.t), Y(p.v));
    ctx.lineTo(X(points[points.length-1].t), h-14); ctx.lineTo(X(points[0].t), h-14); ctx.closePath();
    ctx.fillStyle = color + "38"; ctx.fill();
  }
  ctx.beginPath();
  points.forEach((p,i)=> i ? ctx.lineTo(X(p.t),Y(p.v)) : ctx.moveTo(X(p.t),Y(p.v)));
  ctx.strokeStyle = color; ctx.lineWidth = 1.8; ctx.stroke();
  const last = points[points.length-1];
  ctx.fillStyle = color; ctx.beginPath(); ctx.arc(X(last.t), Y(last.v), 3, 0, 7); ctx.fill();
  if(hl){
    ctx.save();
    ctx.strokeStyle = "#E7EEF7"; ctx.lineWidth = 1; ctx.setLineDash([4,3]);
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
  tip.innerHTML = '<div class="tt-t">' + (a.opts.label || "Value") + " · " + fmtWhen(best.t) + '</div>' +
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

const hist = { lat:[], loss:[], jit:[], dns:[], http:[] };
function push(series, t, v, cap){
  const arr = hist[series]; arr.push({t, v});
  while(arr.length > cap) arr.shift();
}
function windowed(points){
  const cut = (Date.now()/1000) - windowMinutes*60;
  return points.filter(p => p.t >= cut);
}
function fmtSpan(seconds){
  if(seconds < 3600) return Math.max(1, Math.round(seconds/60)) + " min";
  const h = Math.floor(seconds/3600), m = Math.round((seconds % 3600)/60);
  return m ? h + " h " + m + " min" : h + " h";
}
function updateWindowNote(){
  let first = Infinity, last = -Infinity, total = 0;
  for(const k of ["lat","loss","jit","dns","http"]){
    const a = hist[k]; total += a.length;
    if(a.length){ first = Math.min(first, a[0].t); last = Math.max(last, a[a.length-1].t); }
  }
  const note = total === 0 ? "No samples yet."
    : (last - first) < windowMinutes*60 - 60
      ? "Showing all available data (" + fmtSpan(last - first) + ") — the server only keeps the last " + fmtSpan(MAX_KEEP_SECONDS) + " of samples."
      : "Showing last " + fmtSpan(windowMinutes*60) + " (" + total + " samples in window).";
  document.querySelectorAll(".window-note").forEach(n => n.textContent = note);
}

function stateColor(state){ return state==="Running" ? "good" : state==="Paused" ? "warn" : "bad"; }

// --- Monitoring start/stop (POST /api/monitoring/start|stop, same token as /api/*) ---
function syncCtlButtons(){
  const state = lastSnap && lastSnap.monitoring ? lastSnap.monitoring.state : "";
  const running = state === "Running" || state === "Paused";
  $("btnStart").disabled = running;
  $("btnStop").disabled = !running;
  $("monCtlState").textContent = state ? "· " + state : "";
  $("monState").textContent = state ? "· " + state : "";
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
      throw new Error(data.error || ("Request failed (HTTP " + res.status + ")"));
    try { render(await (await fetch(api("/api/snapshot"))).json()); }
    catch(e) { /* the next SSE frame will refresh the state */ }
  } catch(e){
    err.textContent = (action === "start" ? "Could not start monitoring: " : "Could not stop monitoring: ") + e.message;
    err.hidden = false;
  } finally {
    syncCtlButtons();
  }
}
$("btnStart").addEventListener("click", () => controlMonitoring("start"));
$("btnStop").addEventListener("click", () => controlMonitoring("stop"));

function render(snap){
  lastSnap = snap;
  lastMessageAt = Date.now();
  if(snap.series){
    for(const k of ["lat","loss","jit","dns","http"])
      if(Array.isArray(snap.series[k])) hist[k] = snap.series[k].map(p => ({t: p[0], v: p[1]}));
  }
  const cards = [
    ["State", snap.monitoring.state, snap.monitoring.state==="Running"?"good":snap.monitoring.state==="Paused"?"warn":"bad"],
    ["Samples", snap.monitoring.sampleCount, ""],
    ["Availability", snap.monitoring.availabilityPercent.toFixed(1)+"%", snap.monitoring.availabilityPercent>=97?"good":snap.monitoring.availabilityPercent>=90?"warn":"bad"],
    ["Avg latency", snap.monitoring.avgLatencyMs.toFixed(1)+" ms", snap.monitoring.avgLatencyMs<=150?"good":snap.monitoring.avgLatencyMs<=400?"warn":"bad"],
    ["Stability", snap.monitoring.stabilityScore.toFixed(0)+"/100", snap.monitoring.stabilityScore>=75?"good":snap.monitoring.stabilityScore>=50?"warn":"bad"],
    ["Public IP", snap.about.publicIp || "—", ""],
  ];
  $("statCards").innerHTML = cards.map(c =>
    '<div class="card"><div class="k">'+c[0]+'</div><div class="v '+c[2]+'">'+c[1]+'</div></div>').join("");
  syncCtlButtons();
  // Retain up to the longest window; the selector below only displays windowMinutes of it.
  const keepCut = (Date.now()/1000) - MAX_KEEP_SECONDS;
  for(const key of ["lat","loss","jit","dns","http"]) while(hist[key].length && hist[key][0].t < keepCut) hist[key].shift();
  updateWindowNote();
  const lat = windowed(hist.lat), loss = windowed(hist.loss), jit = windowed(hist.jit),
        dns = windowed(hist.dns), http = windowed(hist.http);
  draw($("c-lat"), lat, "#5B9BD5", true, null, { label: "Internet latency", unit: " ms" });
  draw($("c-loss"), loss, "#D9A13B", true, 100, { label: "Packet loss", unit: " %" });
  draw($("c-lat2"), lat, "#5B9BD5", true, null, { label: "Internet latency", unit: " ms" });
  draw($("c-loss2"), loss, "#D9A13B", true, 100, { label: "Packet loss", unit: " %" });
  draw($("c-jit"), jit, "#37B26C", false, null, { label: "Jitter", unit: " ms" });
  draw($("c-dns"), dns, "#9B6FD0", false, null, { label: "DNS response", unit: " ms" });
  draw($("c-http"), http, "#4EC9D4", false, null, { label: "HTTP response", unit: " ms" });
  $("eventList").innerHTML = snap.events.length
    ? snap.events.map(e => '<div class="row"><span class="badge '+e.severity+'">'+e.severity+'</span>'+
        e.message+'<div class="meta">'+fmtTime(e.time)+' · '+e.category+'</div></div>').join("")
    : '<div class="row muted">No events yet.</div>';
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
    $("connText").textContent = "live — SSE connected";
    setBanner(false);
    lastMessageAt = Date.now();
  };
  es.onerror = () => {
    $("lamp").classList.remove("on");
    $("connText").textContent = "reconnecting…";
    setBanner(true, "Connection to the live feed was lost — retrying automatically…");
  };
  es.onmessage = ev => {
    try { render(JSON.parse(ev.data)); } catch(err) { /* ignore malformed frame */ }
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
    $("connText").textContent = "connection stalled — retrying…";
    setBanner(true, "No live data for " + Math.round(silent) + " s — the feed may have stalled. Retrying automatically…");
  }
}, 5000);

// --- Topology: live SVG map (status colors, click for details) + table ------------
function esc(s){ return String(s == null ? "" : s).replace(/&/g,"&amp;").replace(/</g,"&lt;").replace(/>/g,"&gt;").replace(/"/g,"&quot;"); }
let lastTopo = null;
let selectedNodeId = null;
function nodeColor(n){
  if(n.kind === "Local") return "#2E9E5C";
  if(n.kind === "Gateway") return n.status === "online" ? "#E07B39" : "#6B7688";
  return n.status === "online" ? "#37B26C" : "#6B7688";
}
function selectNode(id){
  selectedNodeId = id;
  const n = lastTopo && lastTopo.nodes ? lastTopo.nodes.find(x => String(x.id) === String(id)) : null;
  document.querySelectorAll("#topoMap .tnode").forEach(g => g.classList.toggle("sel", String(g.dataset.id) === String(id)));
  document.querySelectorAll("#topoTable tr[data-id]").forEach(tr => tr.classList.toggle("sel", String(tr.dataset.id) === String(id)));
  if(!n){ $("topoDetail").textContent = "Select a device on the map to see its details."; return; }
  $("topoDetail").textContent = n.label + "\nIP: " + (n.ip || "—") + " · Type: " + n.kind +
    "\nStatus: " + (n.status === "online" ? "online" : "offline") +
    (n.latencyMs != null ? " · Latency: " + n.latencyMs.toFixed(1) + " ms" : "");
}
async function loadTopology(){
  try{
    const res = await fetch(api("/api/topology"));
    const data = await res.json();
    if(!data.nodes || !data.nodes.length){
      lastTopo = data;
      $("topoMap").innerHTML = '<div class="row muted" style="padding:12px">No topology discovered yet. Open the Topology page in the Windows app and press “Refresh discovery”.</div>';
      $("topoTable").innerHTML = "";
      $("topoDetail").textContent = "Select a device on the map to see its details.";
      return;
    }
    lastTopo = data;
    const W = Math.min(920, Math.max(560, $("topoMap").clientWidth || 720)), H = Math.max(340, W*0.55);
    const px = n => Math.min(Math.max((n.x*0.84+0.08)*W, 18), W-18);
    const py = n => Math.min(Math.max((n.y*0.78+0.1)*H, 20), H-36);
    const byId = {};
    data.nodes.forEach(n => byId[n.id] = n);
    let svg = '<svg viewBox="0 0 '+W+' '+H+'" style="width:100%;height:auto" role="group" aria-label="Network topology map">';
    for(const e of data.edges){
      const a = byId[e.from], b = byId[e.to];
      if(!a||!b) continue;
      svg += '<line x1="'+px(a)+'" y1="'+py(a)+'" x2="'+px(b)+'" y2="'+py(b)+'" stroke="'+(e.verified?"#5B9BD5":"#8A93A6")+'" stroke-width="'+(e.verified?2:1.2)+'" '+(e.verified?"":'stroke-dasharray="5,4"')+'><title>'+esc(a.label)+' — '+esc(b.label)+(e.verified?" (verified)":" (unverified)")+'</title></line>';
    }
    for(const n of data.nodes){
      const r = (n.kind==="Local"||n.kind==="Gateway"?15:11);
      const title = n.label + " · " + (n.ip || "") + " · " + n.kind + " · " + (n.status==="online"?"online":"offline") +
        (n.latencyMs!=null ? " · " + n.latencyMs.toFixed(1) + " ms" : "");
      svg += '<g class="tnode'+(String(n.id)===String(selectedNodeId)?" sel":"")+'" tabindex="0" role="button" data-id="'+esc(n.id)+'" aria-label="'+esc(title)+'">' +
        '<title>'+esc(title)+'</title>' +
        '<circle cx="'+px(n)+'" cy="'+py(n)+'" r="'+r+'" fill="'+nodeColor(n)+'" stroke="#ffffff55"/>' +
        '<text x="'+px(n)+'" y="'+(py(n)+r+14)+'" fill="#D8E0EC" font-size="11" text-anchor="middle">'+esc(n.label)+'</text>' +
        '<text x="'+px(n)+'" y="'+(py(n)+r+27)+'" fill="#93A5BC" font-size="10" text-anchor="middle">'+esc(n.ip || "")+'</text>' +
        '</g>';
    }
    svg += '</svg>';
    $("topoMap").innerHTML = svg;
    document.querySelectorAll("#topoMap .tnode").forEach(g => {
      g.addEventListener("click", () => selectNode(g.dataset.id));
      g.addEventListener("keydown", e => { if(e.key === "Enter" || e.key === " "){ e.preventDefault(); selectNode(g.dataset.id); } });
    });
    if(selectedNodeId) selectNode(selectedNodeId);
    $("topoTable").innerHTML = '<table><thead><tr><th>Device</th><th>IP</th><th>Type</th><th>Status</th><th>Latency</th></tr></thead><tbody>'+
      data.nodes.map(n=>'<tr data-id="'+esc(n.id)+'" class="'+(String(n.id)===String(selectedNodeId)?"sel":"")+'"><td>'+esc(n.label)+'</td><td>'+esc(n.ip)+'</td><td>'+esc(n.kind)+'</td><td><span class="dot-node" style="background:'+nodeColor(n)+'"></span>'+(n.status==="online"?"online":"offline")+'</td><td>'+(n.latencyMs!=null? n.latencyMs.toFixed(1)+" ms":"—")+'</td></tr>').join("")+'</tbody></table>';
    document.querySelectorAll("#topoTable tr[data-id]").forEach(tr => tr.addEventListener("click", () => selectNode(tr.dataset.id)));
  } catch(err){ $("topoMap").innerHTML = '<div class="row muted" style="padding:12px">Topology unavailable.</div>'; }
}
setInterval(()=>{ if($("view-topology").classList.contains("active")) loadTopology(); }, 5000);

async function bootstrap(){
  try{
    const res = await fetch(api("/api/snapshot"));
    const snap = await res.json();
    $("aboutVersion").textContent = "Version "+snap.about.version+" · "+snap.about.runtime;
    render(snap);
  } catch(err){}
}
bootstrap();
connect();
window.addEventListener("resize", ()=>{ if(lastSnap) render(lastSnap); });
</script>
</body>
</html>
""";
}
