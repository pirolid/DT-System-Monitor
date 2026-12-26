                                                                    
                                                                                                                   
                                             
                                                                                
                                                                                                                                                        
                                                                           
                                                                                       
                                                                                                                                      
              
                
                                                                    
                                             
                                                                                                              
                                                                        
                                                    
                                                                                                                
  
                                                                                                                                 
const bridge=(window                                        ).chrome?.webview;
const element=                                     (id       )=>document.getElementById(id)     ;
const write=(id       ,value       )=>{element(id).textContent=value};
const post=(action       ,extra       ={})=>bridge?.postMessage({action,...extra});
const number=(value                      )=>value==null?"—":value.toLocaleString(undefined,{minimumFractionDigits:1,maximumFractionDigits:1,useGrouping:false});
const ms=(value                      )=>value==null?"—":Math.round(value)+" ms";
let previous                ;
let expanded=false;
let lastExpandedHeight=0;
const hud=document.querySelector             (".hud") ;
const details=element("details");
let markerUntil=0;
let eventKey="";
let incidentPage=0;
const incidentsPerPage=3;
let planKey="";
let planDirty=false, planSavePending=null, planSequence=0, planEditRevision=0;

const tracks                                                                                                                     = [
  {direction:"down", color:"#66fcef", testColor:"#3e9593", name:"Download", live:null, held:null, timer:0},
  {direction:"up", color:"#84acff", testColor:"#4d6a9c", name:"Upload", live:null, held:null, timer:0}
];

function updateColumn(track                        , column            ){
  const {direction,name}=track;
  write(direction+"-rate",number(column.live));
  write(direction+"-scale",column.scale.toLocaleString(undefined,{maximumFractionDigits:2})+" Mbps");
  const canvas=element                   (direction+"-track");
  const describe=(value            )=>value===null?"unavailable":number(value)+" Mbps";
  const summary=name+": live "+describe(column.live)+", 60-second minimum "+describe(column.minimum)+
    ", session peak "+(column.peak===null?"unavailable":Math.round(column.peak).toLocaleString(undefined,{maximumFractionDigits:0,useGrouping:false})+" Mbps")+", speed test "+describe(column.tested)+", ISP plan "+describe(column.plan);
  canvas.classList.toggle("with-speed-test",column.showSpeedTest);
  canvas.title=summary;
  canvas.setAttribute("aria-label",summary);

  if(column.live!==track.live){
    if(column.live===null || track.live===null || column.live>=Math.max(track.live,track.held??0)){
      window.clearTimeout(track.timer);
      track.held=null;
    }else if(track.held===null || track.live>track.held){
      window.clearTimeout(track.timer);
      track.held=track.live;
      track.timer=window.setTimeout(()=>{
        track.held=null;
        if(previous)drawTrack(track,previous[direction]);
      },1000);
    }
    track.live=column.live;
  }
  drawTrack(track,column);
}

function drawTrack(track                        , column            ){
  const canvas=element                   (track.direction+"-track");
  const ratio=window.devicePixelRatio||1;
  const width=Math.round(canvas.clientWidth*ratio),height=Math.round(canvas.clientHeight*ratio);
  const segments=Math.max(1,Math.floor((width+Math.round(2*ratio))/(12*ratio)));
  if(width<segments*2-1||!height)return;
  if(canvas.width!==width||canvas.height!==height){
    canvas.width=width;
    canvas.height=height;
  }
  const ctx=canvas.getContext("2d");
  if(!ctx)return;

  ctx.fillStyle="#090f15";
  ctx.fillRect(0,0,width,height);
  const gap=Math.min(Math.max(1,Math.round(1.5*ratio)),Math.floor((width-segments)/(segments-1)));
  const ledWidth=Math.round(10*ratio);
  const ledHeight=Math.round(12*ratio);
  const pitch=Math.round(12*ratio);
  const testHeight=column.showSpeedTest?Math.round(20*ratio):0;
  const mainHeight=height-testHeight;
  const top=mainHeight-ledHeight;
  const position=(value       )=>Math.max(0,Math.min(segments,value/column.scale*segments));
  const cellAt=(level       )=>Math.max(0,Math.ceil(level)-1);
  const cellLeft=(index       )=>Math.round(index*pitch);
  const markerAt=(level       )=>{
    const cell=cellAt(level);
    return cellLeft(cell)+Math.max(.5,Math.min(ledWidth-.5,(level-cell)*ledWidth));
  };
  const live=position(column.live??0), held=position(track.held??0);
  for(let index=0;index<segments;index++){
    const x=cellLeft(index);
    const fraction=held>0&&index===cellAt(held)?1:Math.max(0,Math.min(1,live-index));
    ctx.fillStyle="#304755";
    ctx.fillRect(x,top,ledWidth,ledHeight);
    if(fraction>0){
      ctx.fillStyle=track.color;
      ctx.fillRect(x,top,Math.ceil(ledWidth*fraction),ledHeight);
    }
  }
  if(column.peak!==null && Number.isFinite(column.peak) && column.peak>0){
    const markerX=markerAt(position(column.peak));
    const label=Math.round(column.peak).toLocaleString(undefined,{maximumFractionDigits:0,useGrouping:false})+" Mbps";
    ctx.font=`bold ${Math.round(9*ratio)}px Segoe UI, sans-serif`;
    const labelWidth=Math.min(width,Math.ceil(ctx.measureText(label).width+4*ratio));
    const labelX=Math.max(0,Math.min(width-labelWidth,markerX-labelWidth/2));
    const labelCenter=labelX+labelWidth/2;
    const labelHeight=Math.max(1,top-Math.round(3*ratio));
    const bendY=(top+labelHeight)/2;
    ctx.strokeStyle=ctx.fillStyle="#6ee7be";
    ctx.lineWidth=Math.max(1,Math.round(ratio));
    ctx.beginPath();
    ctx.moveTo(labelCenter,labelHeight);
    ctx.lineTo(labelCenter,bendY);
    ctx.lineTo(markerX,bendY);
    ctx.lineTo(markerX,top+ledHeight/2);
    ctx.stroke();
    ctx.fillRect(labelX,0,labelWidth,labelHeight);
    ctx.fillStyle="#0f1e29";
    ctx.textAlign="center";
    ctx.textBaseline="middle";
    ctx.fillText(label,labelCenter,labelHeight/2);
  }
  if(column.showSpeedTest && column.tested!==null){
    const tested=position(column.tested);
    const rowY=mainHeight+Math.round(3*ratio), rowHeight=Math.round(4*ratio);
    const endCell=cellAt(tested);
    for(let i=0;i<segments;i++){
      const x=cellLeft(i);
      ctx.fillStyle="#0a151d";
      ctx.fillRect(x,rowY,ledWidth,rowHeight);
      if(i<tested){
        ctx.fillStyle=i===endCell?track.color:track.testColor;
        ctx.fillRect(x,rowY,Math.ceil(ledWidth*Math.min(1,tested-i)),rowHeight);
      }
    }
    const markerX=markerAt(tested);
    if(tested>0){
      ctx.fillStyle=track.color;
      ctx.fillRect(Math.floor(markerX),rowY,Math.max(1,Math.round(ratio)),rowHeight);
    }
    const label="Speed Test "+number(column.tested)+" Mbps";
    ctx.font=`${Math.round(9*ratio)}px Consolas, monospace`;
    const half=Math.min(width/2,ctx.measureText(label).width/2+2*ratio);
    ctx.textAlign="center";
    ctx.textBaseline="top";
    ctx.fillText(label,Math.max(half,Math.min(width-half,markerX)),rowY+rowHeight+ratio);
  }
}

const pingMeters = ["router","internet"].map(id=>{
  const segments=Array.from({length:8},()=>document.createElement("i"));
  element(id+"-meter").append(...segments);
  return segments;
});

function updatePing(index       , id       , latency                      ){
  const rounded=latency==null?null:Math.round(latency);
  write(id,ms(rounded));
  const active=rounded===null?0:Math.max(1,Math.min(8,Math.ceil(rounded/5)));
  pingMeters[index].forEach((segment,position)=>segment.classList.toggle("on",position<active));
}


function drawHistory(state      ){
  const canvas=element                   ("latency-chart");
  const rect=canvas.getBoundingClientRect();
  if(rect.width<1||rect.height<1)return;
  const ratio=window.devicePixelRatio||1;
  canvas.width=Math.round(rect.width*ratio);canvas.height=Math.round(rect.height*ratio);
  const g=canvas.getContext("2d");
  if(!g)return;
  const points=state.timeline;
  const ceiling=Math.max(40,Math.ceil(Math.max(0,...points.flatMap(p=>[p.router??0,p.internet??0]))/20)*20);
  const w=rect.width,h=rect.height,left=30,right=w-5,base=h-16,top=8;
  const cutoff=Date.now()-60000;
  const x=(time       )=>left+(right-left)*Math.max(0,Math.min(1,(new Date(time).getTime()-cutoff)/60000));
  const y=(value       )=>base-(base-top)*value/ceiling;
  g.scale(ratio,ratio);
  g.font="9px Consolas";
  for(const v of [0,ceiling/2,ceiling]){
    g.fillStyle="#a4c3d5";g.fillText(v+" ms",0,y(v)+1);
    g.strokeStyle="#29465b";g.beginPath();g.moveTo(left,y(v));g.lineTo(right,y(v));g.stroke();
  }
  g.fillStyle="#a4c3d5";g.fillText("60s ago",left,h-3);g.textAlign="right";g.fillText("Now",right,h-3);g.textAlign="left";
  for(const key of ["router","internet"]         ){
    g.strokeStyle=key==="router"?"#78e9fa":"#b3d8ff";g.lineWidth=1.3;g.beginPath();
    let start=true;
    for(const p of points){
      const reading=p[key];
      if(reading===null){start=true;continue;}
      if(start){g.moveTo(x(p.time),y(reading));start=false;}
      else g.lineTo(x(p.time),y(reading));
    }
    g.stroke();
  }
  g.strokeStyle="#ffd092";g.lineWidth=1;g.setLineDash([2,3]);g.beginPath();
  for(const item of state.incidents){
    if(item.type!=="Marker"||new Date(item.time).getTime()<cutoff)continue;
    g.moveTo(x(item.time),top);g.lineTo(x(item.time),base);
  }
  g.stroke();
}
function updatePill(id, valId, probe){
  const pill=element(id);
  const val=element(valId);
  if(!probe){pill.className="d-pill pending";val.textContent="—";return;}
  if(probe.ms!==null&&probe.ms!==undefined){
    const rounded=Math.round(probe.ms);
    pill.className=rounded>=100?"d-pill warn":"d-pill";
    val.textContent=rounded+"ms";
  }else{
    pill.className="d-pill bad";
    val.textContent="Err";
  }
}

function shortTime(iso){
  return new Date(iso).toLocaleTimeString([], {hour:"numeric",minute:"2-digit"});
}
function renderSpeedTab(state) {
  const note = element("speed-result");
  note.textContent = state.testing ? "Measuring your connection…" : state.speedError ?? "";
  note.hidden = !note.textContent;
  const list = element("speed-list");
  list.replaceChildren();
  for (const entry of (state.speedEntries ?? []).filter(entry => entry.result).slice(0, 5)) {
    const result = entry.result;
    const row = list.insertRow();
    const time = new Date(entry.time);
    for (const value of [
      time.toLocaleDateString([], {month:"numeric",day:"numeric"}) + " · " + shortTime(entry.time),
      number(result.download) + " Mbps",
      number(result.upload) + " Mbps",
      result.idle == null ? "—" : Math.round(result.idle) + " ms"
    ]) row.insertCell().textContent = value;
  }
  if (!list.rows.length) {
    const cell = list.insertRow().insertCell();
    cell.colSpan = 4;
    cell.textContent = "No speed tests yet";
  }
  const error = element("speed-history-error");
  error.hidden = !state.speedSaveFailed;
  error.textContent = state.speedSaveFailed ? "Could not save test history." : "";
}
function render(state      ){
  if(previous?.version!==state.version){
    write("app-version",state.version);
    write("settings-version",state.version);
  }
  previous=state;
  document.documentElement.style.setProperty('--system-height', '95px');
  renderSystem(state.system);
  if(expanded&&!element("settings").hidden)drawHistory(state);
  const {reading,probes,settings}=state;
  const startup=element                  ("start-with-windows");
  startup.checked=state.startWithWindows;
  startup.disabled=!state.startupAvailable;
  const adapter=reading.adapter;
  for(const track of tracks)updateColumn(track,state[track.direction]);
  const internet=probes?.a.ms??probes?.b.ms;
  const status=state.warning??(state.system?.loading?"Loading system readings…":state.system&&state.system.cpu==null&&state.system.gpu==null?"System readings unavailable":!state.hasSample?"Reading connection…":!adapter?"No active network adapter":internet!=null?"Connection responding":"Checking internet reachability…");
  write("status",status);
  element("status").classList.toggle("warn",Boolean(state.warning||state.hasSample&&!adapter));
  write("adapter-type",adapter?.type??"—");
  write("overview-adapter-type",adapter?.type??"—");
  updatePing(0,"router",probes?.gateway.ms);
  updatePing(1,"internet",internet);
  write("notice",Date.now()<markerUntil?"Buffering marker saved":state.speedError??(state.testing?"Measuring ISP speed…":state.speed?"Last test "+number(state.speed.download)+" / "+number(state.speed.upload)+" Mbps":""));
  element("notice").classList.toggle("error",Boolean(state.speedError)&&Date.now()>=markerUntil);
  const pin=element("pin");
  pin.setAttribute("aria-pressed",String(settings.pinned));
  pin.title=settings.pinned?"Unpin from above other windows":"Pin above other windows";

  write("adapter-name",adapter?.name??"—");
  write("ip",adapter?.address??"—");
  write("gateway",adapter?.gateway??"—");
  write("external-ip",state.externalIp??"—");
  write("link",adapter?.linkMbps==null?"—":number(adapter.linkMbps)+" Mbps");
  updatePill("pill-ggl","pill-ggl-val",probes?.b);
  const dnsPill=element("pill-dns"),dnsVal=element("pill-dns-val");
  if(!state.dns){dnsPill.className="d-pill pending";dnsVal.textContent="—";}
  else if(/^Resolved/i.test(state.dns)){dnsPill.className="d-pill";dnsVal.textContent="Resolved";}
  else{dnsPill.className="d-pill bad";dnsVal.textContent="Failed";}

  element("check").disabled=Boolean(state.diagnosticsRunning);
  write("check",state.diagnosticsRunning?"Checking…":"Run checks");
  write("checks-feedback",state.diagnosticsRunning?"Checking Google reachability and DNS…":
    state.dns ?? "");
  element("speed-test").disabled=state.testing;
  write("speed-test",state.testing?"Testing…":"Run Speed Test");
  element("isp-test").disabled=state.testing;
  write("isp-test",state.testing?"Testing ISP speed…":"Speed Test");

  renderSpeedTab(state);

  const planStatus=element('plan-save-status');
  planStatus.textContent=state.planNotice??'';
  planStatus.hidden=!state.planNotice;
  planStatus.classList.toggle('error',Boolean(state.planNotice && state.planNotice!=='Plan speeds saved.'));
  if(planSavePending && state.planNotice && state.planRequestId===planSavePending.id){if(state.planNotice==='Plan speeds saved.' && planSavePending.revision===planEditRevision)planDirty=false;planSavePending=null;}
  const nextPlan=JSON.stringify([settings.planDown,settings.planUp]);
  if(!planDirty && planKey!==nextPlan){
    planKey=nextPlan;
    element("plan-down").value=settings.planDown?.toString()??"300";
    element("plan-up").value=settings.planUp?.toString()??"50";
  }

  const update=state.update;
  if(update){
    const titleBtn=element("update-btn");
    const dlBtn=element("download-update");
    const checkBtn=element("check-update");
    const statusEl=element("update-status");
    const hasUpdate=Boolean(update.availableVersion);
    const readyToRestart=hasUpdate&&update.downloaded&&!update.downloading;
    titleBtn.hidden=!hasUpdate||readyToRestart;
    element("restart").title=readyToRestart?"Install the downloaded ZIP before restarting":"Restart System Monitor";
    dlBtn.hidden=!hasUpdate;
    titleBtn.disabled=update.downloading;
    dlBtn.disabled=update.downloading;
    checkBtn.disabled=update.checking||update.downloading;
    if(update.downloading){
      const label=update.progress!=null?update.progress+"%":"…";
      write("update-label",label);
      dlBtn.textContent=label;
    }else if(hasUpdate){
      write("update-label","New v"+update.availableVersion.replace(/-beta$/i," Beta"));
      titleBtn.title=update.downloaded?"Downloaded to Downloads — click to download again":"Download v"+update.availableVersion;
      dlBtn.textContent=update.downloaded?"Re-download":"Download";
    }
    const updText=update.status??"Up to date";
    statusEl.textContent=updText;
    statusEl.className="d-upd-msg"+(hasUpdate?" avail":update.checking?" idle":"");
  }
}

for(const [id,action] of [["restart","restart"],["pin","pin"],["close","close"],["check","diagnostics"],["speed-test","speed"],["isp-test","speed"],["update-btn","download-update"],["check-update","check-update"],["download-update","download-update"]]){
  element(id).addEventListener("click",()=>post(action));
}
element("drag").addEventListener("pointerdown",event=>{if(event.button===0&&event.target instanceof Element&&!event.target.closest("button"))post("drag")});
element("expand").addEventListener("click",()=>{
  expanded=!expanded;
  details.hidden=!expanded;
  lastExpandedHeight=0;
  element("expand").setAttribute("aria-expanded",String(expanded));
  element("expand").title=expanded?"Hide settings and details":"Show settings and details";
  post("expand",{open:expanded});
  if(expanded&&previous&&!element("settings").hidden)drawHistory(previous);
});
element("mark").addEventListener("click",()=>{markerUntil=Date.now()+4000;post("mark")});
for(const id of ['plan-down','plan-up']) element(id).addEventListener('input',()=>{
  planDirty=true;planEditRevision++;
  if(!element('plan-save-status').hidden)post('clear-plan-notice');
});
element("plan-form").addEventListener("submit",event=>{
  event.preventDefault();
  const plan=(id       )=>{const input=element                  (id);return input.value===""?null:input.valueAsNumber};
  planSavePending={id:++planSequence,revision:planEditRevision};
  post("preferences",{down:plan("plan-down"),up:plan("plan-up"),requestId:planSavePending.id});
});
element                  ("start-with-windows").addEventListener("change",event=>{
  post("startup",{enabled:(event.currentTarget                    ).checked});
});
for(const button of document.querySelectorAll                   ("[data-tab]")){
  button.addEventListener("click",()=>{
    for(const tab of document.querySelectorAll                   ("[data-tab]")){
      const active=tab===button;
      tab.setAttribute("aria-current",String(active));
      element(tab.dataset.tab ).hidden=!active;
    }
    if(previous&&button.dataset.tab==="settings")drawHistory(previous);
    if(previous&&button.dataset.tab==="speedtest"){lastSpeedRenderKey="";renderSpeedTab(previous);}
  });
}
(window                                   ).hudSmoke=()=>{
  return {gpuAdapters:previous?.system?.gpuAdapters??[],intelArc:element('intel-usage-progress').style.strokeDasharray,gpuTemperature:element('gpu-temperature').textContent,gpuTemperatureValue:previous?.system?.gpuTemperature??null,ramUsed:element('ram-used').textContent,ramPercent:element('ram-percent').textContent,ramBarWidth:element('ram-led').getBoundingClientRect().width,diskBarWidth:element('disk-led').getBoundingClientRect().width,ramFill:getComputedStyle(element('ram-led').querySelector('.meter-fill')).backgroundColor,diskFill:getComputedStyle(element('disk-led').querySelector('.meter-fill')).backgroundColor,storageActive:getComputedStyle(document.querySelector('.drive-activity i.on')??document.querySelector('.drive-activity i')).backgroundColor,cpuSamples:previous?.system?.cpuSamples??0,gpuSamples:previous?.system?.gpuSamples??0,cpuModel:element('cpu-model').textContent,gpuModel:element('gpu-model').textContent,loaded:Boolean(previous), systemCpu: previous?.system?.cpu ?? null, systemRam: previous?.system?.ram ?? null, systemGpu: previous?.system?.gpu ?? null, driveCount: previous?.system?.drives?.length ?? 0, tracks:document.querySelectorAll(".scope").length,
    contentsFit:[...document.querySelectorAll("main button, .traffic, .footer-row, .status, .tab")].every(item=>{
      const box=item.getBoundingClientRect();
      return !box.width||box.right<=window.innerWidth&&box.bottom<=window.innerHeight;
    }), viewport:[window.innerWidth,window.innerHeight]};
};
const resizeObserver=new ResizeObserver(()=>{
  if(previous)for(const track of tracks)drawTrack(track,previous[track.direction]);
  if(previous&&expanded)drawHistory(previous);
  if(!expanded)return;
  const bottom=Math.max(hud.getBoundingClientRect().bottom,details.getBoundingClientRect().bottom);
  const height=Math.ceil(bottom)+2;
  if(height!==lastExpandedHeight){
    lastExpandedHeight=height;
    post("fit",{height});
  }
});
resizeObserver.observe(hud);
resizeObserver.observe(details);
bridge?.addEventListener("message",event=>render(event.data));
post("ready");
let totalDiskPeak=1, drivePeak={}, drivePage=0, lastSystem=null;
for (const [id,delta] of [['drive-prev',-1],['drive-next',1]]) element(id).addEventListener('click',()=>{drivePage+=delta;if(lastSystem)renderSystem(lastSystem)});
function byteSize(n){return n>=1099511627776?(n/1099511627776).toFixed(1)+' TB':Math.round(n/1073741824)+' GB'}
function cleanModelName(name) {
  return (name ?? '').replace(/\((?:R|TM)\)|[®™]/gi,'').replace(/\s+/g,' ').trim();
}
function formatGpuModel(name) {
  const model=cleanModelName(name)
    .replace(/^NVIDIA\s+(?:GeForce\s+)?/i,'')
    .replace(/^Intel\s+(?=(?:UHD|Iris|Arc|HD)\b)/i,'')
    .replace(/\b(?:Laptop|GPU|Graphics)\b/gi,'')
    .replace(/\s+/g,' ').trim();
  return !model || /^(?:Intel|NVIDIA|AMD|Microsoft Basic (?:Display|Render)(?: Driver| Adapter)?)$/i.test(model)
    ? 'Model unavailable' : model;
}
function formatCpuModel(name) {
  const model=cleanModelName(name);
  const intel=model.match(/\b(?:i[3579]-\d+[a-z0-9]*|Core\s+(?:Ultra\s+)?[3579]\s+\d+[a-z0-9]*)\b/i);
  const amd=model.match(/\bRyzen\s+(?:(?:AI\s+(?:Max\+?\s+)?)?[3579]\s+)?(?:PRO\s+)?(?:HX\s+)?\d+[a-z0-9]*\b/i);
  return intel?.[0] ?? amd?.[0] ?? (model.replace(/^\d+(?:st|nd|rd|th) Gen\s+/i,'').replace(/\s+@\s+.*$/,'').trim() || 'Model unavailable');
}
function renderSystem(s){
 if(!s)return;lastSystem=s;
 const cpuModel=element('cpu-model');
 cpuModel.textContent=formatCpuModel(s.cpuName);
 cpuModel.title=s.cpuName?.trim()||'CPU model unavailable';
 const gpuModel=element('gpu-model'); const adapters=s.gpuAdapters??[]; const intel=adapters.find(a=>a.vendor===0x8086), nvidia=adapters.find(a=>a.vendor===0x10de);
 const displayAdapters=[intel,nvidia].filter(Boolean); if(!displayAdapters.length) displayAdapters.push(...adapters.slice(0,2));
 if(!displayAdapters.length) displayAdapters.push(...(s.gpuNames??[]).slice(0,2).map(name=>({name})));
 const modelKey=JSON.stringify(displayAdapters.map(a=>[a.name,a.vendor]));
 if(gpuModel.dataset.models!==modelKey){gpuModel.replaceChildren(); for(const [index,adapter] of displayAdapters.entries()){if(index)gpuModel.append(document.createElement('br'));const label=document.createElement('span');label.className=adapter.vendor===0x8086?'intel-gpu-name':adapter.vendor===0x10de?'nvidia-gpu-name':'';label.textContent=formatGpuModel(adapter.name);gpuModel.append(label)} if(!displayAdapters.length)gpuModel.textContent='Model unavailable';gpuModel.dataset.models=modelKey}
 gpuModel.title=displayAdapters.length?displayAdapters.map(a=>a.name).join(' / '):'GPU model unavailable';
 const intelUsage=Number.isFinite(intel?.usage)?Math.max(0,Math.min(100,intel.usage)):null;
 const nvidiaUsage=Number.isFinite(nvidia?.usage)?Math.max(0,Math.min(100,nvidia.usage)):null;
 const intelFill=intelUsage??0;element('intel-usage-progress').style.strokeDasharray=`${intelFill} ${100-intelFill}`;
 document.querySelector('.intel-usage-arc').setAttribute('aria-label',intelUsage==null?'Intel GPU usage unavailable':`Intel GPU usage ${Math.round(intelUsage)} percent`);
 for(const [name,val] of [['cpu',s.cpu],['gpu',nvidiaUsage??(!intel?s.gpu:null)]]){element(name+'-gauge').style.setProperty('--value',val??0);write(name+'-value',val==null?'—':Math.round(val)+'%')}
 write('gpu-value',s.gpu==null?'—':Math.round(s.gpu)+'%');

 const temperature=Number.isFinite(s.gpuTemperature)?s.gpuTemperature:null;
 const temperatureFill=temperature==null?0:Math.max(0,Math.min(100,temperature));
 const temperatureColor=temperature==null?'#9bb3bf':temperature>80?'#f35454':temperature>50?'#ffab5c':'#62e2ca';
 element('gpu-temperature-progress').style.stroke=temperatureColor;
 element('gpu-temperature').style.color=temperatureColor;
 element('gpu-temperature-progress').style.strokeDasharray=`${temperatureFill} ${100-temperatureFill}`;
 write('gpu-temperature',temperature==null?'—°C':Math.round(temperature)+'°C');
 element('gpu-temperature').title=temperature==null?'NVIDIA GPU temperature unavailable':'NVIDIA GPU temperature';
 document.querySelector('.temperature-arc').setAttribute('aria-label',temperature==null?'GPU temperature unavailable':`GPU temperature ${Math.round(temperature)} degrees Celsius`);
 write('ram-used',s.ramUsed==null?'—':Math.round(s.ramUsed/1073741824)+' GB');write('ram-percent',s.ram==null?'—':Math.round(s.ram)+'%');write('ram-max',s.ramTotal==null?'—':byteSize(s.ramTotal));
 const fill=(id,val,max)=>{element(id).querySelector('.meter-fill').style.height=(val==null?0:Math.max(0,Math.min(100,val/Math.max(max,.001)*100)))+'%'};
 fill('ram-led',s.ram,100);if(s.disk!=null)totalDiskPeak=Math.max(totalDiskPeak,s.disk);fill('disk-led',s.disk,totalDiskPeak);write('disk-max',totalDiskPeak.toFixed(0));write('disk-value',s.disk==null?'—':s.disk.toFixed(1));
 const container=element('drives');const card=container.parentElement;const perPage=Math.max(1,Math.floor((card.clientHeight-14)/18));const pages=Math.max(1,Math.ceil(s.drives.length/perPage));drivePage=Math.max(0,Math.min(drivePage,pages-1));element('drive-page').textContent=pages>1?(drivePage+1)+'/'+pages:'';element('drive-prev').hidden=pages<=1;element('drive-next').hidden=pages<=1;element('drive-prev').disabled=drivePage===0;element('drive-next').disabled=drivePage===pages-1;container.replaceChildren();for(const d of s.drives.slice(drivePage*perPage,(drivePage+1)*perPage)){let row=document.createElement('div');row.className='drive';let label=document.createElement('span');label.className='drive-name';label.textContent=d.name;let bar=document.createElement('div');bar.className='drive-size';let progress=document.createElement('i');progress.style.width=(d.total?100*d.used/d.total:0)+'%';let caption=document.createElement('span');caption.textContent=byteSize(d.used)+' / '+byteSize(d.total);bar.append(progress,caption);let activity=document.createElement('div');activity.className='drive-activity';activity.title=d.rate==null?'Activity unavailable':d.rate.toFixed(1)+' MB/s';drivePeak[d.name]=Math.max(drivePeak[d.name]||1,d.rate||0);let count=d.rate==null?0:Math.round(Math.min(1,d.rate/drivePeak[d.name])*16);for(let i=0;i<16;i++){let led=document.createElement('i');led.className=i<count?'on':'';activity.append(led)}row.append(label,bar,activity);container.append(row)}
}
