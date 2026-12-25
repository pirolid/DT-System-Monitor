                                                                    
                                                                                                                   
                                             
                                                                                
                                                                                                                                                        
                                                                           
                                                                                       
                                                                                                                                      
              
                
                                                                    
                                             
                                                                                                              
                                                                        
                                                    
                                                                                                                
  
                                                                                                                                 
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
  const w=rect.width,h=rect.height,left=30,right=w-5,base=h-5,top=8;
  const cutoff=Date.now()-60000;
  const x=(time       )=>left+(right-left)*Math.max(0,Math.min(1,(new Date(time).getTime()-cutoff)/60000));
  const y=(value       )=>base-(base-top)*value/ceiling;
  g.scale(ratio,ratio);
  g.font="9px Consolas";
  for(const v of [0,ceiling/2,ceiling]){
    g.fillStyle="#a4c3d5";g.fillText(v+" ms",0,y(v)+1);
    g.strokeStyle="#29465b";g.beginPath();g.moveTo(left,y(v));g.lineTo(right,y(v));g.stroke();
  }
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
function reportProbe(value                ){
  return value===undefined?"Pending":value.ms===null?value.status:ms(value.ms)+" · "+value.status;
}

function render(state      ){
  if(previous?.version!==state.version)write("app-version",state.version);
  previous=state;
  document.documentElement.style.setProperty('--system-height', (95 - 20 * ((state.down?.showSpeedTest?1:0)+(state.up?.showSpeedTest?1:0))) + 'px');
  renderSystem(state.system);
  if(expanded)drawHistory(state);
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
  write("dns-servers",adapter?.dns.join(", ")||"—");
  write("link",adapter?.linkMbps==null?"—":number(adapter.linkMbps)+" Mbps");
  write("gateway-check",reportProbe(probes?.gateway));
  write("cloudflare-check",reportProbe(probes?.a));
  write("google-check",reportProbe(probes?.b));
  write("dns-result",state.dns??"Run checks");
  element                   ("speed-test").disabled=state.testing;
  element                   ("isp-test").disabled=state.testing;
  write("isp-test",state.testing?"Testing ISP speed…":"Speed Test");
  write("speed-result",state.testing?"Measuring connection to Cloudflare…":state.speedError??(state.speed?
    "Download "+number(state.speed.download)+" Mbps · Upload "+number(state.speed.upload)+" Mbps. Idle "+ms(state.speed.idle)+" · under test "+ms(state.speed.loaded)+".":
    "Speed test uses a Cloudflare endpoint and transfers approximately 25 MB."));

  updateSpeedHistory(state.speedHistory);
  const planStatus=element('plan-save-status');
  planStatus.textContent=state.planNotice??'';
  planStatus.hidden=!state.planNotice;
  planStatus.classList.toggle('error',Boolean(state.planNotice && state.planNotice!=='Plan speeds saved.'));
  if(planSavePending && state.planNotice && state.planRequestId===planSavePending.id){if(state.planNotice==='Plan speeds saved.' && planSavePending.revision===planEditRevision)planDirty=false;planSavePending=null;}
  const nextPlan=JSON.stringify([settings.planDown,settings.planUp]);
  if(!planDirty && planKey!==nextPlan){
    planKey=nextPlan;
    element                  ("plan-down").value=settings.planDown?.toString()??"";
    element                  ("plan-up").value=settings.planUp?.toString()??"";
  }
  const nextEvents=JSON.stringify(state.incidents);
  if(eventKey!==nextEvents){
    eventKey=nextEvents;
    renderIncidents(state.incidents);
  }
  const update=state.update;
  if(update){
    const titleBtn=element("update-btn");
    const dlBtn=element("download-update");
    const checkBtn=element("check-update");
    const statusEl=element("update-status");
    const hasUpdate=Boolean(update.availableVersion);
    titleBtn.hidden=!hasUpdate;
    dlBtn.hidden=!hasUpdate;
    titleBtn.disabled=update.downloading;
    dlBtn.disabled=update.downloading;
    checkBtn.disabled=update.checking||update.downloading;
    if(update.downloading){
      const label=update.progress!=null?update.progress+"%":"…";
      titleBtn.textContent=label;
      dlBtn.textContent=label;
    }else if(hasUpdate){
      titleBtn.textContent=update.downloaded?"Downloaded":"v"+update.availableVersion;
      titleBtn.title=update.downloaded?"Downloaded to Downloads — click to download again":"Download v"+update.availableVersion;
      dlBtn.textContent=update.downloaded?"Re-download":"Download";
    }
    statusEl.textContent=update.status??"";
  }
}

function updateSpeedHistory(page                 ){
  const {index,count,entry,saveFailed}=page;
  element                   ("speed-newer").disabled=index===0;
  element                   ("speed-older").disabled=index+1>=count;
  element                   ("speed-export").disabled=count===0;
  write("speed-page",count>0?(index+1)+" / "+count:"");
  let text=entry?new Date(entry.time).toLocaleString()+" · "+entry.status:"No ISP tests recorded.";
  if(entry?.result){
    const {download,upload,idle,loaded}=entry.result;
    text+=" · ↓ "+number(download)+" / ↑ "+number(upload)+" Mbps · "+ms(idle)+" idle · "+ms(loaded)+" loaded";
  }
  const summary=element("speed-entry");
  if(summary.textContent!==text)summary.textContent=text;
  const error=element("speed-history-error");
  error.hidden=!saveFailed;
  if(saveFailed&&error.textContent==="")error.textContent="Speed test history could not be read or saved.";
}

for(const [id,offset] of [["speed-newer",-1],["speed-older",1]]         ){
  element(id).addEventListener("click",()=>post("speed-history",{offset}));
}
element("speed-export").addEventListener("click",()=>post("export-speed"));

function renderIncidents(incidents           ){
  const pages=Math.max(1,Math.ceil(incidents.length/incidentsPerPage));
  incidentPage=Math.max(0,Math.min(pages-1,incidentPage));
  element                   ("newer").disabled=incidentPage===0;
  element                   ("older").disabled=incidentPage+1>=pages;
  write("page-number",(incidentPage+1)+" / "+pages);
  const log=element("events");
  log.replaceChildren();
  if(!incidents.length)log.textContent="No incidents recorded.";
  for(const incident of incidents.slice(incidentPage*incidentsPerPage,(incidentPage+1)*incidentsPerPage)){
    const item=document.createElement("article");item.className="entry";
    const time=document.createElement("time");time.dateTime=incident.time;
    time.textContent=new Date(incident.time).toLocaleString()+" · "+incident.type;
    const label=document.createElement("div");label.textContent=incident.message;
    item.append(time,label);
    if(incident.context){const context=document.createElement("small");context.textContent=incident.context;item.append(context);}
    log.append(item);
  }
}
for(const [id,delta] of [["newer",-1],["older",1]]         ){
  element(id).addEventListener("click",()=>{
    incidentPage+=delta;
    if(previous)renderIncidents(previous.incidents);
  });
}

for(const [id,action] of [["restart","restart"],["pin","pin"],["close","close"],["check","diagnostics"],["speed-test","speed"],["isp-test","speed"],["export","export"],["update-btn","download-update"],["check-update","check-update"],["download-update","download-update"]]){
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
  if(expanded&&previous)drawHistory(previous);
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
    if(previous&&button.dataset.tab==="overview")drawHistory(previous);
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
function renderSystem(s){
 if(!s)return;lastSystem=s;
 const shorten=(value)=>value.replace(/\(R\)|\(TM\)/gi,'').replace(/\b\d+(?:st|nd|rd|th) Gen\s*/i,'').replace(/NVIDIA\s+GeForce\s+/i,'').replace(/Intel\s+UHD\s+Graphics\s+/i,'Intel UHD ').replace(/\s+/g,' ').trim();
 const cpuModel=element('cpu-model');const compactCpu=s.cpuName?.match(/\bi[3579]-\d{4,5}[A-Za-z0-9]*/i)?.[0];cpuModel.textContent=s.cpuName?(compactCpu??shorten(s.cpuName)):'—';cpuModel.title=s.cpuName??'CPU model unavailable';
 const gpuModel=element('gpu-model'); const adapters=s.gpuAdapters??[]; const intel=adapters.find(a=>a.vendor===0x8086), nvidia=adapters.find(a=>a.vendor===0x10de);
 const displayAdapters=[intel,nvidia].filter(Boolean); if(!displayAdapters.length) displayAdapters.push(...adapters.slice(0,2));
 const modelKey=JSON.stringify(displayAdapters.map(a=>[a.name,a.vendor]));
 if(gpuModel.dataset.models!==modelKey){gpuModel.replaceChildren(); for(const [index,adapter] of displayAdapters.entries()){if(index)gpuModel.append(document.createElement('br'));const label=document.createElement('span');label.className=adapter.vendor===0x8086?'intel-gpu-name':adapter.vendor===0x10de?'nvidia-gpu-name':'';label.textContent=shorten(adapter.name).replace(/^Intel UHD /i,'UHD ');gpuModel.append(label)} if(!displayAdapters.length)gpuModel.textContent='—';gpuModel.dataset.models=modelKey}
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



