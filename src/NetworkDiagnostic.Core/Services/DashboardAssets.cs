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
<meta name="theme-color" content="#10161F">
<link rel="manifest" href="/manifest.webmanifest">
<link rel="icon" type="image/png" href="/icon.png">
<link rel="apple-touch-icon" href="/icon.png">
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
      <div class="toolbar"><span class="hint">Window:</span><div class="seg" role="group" aria-label="Chart time window"><button type="button" data-mins="10" class="active">10 min</button><button type="button" data-mins="60">1 h</button><button type="button" data-mins="360">6 h</button></div><span class="hint window-note"></span></div>
      <div class="chart"><h3>Internet latency (ms)</h3><canvas id="c-lat2"></canvas></div>
      <div class="chart"><h3>Packet loss (%)</h3><canvas id="c-loss2"></canvas></div>
      <div class="chart"><h3>Jitter (ms)</h3><canvas id="c-jit"></canvas></div>
      <div class="chart"><h3>DNS response (ms)</h3><canvas id="c-dns"></canvas></div>
      <div class="chart"><h3>HTTP response (HEAD) (ms)</h3><canvas id="c-http"></canvas></div>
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
  if(seconds < 3600) return tf("{0} min", Math.max(1, Math.round(seconds/60)));
  const h = Math.floor(seconds/3600), m = Math.round((seconds % 3600)/60);
  return m ? tf("{0} h {1} min", h, m) : tf("{0} h", h);
}
function updateWindowNote(){
  let first = Infinity, last = -Infinity, total = 0;
  for(const k of ["lat","loss","jit","dns","http"]){
    const a = hist[k]; total += a.length;
    if(a.length){ first = Math.min(first, a[0].t); last = Math.max(last, a[a.length-1].t); }
  }
  const note = total === 0 ? t("No samples yet.")
    : (last - first) < windowMinutes*60 - 60
      ? tf("Showing all available data ({0}) — the server only keeps the last {1} of samples.", fmtSpan(last - first), fmtSpan(MAX_KEEP_SECONDS))
      : tf("Showing last {0} ({1} samples in window).", fmtSpan(windowMinutes*60), total);
  document.querySelectorAll(".window-note").forEach(n => n.textContent = note);
}

function stateColor(state){ return state==="Running" ? "good" : state==="Paused" ? "warn" : "bad"; }

// --- Monitoring start/stop (POST /api/monitoring/start|stop, same token as /api/*) ---
function syncCtlButtons(){
  const state = lastSnap && lastSnap.monitoring ? lastSnap.monitoring.state : "";
  const running = state === "Running" || state === "Paused";
  $("btnStart").disabled = running;
  $("btnStop").disabled = !running;
  $("monCtlState").textContent = state ? "· " + t(state) : "";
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
  if(snap.series){
    for(const k of ["lat","loss","jit","dns","http"])
      if(Array.isArray(snap.series[k])) hist[k] = snap.series[k].map(p => ({t: p[0], v: p[1]}));
  }
  const cards = [
    [t("State"), t(snap.monitoring.state), snap.monitoring.state==="Running"?"good":snap.monitoring.state==="Paused"?"warn":"bad"],
    [t("Samples"), snap.monitoring.sampleCount, ""],
    [t("Availability"), snap.monitoring.availabilityPercent.toFixed(1)+"%", snap.monitoring.availabilityPercent>=97?"good":snap.monitoring.availabilityPercent>=90?"warn":"bad"],
    [t("Avg latency"), snap.monitoring.avgLatencyMs.toFixed(1)+" ms", snap.monitoring.avgLatencyMs<=150?"good":snap.monitoring.avgLatencyMs<=400?"warn":"bad"],
    [t("Stability"), snap.monitoring.stabilityScore.toFixed(0)+"/100", snap.monitoring.stabilityScore>=75?"good":snap.monitoring.stabilityScore>=50?"warn":"bad"],
    [t("Public IP"), snap.about.publicIp || "—", ""],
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
  draw($("c-lat"), lat, "#5B9BD5", true, null, { label: t("Internet latency"), unit: " ms" });
  draw($("c-loss"), loss, "#D9A13B", true, 100, { label: t("Packet loss"), unit: " %" });
  draw($("c-lat2"), lat, "#5B9BD5", true, null, { label: t("Internet latency"), unit: " ms" });
  draw($("c-loss2"), loss, "#D9A13B", true, 100, { label: t("Packet loss"), unit: " %" });
  draw($("c-jit"), jit, "#37B26C", false, null, { label: t("Jitter"), unit: " ms" });
  draw($("c-dns"), dns, "#9B6FD0", false, null, { label: t("DNS response"), unit: " ms" });
  draw($("c-http"), http, "#4EC9D4", false, null, { label: t("HTTP response (HEAD)"), unit: " ms" });
  $("eventList").innerHTML = snap.events.length
    ? snap.events.map(e => '<div class="row"><span class="badge '+e.severity+'">'+t(e.severity)+'</span>'+
        esc(tm(e.message))+'<div class="meta">'+fmtTime(e.time)+' · '+t(e.category)+'</div></div>').join("")
    : '<div class="row muted">' + t("No events yet.") + '</div>';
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
    $("connText").textContent = t("connection stalled — retrying…");
    setBanner(true, tf("No live data for {0} s — the feed may have stalled. Retrying automatically…", Math.round(silent)));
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
  if(!n){ $("topoDetail").textContent = t("Select a device on the map to see its details."); return; }
  $("topoDetail").textContent = n.label + "\n" + tf("IP: {0} · Type: {1}", n.ip || "—", t(n.kind)) +
    "\n" + tf("Status: {0}", n.status === "online" ? t("online") : t("offline")) +
    (n.latencyMs != null ? tf(" · Latency: {0} ms", n.latencyMs.toFixed(1)) : "");
}
async function loadTopology(){
  try{
    const res = await fetch(api("/api/topology"));
    const data = await res.json();
    if(!data.nodes || !data.nodes.length){
      lastTopo = data;
      $("topoMap").innerHTML = '<div class="row muted" style="padding:12px">' + t("No topology discovered yet. Open the Topology page in the Windows app and press “Refresh discovery”.") + '</div>';
      $("topoTable").innerHTML = "";
      $("topoDetail").textContent = t("Select a device on the map to see its details.");
      return;
    }
    lastTopo = data;
    const W = Math.min(920, Math.max(560, $("topoMap").clientWidth || 720)), H = Math.max(340, W*0.55);
    const px = n => Math.min(Math.max((n.x*0.84+0.08)*W, 18), W-18);
    const py = n => Math.min(Math.max((n.y*0.78+0.1)*H, 20), H-36);
    const byId = {};
    data.nodes.forEach(n => byId[n.id] = n);
    let svg = '<svg viewBox="0 0 '+W+' '+H+'" style="width:100%;height:auto" role="group" aria-label="' + t("Network topology map") + '">';
    for(const e of data.edges){
      const a = byId[e.from], b = byId[e.to];
      if(!a||!b) continue;
      svg += '<line x1="'+px(a)+'" y1="'+py(a)+'" x2="'+px(b)+'" y2="'+py(b)+'" stroke="'+(e.verified?"#5B9BD5":"#8A93A6")+'" stroke-width="'+(e.verified?2:1.2)+'" '+(e.verified?"":'stroke-dasharray="5,4"')+'><title>'+esc(a.label)+' — '+esc(b.label)+(e.verified?t(" (verified)"):t(" (unverified)"))+'</title></line>';
    }
    for(const n of data.nodes){
      const r = (n.kind==="Local"||n.kind==="Gateway"?15:11);
      const title = n.label + " · " + (n.ip || "") + " · " + t(n.kind) + " · " + (n.status==="online"?t("online"):t("offline")) +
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
    $("topoTable").innerHTML = '<table><thead><tr><th>'+t("Device")+'</th><th>'+t("IP")+'</th><th>'+t("Type")+'</th><th>'+t("Status")+'</th><th>'+t("Latency")+'</th></tr></thead><tbody>'+
      data.nodes.map(n=>'<tr data-id="'+esc(n.id)+'" class="'+(String(n.id)===String(selectedNodeId)?"sel":"")+'"><td>'+esc(n.label)+'</td><td>'+esc(n.ip)+'</td><td>'+esc(t(n.kind))+'</td><td><span class="dot-node" style="background:'+nodeColor(n)+'"></span>'+(n.status==="online"?t("online"):t("offline"))+'</td><td>'+(n.latencyMs!=null? n.latencyMs.toFixed(1)+" ms":"—")+'</td></tr>').join("")+'</tbody></table>';
    document.querySelectorAll("#topoTable tr[data-id]").forEach(tr => tr.addEventListener("click", () => selectNode(tr.dataset.id)));
  } catch(err){ $("topoMap").innerHTML = '<div class="row muted" style="padding:12px">' + t("Topology unavailable.") + '</div>'; }
}
setInterval(()=>{ if($("view-topology").classList.contains("active")) loadTopology(); }, 5000);

async function bootstrap(){
  try{
    const res = await fetch(api("/api/snapshot"));
    const snap = await res.json();
    $("aboutVersion").textContent = tf("Version {0} · {1}", snap.about.version, snap.about.runtime);
    render(snap);
  } catch(err){}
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

    private const string IconPngBase64 = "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";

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
        .dot-node{margin-right:0;margin-left:7px}
        .topo-legend .sw{margin-right:0;margin-left:5px}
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
          "Select a device on the map to see its details.": "برای دیدن جزئیات، دستگاهی را روی نقشه انتخاب کنید.",
          "IP: {0} · Type: {1}": "IP: {0} · نوع: {1}",
          "Status: {0}": "وضعیت: {0}",
          " · Latency: {0} ms": " · تأخیر: {0} میلی‌ثانیه",
          "online": "آنلاین",
          "offline": "آفلاین",
          "No topology discovered yet. Open the Topology page in the Windows app and press “Refresh discovery”.": "هنوز توپولوژی‌ای کشف نشده است. صفحهٔ توپولوژی را در برنامهٔ ویندوز باز کنید و «تازه‌سازی کشف» را بزنید.",
          "Topology unavailable.": "توپولوژی در دسترس نیست.",
          "Network topology map": "نقشهٔ توپولوژی شبکه",
          " (verified)": " (تأییدشده)",
          " (unverified)": " (تأییدنشده)",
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
          "Probe failed: {0}": "پروب ناموفق بود: {0}"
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
        html = html.Replace(">Topology</button>", ">توپولوژی</button>");
        html = html.Replace(">About</button>", ">درباره</button>");
        html = html.Replace("<span id=\"connText\" aria-live=\"polite\">connecting…</span>",
            "<span id=\"connText\" aria-live=\"polite\">در حال اتصال…</span>");
        html = html.Replace("<span id=\"sseBannerText\">Connection to the live feed was lost — retrying automatically…</span>",
            "<span id=\"sseBannerText\">اتصال به دادهٔ زنده قطع شد — تلاش خودکار برای اتصال مجدد…</span>");
        html = html.Replace("<button class=\"btn\" id=\"sseRetry\" type=\"button\">Retry now</button>",
            "<button class=\"btn\" id=\"sseRetry\" type=\"button\">تلاش مجدد</button>");
        html = html.Replace("<h2>Dashboard</h2>", "<h2>داشبورد</h2>");
        html = html.Replace("<span class=\"hint\">Window:</span>", "<span class=\"hint\">بازه:</span>");
        html = html.Replace(">10 min</button>", ">۱۰ دقیقه</button>");
        html = html.Replace(">1 h</button>", ">۱ ساعت</button>");
        html = html.Replace(">6 h</button>", ">۶ ساعت</button>");
        html = html.Replace("<h3>Internet latency (ms)</h3>", "<h3>تأخیر اینترنت (میلی‌ثانیه)</h3>");
        html = html.Replace("<h3>Packet loss (%)</h3>", "<h3>از دست رفتن بسته (٪)</h3>");
        html = html.Replace("<h3>Jitter (ms)</h3>", "<h3>جیتر (میلی‌ثانیه)</h3>");
        html = html.Replace("<h3>DNS response (ms)</h3>", "<h3>پاسخ DNS (میلی‌ثانیه)</h3>");
        html = html.Replace("<h3>HTTP response (HEAD) (ms)</h3>", "<h3>پاسخ HTTP (HEAD) (میلی‌ثانیه)</h3>");
        html = html.Replace("<h2>Live monitoring <span", "<h2>پایش زنده <span");
        html = html.Replace(">Start monitoring</button>", ">شروع پایش</button>");
        html = html.Replace(">Stop monitoring</button>", ">توقف پایش</button>");
        html = html.Replace("<h3 style=\"margin-top:0\">Quick tools</h3>", "<h3 style=\"margin-top:0\">ابزارهای سریع</h3>");
        html = html.Replace(">DNS lookup</option>", ">جستجوی DNS</option>");
        html = html.Replace(">HTTP check</option>", ">بررسی HTTP</option>");
        html = html.Replace("placeholder=\"Target (host, name or URL)\"", "placeholder=\"هدف (هاست، نام یا URL)\"");
        html = html.Replace("id=\"btnToolRun\" type=\"button\">Run</button>", "id=\"btnToolRun\" type=\"button\">اجرا</button>");
        html = html.Replace("<h2 style=\"margin-top:20px\">Events</h2>", "<h2 style=\"margin-top:20px\">رویدادها</h2>");
        html = html.Replace("<h2>Topology</h2>", "<h2>توپولوژی</h2>");
        html = html.Replace("Discovered devices, refreshed automatically. Run a discovery in the Windows app to populate the map.",
            "دستگاه‌های کشف‌شده، با تازه‌سازی خودکار. برای پر کردن نقشه، در برنامهٔ ویندوز یک کشف اجرا کنید.");
        html = html.Replace("<h3>Network map</h3>", "<h3>نقشهٔ شبکه</h3>");
        html = html.Replace(">This device</span>", ">این دستگاه</span>");
        html = html.Replace(">Gateway</span>", ">گیت‌وی</span>");
        html = html.Replace(">Online</span>", ">آنلاین</span>");
        html = html.Replace(">Offline</span>", ">آفلاین</span>");
        html = html.Replace(">Verified link</span>", ">پیوند تأییدشده</span>");
        html = html.Replace(">Unverified link</span>", ">پیوند تأییدنشده</span>");
        html = html.Replace("id=\"topoDetail\">Select a device on the map to see its details.</div>",
            "id=\"topoDetail\">برای دیدن جزئیات، دستگاهی را روی نقشه انتخاب کنید.</div>");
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

