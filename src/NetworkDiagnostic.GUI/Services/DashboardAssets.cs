namespace NetworkDiagnostic.GUI.Services;

/// <summary>
/// Embedded assets for the local web dashboard: a single-page app served from memory.
/// It never reloads the page — live data arrives over Server-Sent Events and is rendered
/// into canvas charts. The visual language mirrors the WPF dark theme.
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
.brand .dot{width:34px;height:34px;border-radius:10px;background:linear-gradient(135deg,var(--accent),#7EC3F5);display:flex;align-items:center;justify-content:center;font-size:18px}
.brand h1{font-size:12.5px; letter-spacing:.06em; font-weight:600}
.nav{display:flex; flex-direction:column; gap:2px;}
.nav button{all:unset; cursor:pointer; display:flex; align-items:center; gap:11px; padding:9px 11px; border-radius:8px; color:var(--text2); font-size:13.5px;}
.nav button:hover{background:#16202E; color:var(--text)}
.nav button.active{background:#1B2C41; color:var(--text)}
.nav .icon{font-family:"Segoe MDL2 Assets","Segoe Fluent Icons",sans-serif; color:var(--accent)}
.conn{margin-top:auto; font-size:11.5px; color:var(--text2); padding:10px; border-top:1px solid var(--card-border); display:flex; gap:8px; align-items:center;}
.conn .lamp{width:9px;height:9px;border-radius:50%;background:var(--bad);}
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
.chart canvas{width:100%; height:170px; display:block;}
.list{background:var(--card); border:1px solid var(--card-border); border-radius:12px; padding:6px 4px; max-height:340px; overflow:auto;}
.list .row{padding:9px 12px; border-bottom:1px solid #1F2B3C; font-size:12.5px;}
.list .row:last-child{border-bottom:0}
.list .row .meta{color:var(--text2); font-size:11.5px;}
.badge{display:inline-block; padding:1px 8px; border-radius:5px; font-size:10.5px; font-weight:700; color:#fff; margin-right:8px}
.badge.Critical{background:var(--bad)} .badge.Warning{background:var(--warn)} .badge.Informational{background:var(--info)} .badge.Good{background:var(--good)}
table{width:100%; border-collapse:collapse; background:var(--card); border-radius:12px; overflow:hidden; font-size:12.5px}
th,td{padding:8px 12px; text-align:left; border-bottom:1px solid #1F2B3C; overflow-wrap:anywhere}
th{color:var(--text2); font-size:11px; text-transform:uppercase; letter-spacing:.06em; background:#141D2A}
.dot-node{display:inline-block;width:10px;height:10px;border-radius:50%;margin-right:7px}
a{color:var(--accent2); text-decoration:none} a:hover{text-decoration:underline}
.muted{color:var(--text2)}
.toolbar{display:flex; gap:10px; align-items:center; margin-bottom:14px; flex-wrap:wrap}
.toolbar .hint{font-size:12px; color:var(--text2)}
@media (max-width:880px){
  .app{flex-direction:column}
  .sidebar{width:100%; flex-direction:row; align-items:center; overflow-x:auto; padding:10px}
  .brand{padding:0 10px 0 0} .brand h1{display:none}
  .nav{flex-direction:row;} .conn{display:none}
  main{padding:14px}
}
</style>
</head>
<body>
<div class="app">
  <aside class="sidebar">
    <div class="brand"><div class="dot">&#xE9F9;</div><h1>NETWORK DIAGNOSTIC SUITE</h1></div>
    <nav class="nav" id="nav">
      <button data-view="dashboard" class="active"><span class="icon">&#xE80F;</span>Dashboard</button>
      <button data-view="monitoring"><span class="icon">&#xE7F4;</span>Live Monitoring</button>
      <button data-view="topology"><span class="icon">&#xF265;</span>Topology</button>
      <button data-view="about"><span class="icon">&#xE946;</span>About</button>
    </nav>
    <div class="conn"><span class="lamp" id="lamp"></span><span id="connText">connecting…</span></div>
  </aside>
  <main>
    <section class="view active" id="view-dashboard">
      <h2>Dashboard</h2>
      <div class="cards" id="statCards"></div>
      <div class="chart"><h3>Internet latency (ms)</h3><canvas id="c-lat"></canvas></div>
      <div class="chart"><h3>Packet loss (%)</h3><canvas id="c-loss"></canvas></div>
    </section>
    <section class="view" id="view-monitoring">
      <h2>Live monitoring <span class="muted" id="monState" style="font-size:13px"></span></h2>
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
      <div id="topoWrap" class="chart"></div>
      <div id="topoTable"></div>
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
<script>
"use strict";
const $ = id => document.getElementById(id);
// Access token passthrough: the app opens this page with ?t=..., and every API/SSE call
// must carry the same token (EventSource cannot send headers, so the query string is used).
const TOKEN = new URLSearchParams(location.search).get("t") || "";
const api = p => p + (TOKEN ? (p.includes("?") ? "&" : "?") + "t=" + encodeURIComponent(TOKEN) : "");
document.querySelectorAll("#nav button").forEach(b => b.addEventListener("click", () => {
  document.querySelectorAll("#nav button").forEach(x => x.classList.remove("active"));
  document.querySelectorAll(".view").forEach(v => v.classList.remove("active"));
  b.classList.add("active"); $("view-" + b.dataset.view).classList.add("active");
  if (b.dataset.view === "topology") loadTopology();
}));

function draw(canvas, points, color, area, fixedMax){
  if(!canvas) return;
  const dpr = window.devicePixelRatio || 1;
  const w = canvas.clientWidth, h = canvas.clientHeight;
  if(canvas.width !== w*dpr || canvas.height !== h*dpr){ canvas.width = w*dpr; canvas.height = h*dpr; }
  const ctx = canvas.getContext("2d");
  ctx.setTransform(dpr,0,0,dpr,0,0);
  ctx.clearRect(0,0,w,h);
  ctx.font = "10px system-ui"; ctx.fillStyle = "#5C6C82"; ctx.strokeStyle = "#223046"; ctx.lineWidth = 1;
  for(let g=0; g<5; g++){ const y = h*(g/4)+0.5; ctx.beginPath(); ctx.moveTo(30,y); ctx.lineTo(w-6,y); ctx.stroke(); }
  if(points.length === 0){ ctx.fillStyle="#5C6C82"; ctx.fillText("no samples yet — press Start in the Windows app", 36, h/2); return; }
  const vals = points.map(p=>p.v);
  let max = fixedMax || Math.max(...vals)*1.15 || 1; const min = 0;
  const t0 = points[0].t, t1 = Math.max(points[points.length-1].t, t0+1);
  const X = t => 30 + (w-40)*(t-t0)/(t1-t0);
  const Y = v => h-14 - (h-24)*((v-min)/(max-min));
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
}

const hist = { lat:[], loss:[], jit:[], dns:[], http:[] };
function push(series, t, v, cap){
  const arr = hist[series]; arr.push({t, v});
  while(arr.length > cap) arr.shift();
}
function fmtTime(ts){ const d = new Date(ts*1000); return d.toTimeString().slice(0,8); }

function stateColor(state){ return state==="Running" ? "good" : state==="Paused" ? "warn" : "bad"; }

function render(snap){
  lastSnap = snap;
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
  $("monState").textContent = snap.monitoring.state ? "· "+snap.monitoring.state : "";
  const cutoff = (Date.now()/1000) - 600;
  for(const key of ["lat","loss","jit","dns","http"]) while(hist[key].length && hist[key][0].t < cutoff) hist[key].shift();
  draw($("c-lat"), hist.lat, "#5B9BD5", true);
  draw($("c-loss"), hist.loss, "#D9A13B", true, 100);
  draw($("c-lat2"), hist.lat, "#5B9BD5", true);
  draw($("c-loss2"), hist.loss, "#D9A13B", true, 100);
  draw($("c-jit"), hist.jit, "#37B26C", false);
  draw($("c-dns"), hist.dns, "#9B6FD0", false);
  draw($("c-http"), hist.http, "#4EC9D4", false);
  $("eventList").innerHTML = snap.events.length
    ? snap.events.map(e => '<div class="row"><span class="badge '+e.severity+'">'+e.severity+'</span>'+
        e.message+'<div class="meta">'+fmtTime(e.time)+' · '+e.category+'</div></div>').join("")
    : '<div class="row muted">No events yet.</div>';
}

function connect(){
  const es = new EventSource(api("/events"));
  es.onopen = () => { $("lamp").classList.add("on"); $("connText").textContent = "live — SSE connected"; };
  es.onerror = () => { $("lamp").classList.remove("on"); $("connText").textContent = "reconnecting…"; };
  es.onmessage = ev => {
    try { render(JSON.parse(ev.data)); } catch(err) { /* ignore malformed frame */ }
  };
}

async function loadTopology(){
  try{
    const res = await fetch(api("/api/topology"));
    const data = await res.json();
    if(!data.nodes || !data.nodes.length){
      $("topoWrap").innerHTML = '<div class="row muted" style="padding:12px">No topology discovered yet. Open the Topology page in the Windows app and press “Refresh discovery”.</div>';
      $("topoTable").innerHTML = ""; return;
    }
    const W = Math.min(920, Math.max(560, $("topoWrap").clientWidth || 720)), H = Math.max(340, W*0.55);
    const px = n => (n.x*0.84+0.08)*W, py = n => (n.y*0.78+0.1)*H;
    const color = n => n.kind==="Local" ? "#2E9E5C" : n.kind==="Gateway" ? (n.status==="online"?"#E07B39":"#6B7688") : (n.status==="online"?"#37B26C":"#6B7688");
    let svg = '<svg viewBox="0 0 '+W+' '+H+'" style="width:100%;height:auto">';
    for(const e of data.edges){
      const a = data.nodes.find(n=>n.id===e.from), b = data.nodes.find(n=>n.id===e.to);
      if(!a||!b) continue;
      svg += '<line x1="'+px(a)+'" y1="'+py(a)+'" x2="'+px(b)+'" y2="'+py(b)+'" stroke="'+(e.verified?"#5B9BD5":"#8A93A6")+'" stroke-width="'+(e.verified?2:1.2)+'" '+(e.verified?"":'stroke-dasharray="5,4"')+'/>';
    }
    for(const n of data.nodes){
      svg += '<circle cx="'+px(n)+'" cy="'+py(n)+'" r="'+(n.kind==="Local"||n.kind==="Gateway"?15:11)+'" fill="'+color(n)+'" stroke="#ffffff55"/>';
      svg += '<text x="'+px(n)+'" y="'+(py(n)+30)+'" fill="#D8E0EC" font-size="11" text-anchor="middle">'+n.label.replace(/[<>&]/g,"")+'</text>';
    }
    svg += '</svg>';
    $("topoWrap").innerHTML = svg;
    $("topoTable").innerHTML = '<table><thead><tr><th>Device</th><th>IP</th><th>Type</th><th>Status</th><th>Latency</th></tr></thead><tbody>'+
      data.nodes.map(n=>'<tr><td>'+n.label+'</td><td>'+n.ip+'</td><td>'+n.kind+'</td><td><span class="dot-node" style="background:'+color(n)+'"></span>'+(n.status==="online"?"online":"offline")+'</td><td>'+(n.latencyMs!=null? n.latencyMs.toFixed(1)+" ms":"—")+'</td></tr>').join("")+'</tbody></table>';
  } catch(err){ $("topoWrap").innerHTML = '<div class="row muted" style="padding:12px">Topology unavailable.</div>'; }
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
let lastSnap = null;
</script>
</body>
</html>
""";
}
