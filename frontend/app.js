/// MODULE: Live Decision Workbench
/// PURPOSE: Renders the focused symbol from the live assessment API; no synthetic snapshots are used.
const $=id=>document.getElementById(id);
// Sequence guard must exist before the initial render can invoke the async refresh.
let decisionRefreshSequence=0;
const LIVE_ASSESSMENT_TIMEOUT_MS=20000;
const OVERNIGHT_METRIC_TIMEOUT_MS=20000;
let overnightPriceSummarySequence=0;
let overnightPriceSummaryController=null;
// Restore the selected workspace before any startup chart or live-assessment request can fire.
try{const savedMode=localStorage.getItem("mcc.workspaceMode.v1");if(savedMode==="overnight"||savedMode==="momentum")$("mode").value=savedMode;}catch{}
$("mode")?.addEventListener("change",()=>{try{localStorage.setItem("mcc.workspaceMode.v1",$("mode").value);}catch{}});
const feedbackKey="mcc.dashboardFeedback.v1";
const instrumentMetadataCache=new Map();
function symbolDisplayName(symbol){const item=instrumentMetadataCache.get(symbol);return item?.name?symbol+" — "+item.name:symbol;}
async function refreshInstrumentTitle(symbol){
 const heading=$("mainChartTitle");if(!heading)return;const ticker=String(symbol||"").trim().toUpperCase();if(!ticker)return;
 const cached=instrumentMetadataCache.get(ticker);if(cached){heading.textContent=symbolDisplayName(ticker);return;}
 heading.textContent=ticker+" — loading instrument name…";
 try{const response=await fetch("/api/market-data/instrument?"+new URLSearchParams({symbol:ticker}),{cache:"no-store",headers:{Accept:"application/json"}});
 const data=await response.json().catch(()=>({}));if(!response.ok)throw Error(data.detail||data.error||("HTTP "+response.status));
 instrumentMetadataCache.set(ticker,data);if(($("symbol")?.value||"").trim().toUpperCase()===ticker)heading.textContent=symbolDisplayName(ticker);
 }catch{
  try{
   const response=await fetch("/api/market-data/yahoo-extended-hours?"+new URLSearchParams({symbol:ticker}),{cache:"no-store",headers:{Accept:"application/json"}});
   const quote=await response.json();if(!response.ok)throw Error("Yahoo metadata unavailable");
   instrumentMetadataCache.set(ticker,{symbol:ticker,name:quote.name||null});
  }catch{instrumentMetadataCache.set(ticker,{symbol:ticker,name:null});}
  if(($("symbol")?.value||"").trim().toUpperCase()===ticker)heading.textContent=instrumentMetadataCache.get(ticker).name?symbolDisplayName(ticker):ticker+" — instrument name unavailable";
 }
}
function setDockClassification(label,kind="unknown"){const node=$("prototype-symbol-classification");if(node){node.textContent=label;node.className="prototype-symbol-classification classification-"+kind;}}
async function refreshOvernightDockClassification(symbol){
 const ticker=String(symbol||"").trim().toUpperCase();if(!ticker)return;
 setDockClassification("BORING WINNER · CHECKING RESEARCH","unknown");
 try{
  const response=await fetch("/api/overnight-scanner/thinkorswim-daily-bars?"+new URLSearchParams({symbol:ticker,limit:"1"}),{cache:"no-store",headers:{Accept:"application/json"}});
  const rows=await response.json();if(!response.ok)throw Error("reference lookup failed");
  if(($("symbol")?.value||"").trim().toUpperCase()!==ticker||$("mode")?.value!=="overnight")return;
  const result=Array.isArray(rows)&&rows.length?rows[0].calculation?.boringWinnerPass:null;
  if(result===true)setDockClassification("BORING WINNER · PASS · RESEARCH ONLY","high");
  else if(result===false)setDockClassification("BORING WINNER · FAIL · RESEARCH ONLY","blocked");
  else setDockClassification("BORING WINNER · NOT CALCULATED","unknown");
 }catch{if(($("symbol")?.value||"").trim().toUpperCase()===ticker&&$("mode")?.value==="overnight")setDockClassification("BORING WINNER · DATA?","unknown");}
}
function updateDockClassificationFromAssessment(data){
 const classification=String(data?.opportunityQuality?.classification||"DataUnknown");
 const map={ReadyHighOpportunity:["QUALITY — HIGH","high"],ReadyModerate:["QUALITY — MODERATE","moderate"],ReadyBoring:["QUALITY — LOW","boring"],ReadyExtended:["TIMING — EXTENDED","extended"],WatchDeveloping:["WATCH — DEVELOPING","watch"],Blocked:["BLOCKED","blocked"],DataUnknown:["DATA?","unknown"]};
 const [label,kind]=map[classification]||["DATA?","unknown"];setDockClassification("OPPORTUNITY QUALITY · "+label,kind);
}


/// MODULE: Exchange session countdown
/// PURPOSE: Render the API's calendar-backed next session transition in the header.
/// SAFETY: If the API/calendar is unavailable, show DATA? rather than a guessed countdown.
let marketSessionTargetUtc = null;
let overnightEvaluationTargetUtc = null;
let overnightBuyDeadlineUtc = null;
let overnightBuyWindowStartUtc = null;
let overnightSellWindowStartUtc = null;
let overnightSellWindowEndUtc = null;
let overnightBuySessionDate = null;
let overnightSellSessionDate = null;
let overnightMarketPhase = "UNKNOWN";
let overnightEvaluationOpen = false;
let overnightLateBuyDeadlineUtc = null;
let marketSessionRefreshInFlight = false;
async function refreshMarketSessionClock(){
 if(marketSessionRefreshInFlight)return;
 marketSessionRefreshInFlight=true;
 try{
  const response=await fetch("/api/market-session/clock",{cache:"no-store",headers:{Accept:"application/json"}});
  const data=await response.json();
  if(!response.ok)throw new Error(data.detail||data.error||("HTTP "+response.status));
  const target=new Date(data.targetUtc);
  if(Number.isNaN(target.getTime()))throw new Error("Invalid market-session target timestamp.");
  marketSessionTargetUtc=target.getTime();
  const evaluationTarget=new Date(data.overnightEvaluationStartUtc);
  const buyDeadline=new Date(data.overnightBuyDeadlineUtc);
   const buyWindowStart=new Date(data.overnightBuyWindowStartUtc),sellWindowStart=new Date(data.overnightSellWindowStartUtc),sellWindowEnd=new Date(data.overnightSellWindowEndUtc);
  if(Number.isNaN(evaluationTarget.getTime())||Number.isNaN(buyDeadline.getTime())||Number.isNaN(buyWindowStart.getTime())||Number.isNaN(sellWindowStart.getTime())||Number.isNaN(sellWindowEnd.getTime()))throw new Error("Invalid Overnight process schedule.");
  overnightEvaluationTargetUtc=evaluationTarget.getTime();
  overnightBuyDeadlineUtc=buyDeadline.getTime();
  overnightBuyWindowStartUtc=buyWindowStart.getTime();
  overnightSellWindowStartUtc=sellWindowStart.getTime();
  overnightSellWindowEndUtc=sellWindowEnd.getTime();
  overnightBuySessionDate=data.overnightBuySessionDate||null;
  overnightSellSessionDate=data.overnightSellSessionDate||null;
  overnightMarketPhase=String(data.phase||"UNKNOWN").toUpperCase();
  overnightEvaluationOpen=data.overnightEvaluationOpen===true;
  const lateDeadline=new Date(data.overnightLateBuyDeadlineUtc);
  // Late buy window (close + 60 min, 2026-11-16); older APIs omit it, so it stays null.
  overnightLateBuyDeadlineUtc=Number.isNaN(lateDeadline.getTime())||lateDeadline.getTime()<=0?null:lateDeadline.getTime();
  const label=$("marketSessionLabel"),detail=$("marketSessionDetail");
  if(label)label.textContent=data.label||"Until Market opens";
  if(detail)detail.textContent=(data.exchangeTimeZone||"America/New_York")+" · "+(data.targetEvent||"NEXT SESSION TRANSITION")+" · "+(data.calendarVersion||"CALENDAR UNKNOWN");
  renderMarketSessionCountdown();
 }catch(error){
  marketSessionTargetUtc=null;
  if($("marketSessionLabel"))$("marketSessionLabel").textContent="Market session clock";
  if($("marketSessionCountdown"))$("marketSessionCountdown").textContent="DATA?";
  overnightEvaluationTargetUtc=null;overnightBuyDeadlineUtc=null;overnightBuyWindowStartUtc=null;overnightSellWindowStartUtc=null;overnightSellWindowEndUtc=null;overnightBuySessionDate=null;overnightSellSessionDate=null;overnightMarketPhase="UNKNOWN";overnightEvaluationOpen=false;
   if($("overnightBuyWindowSchedule"))$("overnightBuyWindowSchedule").textContent="Buy window · DATA?";if($("overnightSellWindowSchedule"))$("overnightSellWindowSchedule").textContent="GTC_EXT sell window · DATA?";
  if($("overnightEvaluationCountdown"))$("overnightEvaluationCountdown").textContent="DATA?";
  if($("overnightBuyCountdown"))$("overnightBuyCountdown").textContent="DATA?";
  if($("marketSessionDetail"))$("marketSessionDetail").textContent="Unavailable · "+error.message;
 }finally{marketSessionRefreshInFlight=false;}
}
function renderMarketSessionCountdown(){
 const node=$("marketSessionCountdown");
 if(!node||marketSessionTargetUtc===null)return;
 const remaining=Math.max(0,Math.ceil((marketSessionTargetUtc-Date.now())/1000));
 const days=Math.floor(remaining/86400),hours=Math.floor((remaining%86400)/3600),minutes=Math.floor((remaining%3600)/60),seconds=remaining%60;
 const pad=value=>String(value).padStart(2,"0");
 node.textContent=(days?days+"d ":"")+pad(hours)+"h "+pad(minutes)+"m "+pad(seconds)+"s";
 if(remaining===0)void refreshMarketSessionClock();
 const formatCountdown=target=>{const seconds=Math.max(0,Math.ceil((target-Date.now())/1000));const d=Math.floor(seconds/86400),h=Math.floor((seconds%86400)/3600),m=Math.floor((seconds%3600)/60),s=seconds%60;return (d?d+"d ":"")+pad(h)+"h "+pad(m)+"m "+pad(s)+"s";};
 const evaluationLabel=$("overnightEvaluationLabel"),evaluationCountdown=$("overnightEvaluationCountdown"),buyLabel=$("overnightBuyCountdownLabel"),buyCountdown=$("overnightBuyCountdown");
 const now=Date.now(),evaluationWindowOpen=overnightEvaluationTargetUtc!==null&&overnightBuyDeadlineUtc!==null&&now>=overnightEvaluationTargetUtc&&now<overnightBuyDeadlineUtc;
 if(evaluationLabel)evaluationLabel.textContent=evaluationWindowOpen?"Overnight candidate evaluation · OPEN":"Overnight candidate evaluation begins in";
 if(evaluationCountdown)evaluationCountdown.textContent=overnightEvaluationTargetUtc===null?"DATA?":(evaluationWindowOpen?"OPEN":formatCountdown(overnightEvaluationTargetUtc));
 // Compact header (2026-11-16): one countdown that follows the buy window: before it, during it (urgency colours),
 // the late after-hours window, then closed.
 if(buyCountdown){
  buyCountdown.classList.remove("countdown-normal","countdown-caution","countdown-urgent","countdown-critical","countdown-closed");
  const lateOpen=overnightBuyDeadlineUtc!==null&&overnightLateBuyDeadlineUtc!==null&&now>=overnightBuyDeadlineUtc&&now<overnightLateBuyDeadlineUtc;
  if(evaluationWindowOpen){
   const secondsLeft=Math.max(0,Math.ceil((overnightBuyDeadlineUtc-now)/1000));
   buyCountdown.textContent=formatCountdown(overnightBuyDeadlineUtc);
   buyCountdown.classList.add(secondsLeft<=600?"countdown-critical":secondsLeft<=1800?"countdown-urgent":"countdown-caution");
   if(buyLabel)buyLabel.textContent="Buy window · closes in";
  }else if(lateOpen){
   buyCountdown.textContent=formatCountdown(overnightLateBuyDeadlineUtc);
   buyCountdown.classList.add("countdown-urgent");
   if(buyLabel)buyLabel.textContent="Late window (LMT EXT) · ends in";
  }else if(overnightEvaluationTargetUtc!==null&&now<overnightEvaluationTargetUtc){
   buyCountdown.textContent=formatCountdown(overnightEvaluationTargetUtc);
   buyCountdown.classList.add("countdown-normal");
   if(buyLabel)buyLabel.textContent="Buy window in";
  }else{
   buyCountdown.textContent="CLOSED";
   buyCountdown.classList.add("countdown-closed");
   if(buyLabel)buyLabel.textContent="Buy window";
  }
 }
 const buySchedule=$("overnightBuyWindowSchedule"),sellSchedule=$("overnightSellWindowSchedule");
 const azTime=stamp=>new Date(stamp).toLocaleTimeString("en-US",{timeZone:"America/Phoenix",hour:"numeric",minute:"2-digit"});
 if(buySchedule&&overnightBuyWindowStartUtc!==null&&overnightBuyDeadlineUtc!==null)buySchedule.textContent="Buy window · "+(overnightBuySessionDate||"date unknown")+" · "+azTime(overnightBuyWindowStartUtc)+"–"+azTime(overnightBuyDeadlineUtc)+" Arizona";
 if(sellSchedule&&overnightSellWindowStartUtc!==null&&overnightSellWindowEndUtc!==null)sellSchedule.textContent="GTC_EXT sell · "+(overnightSellSessionDate||"date unknown")+" · "+azTime(overnightSellWindowStartUtc)+"–"+azTime(overnightSellWindowEndUtc)+" Arizona";
}
void refreshMarketSessionClock();
window.setInterval(renderMarketSessionCountdown,1000);
window.setInterval(()=>{if(document.visibilityState==="visible")void refreshMarketSessionClock();},60000);
/// <summary>
/// Opening entry hold (2026-11-21, operator request; INTRADAY MOMENTUM only, hidden in BORING OVERNIGHT). Shows the
/// setting and today's window in the Red Zone header and saves changes with PUT /api/intraday/settings. Inside the hold
/// the API turns a qualifying EXECUTION READY into PREPARE TO BUY · OPENING HOLD; exits and HOLDING cards are never
/// held. Times are converted from the API's UTC instants to America/Phoenix and America/New_York for the date in
/// question (no fixed offset). Called on load, every 60 s (settings) and every 1 s (countdown).
/// </summary>
const openingHoldState={minutes:null,openUtc:NaN,releaseUtc:NaN,tradingSession:false,easternDate:null,loaded:false,error:null};
/// <summary>"8:30 AM" in the given IANA zone. Called by renderOpeningHold and liveStateView.</summary>
function openingHoldClock(stamp,zone){return new Date(stamp).toLocaleTimeString("en-US",{timeZone:zone,hour:"numeric",minute:"2-digit"});}
/// <summary>Reads the hold setting and today's window from the API, then re-renders. Called on load, every 60 s and after a save.</summary>
async function loadOpeningHold(){
 try{
  const response=await fetch("/api/intraday/settings",{cache:"no-store",headers:{Accept:"application/json"}});
  const data=await response.json();
  if(!response.ok)throw new Error(data.detail||data.error||("HTTP "+response.status));
  const today=data.today||{};
  openingHoldState.minutes=Number(data.openingEntryHoldMinutes);
  openingHoldState.openUtc=Date.parse(today.regularOpenUtc);
  openingHoldState.releaseUtc=Date.parse(today.releaseUtc);
  openingHoldState.tradingSession=today.tradingSession===true;
  openingHoldState.easternDate=today.easternDate||null;
  openingHoldState.loaded=true;
  openingHoldState.error=null;
  const select=$("openingHoldMinutes");
  if(select&&document.activeElement!==select&&Number.isFinite(openingHoldState.minutes)){
   if(![...select.options].some(option=>Number(option.value)===openingHoldState.minutes)){const option=document.createElement("option");option.value=String(openingHoldState.minutes);option.textContent=openingHoldState.minutes+" min";select.append(option);}
   select.value=String(openingHoldState.minutes);
  }
 }catch(error){openingHoldState.error=error.message;}
 renderOpeningHold();
}
/// <summary>Writes the hold status line: off, before the open, ACTIVE with a countdown, ended, or no session today. Called every second.</summary>
function renderOpeningHold(){
 const bar=$("openingHoldBar"),node=$("openingHoldStatus");
 if(!bar||!node)return;
 bar.classList.remove("active","error");
 if(!openingHoldState.loaded){
  if(openingHoldState.error){bar.classList.add("error");node.textContent="Opening hold: DATA? · "+openingHoldState.error;}
  else node.textContent="Opening hold: loading…";
  return;
 }
 const minutes=openingHoldState.minutes,open=openingHoldState.openUtc,release=openingHoldState.releaseUtc,now=Date.now();
 const failed=openingHoldState.error?" · "+openingHoldState.error:"";
 if(failed)bar.classList.add("error");
 if(!(minutes>0)){node.textContent="Off · EXECUTION READY can appear from the 09:30 ET open"+failed;return;}
 if(!Number.isFinite(open)||!Number.isFinite(release)){bar.classList.add("error");node.textContent=minutes+" min · DATA? · window times missing"+failed;return;}
 const az=stamp=>openingHoldClock(stamp,"America/Phoenix"),et=stamp=>openingHoldClock(stamp,"America/New_York");
 const span=az(open)+"–"+az(release)+" AZ ("+et(open)+"–"+et(release)+" ET)";
 if(!openingHoldState.tradingSession){node.textContent=minutes+" min · no regular session on "+(openingHoldState.easternDate||"this date")+" ET"+failed;return;}
 if(now<open){node.textContent=minutes+" min · today "+span+" · new entries held until "+az(release)+" AZ · exits never held"+failed;return;}
 if(now<release){
  bar.classList.add("active");
  const left=Math.max(0,Math.ceil((release-now)/1000));
  node.textContent="ACTIVE · new entries held until "+az(release)+" AZ ("+et(release)+" ET) · "+Math.floor(left/60)+"m "+String(left%60).padStart(2,"0")+"s left · exits never held"+failed;
  return;
 }
 node.textContent=minutes+" min · ended "+az(release)+" AZ ("+et(release)+" ET) · EXECUTION READY allowed"+failed;
}
$("openingHoldMinutes")?.addEventListener("change",async event=>{
 const select=event.target,minutes=Number(select.value),previous=openingHoldState.minutes,node=$("openingHoldStatus");
 if(node)node.textContent="Saving opening hold…";
 try{
  const response=await fetch("/api/intraday/settings",{method:"PUT",headers:{"Content-Type":"application/json",Accept:"application/json"},body:JSON.stringify({openingEntryHoldMinutes:minutes})});
  const data=await response.json();
  if(!response.ok)throw new Error(data.detail||data.error||("HTTP "+response.status));
  await loadOpeningHold();
  $("refreshRedZone")?.click();
 }catch(error){
  if(Number.isFinite(previous))select.value=String(previous);
  openingHoldState.error="save failed: "+error.message;
  renderOpeningHold();
 }
});
void loadOpeningHold();
window.setInterval(renderOpeningHold,1000);
window.setInterval(()=>{if(document.visibilityState==="visible")void loadOpeningHold();},60000);


/// PURPOSE: Track dynamic WebSocket subscription requests before any startup refresh can run.
const requestedMinuteBarSymbols=new Set();
/// PURPOSE: Per-symbol live-assessment de-duplication. Declared before the first render() so the
/// startup Intraday assessment does not hit a temporal-dead-zone ReferenceError.
const liveAssessmentInFlight=new Map();
function render(){
 const overnight=$("mode")?.value==="overnight";
 document.body.classList.toggle("boring-overnight-mode",overnight);
 $("overnightPanel")?.classList.toggle("hidden",!overnight);
 // The qualification section is a sibling of overnightPanel, so it needs its own mode gate.
 $("overnight-qualification")?.classList.toggle("hidden",!overnight);
 $("overnight-opportunity-status")?.classList.toggle("hidden",!overnight);
 if(overnight&&$("overnightSymbol")&&$("symbol")?.value)$("overnightSymbol").value=$("symbol").value.trim().toUpperCase();
 const eyebrow=document.querySelector(".hero-card .eyebrow");
 if(eyebrow)eyebrow.textContent=overnight?"BORING OVERNIGHT · RESEARCH":"LIVE OPPORTUNITY CLASSIFICATION";
 if(overnight){
  const classification=$("classification"),headline=$("headline"),eligibility=$("eligibility"),freshness=$("freshness");
  if(classification){classification.textContent="BORING OVERNIGHT · RESEARCH";classification.className="classification boring";}
  if(headline)headline.textContent="Overnight workspace uses historical Daily and extended-hours chart evidence. Intraday 5M permission and 1M execution are not evaluated in this mode.";
  if(eligibility)eligibility.textContent="Intraday permission: NOT USED";
  if(freshness)freshness.textContent="Overnight chart: latest available bars · not a live-permission freshness gate";
  const source=$("decisionSource");if(source)source.textContent="Overnight research mode · no 5M/1M permission request";
  void refreshFocusedPriceChart();
 }else{
  void refreshDecisionExplanation();
  void refreshFocusedPriceChart();
 }
}
$("mode")?.addEventListener("change",()=>{render();renderMorningReport();});
$("symbol")?.addEventListener("change",render);
$("reset")?.addEventListener("click",()=>{if($("mode"))$("mode").value="momentum";render();void refreshFocusedPriceChart();});
render();
window.setInterval(()=>{
 if(document.visibilityState!=="visible")return;
 if($("mode")?.value==="overnight"){void refreshFocusedPriceChart();return;}
 void refreshRedZoneAssessments();void refreshFocusedPriceChart();void refreshDecisionExplanation();void loadMinuteBarStreamStatus();
},15000);


/// MODULE: Quick Start guide
/// PURPOSE: Opens the user-facing workflow guide without navigating away from the dashboard.
const quickStartDialog=$("quickStartDialog");
function openQuickStart(){if(quickStartDialog&&!quickStartDialog.open)quickStartDialog.showModal();}
$("openQuickStart")?.addEventListener("click",openQuickStart);
$("openQuickStartFooter")?.addEventListener("click",openQuickStart);
$("closeQuickStart")?.addEventListener("click",()=>quickStartDialog?.close());


const scannerData={
 momentum:[
  {symbol:"XRPN",score:86,status:"WATCH",reason:"Participation and setup require chart confirmation."},
  {symbol:"MNSB",score:78,status:"WATCH",reason:"Developing momentum; no active execution event in this demo."},
  {symbol:"DEMO",score:64,status:"BLOCKED",reason:"Illustrative candidate; required data is not loaded."}
 ],
 breakout:[
  {symbol:"MNSB",score:81,status:"WATCH",reason:"Breakout candidate; resistance and volume are unverified."},
  {symbol:"XRPN",score:73,status:"BLOCKED",reason:"Do not rank without a fresh chart snapshot."}
 ],
 reclaim:[
  {symbol:"XRPN",score:79,status:"WATCH",reason:"Reclaim candidate; 5M permission must be checked."},
  {symbol:"DEMO",score:58,status:"DATA?",reason:"Missing source data."}
 ],
 discovery:[
  {symbol:"MNSB",score:70,status:"WATCH",reason:"Discovery only; not an overnight qualification."},
  {symbol:"XRPN",score:68,status:"WATCH",reason:"Discovery only; catalyst and tradability are unverified."}
 ]
};

/// MODULE STATE: Declare Red Zone state before startup refreshes or restored imports can render it.
let redZoneAssessmentRefreshers=[];
let redZoneSoundEnabled=(()=>{try{return localStorage.getItem("mcc.redZoneSound.v1")!=="off";}catch{return true;}})(),redZoneAudioContext=null,previousRedZoneSymbols=null,suppressNextRedZoneAlert=false;
/// RED ZONE STATE COLOURS (2026-11-16): last displayed tone per symbol, used to detect state transitions.
const previousRedZoneTone=new Map();
const redZoneStateLog=[];
// 2026-12-01 (operator request): sounds for "becomes EXECUTION READY" and "becomes Hot 70+" on a Red Zone card.
// For the first 30 s after the page loads, a first look at a symbol only records its state (no sound for what was already true).
const REDZONE_FIRST_LOOK_MS=30000,REDZONE_READY_REPEAT_MS=300000,redZonePageLoadedAt=Date.now();
const redZoneReadyAlertAt=new Map(),redZoneHotAnnounced=new Set(),redZoneHotSeen=new Set();
// 2026-12-01 (operator decision "Move it up, top 4 only"): when each symbol last turned EXECUTION READY; cleared on any other state.
const redZoneReadySince=new Map();
/// <summary>
/// Puts EXECUTION READY cards first in the INTRADAY MOMENTUM Red Zone (earliest READY on top), the rest in their
/// original order (2.a / import / pin order), and renumbers the rank pills. Only the four cards shown are reordered;
/// nothing is pulled in from beyond them. Display order only: no signal, gate or sound depends on it.
/// Called after the Red Zone renders and after each card's state is applied.
/// </summary>
function orderRedZoneCards(){
 const grid=$("redZoneGrid");
 if(!grid||$("mode")?.value==="overnight")return;
 const cards=[...grid.querySelectorAll(":scope > .redzone-card[data-symbol]")];
 if(!cards.length)return;
 const sorted=cards.slice().sort((a,b)=>{
  const ra=redZoneReadySince.get(a.dataset.symbol),rb=redZoneReadySince.get(b.dataset.symbol);
  if((ra!==undefined)!==(rb!==undefined))return ra!==undefined?-1:1;
  if(ra!==undefined&&ra!==rb)return ra-rb;
  return Number(a.dataset.baseIndex)-Number(b.dataset.baseIndex);
 });
 if(sorted.some((card,index)=>card!==cards[index]))grid.append(...sorted);
 sorted.forEach((card,index)=>{
  const pill=card.querySelector(".rank-pill");if(!pill)return;
  const base=Number(card.dataset.baseIndex)+1,moved=base!==index+1;
  pill.textContent="#"+(index+1);
  pill.title=moved?(redZoneReadySince.has(card.dataset.symbol)?"Moved to #"+(index+1)+" because it is EXECUTION READY (list order #"+base+").":"List order #"+base+"; moved down because a card above it is EXECUTION READY."):"List order #"+base+".";
 });
}
/// <summary>True once the page has been open long enough that a first look at a symbol is a real change. Called by observeRedZoneState and observeRedZoneHot.</summary>
function redZoneAlertsSettled(){return Date.now()-redZonePageLoadedAt>REDZONE_FIRST_LOOK_MS;}
/// <summary>Adds one line to the Red Zone "State changes" log (newest first, six kept). Called by the state and Hot alerts.</summary>
function logRedZoneChange(text){
 const time=new Date().toLocaleTimeString("en-US",{timeZone:"America/Phoenix",hour:"2-digit",minute:"2-digit",second:"2-digit",hour12:true});
 redZoneStateLog.unshift(time+" AZ · "+text);
 redZoneStateLog.length=Math.min(redZoneStateLog.length,6);
 const log=$("redZoneStateLog");if(log)log.textContent="State changes: "+redZoneStateLog.join(" · ");
}
const HELD_SYMBOLS_KEY="mcc.heldSymbols.v1";
/// <summary>Reads the operator-declared HOLDING symbols (browser only; MCC has no broker position data). Called by every state view.</summary>
function readHeldSymbols(){try{const value=JSON.parse(localStorage.getItem(HELD_SYMBOLS_KEY)||"[]");return new Set(Array.isArray(value)?value.map(x=>String(x).toUpperCase()):[]);}catch{return new Set();}}
/// <summary>Marks or clears HOLDING for one symbol and forgets its last tone so the switch itself does not sound an alert. Called by the card toggle.</summary>
function setHeldSymbol(symbol,held){const ticker=String(symbol||"").toUpperCase(),set=readHeldSymbols();if(held)set.add(ticker);else set.delete(ticker);try{localStorage.setItem(HELD_SYMBOLS_KEY,JSON.stringify([...set]));}catch{/* storage blocked: toggle lasts until reload */}previousRedZoneTone.delete(ticker);if(typeof renderPositionWatch==="function")void renderPositionWatch();}
const RED_ZONE_TONE_HINTS={
 wait:"Wait · no setup yet.",
 prepare:"Heating up · 5M permission; waiting for 1M confirmation.",
 ready:"Step 6.a · 5M permission + 1M confirmation. Your call: limit buy in Schwab.",
 runner:"Holding · 5M trend intact.",
 waning:"Step 6.b · Winding down. Plan or place your limit sell.",
 sell:"Step 6.c · Sell state. Get out.",
 data:"No live state · data stale, missing, or outside the regular session (07:30–14:00 AZ in standard time)."
};
/// <summary>
/// Chooses the decision to display for a live assessment: the held-position decision when the operator marked the
/// symbol HOLDING, otherwise the no-position decision. Returns the TOS-style label, tone and hint. Called by the Red
/// Zone cards and the focused classification on every refresh.
/// </summary>
/// <summary>
/// Opportunity-quality tag for a no-position EXECUTION READY state (2026-11-18, operator request): HIGH = hot,
/// MODERATE, LOW = ready but not exciting, EXTENDED = late. The server grades only when V2 allows the entry, so any other
/// classification returns null. Diagnostic and provisional: it never changes the V2 state. Called by liveStateView and
/// the Signal log.
/// </summary>
const OPPORTUNITY_QUALITY_TAGS={ReadyHighOpportunity:["QUALITY HIGH","high"],ReadyModerate:["QUALITY MODERATE","moderate"],ReadyBoring:["QUALITY LOW","low"],ReadyExtended:["EXTENDED","extended"]};
const OPPORTUNITY_QUALITY_REASON_TEXT={LowRelativeVolume:"5M RVOL under 1.5x",MomentumNotConfirmed:"1M momentum not confirmed",LimitedRecentRange:"last 30 1M bars span under 1 ATR",EntryExtended:"1.5+ ATR extended",ResistanceTooClose:"prior high within 0.5 ATR",StrongParticipation:"5M RVOL 2.5x+"};
function opportunityQualityTag(classification,reasons){
 const tag=OPPORTUNITY_QUALITY_TAGS[String(classification||"")];if(!tag)return null;
 const why=(Array.isArray(reasons)?reasons:[]).map(r=>OPPORTUNITY_QUALITY_REASON_TEXT[r]).filter(Boolean);
 const lead=tag[1]==="high"?"Hot: ":tag[1]==="low"?"Ready but not exciting: ":tag[1]==="extended"?"Late entry: ":"Moderate: ";
 return{text:tag[0],kind:tag[1],why:lead+(why.length?why.join(", "):"RVOL 1.5–2.5x, momentum and range OK")+". Provisional grade; does not change the V2 state."};
}
/// <summary>
/// The 1M distance above VWAP in ATR when it is at or over the 2.00 entry block and the V2 state is PREPARE TO BUY or
/// BUY (so the card would otherwise look like a candidate); otherwise null. Called by liveStateView and trackRedZoneExtended.
/// </summary>
function redZoneExtensionOf(data,decision){
 if(!decision||!/^(PrepareBuy|Buy)$/.test(String(decision.state)))return null;
 const one=data?.oneMinute||{},ext=Number(one.extensionAtr),close=Number(one.close),vwap=Number(one.vwap);
 return one.extensionAtr!=null&&Number.isFinite(ext)&&Number.isFinite(close)&&Number.isFinite(vwap)&&close>vwap&&ext>=2.00?ext:null;
}
var redZoneExtended=new Map();
var RED_ZONE_EXTENDED_REMOVE_ATR=4.00,RED_ZONE_EXTENDED_RETURN_ATR=3.50;
/// <summary>
/// Hot-but-extended watch (2026-12-02, operator request; line moved to 4.00 ATR the same day because 2.00 is a study-parity
/// value, not a measured edge): in Automatic mode an unpinned, unheld symbol that is 4.00+ ATR above VWAP leaves the Red Zone
/// so the next candidate takes its slot, and is listed in the note under the Red Zone; it is re-checked every refresh and
/// returns when it is back under 3.50 ATR (so it cannot flicker at the line). Between 2.00 and 4.00 ATR it keeps its slot
/// and shows EXTENDED · WAIT FOR PULLBACK. Called after each card assessment and for
/// the listed symbols in refreshRedZoneAssessments.
/// </summary>
function trackRedZoneExtended(symbol,data){
 const sym=String(symbol||"").toUpperCase();
 if(!sym||$("mode")?.value==="overnight"||readHeldSymbols().has(sym))return;
 const state=readRedZoneState();if(state.mode==="manual"||(state.pinned||[]).includes(sym))return;
 const decision=data?.decision||null;if(!decision)return;
 const ext=redZoneExtensionOf(data,decision),had=redZoneExtended.has(sym);
 const stays=ext!==null&&ext>=(had?RED_ZONE_EXTENDED_RETURN_ATR:RED_ZONE_EXTENDED_REMOVE_ATR);
 if(stays){
  redZoneExtended.set(sym,{extension:ext,at:Date.now()});
  if(had)renderRedZoneExtendedNote();
  else{
   // Alert sound (2026-12-02, operator request): a falling four-note cue when a symbol newly becomes HOT BUT EXTENDED. Silent
   // for the first 20 s after page load (the first assessments are not a change) and when Sound alerts is OFF.
   if(performance.now()>20000)playRedZoneAlert("extended");
   setTimeout(renderMorningReport,0);
  }
 }
 else if(had){redZoneExtended.delete(sym);setTimeout(renderMorningReport,0);}
}
/// <summary>Writes "HOT BUT EXTENDED, not in the Red Zone: IRWD (Hot 88, 8.45 ATR above VWAP)" under the Red Zone status line, or hides it. Called by renderMorningReport and trackRedZoneExtended.</summary>
function renderRedZoneExtendedNote(){
 let node=$("redZoneExtendedNote");
 if(!node){const anchor=$("redZoneManageStatus");if(!anchor)return;node=document.createElement("p");node.id="redZoneExtendedNote";node.className="notice";node.setAttribute("role","status");anchor.insertAdjacentElement("afterend",node);}
 const items=$("mode")?.value==="overnight"?[]:[...redZoneExtended.entries()];
 node.hidden=!items.length;
 node.textContent=items.length?"HOT BUT EXTENDED, not in the Red Zone (1M "+RED_ZONE_EXTENDED_REMOVE_ATR.toFixed(2)+"+ ATR above VWAP; EXECUTION READY stays withheld): "+items.map(([s,v])=>{const hot=autoScanCandidateFor(s)?.hot?.score;return s+" ("+(hot!=null?"Hot "+hot+", ":"")+v.extension.toFixed(2)+" ATR)";}).join(" · ")+". Each returns when it is back under "+RED_ZONE_EXTENDED_RETURN_ATR.toFixed(2)+" ATR.":"";
}
function liveStateView(symbol,data){
 const held=readHeldSymbols().has(String(symbol||"").toUpperCase());
 const decision=held&&data?.heldPositionDecision?data.heldPositionDecision:(data?.decision||null);
 if(!decision){
  // 2026-11-18 (operator request): a held stock whose 1M bar is stale on the free IEX feed (no IEX trade for a few
  // minutes) but whose 5M bar is fresh shows its 5M state instead of "STALE MARKET DATA". Nothing is filled in for 1M.
  if(held){const fiveOnly=heldFiveMinuteOnlyView(data);if(fiveOnly)return{...fiveOnly,held,decision:null};}
  return{label:humanizeSignalState(data?.evaluationStatus||data?.status||"DATA?"),tone:"data",held,decision:null,hint:RED_ZONE_TONE_HINTS.data};
 }
 const tone=decision.stateTone||(decision.entryAllowed===true?"ready":"data");
 const label=decision.stateLabel||humanizeSignalState(decision.state);
 // Opening entry hold (2026-11-21): every entry condition passed, but EXECUTION READY is withheld until the release time.
 if(!held&&decision.openingHoldWithheld===true){
  const release=Date.parse(data?.openingHold?.releaseUtc);
  const until=Number.isFinite(release)?openingHoldClock(release,"America/Phoenix")+" AZ ("+openingHoldClock(release,"America/New_York")+" ET)":"the hold ends";
  return{label:label+" · OPENING HOLD",tone,held,decision,hint:"Entry conditions met, but EXECUTION READY is withheld until "+until+" by the opening hold. Exits are never held."};
 }
 // 1M execution window (2026-11-25): MCC conditions met, but no 1M study trigger in the last 2 bars (READY is an event).
 if(!held&&decision.executionWindowWithheld===true){
  return{label:label+" · WAIT FOR 1M TRIGGER",tone,held,decision,hint:"Entry conditions met, but EXECUTION READY needs a new 1M trigger (breakout, reclaim, retest, continuation or confirmation candle) and lasts 2 bars, as on the TOS 1M chart. Exits are never held."};
 }
 // Extended (2026-12-02, operator request after IRWD at 8.45 ATR still showed PREPARE TO BUY): above VWAP by 2.00 ATR or
 // more on 1M, the card says so, in the TOS wording (CANDIDATE BLOCKED: EXTENSION DANGER). Grey tone: no PREPARE alert.
 const extendedBy=!held?redZoneExtensionOf(data,decision):null;
 if(extendedBy!==null)return{label:"EXTENDED · WAIT FOR PULLBACK",tone:"wait",held,decision,extended:extendedBy,hint:"1M close is "+extendedBy.toFixed(2)+" ATR above VWAP (entry block 2.00), so EXECUTION READY is withheld; the TOS 1M study shows CANDIDATE BLOCKED: EXTENSION DANGER. It can return when it is back under 2.00 ATR."};
 const quality=!held&&decision.entryAllowed===true?opportunityQualityTag(data?.opportunityQuality?.classification,data?.opportunityQuality?.reasons):null;
 if(quality)return{label:label+" · "+quality.text,tone,held,decision,quality,hint:(RED_ZONE_TONE_HINTS[tone]?RED_ZONE_TONE_HINTS[tone]+" ":"")+quality.why};
 return{label,tone,held,decision,hint:RED_ZONE_TONE_HINTS[tone]||""};
}
/// <summary>
/// Held stock, 1M stale but 5M fresh (2026-11-18): the 5M state from the ported TOS permission latch, labelled 5M ONLY.
/// Structural damage or major failure (2 bars) = STRUCTURE BROKEN (sell tone); permission YES = TREND INTACT (runner);
/// permission NO otherwise = PERMISSION LOST (waning). Returns null when the 5M bar is not fresh or the latch is
/// missing, so the normal DATA view applies. Called by liveStateView.
/// </summary>
function heldFiveMinuteOnlyView(data){
 if(data?.evaluationStatus!=="STALE_MARKET_DATA")return null;
 const five=data.fiveMinute||{},latch=five.permissionLatch;
 if(five.freshness!=="FRESH"||!latch||typeof latch.permission!=="boolean")return null;
 const age=Number(data.oneMinute?.ageSeconds);
 const quiet=Number.isFinite(age)?"1M: no IEX trade for "+Math.floor(age/60)+"m "+String(Math.round(age%60)).padStart(2,"0")+"s (the free feed sees only part of the volume; check TOS 1M).":"1M: no recent IEX bar; check TOS 1M.";
 const since=latch.grantedSinceUtc?" since "+new Date(latch.grantedSinceUtc).toLocaleTimeString("en-US",{timeZone:"America/Phoenix",hour:"numeric",minute:"2-digit"})+" AZ":"";
 if(latch.structuralDamagePersistent||latch.majorFailurePersistent)
  return{label:"HOLDING · 5M STRUCTURE BROKEN",tone:"sell",fiveOnly:true,hint:"5M ONLY · "+(latch.blockLabel||"structural damage")+". Plan your exit. "+quiet};
 if(latch.permission)
  return{label:"HOLDING · 5M TREND INTACT",tone:"runner",fiveOnly:true,hint:"5M ONLY · permission YES"+since+". "+quiet};
 return{label:"HOLDING · 5M PERMISSION LOST",tone:"waning",fiveOnly:true,hint:"5M ONLY · "+(latch.blockLabel||"permission NO")+". Plan or place your limit sell. "+quiet};
}
/// <summary>
/// Records a state transition and sounds the matching alert. No alert on the first observation or when leaving DATA?
/// (so page load and the session open stay quiet). Alerts: PREPARE TO BUY, EXECUTION READY, RUNNER WANING / PREPARE TO
/// SELL, SELL / GET OUT. Returns true when the tone changed. Called after every card refresh and for off-screen pins.
/// </summary>
function observeRedZoneState(symbol,view){
 const key=String(symbol||"").toUpperCase(),prior=previousRedZoneTone.get(key);
 previousRedZoneTone.set(key,view.tone);
 if(view.tone==="ready"){if(!redZoneReadySince.has(key))redZoneReadySince.set(key,Date.now());}
 else redZoneReadySince.delete(key);
 if(prior===view.tone)return false;
 let sound=null;
 if(view.tone==="ready"){
  // EXECUTION READY (2026-12-01): also after STALE/DATA? and when a symbol arrives already READY; a READY that only
  // flickered through STALE does not repeat within 5 minutes.
  const last=redZoneReadyAlertAt.get(key)??0,flicker=(prior===undefined||prior==="data")&&Date.now()-last<REDZONE_READY_REPEAT_MS;
  if((prior!==undefined||redZoneAlertsSettled())&&!flicker)sound="ready";
 }
 else if(prior!==undefined&&prior!=="data"&&["prepare","waning","sell"].includes(view.tone))sound=view.tone;
 if(sound){
  if(sound==="ready")redZoneReadyAlertAt.set(key,Date.now());
  playRedZoneAlert(sound);
  logRedZoneChange(key+" → "+view.label+(view.held?" (HOLDING)":""));
 }
 return prior!==undefined;
}
/// <summary>
/// Sounds the Hot alert when a Red Zone symbol's 2.a Hot score reaches 70+ (band HOT) from WARM or COOL, or is first
/// seen HOT once the page has settled. It re-arms only after the symbol drops back to WARM or COOL; DATA? (not in the
/// latest 2.a scan) neither alerts nor re-arms. Operator request 2026-12-01; display and sound only, never an order.
/// Called by the Red Zone card build and refreshRedZoneHotChips.
/// </summary>
function observeRedZoneHot(symbol,hot){
 const key=String(symbol||"").toUpperCase(),band=String(hot?.band||"DATA?");
 if(!key||$("mode")?.value==="overnight")return;
 if(band==="WARM"||band==="COOL"){redZoneHotSeen.add(key);redZoneHotAnnounced.delete(key);return;}
 if(band!=="HOT"||hot?.score==null||redZoneHotAnnounced.has(key))return;
 const known=redZoneHotSeen.has(key);
 redZoneHotSeen.add(key);redZoneHotAnnounced.add(key);
 if(!known&&!redZoneAlertsSettled())return;
 playRedZoneAlert("hot");
 logRedZoneChange(key+" → 🔥 Hot "+hot.score);
}

/// MODULE: Red Zone reason colours (2026-11-30, operator request)
/// PURPOSE: Colours each part of a Red Zone card's reason line. Imported Overnight metrics use MCC's own Boring history
/// gates (the same checks as renderOvernightQualification: ON win >= 60, 20D avg >= 0.10, 5D > 20D avg, current ON < 3,
/// above 20 SMA = 1): green = gate met, red = gate not met, grey = DATA? (unknown, never a failed gate). Median, momentum
/// and score have no MCC gate and stay uncoloured. Other reason text is coloured by wording: red = blocked/failed,
/// amber = caution (discovery only, unverified, chase/extended), grey = missing data, green = passed. Once the live
/// assessment arrives (INTRADAY MOMENTUM), the line is the decision sentence coloured by the card's state, the quality
/// label by class, and the disclaimer in grey. Display only; nothing reads these colours.
/// <summary>Tone class for one free-text reason part. Called by renderRedZoneReason.</summary>
function redZoneReasonTone(text){
 const t=String(text||"");
 if(/DATA\?|UNKNOWN|unavailable|not loaded|not established|missing|no reason supplied/i.test(t))return "reason-unknown";
 if(/\bBLOCKED\b|\bFAIL(ED)?\b|\bexcluded\b|do not rank/i.test(t))return "reason-bad";
 if(/discovery only|unverified|not entry permission|not trade permission|not an overnight qualification|must be checked|require|review|\bCHASE\b|\bEXTENDED\b|\bOFF_HIGH\b/i.test(t))return "reason-caution";
 if(/\bpassed\b|\bPASS\b/i.test(t))return "reason-good";
 return "";
}
/// <summary>Builds the coloured reason line for one Red Zone card. Called when the Red Zone renders.</summary>
function renderRedZoneReason(host,item){
 const parts=[];
 const m=item?.overnightMetrics,text=String(item?.reason||"");
 const num=value=>{const raw=String(value??"").trim();if(!raw||/^(loading|data\?|—|n\/a)$/i.test(raw))return null;const n=Number(raw.replace("%","").replace(/,/g,""));return Number.isFinite(n)?n:null;};
 if(m&&/^ON win /.test(text)){
  const avg=num(m.avgOn);
  const gate=(label,value,test,rule)=>{const n=num(value);const met=n===null?null:test(n);parts.push({text:label+" "+(n===null?"DATA?":value),tone:met===null?"reason-unknown":met?"reason-good":"reason-bad",title:met===null?"DATA? — unknown, not a failed gate. MCC gate: "+rule:(met?"Meets":"Fails")+" MCC Boring history gate: "+rule});};
  gate("ON win",m.onWin,n=>n>=60,"ON win % ≥ 60");
  gate("20D avg",m.avgOn,n=>n>=0.10,"AVG ON % ≥ 0.10");
  parts.push({text:"median "+(num(m.medianOn)===null?"DATA?":m.medianOn),tone:num(m.medianOn)===null?"reason-unknown":"",title:"No MCC gate; shown for context."});
  gate("5D",m.fiveDayOn,n=>avg!==null&&n>avg,"5D ON % > AVG ON % (20D)");
  parts.push({text:"momentum "+(num(m.onMomentum)===null?"DATA?":m.onMomentum),tone:num(m.onMomentum)===null?"reason-unknown":"",title:"No MCC gate; shown for context."});
  gate("current ON",m.currentOn,n=>n<3,"Current ON % < 3");
  gate("above 20 SMA",m.above20Sma,n=>n===1,"Above 20 SMA = 1");
 }else{
  for(const piece of (text||"No reason supplied.").split(/\s+·\s+|(?<=\.)\s+(?=\S)/)){if(piece.trim())parts.push({text:piece.trim(),tone:redZoneReasonTone(piece),title:""});}
 }
 setRedZoneReasonParts(host,parts);
}
/// <summary>Writes reason parts ({text, tone, title}) as coloured spans joined by " · ". Called by both reason builders.</summary>
function setRedZoneReasonParts(host,parts){
 const nodes=[];
 parts.filter(part=>part&&String(part.text||"").trim()).forEach((part,index)=>{
  if(index>0){const sep=document.createElement("span");sep.className="reason-sep";sep.textContent=" · ";nodes.push(sep);}
  const span=document.createElement("span");span.textContent=String(part.text).trim();if(part.tone)span.className=part.tone;if(part.title)span.title=part.title;nodes.push(span);
 });
 host.replaceChildren(...nodes);
}
/// <summary>
/// Reason colour for the live decision sentence, from the card's state tone: ready/runner = green, prepare/waning =
/// amber, sell = red, data = grey, wait = uncoloured. Called by updateRedZoneCardAssessment.
/// </summary>
function redZoneDecisionTone(tone){return {ready:"reason-good",runner:"reason-good",prepare:"reason-caution",waning:"reason-caution",sell:"reason-bad",data:"reason-unknown"}[tone]||"";}
/// <summary>
/// Reason colour for the Opportunity Quality label: HIGH = green; MODERATE and WATCH — DEVELOPING = amber; LOW,
/// TIMING — EXTENDED and BLOCKED = red; DATA? = grey. Called by updateRedZoneCardAssessment.
/// </summary>
function redZoneQualityTone(label){
 const t=String(label||"").toUpperCase();
 if(/DATA\?|UNKNOWN/.test(t))return "reason-unknown";
 if(/HIGH/.test(t))return "reason-good";
 if(/LOW|EXTENDED|BLOCKED|EXCLUDED/.test(t))return "reason-bad";
 if(/MODERATE|DEVELOPING/.test(t))return "reason-caution";
 return "";
}

let restoredScannerImport=null;
try{
 const saved=JSON.parse(localStorage.getItem("mcc.scannerImport.v1")||"null");
 if(saved&&Array.isArray(saved.rows)&&saved.rows.every(row=>row&&typeof row.symbol==="string"))restoredScannerImport=saved;
}catch{restoredScannerImport=null;}

async function refreshLiveMovers(selectLive=true,quiet=false){
 const button=$("refreshMarketMovers"),status=$("liveMoversStatus");
 if(button&&button.disabled&&!quiet)return;
 if(button&&!quiet)button.disabled=true;
 if(status&&!quiet)status.textContent="Loading persisted Alpaca discovery events…";
 try{
  const response=await fetch("/api/scanner/discoveries?limit=200",{cache:"no-store",headers:{Accept:"application/json"}});
  const data=await response.json();
  if(!response.ok)throw new Error(data.error||("HTTP "+response.status));
  const seen=new Set();
  scannerData.live=(data.discoveries||[]).map(envelope=>{
   const item=envelope.discovery||{},fields=item.rawFields||{},ticker=String(item.symbol||"").toUpperCase();
   if(!ticker||seen.has(ticker))return null;seen.add(ticker);
   const pct=fields.percent_change==null?null:Number(fields.percent_change);
   const move=pct===null||!Number.isFinite(pct)?"DATA?":(pct>=0?"+":"")+pct.toFixed(2)+"%";
   const groupCode=item.scannerGroup==="ALPACA_TOP_GAINERS"?"ATG¹":item.scannerGroup==="ALPACA_TOP_LOSERS"?"ATL¹":(item.scannerGroup||"DISCOVERY");
   const sourceDate=item.sourceTimestamp?new Date(item.sourceTimestamp):null;
   const sourceLocal=sourceDate&&!Number.isNaN(sourceDate.getTime())?sourceDate.toLocaleString("en-US",{timeZone:"America/Phoenix",hour12:true})+" Arizona":"UNKNOWN";
   const received=envelope.receivedAt?new Date(envelope.receivedAt):null;
   const age=received&&!Number.isNaN(received.getTime())?Math.max(0,Math.round((Date.now()-received.getTime())/60000))+" min since receipt":"UNKNOWN";
   return {symbol:ticker,score:pct,scoreLabel:move,status:"DISCOVERY — NOT QUALIFIED",extension:"NOT CALCULATED",freshness:age,
    reason:groupCode+" · change "+move+" · source "+sourceLocal};
  }).filter(Boolean);
  let option=document.querySelector('#scannerGroup option[value="live"]');
  if(!option){option=document.createElement("option");option.value="live";option.textContent="E · Alpaca live discovery";$("scannerGroup").append(option);}
  if(selectLive)$("scannerGroup").value="live";
  const health=data.health||{};
  if(status)status.textContent="Alpaca · "+(health.status||"UNKNOWN")+" · "+(data.count??0)+" persisted events · "+(data.configured?"credentials configured":"credentials missing")+" · source is SIP-based"+(quiet?" · auto-refresh 30s":"");
  if($("scannerGroup")?.value==="live"){renderScanner();renderMorningReport();}
 }catch(error){if(status)status.textContent="Market-mover retrieval failed: "+error.message;}
 finally{if(button&&!quiet)button.disabled=false;}
}
$("refreshMarketMovers")?.addEventListener("click",()=>void refreshLiveMovers(true,false));
window.setInterval(()=>{if(document.visibilityState==="visible"&&$("scannerGroup")?.value==="live")void refreshLiveMovers(false,true);},30000);




/// MODULE: API-backed focus charts
/// PURPOSE: Draw real close-price lines for the focused symbol and Red Zone candidates.
/// DATA RULE: An empty/failed request is displayed as unavailable, never as a flat/zero line.
const svgNs="http://www.w3.org/2000/svg";
async function fetchPriceSeries(symbol,minutes=180){
 const to=new Date(),from=new Date(to.getTime()-minutes*60000);
 const params=new URLSearchParams({symbol,timeframe:"1m",from:from.toISOString(),to:to.toISOString(),providerName:"Alpaca"});
 const response=await fetch("/api/market-data/bars?"+params.toString(),{cache:"no-store",headers:{Accept:"application/json"}});
 const body=await response.json();if(!response.ok)throw new Error(body.detail||body.error||("HTTP "+response.status));
 return (Array.isArray(body.bars)?body.bars:[]).filter(b=>Number.isFinite(Number(b.close))&&Number.isFinite(new Date(b.timestamp).getTime())).sort((a,b)=>new Date(a.timestamp)-new Date(b.timestamp));
}
function drawPriceLine(container,bars,label){
 container.replaceChildren();
 if(!bars.length){const p=document.createElement("p");p.className="chart-unavailable";p.textContent=label+" · price history unavailable (no returned bars)";container.append(p);return;}
 const width=600,height=150,pad=12,values=bars.map(b=>Number(b.close)),min=Math.min(...values),max=Math.max(...values),span=max-min||Math.max(Math.abs(max)*0.001,0.01);
 const points=values.map((v,i)=>{const x=pad+i/(Math.max(1,values.length-1))*(width-2*pad),y=height-pad-(v-min)/span*(height-2*pad);return x.toFixed(1)+","+y.toFixed(1);}).join(" ");
 const svg=document.createElementNS(svgNs,"svg");svg.setAttribute("viewBox","0 0 "+width+" "+height);svg.setAttribute("role","img");svg.setAttribute("aria-label",label+" close price line");
 const line=document.createElementNS(svgNs,"polyline");line.setAttribute("points",points);line.setAttribute("fill","none");line.setAttribute("stroke","currentColor");line.setAttribute("stroke-width","2.5");line.setAttribute("stroke-linecap","round");line.setAttribute("stroke-linejoin","round");
 svg.append(line);
 const meta=document.createElement("div");meta.className="chart-meta";meta.textContent=bars.length+" × 1m bars · "+new Date(bars[0].timestamp).toLocaleTimeString()+"–"+new Date(bars[bars.length-1].timestamp).toLocaleTimeString()+" · latest $"+values[values.length-1].toFixed(2);
 container.append(svg,meta);
}
async function fetchLiveAssessment(symbol){
 const ticker=String(symbol||"").trim().toUpperCase();
 if(liveAssessmentInFlight.has(ticker))return liveAssessmentInFlight.get(ticker);
 const request=(async()=>{
  const params=new URLSearchParams({symbol:ticker,providerName:"Alpaca"});
  const controller=new AbortController();
  let timeoutId=null;
  try{
   timeoutId=window.setTimeout(()=>controller.abort(),LIVE_ASSESSMENT_TIMEOUT_MS);
   const response=await fetch("/api/market-data/live-assessment?"+params.toString(),{cache:"no-store",headers:{Accept:"application/json"},signal:controller.signal});
   let body;
   try{body=await response.json();}catch(error){if(controller.signal.aborted)throw error;body={};}
   if(!response.ok)throw new Error(body.detail||body.error||("HTTP "+response.status));
   return body;
  }catch(error){
   if(controller.signal.aborted)throw new Error("Live assessment timed out after "+(LIVE_ASSESSMENT_TIMEOUT_MS/1000)+" seconds. The request was cancelled; check API responsiveness and server diagnostics.");
   throw error;
  }finally{if(timeoutId!==null)window.clearTimeout(timeoutId);}
 })();
 liveAssessmentInFlight.set(ticker,request);
 try{return await request;}finally{if(liveAssessmentInFlight.get(ticker)===request)liveAssessmentInFlight.delete(ticker);}
}
/// <summary>" · 1M data 8/15 min THIN" for the 1M coverage gate (2026-11-18): EXECUTION READY is withheld below 80%. Called by the freshness lines.</summary>
function coverageText(cov){
 if(!cov||!(cov.possible>0))return "";
 return " · 1M data "+cov.present+"/"+cov.possible+" min"+(cov.thin?" THIN (no EXECUTION READY)":"");
}
function sourceFreshness(label,ageSeconds){
 if(!label)return "UNKNOWN";
 return label+(ageSeconds!==null&&ageSeconds!==undefined&&Number.isFinite(Number(ageSeconds))?" · "+Math.max(0,Number(ageSeconds)).toFixed(0)+"s":"");
}
function humanizeSignalState(value){return String(value||"UNKNOWN").replace(/([a-z])([A-Z])/g,"$1 $2").replaceAll("_"," ").toUpperCase();}
function formatMetric(value,digits=2,suffix=""){return value===null||value===undefined||!Number.isFinite(Number(value))?"UNKNOWN":Number(value).toFixed(digits)+suffix;}
/// <summary>"YES (TOS latch since 8:35 AM AZ)" / "NO · persistent structural damage …" / "UNKNOWN" for a live assessment's 5M permission. Called by the Red Zone card gate line.</summary>
function permissionLatchText(five,decision){
 const value=five?.scoreBreakdown?.permission??decision?.fiveMinutePermission,latch=five?.permissionLatch;
 if(value===true)return "YES"+(latch?.grantedSinceUtc?" (TOS latch since "+new Date(latch.grantedSinceUtc).toLocaleTimeString("en-US",{timeZone:"America/Phoenix",hour:"numeric",minute:"2-digit"})+" AZ)":" (TOS latch)");
 if(value===false)return "NO"+(latch?.blockLabel?" · "+latch.blockLabel:"");
 return "UNKNOWN";
}
function setV2ScoreDisplay(node,scoreBreakdown,decision,evaluationStatus){
 if(!node)return;
 const rawScore=scoreBreakdown?.score;
 if(rawScore===null||rawScore===undefined||!Number.isFinite(Number(rawScore))||scoreBreakdown?.status!=="CURRENT"){
  node.className="redzone-score score-unknown";node.textContent="V2 5M score: UNKNOWN · "+(evaluationStatus||"NOT EVALUATED");return;
 }
 const score=Number(rawScore),entryReady=decision?.entryAllowed===true;
 const band=score<=2?"score-low":score<=4?"score-mid":"score-high";
 node.className="redzone-score "+band;
 const marker=score<=2?"✕ ":score>=5?"✓ ":"";
 // 2026-11-17: 5M permission is the TOS latch (scoreBreakdown.permission), not score >= 5; the score is alignment only.
 const permitted=scoreBreakdown?.permission===true;
 const suffix=entryReady?" · EXECUTION READY":permitted?(decision?" · 5M PERMISSION; CHECK 1M STATE":" · 5M PERMISSION; 1M NOT EVALUATED"):score<=2?" · LOW ALIGNMENT":score>=5?" · ALIGNED; NO 5M PERMISSION YET":" · PARTIAL ALIGNMENT";
 node.textContent=marker+"V2 5M score: "+score+"/6"+suffix;
}
async function refreshDecisionExplanation(){
 const requestId=++decisionRefreshSequence;
 if($("mode")?.value==="overnight"){
  if($("classification")){$("classification").textContent="BORING OVERNIGHT · RESEARCH";$("classification").className="classification boring";}
  if($("headline"))$("headline").textContent="Intraday permission and execution freshness are not part of Overnight research mode.";
  if($("eligibility"))$("eligibility").textContent="Intraday permission: NOT USED";
  if($("freshness"))$("freshness").textContent="Overnight chart: latest available bars";
  if($("decisionSource"))$("decisionSource").textContent="Overnight research mode · intraday assessment bypassed";
  return;
 }
 const symbol=($("symbol")?.value||"").trim().toUpperCase();
 const classification=$("classification"),headline=$("headline"),price=$("price"),dailyVwap=$("dailyVwap"),atr14=$("atr14"),rvol=$("rvol"),extension=$("extension"),eligibility=$("eligibility"),freshness=$("freshness"),reasons=$("reasons"),fiveState=$("fiveState"),oneState=$("oneState"),scoreNode=$("decisionScore"),sourceNode=$("decisionSource");
 if(!symbol||!classification)return;
 classification.textContent="UPDATING TO "+symbol;classification.className="classification watch";
 if(headline)headline.textContent="Updating to "+symbol+"… requesting current completed 1M and 5M bars.";
 try{
  const data=await fetchLiveAssessment(symbol);
  if(requestId!==decisionRefreshSequence)return;
  const one=data.oneMinute||{},five=data.fiveMinute||{},decision=data.decision||null;
   updateDockClassificationFromAssessment(data);
  const transportLabel=$("marketTransportLabel");
  if(transportLabel)transportLabel.textContent=one.sourceTransport==="ALPACA_WEBSOCKET_LATEST_BAR"?"ALPACA 1M WS / 5M REST · 15s UI REFRESH":"ALPACA REST · 15s UI REFRESH";
  const fiveMinutePermission=five.scoreBreakdown?.permission??decision?.fiveMinutePermission,permission=fiveMinutePermission===true?"YES":fiveMinutePermission===false?"NO":"UNKNOWN",execution=decision?.oneMinuteExecution||"UNKNOWN",ready=decision?.entryAllowed===true;
  const focusedView=liveStateView(symbol,data);
  classification.textContent=focusedView.label+(focusedView.held&&!/^HOLDING/.test(focusedView.label)?" · HOLDING":"");
  $("main-chart-section")?.classList.toggle("is-held",!!focusedView.held);
  classification.className="classification "+(ready?"high":fiveMinutePermission?"boring":"watch")+" state-tone-"+focusedView.tone;
  if(headline)headline.textContent=focusedView.fiveOnly?focusedView.hint:(decision?.reason||data.evaluationReason||"No decision reason returned.")+(focusedView.quality?" "+focusedView.quality.why:"");
  if(price)price.textContent=one.close==null?"DATA?":"$"+Number(one.close).toFixed(5);
  void refreshDayChange(symbol,one.close,one.sourceTimestampUtc);
  const oneMinuteTimestamp=$("oneMinuteTimestamp");
  if(oneMinuteTimestamp){
   const sourceTime=one.sourceTimestampUtc?new Date(one.sourceTimestampUtc):null;
   const completedTime=one.completedAtUtc?new Date(one.completedAtUtc):null;
   const validTime=value=>value&&!Number.isNaN(value.getTime());
   const azTime=value=>value.toLocaleTimeString("en-US",{timeZone:"America/Phoenix",hour:"2-digit",minute:"2-digit",second:"2-digit",hour12:true});
   oneMinuteTimestamp.textContent=validTime(sourceTime)&&validTime(completedTime)
    ?"Closed "+azTime(completedTime)+" AZ · bar "+azTime(sourceTime)+"–"+azTime(completedTime)+" AZ · "+completedTime.toISOString().slice(11,19)+"Z"
    :validTime(sourceTime)?"Bar start "+azTime(sourceTime)+" AZ · completion timestamp unavailable":"Source timestamp unavailable";
   oneMinuteTimestamp.title="The candle timestamp is its start time. MCC intentionally evaluates the last completed 1-minute bar; the current in-progress minute is excluded.";
  }
  if(dailyVwap)dailyVwap.textContent=one.vwap==null?"DATA?":"$"+Number(one.vwap).toFixed(5);
  // 2026-11-30: the tile details kept Boring Overnight wording in INTRADAY MOMENTUM; say what the intraday value is.
  const vwapDetailNode=$("dailyVwapDetail");if(vwapDetailNode)vwapDetailNode.textContent="Today's session VWAP from 09:30 ET (Alpaca IEX volume) · compare with the white RthVWAPLine on the TOS 1m chart";
  const rvolDetailNode=$("rvolDetail");if(rvolDetailNode)rvolDetailNode.textContent="5M same-time-of-day relative volume (V2 participation check)";
  if(atr14)atr14.textContent=one.atr==null?"DATA?":"$"+Number(one.atr).toFixed(5);
  if(rvol)rvol.textContent=five.relativeVolume==null?"UNKNOWN":Number(five.relativeVolume).toFixed(2)+"×";
  if(extension)extension.textContent=one.extensionAtr==null?"DATA?":Number(one.extensionAtr).toFixed(2)+" ATR";
  if(eligibility)eligibility.textContent="5M permission: "+permission;
  if(freshness)freshness.textContent="1M "+sourceFreshness(one.freshness,one.ageSeconds)+" · 5M "+sourceFreshness(five.freshness,five.ageSeconds)+coverageText(one.coverageLast15);
  if(fiveState)fiveState.textContent="5M permission: "+permission+(decision?.fiveMinuteStructureBull===true?" · bullish structure":decision?.fiveMinuteStructureBull===false?" · structure not bullish":"");
  if(oneState)oneState.textContent="1M execution: "+execution+(ready?" · entry gate passed":"");
  setV2ScoreDisplay(scoreNode,five.scoreBreakdown,decision,data.evaluationStatus);
  const lines=[decision?.reason?"Decision: "+decision.reason:"Decision unavailable: "+(data.evaluationReason||data.evaluationStatus||"No evaluation details returned.")];
  for(const criterion of (five.scoreBreakdown?.criteria||[])){const mark=criterion.passed===true?"✓":criterion.passed===false?"✕":"?";lines.push(mark+" "+criterion.label+(criterion.passed===null?" — unavailable":""));}
  if(five.relativeVolumeBaselineSamples!==undefined)lines.push("5M same-time RVOL baseline: "+five.relativeVolumeBaselineSamples+" prior-session samples; minimum 5.");
  if(one.sourceTimestampUtc)lines.push("1M source bar: "+new Date(one.sourceTimestampUtc).toLocaleString());
  if(five.sourceTimestampUtc)lines.push("5M source bar: "+new Date(five.sourceTimestampUtc).toLocaleString());
  if(one.close!=null&&one.vwap!=null&&one.atr!=null)lines.push("1M extension inputs: close $"+Number(one.close).toFixed(5)+" · Daily VWAP $"+Number(one.vwap).toFixed(5)+" · ATR14 $"+Number(one.atr).toFixed(5)+" · extension "+formatMetric(one.extensionAtr,2)+" ATR.");
  if(one.ema9!=null&&one.ema20!=null)lines.push("1M EMA9 "+formatMetric(one.ema9)+" · EMA20 "+formatMetric(one.ema20)+" · RSI "+formatMetric(one.rsi,1));
  if(reasons)reasons.replaceChildren(...lines.map(line=>{const li=document.createElement("li");li.textContent=line;return li;}));
  if(sourceNode)sourceNode.textContent="Source "+(data.provider||"UNKNOWN")+" · configured "+(data.configuredFeed||"feed UNKNOWN")+" · observed 1M "+(one.feed||data.feed||"UNKNOWN")+"/5M "+(five.feed||data.feed||"UNKNOWN")+" · 1M "+(one.sourceTransport||"UNKNOWN")+" · 5M REST · "+(data.evaluationStatus||"UNKNOWN")+" · evaluated "+(data.evaluatedAtUtc?new Date(data.evaluatedAtUtc).toLocaleTimeString():"UNKNOWN");
 }catch(error){
  classification.textContent="DATA UNAVAILABLE";classification.className="classification watch";
  if(headline)headline.textContent="Live assessment request failed: "+error.message;
  void refreshDayChange(symbol,null,null);
  if(price)price.textContent="DATA?";if($("oneMinuteTimestamp"))$("oneMinuteTimestamp").textContent="Source timestamp unavailable";if(dailyVwap)dailyVwap.textContent="DATA?";if(atr14)atr14.textContent="DATA?";if(rvol)rvol.textContent="UNKNOWN";if(extension)extension.textContent="DATA?";
  if(eligibility)eligibility.textContent="5M permission: UNKNOWN";if(freshness)freshness.textContent="Freshness: UNKNOWN";
  if(fiveState)fiveState.textContent="5M permission: UNKNOWN";if(oneState)oneState.textContent="1M execution: UNKNOWN";
  setV2ScoreDisplay(scoreNode,null,null,"REQUEST FAILED");
  if(reasons)reasons.replaceChildren(Object.assign(document.createElement("li"),{textContent:error.message}));
  if(sourceNode)sourceNode.textContent="No live assessment received.";
 }
}
async function refreshOvernightPriceSummary(symbol){
 const requestId=++overnightPriceSummarySequence;
 overnightPriceSummaryController?.abort();
 const controller=new AbortController();overnightPriceSummaryController=controller;
 const c=$("overnightAtClosePrice"),ct=$("overnightAtCloseTimestamp"),p=$("overnightCurrentPrice"),pl=$("overnightCurrentPriceLabel"),pt=$("overnightCurrentPriceTimestamp");
 const price=$("price"),oneMinuteTimestamp=$("oneMinuteTimestamp"),dailyVwapNode=$("dailyVwap"),atr14Node=$("atr14"),rvolNode=$("rvol"),extensionNode=$("extension");
 const priceDetail=$("priceMetricDetail"),vwapDetail=$("dailyVwapDetail"),atrDetail=$("atr14Detail"),rvolDetail=$("rvolDetail"),extensionDetail=$("extensionDetail");
 const isCurrent=()=>requestId===overnightPriceSummarySequence&&$("mode")?.value==="overnight"&&($("symbol")?.value||"").trim().toUpperCase()===String(symbol||"").trim().toUpperCase();
 [c,p,price,dailyVwapNode,atr14Node,extensionNode].forEach(x=>{if(x)x.textContent="LOADING…";});
 if(rvolNode)rvolNode.textContent="NOT USED";
 if(oneMinuteTimestamp)oneMinuteTimestamp.textContent="Historical bar timestamp: loading…";
 if(priceDetail)priceDetail.textContent="Latest returned 1M bar close · research only";
 if(vwapDetail)vwapDetail.textContent="Last available regular-session VWAP · historical diagnostic";
 if(atrDetail)atrDetail.textContent="1M simple average True Range · last 14 returned ranges";
 if(rvolDetail)rvolDetail.textContent="NOT EVALUATED in Boring Overnight mode; intraday same-time RVOL is not used.";
 if(extensionDetail)extensionDetail.textContent="Historical |1M close − RTH VWAP| / 1M ATR14 · diagnostic only";
 const timeoutId=window.setTimeout(()=>controller.abort(),OVERNIGHT_METRIC_TIMEOUT_MS);
 try{
  const to=new Date(),from=new Date(to.getTime()-5*86400000),q=new URLSearchParams({symbol,timeframe:"1m",from:from.toISOString(),to:to.toISOString(),providerName:"Alpaca"});
  const r=await fetch("/api/market-data/bars?"+q,{cache:"no-store",headers:{Accept:"application/json"},signal:controller.signal});
  let d;try{d=await r.json();}catch(error){if(controller.signal.aborted)throw error;throw Error("Daily/1M historical bars returned an unreadable response.");}
  if(!r.ok)throw Error(d.detail||d.error||("HTTP "+r.status));
  const bars=(Array.isArray(d.bars)?d.bars:[]).filter(b=>Number.isFinite(Number(b.close))&&Number.isFinite(new Date(b.timestamp).getTime())).sort((x,y)=>new Date(x.timestamp)-new Date(y.timestamp));
  if(!isCurrent())return;
  const parts=ts=>Object.fromEntries(new Intl.DateTimeFormat("en-US",{timeZone:"America/New_York",weekday:"short",year:"numeric",month:"2-digit",day:"2-digit",hour:"2-digit",minute:"2-digit",hourCycle:"h23"}).formatToParts(new Date(ts)).map(x=>[x.type,x.value]));
  const local=ts=>new Date(ts).toLocaleString("en-US",{timeZone:"America/Phoenix",hour12:true});
  const last=bars.at(-1),asOfParts=parts(Date.now()),asOfMinute=Number(asOfParts.hour)*60+Number(asOfParts.minute),asOfDate=asOfParts.year+"-"+asOfParts.month+"-"+asOfParts.day;
  const rth=bars.filter(b=>{const z=parts(b.timestamp),m=Number(z.hour)*60+Number(z.minute),date=z.year+"-"+z.month+"-"+z.day;return !["Sat","Sun"].includes(z.weekday)&&m>=570&&m<960&&(date<asOfDate||(asOfMinute>=960&&date===asOfDate));}).at(-1);
  const rthDate=rth?(()=>{const z=parts(rth.timestamp);return z.year+"-"+z.month+"-"+z.day;})():null;
  const sessionBars=rthDate?bars.filter(b=>{const z=parts(b.timestamp),m=Number(z.hour)*60+Number(z.minute);return z.year+"-"+z.month+"-"+z.day===rthDate&&m>=570&&m<960;}):[];
  const volumeBars=sessionBars.filter(b=>Number.isFinite(Number(b.volume))&&Number(b.volume)>0&&Number.isFinite(Number(b.high))&&Number.isFinite(Number(b.low)));
  const volumeTotal=volumeBars.reduce((sum,b)=>sum+Number(b.volume),0);
  const dailyVwap=volumeTotal>0?volumeBars.reduce((sum,b)=>sum+((Number(b.high)+Number(b.low)+Number(b.close))/3)*Number(b.volume),0)/volumeTotal:null;
  const trueRanges=bars.slice(1).map((b,i)=>{const high=Number(b.high),low=Number(b.low),prior=Number(bars[i].close);return Number.isFinite(high)&&Number.isFinite(low)&&Number.isFinite(prior)?Math.max(high-low,Math.abs(high-prior),Math.abs(low-prior)):null;}).filter(Number.isFinite);
  const atr14=trueRanges.length>=14?trueRanges.slice(-14).reduce((sum,x)=>sum+x,0)/14:null;
  const extension=last&&dailyVwap!==null&&atr14!==null&&atr14>0?Math.abs(Number(last.close)-dailyVwap)/atr14:null;
  const fmt=x=>x===null||x===undefined||!Number.isFinite(Number(x))?"DATA?":Number(x).toFixed(4);
  if(price)price.textContent=last?"$"+fmt(last.close):"DATA? — NO 1M BAR";
  void refreshDayChange(symbol,last?.close,last?.timestamp);
  if(oneMinuteTimestamp)oneMinuteTimestamp.textContent=last?"Last returned 1M bar · "+local(last.timestamp)+" Arizona · "+(d.provider||"UNKNOWN")+"/"+(d.feed||"UNKNOWN")+" · not a live quote":"Data not found in sources: no 1M bars returned.";
  if(priceDetail)priceDetail.textContent="Latest returned 1M bar close · historical research only; not an executable quote";
  if(dailyVwapNode)dailyVwapNode.textContent=dailyVwap===null?"DATA?":"$"+fmt(dailyVwap);
  if(vwapDetail)vwapDetail.textContent=rthDate?"RTH 1M typical-price VWAP proxy · session "+rthDate+" · "+volumeBars.length+" volume bars":"DATA? · no qualifying RTH volume bars";
  if(atr14Node)atr14Node.textContent=atr14===null?"DATA?":"$"+fmt(atr14);
  if(atrDetail)atrDetail.textContent="1M simple average True Range · "+trueRanges.length+" ranges available · "+(trueRanges.length>=14?"14-bar value":"14 required");
  if(rvolNode)rvolNode.textContent="NOT USED";
  if(rvolDetail)rvolDetail.textContent="Intraday same-time 5M RVOL is intentionally not evaluated in Boring Overnight mode.";
  if(extensionNode)extensionNode.textContent=extension===null?"DATA?":extension.toFixed(2)+" ATR";
  if(extensionDetail)extensionDetail.textContent=extension===null?"DATA? · requires a 1M close, RTH VWAP and 14-bar ATR":"Historical |1M close − RTH VWAP| / 1M ATR14 · diagnostic only";
  if(c)c.textContent=rth?"$"+Number(rth.close).toFixed(4):"DATA? — NO RTH BAR";
  if(ct){const z=rth?parts(rth.timestamp):null;ct.textContent=rth?"Last RTH 1M bar close · "+local(rth.timestamp)+" Arizona"+(z.hour==="15"&&z.minute==="59"?" · final 1M bar before 16:00 ET; official auction print not verified":" · exact session-close bar not established"):"Data not found in sources: no RTH 1M bar returned.";}
  const reasonList=$("reasons"),source=$("decisionSource"),score=$("decisionScore"),notice=$("mcc-static-0086-div");
  if(reasonList){reasonList.replaceChildren(...[
   "Overnight historical 1M close "+(last?"$"+fmt(last.close):"DATA?"),
   "Last RTH VWAP (1M typical-price proxy) "+(dailyVwap===null?"DATA?":"$"+fmt(dailyVwap)),
   "1M ATR14 (simple average True Range) "+(atr14===null?"DATA?":"$"+fmt(atr14)),
   "ATR extension "+(extension===null?"DATA?":extension.toFixed(2)+" ATR"),
   "Intraday 5M relative volume NOT USED in Boring Overnight mode."
  ].map(text=>Object.assign(document.createElement("li"),{textContent:text})));}
  if(source)source.textContent="Overnight diagnostic calculations · "+(d.provider||"UNKNOWN")+"/"+(d.feed||"UNKNOWN")+" · RTH VWAP session "+(rthDate||"UNKNOWN")+" · latest 1M bar "+(last?local(last.timestamp)+" Arizona":"UNKNOWN")+" · no intraday permission or execution evaluation.";
  if(score){score.textContent="OVERNIGHT DIAGNOSTICS · NOT A SIGNAL";score.className="redzone-score score-unknown";}
  if(notice)notice.textContent="These 1M close / RTH VWAP / ATR14 / extension values are descriptive historical diagnostics only. Relative volume is not evaluated in Boring Overnight mode. None establishes Boring Overnight qualification, 5M permission, 1M execution readiness, consolidated coverage, or an executable quote.";
  const readReference=async url=>{
   const referenceController=new AbortController(),referenceTimeout=window.setTimeout(()=>referenceController.abort(),5000);
   try{const response=await fetch(url,{cache:"no-store",headers:{Accept:"application/json"},signal:referenceController.signal});const body=await response.json();if(!response.ok)throw Error(body.detail||body.error||("HTTP "+response.status));return body;}
   finally{window.clearTimeout(referenceTimeout);}
  };
  const [tradeResult,yahooResult]=await Promise.allSettled([
   readReference("/api/market-data/latest-trade?"+new URLSearchParams({symbol})),
   readReference("/api/market-data/yahoo-extended-hours?"+new URLSearchParams({symbol}))
  ]);
  if(!isCurrent())return;
  const latestTrade=tradeResult.status==="fulfilled"?tradeResult.value.trade||null:null;
  const latestTradeError=tradeResult.status==="rejected"?tradeResult.reason?.message||"latest trade unavailable":null;
  const yahooQuote=yahooResult.status==="fulfilled"?yahooResult.value:null;
  const yahooError=yahooResult.status==="rejected"?yahooResult.reason?.message||"Yahoo reference unavailable":null;
  const barTimestamp=last?new Date(last.timestamp).getTime():0,tradeTimestamp=latestTrade?new Date(latestTrade.timestampUtc).getTime():0,yahooTimestamp=yahooQuote?.postMarketTimeUtc?new Date(yahooQuote.postMarketTimeUtc).getTime():0;
  const useTrade=latestTrade&&Number.isFinite(tradeTimestamp)&&tradeTimestamp>=barTimestamp;
  const useYahoo=yahooQuote?.postMarketPrice!=null&&Number.isFinite(yahooTimestamp)&&yahooTimestamp>=Math.max(barTimestamp,useTrade?tradeTimestamp:0);
  const shownPrice=useYahoo?Number(yahooQuote.postMarketPrice):useTrade?Number(latestTrade.price):last?Number(last.close):null;
  const shownTimestamp=useYahoo?yahooQuote.postMarketTimeUtc:useTrade?latestTrade.timestampUtc:last?.timestamp;
  const shownAgeMinutes=shownTimestamp?Math.max(0,(Date.now()-new Date(shownTimestamp).getTime())/60000):null;
  const shownParts=shownTimestamp?parts(shownTimestamp):null,shownMinute=shownParts?Number(shownParts.hour)*60+Number(shownParts.minute):-1;
  const shownSession=shownMinute>=960&&shownMinute<1200?"AFTER-HOURS":shownMinute>=240&&shownMinute<570?"PREMARKET":shownMinute>=570&&shownMinute<960?"REGULAR SESSION":"EXTENDED SESSION";
  if(p)p.textContent=shownPrice!==null&&Number.isFinite(shownPrice)?"$"+shownPrice.toFixed(4):"DATA? — NO TRADE OR BAR";
  if(pl)pl.textContent=useYahoo?(shownAgeMinutes>5?"LAST AFTER-HOURS PRICE · STALE":"AFTER-HOURS PRICE"):useTrade?(shownAgeMinutes>5?"LAST IEX TRADE · STALE":shownSession==="AFTER-HOURS"?"AFTER-HOURS PRICE":shownSession==="PREMARKET"?"PREMARKET PRICE":"LATEST PROVIDER TRADE"):"LAST RETURNED 1M BAR";
  if(pt)pt.textContent=useYahoo?"Yahoo Finance after-hours reference · "+local(yahooQuote.postMarketTimeUtc)+" Arizona · "+(shownAgeMinutes<=5?"recent reference":"STALE "+shownAgeMinutes.toFixed(0)+" minutes")+" · not NBBO / not executable":useTrade?"Alpaca latest "+shownSession.toLowerCase()+" trade · "+local(latestTrade.timestampUtc)+" Arizona · "+String(latestTrade.feed||"UNKNOWN").toUpperCase()+" · "+(shownAgeMinutes<=5?"recent provider trade":"STALE "+shownAgeMinutes.toFixed(0)+" minutes")+" · not NBBO / not guaranteed executable":last?"Last returned 1M bar close · "+local(last.timestamp)+" Arizona · "+(d.provider||"UNKNOWN")+"/"+(d.feed||"UNKNOWN")+" · "+(latestTradeError?"latest trade unavailable: "+latestTradeError:"no newer trade on configured feed")+(yahooError?" · Yahoo reference unavailable: "+yahooError:"")+" · not a live quote":"Data not found in sources: no 1M bars or latest trade returned.";
 }catch(error){
  if(!isCurrent())return;
  const message=controller.signal.aborted?"Overnight historical metric request timed out after "+(OVERNIGHT_METRIC_TIMEOUT_MS/1000)+" seconds. Check the bars API and server diagnostics.":error.message;
  if(c)c.textContent="DATA?";if(p)p.textContent="DATA?";if(ct)ct.textContent="Historical price request failed · "+message;if(pt)pt.textContent="Historical price request failed · source timestamp unavailable";
  void refreshDayChange(symbol,null,null);
  if(price)price.textContent="DATA?";if(oneMinuteTimestamp)oneMinuteTimestamp.textContent="Historical bar unavailable · "+message;
  if(dailyVwapNode)dailyVwapNode.textContent="DATA?";if(atr14Node)atr14Node.textContent="DATA?";if(rvolNode)rvolNode.textContent="NOT USED";if(extensionNode)extensionNode.textContent="DATA?";
  if(priceDetail)priceDetail.textContent=message;if(vwapDetail)vwapDetail.textContent=message;if(atrDetail)atrDetail.textContent=message;if(rvolDetail)rvolDetail.textContent="Intraday same-time 5M RVOL is intentionally not evaluated in Boring Overnight mode.";if(extensionDetail)extensionDetail.textContent=message;
  const source=$("decisionSource");if(source)source.textContent="Overnight historical metrics unavailable · "+message;
  const reasonList=$("reasons");if(reasonList)reasonList.replaceChildren(Object.assign(document.createElement("li"),{textContent:message}));
 }finally{
  window.clearTimeout(timeoutId);
  if(overnightPriceSummaryController===controller)overnightPriceSummaryController=null;
 }
}
async function refreshFocusedPriceChart(){
 const host=$("focusPriceChart");if(!host)return;
 const symbol=($("symbol")?.value||"").trim().toUpperCase();
 void refreshInstrumentTitle(symbol);
 if($("mode")?.value==="overnight"){
  void refreshOvernightPriceSummary(symbol);
  host.replaceChildren();
  const badge=$("mainChartSymbol");if(badge)badge.textContent=symbol||"NO SYMBOL";
  const title=document.createElement("div");title.className="chart-title";title.textContent=symbolDisplayName(symbol)+" · 5-minute extended-hours research chart";host.append(title);
  try{
   const to=new Date(),from=new Date(to.getTime()-5*86400000);
   const params=new URLSearchParams({symbol,timeframe:"5m",from:from.toISOString(),to:to.toISOString(),providerName:"Alpaca"});
   const response=await fetch("/api/market-data/bars?"+params.toString(),{cache:"no-store",headers:{Accept:"application/json"}});
   const data=await response.json();if(!response.ok)throw new Error(data.detail||data.error||("HTTP "+response.status));
   const bars=(Array.isArray(data.bars)?data.bars:[]).filter(b=>Number.isFinite(Number(b.close))&&Number.isFinite(new Date(b.timestamp).getTime())).sort((a,b)=>new Date(a.timestamp)-new Date(b.timestamp));
   drawPriceLine(host,bars,symbol);
   const chartTitle=document.createElement("div");chartTitle.className="chart-title";chartTitle.textContent=symbolDisplayName(symbol)+" · 5-minute extended-hours research chart";host.prepend(chartTitle);
   const last=bars.length?bars[bars.length-1]:null;
   const detail=document.createElement("p");detail.className="chart-meta";
   detail.textContent="Source "+(data.provider||"UNKNOWN")+"/"+(data.feed||"UNKNOWN")+" · "+bars.length+" returned 5M bars · latest source bar "+(last?new Date(last.timestamp).toLocaleString("en-US",{timeZone:"America/Phoenix"})+" Arizona":"NOT AVAILABLE")+" · intraday permission NOT EVALUATED · no stale-permission status applies in Overnight mode.";
   host.append(detail);
  }catch(error){const p=document.createElement("p");p.className="chart-unavailable";p.textContent="Overnight historical chart unavailable · "+error.message;host.append(p);}
  return;
 }
 void ensureMinuteBarSubscription(symbol);host.replaceChildren();
 const symbolBadge=$("mainChartSymbol");if(symbolBadge)symbolBadge.textContent=symbol||"NO SYMBOL";
 const title=document.createElement("div");title.className="chart-title";title.textContent=symbolDisplayName(symbol)+" · 1-minute OHLCV close · auto-refresh 15s";host.append(title);
 try{
  const data=await fetchLiveAssessment(symbol);
  drawPriceLine(host,data.oneMinute?.chartBars||[],symbol);
  const decision=data.decision||{};
  const detail=document.createElement("p");detail.className="chart-meta";
  detail.textContent="Source "+(data.provider||"UNKNOWN")+"/"+(data.feed||"feed unknown")+
   " · 1M "+sourceFreshness(data.oneMinute?.freshness,data.oneMinute?.ageSeconds)+
   " · 5M "+sourceFreshness(data.fiveMinute?.freshness,data.fiveMinute?.ageSeconds)+
   " · 1M transport "+(data.oneMinute?.sourceTransport||"UNKNOWN")+" · 5M transport REST"+
   " · 5M permission "+(decision.fiveMinutePermission===true?"YES":decision.fiveMinutePermission===false?"NO":"UNKNOWN")+
   " · 1M execution "+(decision.oneMinuteExecution||data.evaluationStatus||"UNKNOWN")+
   " · evaluated "+(data.evaluatedAtUtc||"UNKNOWN");
  host.append(detail);
  if(data.evaluationReason&& !data.decision){const reason=document.createElement("p");reason.className="chart-meta";reason.textContent=data.evaluationReason;host.append(reason);}
 }catch(e){const p=document.createElement("p");p.className="chart-unavailable";p.textContent="Live assessment unavailable · "+e.message;host.append(p);}
}

function localDateTimeValue(date){
 const pad=value=>String(value).padStart(2,"0");
 return date.getFullYear()+"-"+pad(date.getMonth()+1)+"-"+pad(date.getDate())+"T"+pad(date.getHours())+":"+pad(date.getMinutes());
}
if($("apiScanFrom")&&$("apiScanTo")){
 const end=new Date(),start=new Date(end.getTime()-6*60*60*1000);
 $("apiScanFrom").value=localDateTimeValue(start);$("apiScanTo").value=localDateTimeValue(end);
}
$("apiScannerForm")?.addEventListener("submit",async event=>{
 event.preventDefault();
 const button=$("apiScanRun"),source=$("scannerSource");
 const symbols=$("apiScanSymbols").value.trim().split(/[\s,;]+/).filter(Boolean);
 if(!symbols.length||symbols.length>50){source.textContent="Enter between 1 and 50 symbols.";return;}
 const from=new Date($("apiScanFrom").value),to=new Date($("apiScanTo").value);
 if(!Number.isFinite(from.getTime())||!Number.isFinite(to.getTime())||from>=to){source.textContent="Invalid scan window; From must precede To.";return;}
 button.disabled=true;source.textContent="Requesting historical bars from MCC API…";
 try{
  const params=new URLSearchParams({symbols:symbols.join(","),timeframe:$("apiScanTimeframe").value,from:from.toISOString(),to:to.toISOString(),providerName:"Alpaca"});
  const response=await fetch("/api/scanner/universe?"+params.toString(),{cache:"no-store",headers:{Accept:"application/json"}});
  const data=await response.json();
  if(!response.ok)throw new Error(data.error||("HTTP "+response.status));
  scannerData.api=(data.results||[]).map(item=>({
   symbol:item.symbol,
   score:item.changePercent==null?"—":(item.changePercent>=0?"+":"")+item.changePercent.toFixed(2)+"%",
   status:item.status,
   extension:item.observedRangePercent==null?"DATA?":item.observedRangePercent.toFixed(2)+"% range",
   freshness:item.latestBarAgeMinutes==null?"UNKNOWN":item.latestBarAgeMinutes+" min old",
   reason:item.barCount+" bars · volume "+(item.summedVolume??"DATA?")+" · "+item.interpretation
  }));
  let option=document.querySelector('#scannerGroup option[value="api"]');
  if(!option){option=document.createElement("option");option.value="api";option.textContent="API historical scan";$("scannerGroup").append(option);}
  $("scannerGroup").value="api";
  source.textContent="API scan · "+data.scannedSymbolCount+" supplied symbols · "+data.provider+" · "+data.timeframe+" · "+new Date(data.generatedAtUtc).toLocaleTimeString();
  renderScanner();renderMorningReport();
 }catch(error){source.textContent="API scan failed: "+error.message+" · confirm this dashboard is served by MCC API.";}
 finally{button.disabled=false;}
});

function renderScanner(){
 const rows=$("scannerRows"),group=$("scannerGroup").value;
 rows.replaceChildren(...(scannerData[group]||[]).map(candidate=>{
  const tr=document.createElement("tr");
  const statusClass=candidate.status==="BLOCKED"?"status-blocked":candidate.status==="WATCH"?"status-watch":"status-ready";
  const cell=value=>{const td=document.createElement("td");td.textContent=value??"DATA?";return td;};
  tr.append(cell(candidate.symbol),cell(candidate.scoreLabel??candidate.score),cell(candidate.status),cell(candidate.extension||"DATA?"),cell(candidate.freshness||"UNKNOWN"),cell(candidate.reason),document.createElement("td"));
  const button=document.createElement("button");button.className="row-action";button.textContent="Watch";button.type="button";button.addEventListener("click",()=>addWatch(candidate.symbol));tr.lastElementChild.append(button);return tr;
 }));
}

/// MODULE: Boring Overnight qualification
/// PURPOSE: Evaluate imported historical gates and display source-backed Daily/catalyst evidence for a bounded top-four review set.
/// IMPORTANT: Provisional catalyst triage never clears a candidate; no READY state is possible from this panel.
const overnightLiveEvidence = new Map();
const overnightShortlistStorageKey="mcc.overnightShortlists.v1";
let overnightShortlistMode="mcc",overnightManualSymbols=[];
try{const saved=JSON.parse(localStorage.getItem(overnightShortlistStorageKey)||"null");if(saved&&Array.isArray(saved.manualSymbols))overnightManualSymbols=[...new Set(saved.manualSymbols.map(x=>String(x).trim().toUpperCase()).filter(Boolean))].slice(0,4);if(saved?.mode==="manual")overnightShortlistMode="manual";}catch{}
function saveOvernightShortlists(){try{localStorage.setItem(overnightShortlistStorageKey,JSON.stringify({mode:overnightShortlistMode,manualSymbols:overnightManualSymbols}));}catch{}}
function renderOvernightShortlistPicker(rows){
 const picker=$("overnightManualTopFourPicker"),summary=$("overnightShortlistSummary");if(!picker)return;
 const symbols=[...new Set(rows.map(x=>String(x.symbol||"").trim().toUpperCase()).filter(Boolean))];overnightManualSymbols=overnightManualSymbols.filter(x=>symbols.includes(x)).slice(0,4);picker.replaceChildren();
 const scoreOf=item=>{const raw=String(item.score??"").replace(/,/g,"").match(/-?\d+(?:\.\d+)?/);return raw?Number(raw[0]):-Infinity;};
 const sortedRows=rows.slice().sort((a,b)=>scoreOf(b)-scoreOf(a)||String(a.symbol).localeCompare(String(b.symbol)));
 const uniqueRows=[];const seenSymbols=new Set();
 for(const item of sortedRows){const symbol=String(item.symbol||"").trim().toUpperCase();if(!symbol||seenSymbols.has(symbol))continue;seenSymbols.add(symbol);uniqueRows.push(item);}
 const ranked=getBoringOvernightCandidateRows(4).map(x=>String(x.symbol||"").toUpperCase());
 const paint=(id,items,empty)=>{const host=$(id);if(!host)return;host.replaceChildren();(items.length?items:[]).forEach((symbol,index)=>{const tag=document.createElement("span");tag.className="overnight-shortlist-symbol";tag.textContent=(index+1)+". "+symbol;host.append(tag);});if(!items.length){const note=document.createElement("span");note.className="muted small";note.textContent=empty;host.append(note);}};
 paint("overnightMccTopFourDisplay",ranked,"No imported rows");paint("overnightMyTopFourDisplay",overnightManualSymbols,"none selected");
 symbols.forEach(symbol=>{const label=document.createElement("label");label.className="overnight-shortlist-option";const input=document.createElement("input");input.type="checkbox";input.value=symbol;input.checked=overnightManualSymbols.includes(symbol);input.disabled=!input.checked&&overnightManualSymbols.length>=4;input.addEventListener("change",()=>{if(input.checked){if(overnightManualSymbols.length>=4){input.checked=false;return;}overnightManualSymbols.push(symbol);}else overnightManualSymbols=overnightManualSymbols.filter(x=>x!==symbol);saveOvernightShortlists();renderOvernightShortlistPicker(rows);updateOvernightShortlistMode();renderCatalystHumanReviewQueue();});const name=document.createElement("span");name.textContent=symbol;label.append(input,name);picker.append(label);});
 if(summary)summary.textContent=overnightManualSymbols.length+"/4"+(overnightManualSymbols.length===4?" ✓":"");
 const manual=$("overnightShortlistManual");if(manual)manual.disabled=overnightManualSymbols.length!==4;
 renderCatalystBlockedNote();
}
function updateOvernightShortlistMode(){
 const mcc=$("overnightShortlistMcc"),manual=$("overnightShortlistManual"),button=$("overnightQualRefreshMarket"),active=$("overnightShortlistActive");
 if(mcc){mcc.setAttribute("aria-pressed",String(overnightShortlistMode==="mcc"));mcc.classList.toggle("active",overnightShortlistMode==="mcc");}
 if(manual){manual.setAttribute("aria-pressed",String(overnightShortlistMode==="manual"));manual.classList.toggle("active",overnightShortlistMode==="manual");manual.disabled=overnightManualSymbols.length!==4;}
 if(button){button.textContent="Fetch Daily + catalyst";button.title=overnightShortlistMode==="mcc"?"Fetch Daily + catalyst for Boring Top 4":"Fetch Daily + catalyst for My Top 4";}
 if(active)active.textContent=overnightShortlistMode==="mcc"?"Active group: Boring Top 4 · median-first historical profile":"Active group: My Top 4 · "+(overnightManualSymbols.length===4?overnightManualSymbols.join(", "):"select four symbols");
}
$("overnightShortlistMcc")?.addEventListener("click",()=>{overnightShortlistMode="mcc";saveOvernightShortlists();updateOvernightShortlistMode();syncReadySymbolsFromTopFour();renderMorningReport();});
$("overnightShortlistManual")?.addEventListener("click",()=>{if(overnightManualSymbols.length!==4)return;overnightShortlistMode="manual";saveOvernightShortlists();updateOvernightShortlistMode();syncReadySymbolsFromTopFour();renderMorningReport();});
async function fetchOvernightTopFourEvidence(){
 const rows=Array.isArray(scannerData.imported)?scannerData.imported:[];const button=$("overnightQualRefreshMarket"),status=$("overnightQualificationStatus");
 if(!rows.length){if(status)status.textContent="Import the Overnight Scanner CSV first.";return;}
 const scoreOf=item=>{const raw=String(item.score??"").replace(/,/g,"").match(/-?\d+(?:\.\d+)?/);return raw?Number(raw[0]):-Infinity;};
 const sortedRows=rows.slice().sort((a,b)=>scoreOf(b)-scoreOf(a)||String(a.symbol).localeCompare(String(b.symbol)));
 const uniqueRows=[];const seenSymbols=new Set();
 for(const item of sortedRows){const symbol=String(item.symbol||"").trim().toUpperCase();if(!symbol||seenSymbols.has(symbol))continue;seenSymbols.add(symbol);uniqueRows.push(item);}
 const ranked=uniqueRows;
 const selected=overnightShortlistMode==="manual"?overnightManualSymbols.map(symbol=>uniqueRows.find(item=>String(item.symbol||"").trim().toUpperCase()===symbol)).filter(Boolean):getBoringOvernightCandidateRows(4);
 if(selected.length!==4){const warn=document.createElement("span");warn.className="import-warning";if(status)status.replaceChildren(warn);warn.textContent=overnightShortlistMode==="manual"?"Select exactly four symbols in My Top 4 before fetching.":(scannerData.importedHasOvernightColumns===false?"⚠ Nothing fetched: Boring Top 4 is empty because the imported CSV has no Overnight columns (ON Win %, AVG ON %, and the rest). Re-export with those columns, or open the picker, choose four symbols, click My Top 4, then Fetch again.":"⚠ Nothing fetched: MCC could not identify four distinct imported candidates. Use My Top 4 instead.");return;}
 if(button)button.disabled=true;if(status)status.textContent="Fetching Daily and catalyst evidence for "+(overnightShortlistMode==="manual"?"My Top 4":"MCC Top 4")+": "+selected.map(x=>x.symbol).join(", ")+"…";
 const results=await Promise.all(selected.map(async item=>{
  const symbol=String(item.symbol||"").trim().toUpperCase();
  const get=async path=>{const response=await fetch(path,{cache:"no-store",headers:{Accept:"application/json"}});if(!response.ok){let detail="HTTP "+response.status;try{const body=await response.json();detail=body.detail||body.title||body.error||detail;}catch{}throw new Error(detail);}return response.json();};
  const [daily,catalyst]=await Promise.allSettled([
   get("/api/market-data/daily?symbol="+encodeURIComponent(symbol)),
   get("/api/market-data/catalyst-assessment?symbol="+encodeURIComponent(symbol))
  ]);
  const evidence={
   daily:daily.status==="fulfilled"?daily.value:null,
   dailyError:daily.status==="rejected"?daily.reason.message:null,
   catalyst:catalyst.status==="fulfilled"?catalyst.value:null,
   catalystError:catalyst.status==="rejected"?catalyst.reason.message:null,
   retrievedAtUtc:new Date().toISOString()
  };
  overnightLiveEvidence.set(symbol,evidence);
  return {symbol,evidence};
 }));
 if(button)button.disabled=false;
 renderOvernightQualification();
 renderOvernightTopFourEvidence(results);
 const failed=results.filter(x=>x.evidence.dailyError||x.evidence.catalystError);
 renderCatalystHumanReviewQueue();
 if(status)status.textContent="Live evidence fetched for "+results.length+" distinct candidates ("+results.map(x=>x.symbol).join(", ")+"): "+(results.length-failed.length)+" complete, "+failed.length+" with provider/API errors. The human-review queue lists only articles actually returned; a symbol with no returned articles remains UNKNOWN, not CLEAR. Other imported rows remain DATA?. No candidate can become READY because catalyst clearance and 5M/1M evidence are not validated.";
}


function getOvernightTopSymbols(limit=20){
 return getBoringOvernightCandidateRows(limit).map(item=>String(item.symbol||"").trim().toUpperCase()).filter(Boolean);
}
function populateDailyAuditFromOvernightTop20(){
 const scannerInput=$("apiScanSymbols"),topSymbols=getOvernightTopSymbols(20);
 if(scannerInput&&topSymbols.length)scannerInput.value=topSymbols.join(",");

 const input=$("dailyAuditSymbols"),status=$("dailyAuditStatus");
 const symbols=getOvernightTopSymbols(20);
 if(!input||!symbols.length)return;
 input.value=symbols.join(",");
 if(status)status.textContent="Populated with "+symbols.length+" unique Boring Overnight shortlist symbols, median-first. Click Validate Daily data to request their 20-session evidence; this step only fills the input.";
}

async function fetchDailyDataAudit(){
 const input=$("dailyAuditSymbols"),button=$("dailyAuditRefresh"),status=$("dailyAuditStatus"),body=$("dailyAuditRows");
 if(!input||!body)return;
 const symbols=[...new Set(input.value.split(",").map(x=>x.trim().toUpperCase()).filter(x=>/^[A-Z0-9.-]{1,8}$/.test(x)))];
 if(!symbols.length){if(status)status.textContent="Enter at least one valid ticker.";return;}
 if(symbols.length>20){if(status)status.textContent="Daily data audit accepts at most 20 symbols per run.";return;}
 if(button)button.disabled=true;
 if(status)status.textContent="Requesting Daily bars and recalculating 20-session metrics for "+symbols.join(", ")+"…";
 const results=new Array(symbols.length);let nextIndex=0;
 const worker=async()=>{while(true){const index=nextIndex++;if(index>=symbols.length)return;const symbol=symbols[index];
  try{
   const response=await fetch("/api/market-data/daily?symbol="+encodeURIComponent(symbol),{cache:"no-store",headers:{Accept:"application/json"}});
   const payload=await response.json();
   if(!response.ok)throw new Error(payload.detail||payload.title||payload.error||("HTTP "+response.status));
   results[index]={symbol,payload,error:null};
  }catch(error){results[index]={symbol,payload:null,error:error.message};}
 }};
 await Promise.all(Array.from({length:Math.min(4,symbols.length)},worker));
 if(button)button.disabled=false;
 const cell=value=>{const td=document.createElement("td");td.textContent=value===null||value===undefined||value===""?"DATA?":String(value);return td;};
 const fmt=(value,digits=4)=>value===null||value===undefined||!Number.isFinite(Number(value))?"DATA?":Number(value).toLocaleString(undefined,{maximumFractionDigits:digits});
 body.replaceChildren(...results.map(result=>{
  const tr=document.createElement("tr");
  if(result.error){
   tr.append(cell(result.symbol),cell("ERROR · "+result.error),cell(null),cell(null),cell("DATA? / 20"),cell(null),cell(null),cell(null),cell(null),cell("UNKNOWN"),cell("DATA?"),cell(null));
   tr.className="qualification-pending";return tr;
  }
  const d=result.payload||{},complete=d.validSessionCount===20&&Array.isArray(d.missingSessionDates)&&d.missingSessionDates.length===0;
  const sipStatus=typeof d.sipRequestStatus==="string"?d.sipRequestStatus:"";
  const feedLabel=(d.provider||"UNKNOWN")+" / "+(d.feed||"UNKNOWN")+(sipStatus==="SIP_DELAYED_HISTORICAL_OK"?" · delayed historical SIP":sipStatus?" · SIP refused, fell back":"");
  const latest=(d.latestExpectedSessionDate||"EXPECTED UNKNOWN")+" · actual "+(d.latestCompletedSessionTimestampUtc||"MISSING");
  const sessionLabel=(d.validSessionCount??0)+"/20";
  const missing=Array.isArray(d.missingSessionDates)&&d.missingSessionDates.length?d.missingSessionDates.join(", "):complete?"NONE":"UNKNOWN";
  const fresh=d.dataFresh===true?"FRESH":d.dataFresh===false?"STALE / LATEST MISSING":"UNKNOWN";
  const qualified=d.qualificationUsable===true?"QUALIFICATION USABLE":"DATA? · "+(d.feedCoverage||d.completeness||"INCOMPLETE");
  const missingCell=cell(missing);missingCell.className=missing==="NONE"?"audit-status-good":missing==="UNKNOWN"?"audit-status-unknown":"audit-status-warning";
  tr.append(cell(result.symbol),cell(feedLabel),cell(d.adjustment),cell(latest),cell(d.retrievedAtUtc),cell(sessionLabel),cell(fmt(d.observedClose)),cell(fmt(d.observedSma20)),cell(fmt(d.observedAverageDailyVolume20,0)),cell(fresh),cell(qualified),missingCell);
  tr.className=d.qualificationUsable===true?"qualification-pending":"qualification-blocked";
  return tr;
 }));
 const errors=results.filter(x=>x.error).length;
 const passes=results.filter(x=>x.payload?.qualificationUsable===true).length;
 if(status)status.textContent="Daily API checked "+results.length+" symbol(s): "+passes+" qualification-usable, "+(results.length-passes-errors)+" returned but DATA? / diagnostic-only, "+errors+" API errors. Values shown as observed source metrics; no independent-source parity is implied.";
}
$("dailyAuditRefresh")?.addEventListener("click",()=>void fetchDailyDataAudit());

$("tosDailyReferenceImport")?.addEventListener("click",async()=>{
 const status=$("tosDailyReferenceStatus"),file=$("tosDailyReferenceFile")?.files?.[0];
 const symbol=String($("tosDailyReferenceSymbol")?.value||"").trim().toUpperCase();
 const rowsHost=$("tosDailyReferenceRows"),button=$("tosDailyReferenceImport");
 if(!/^[A-Z0-9.-]{1,8}$/.test(symbol)){status.textContent="Enter one valid symbol.";return;}
 if(!file){status.textContent="Choose a Thinkorswim daily OHLC CSV first.";return;}
 button.disabled=true;status.textContent="Reading TOS daily OHLC reference…";
 try{
  const raw=String(await file.text()).replace(/^\uFEFF/,""),lines=raw.split(/\r?\n/).filter(x=>x.trim());
  if(lines[0]&&/^sep=./i.test(lines[0]))lines.shift();
  if(!lines.length)throw new Error("CSV is empty.");
  const delimiter=detectCsvDelimiter(lines[0]),headers=parseCsvLine(lines[0],delimiter).map(normalizeCsvHeader);
  const find=(...names)=>names.map(n=>headers.indexOf(n)).find(i=>i>=0);
  const ix={date:find("date","sessiondate","tradingdate"),open:find("open"),high:find("high"),low:find("low"),close:find("close")};
  if(Object.values(ix).some(v=>v===undefined))throw new Error("CSV requires Date, Open, High, Low, Close headers.");
  const bars=lines.slice(1).map((line,index)=>{
   const v=parseCsvLine(line,delimiter),dateText=String(v[ix.date]||"").trim();
   let dateMatch=dateText.match(/^(\d{4})-(\d{1,2})-(\d{1,2})/);
   let sessionDate;
   if(dateMatch)sessionDate=dateMatch[1]+"-"+dateMatch[2].padStart(2,"0")+"-"+dateMatch[3].padStart(2,"0");
   else {const us=dateText.match(/^(\d{1,2})\/(\d{1,2})\/(\d{4})$/);if(us)sessionDate=us[3]+"-"+us[1].padStart(2,"0")+"-"+us[2].padStart(2,"0");}
   const number=i=>Number(String(v[i]??"").replace(/[$,%\s,]/g,""));
   if(!sessionDate||[ix.open,ix.high,ix.low,ix.close].some(i=>!Number.isFinite(number(i))))return null;
   return {sessionDate,open:number(ix.open),high:number(ix.high),low:number(ix.low),close:number(ix.close)};
  }).filter(Boolean).sort((a,b)=>a.sessionDate.localeCompare(b.sessionDate));
  if(bars.length<21)throw new Error("Only "+bars.length+" valid daily bars parsed; 21 are required to calculate 20 daily gaps.");
  const request={symbol,source:"Thinkorswim daily OHLC CSV",aggregation:"DAY",extendedHours:$("tosDailyExtendedHours").checked,
   corporateActionAdjusted:$("tosDailyAdjusted").checked,chartTimeZone:$("tosDailyTimezone").value.trim(),bars};
  const response=await fetch("/api/overnight-scanner/thinkorswim-daily-bars",{method:"POST",headers:{"Content-Type":"application/json","Accept":"application/json"},body:JSON.stringify(request)});
  const payload=await response.json();if(!response.ok)throw new Error(payload.error||payload.detail||("HTTP "+response.status));
  const calc=payload.calculation||{},sourceRow=(scannerData.imported||[]).find(x=>String(x.symbol).toUpperCase()===symbol),m=sourceRow?.overnightMetrics||{};
  const values=[
   ["ON WIN %",m.onWin,calc.onWinPct,2],["AVG ON %",m.avgOn,calc.avgOnPct,2],["Median ON %",m.medianOn,calc.medianOnPct,2],
   ["5D ON %",m.fiveDayOn,calc.fiveDayOnPct,2],["ON Momentum",m.onMomentum,calc.onMomentum,2],
   ["Current ON %",m.currentOn,calc.currentOnPct,2],["Above 20 SMA",m.above20Sma,calc.above20Sma,0],["Overnight Score",sourceRow?.score,calc.overnightScore,2]
  ];
  rowsHost.replaceChildren(...values.map(([label,tos,mcc,digits])=>{
   const tr=document.createElement("tr"),a=Number(String(tos??"").replace(/[% ,]/g,"")),b=Number(mcc);
   const valid=tos!==null&&tos!==undefined&&String(tos).trim()!==""&&Number.isFinite(a)&&Number.isFinite(b);
   const match=valid&&a.toFixed(digits)===b.toFixed(digits);
   for(const value of [label,valid?a.toFixed(digits):"DATA?",Number.isFinite(b)?b.toFixed(digits):"DATA?",valid?(match?"MATCH":"MISMATCH"):"NO SCANNER VALUE"]){const td=document.createElement("td");td.textContent=value;tr.append(td);}
   tr.className=valid?(match?"qualification-pending":"qualification-blocked"):"qualification-pending";return tr;
  }));
  const matches=values.filter(([_,tos,mcc,d])=>tos!==null&&tos!==undefined&&String(tos).trim()!==""&&Number.isFinite(Number(String(tos).replace(/[% ,]/g,"")))&&Number.isFinite(Number(mcc))&&Number(String(tos).replace(/[% ,]/g,"")).toFixed(d)===Number(mcc).toFixed(d)).length;
  status.textContent=payload.status+" · "+symbol+" · "+bars.length+" TOS daily bars · "+matches+"/8 displayed fields match to scanner display precision · "+calc.calculationVersion+" · import "+payload.importId+". This verifies arithmetic against the supplied TOS bars, not the aggregation's extended-hours semantics or independent source entitlement.";
 }catch(error){status.textContent="TOS reference import/parity failed: "+error.message;}
 finally{button.disabled=false;}
});

$("dailyAuditTop20")?.addEventListener("click",populateDailyAuditFromOvernightTop20);

function renderOvernightTopFourEvidence(results){
 const body=$("overnightTopFourEvidenceRows");if(!body)return;
 const cell=value=>{const td=document.createElement("td");td.textContent=value===null||value===undefined||value===""?"UNKNOWN":String(value);return td;};
 body.replaceChildren(...results.map(({symbol,evidence})=>{
  const d=evidence.daily,c=evidence.catalyst,articles=Array.isArray(c?.articles)?c.articles:[],tr=document.createElement("tr");
  const dailyResult=evidence.dailyError?"ERROR":d?.qualificationUsable===true?"QUALIFICATION USABLE":d?.completeness||"DATA?";
  const dailyCoverage=d?[d.feedCoverage||"UNKNOWN",(d.validSessionCount??0)+"/20 sessions",d.dataFresh===true?"FRESH":"NOT FRESH"].join(" · "):"UNKNOWN";
  const catalystResult=evidence.catalystError?"ERROR":c?.status||"UNKNOWN";
  const coverage=c?(c.coverageComplete===true?"COMPLETE":"INCOMPLETE / UNKNOWN"):"UNKNOWN";
  // An absent error is "none", not UNKNOWN (UNKNOWN stays for genuinely missing values). 2026-11-16.
  const errorCell=(error,succeeded)=>cell(error?error:succeeded?"none":null);
  tr.append(cell(symbol),cell(dailyResult),cell(dailyCoverage),errorCell(evidence.dailyError,!!d),cell(catalystResult),cell(articles.length),cell(coverage),errorCell(evidence.catalystError,!!c));
  tr.className=evidence.dailyError||evidence.catalystError?"qualification-blocked":"qualification-pending";return tr;
 }));
}
function renderCatalystHumanReviewQueue(){
 const host=$("catalystReviewQueue"),count=$("catalystReviewQueueCount");if(!host)return;
 const rows=[];
 overnightLiveEvidence.forEach((evidence,symbol)=>{
  (Array.isArray(evidence.catalyst?.articles)?evidence.catalyst.articles:[]).forEach(item=>{const article=item.article||item;rows.push({symbol,item,article,evidence});});
 });
 if(count)count.textContent=rows.length+" articles";
 if(!rows.length){host.replaceChildren(Object.assign(document.createElement("p"),{className:"muted small",textContent:"No articles returned for the currently fetched candidate groups. No news is UNKNOWN, not CLEAR."}));return;}
 host.replaceChildren(...rows.map(({symbol,item,article,evidence})=>{
  const card=document.createElement("article");card.className="catalyst-review-card";
  const title=document.createElement("strong");title.textContent=symbol+" · "+(article.headline||"Untitled article");
  const meta=document.createElement("p");meta.className="muted small";meta.textContent=[item.severity||"UNCLASSIFIED",(article.publishedAtUtc||"Publication time unavailable"),(item.categories||[]).join(", ")].filter(Boolean).join(" · ");
  const summary=document.createElement("p");summary.className="small";summary.textContent=article.summary||item.reason||"No article summary supplied.";
  const link=document.createElement("a");link.href=article.url||"#";link.target="_blank";link.rel="noopener noreferrer";link.textContent="Open source article";
  const controls=document.createElement("div");controls.className="catalyst-review-controls";
  const label=document.createElement("select");label.setAttribute("aria-label","Human catalyst label for "+symbol);
  ["MATERIAL_RISK","MATERIAL_EVENT","NON_MATERIAL","IRRELEVANT","DUPLICATE","UNCERTAIN"].forEach(value=>{const option=document.createElement("option");option.value=value;option.textContent=value;label.append(option);});
  const notes=document.createElement("textarea");notes.maxLength=2000;notes.placeholder="At least 40 characters: cite specific facts from the article and explain why they fit this label. Do not rely on a recommendation.";notes.setAttribute("aria-label","Review notes for "+symbol);
  const save=document.createElement("button");save.type="button";save.className="quiet-button";save.textContent="Save human review";
  const status=document.createElement("span");status.className="muted small";
  save.addEventListener("click",async()=>{
   if(!article.url||!/^https?:\/\//i.test(article.url)){status.textContent="Cannot save: source article URL is missing or invalid.";return;}
   if(notes.value.trim().length<40||/because you said|because chatgpt said|because the assistant said|you told me|your recommendation|assistant recommendation|after reviewing it|certainly fits|i can confirm this|definitely more than|this is more than|it certainly fits/i.test(notes.value)){status.textContent="Add at least 40 characters of article-specific facts and explain why they support the label. Generic confirmation and assistant recommendations are not evidence.";return;}
   save.disabled=true;status.textContent="Saving append-only review…";
   try{
    const response=await fetch("/api/market-data/catalyst-reviews",{method:"POST",headers:{"Content-Type":"application/json","Accept":"application/json"},body:JSON.stringify({symbol,articleId:article.id||null,headline:article.headline||"Untitled article",url:article.url,publishedAtUtc:article.publishedAtUtc||null,source:"Alpaca News",label:label.value,ruleSetVersion:evidence.catalyst?.ruleSetVersion||"MCC-CATALYST-TRIAGE-1.0",notes:notes.value||null,predictedSeverity:item.severity||"UNCLASSIFIED",predictedCategories:item.categories||[]})});
    const payload=await response.json();if(!response.ok)throw new Error(payload.detail||payload.title||payload.error||("HTTP "+response.status));
    status.textContent="Saved "+label.value+" · "+(payload.reviewId||payload.review?.reviewId||"review recorded")+". This does not clear catalyst status.";
    const overall=$("catalystReviewStatus");
    if(overall){
     overall.textContent="Human review appended for "+symbol+". Refreshing chronological triage validation…";
     try{
      const validationResponse=await fetch("/api/market-data/catalyst-reviews/validation",{cache:"no-store",headers:{Accept:"application/json"}});
      const validation=await validationResponse.json();
      if(!validationResponse.ok)throw new Error(validation.detail||validation.title||"HTTP "+validationResponse.status);
      const holdout=validation.holdout||{};
      const pct=value=>value==null?"n/a":(value*100).toFixed(1)+"%";
      const excluded=validation.exclusionBreakdown||{};
      const exclusionText="Excluded: "+(excluded.missingSavedPrediction||0)+" missing saved prediction, "+(excluded.nonEvaluableLabel||0)+" non-evaluable label, "+(excluded.duplicateSameLabelReview||0)+" duplicate review, "+(excluded.conflictingArticleReview||0)+" conflicting-article review(s).";
      overall.textContent=validation.status==="TIME_ORDERED_HOLDOUT_METRICS_AVAILABLE"
       ?"Human labels: "+validation.includedUniqueReviewCount+" unique · chronological holdout N="+validation.holdoutCount+" · precision "+pct(holdout.precision)+" · recall "+pct(holdout.recall)+". "+exclusionText+" Descriptive only; not catalyst clearance."
       :"Human labels saved: "+validation.includedUniqueReviewCount+" usable unique review(s); holdout validation "+validation.status+". "+exclusionText+" Need both human-positive and human-negative labels in the later time slice. No catalyst clearance.";
     }catch(validationError){overall.textContent="Human review saved; validation metrics unavailable: "+validationError.message+". Automated triage remains unchanged.";}
    }
   }catch(error){status.textContent="Review save failed: "+error.message;save.disabled=false;}
  });
  controls.append(label,notes,save);card.append(title,meta,summary,link,controls,status);return card;
 }));
}

async function renderOvernightQualification(){
 const body=$("overnightQualificationRows");
 if(!body)return;
 const rows=Array.isArray(scannerData.imported)?scannerData.imported:[];
 renderOvernightShortlistPicker(rows);updateOvernightShortlistMode();if(typeof syncReadySymbolsFromTopFour==="function")syncReadySymbolsFromTopFour();
 const setText=(id,value)=>{const node=$(id);if(node)node.textContent=String(value);};
 setText("overnightQualImported",rows.length);
 if(!rows.length){
  body.replaceChildren(Object.assign(document.createElement("tr"),{innerHTML:"<td colspan=\"15\">Import the Overnight Scanner CSV from Scanner Workbench → Candidate discovery.</td>"}));
  setText("overnightQualificationStatus","No imported scanner rows. This panel does not run a new Thinkorswim scan.");
  setText("overnightQualPass","DATA?");setText("overnightQualFail","DATA?");setText("overnightQualUnknown","DATA?");setText("overnightQualExcluded","DATA?");setText("overnightQualReady","0");
  return;
 }
 let exclusionSet=null,exclusionCount="DATA?",exclusionError=null;
 try{
  const response=await fetch("/api/watchlists/exclusions",{cache:"no-store",headers:{Accept:"application/json"}});
  if(!response.ok)throw new Error("HTTP "+response.status);
  const payload=await response.json(),entries=Array.isArray(payload)?payload:(Array.isArray(payload.symbols)?payload.symbols:null);
  if(!entries)throw new Error("Unexpected exclusion response shape");
  const normalize=value=>String(value||"").toUpperCase().replace(/[^A-Z0-9]/g,"");
  exclusionSet=new Set(entries.map(x=>normalize(x.symbol??x.Symbol)).filter(Boolean));
  exclusionCount=entries.length;
 }catch(error){exclusionError=error.message;}
 const metric=value=>{const raw=String(value??"").trim();if(!raw||/^(loading|data\?|—|n\/a)$/i.test(raw))return null;const n=Number(raw.replace("%","").replace(/,/g,"").trim());return Number.isFinite(n)?n:null;};
 const fmt=value=>value===null||value===undefined?"DATA?":Number(value).toLocaleString(undefined,{maximumFractionDigits:3});
 let passed=0,failed=0,unknown=0,excluded=0;
 const evaluated=rows.map(item=>{
  const m=item.overnightMetrics||{};
  const onWin=metric(m.onWin),avgOn=metric(m.avgOn),medianOn=metric(m.medianOn),fiveDay=metric(m.fiveDayOn),onMomentum=metric(m.onMomentum),currentOn=metric(m.currentOn),above20=metric(m.above20Sma),score=metric(item.score);
  const checks=[onWin>=60,avgOn>=0.10,fiveDay>avgOn,currentOn<3,above20===1];
  // All eight source columns are required for a complete imported scanner observation.
  // Do not call a row PASS when Median, Momentum, or Overnight Score is missing.
  const requiredMetrics=[onWin,avgOn,medianOn,fiveDay,onMomentum,currentOn,above20,score];
  // Missing custom-expression output is UNKNOWN, never a failed historical gate.
  const history=requiredMetrics.some(value=>value===null)?"DATA?":checks.every(Boolean)?"PASS":"FAIL";
  if(history==="PASS")passed++;else if(history==="FAIL")failed++;else unknown++;
  const normalized=String(item.symbol||"").toUpperCase().replace(/[^A-Z0-9]/g,"");
  const isExcluded=exclusionSet?exclusionSet.has(normalized):null;
  if(isExcluded)excluded++;
  const live=overnightLiveEvidence.get(String(item.symbol||"").toUpperCase())||{};
  const daily=live.daily||null,catalyst=live.catalyst||null;
  const dailyUsable=daily?.qualificationUsable===true;
  const price=dailyUsable&&daily.price!==null&&daily.price!==undefined&&Number.isFinite(Number(daily.price))?Number(daily.price):null;
  const averageVolume=dailyUsable&&daily.averageDailyVolume20!==null&&daily.averageDailyVolume20!==undefined&&Number.isFinite(Number(daily.averageDailyVolume20))?Number(daily.averageDailyVolume20):null;
  const dailyGate=price!==null&&averageVolume!==null?(price<5||averageVolume<500000?"FAIL":"PASS"):"DATA?";
  const catalystStatus=catalyst?.status||"UNKNOWN";
  const catalystLabel=live.catalystError?"ERROR · "+live.catalystError:!catalyst?(live.dailyError||live.daily?"NOT LOADED":"NOT FETCHED"):catalystStatus+(catalyst.coverageComplete===false?" · COVERAGE INCOMPLETE":"");
  const catalystRisk=catalystStatus==="RISK_PRESENT";
  const decision=isExcluded===true?"BLOCKED · SCHWAB EXCLUSION":exclusionError?"DATA? · EXCLUSION LIST":history==="FAIL"?"BLOCKED · HISTORICAL GATE":dailyGate==="FAIL"?"BLOCKED · DAILY PRICE / LIQUIDITY":catalystRisk?"BLOCKED · CATALYST RISK":daily?.qualificationUsable!==true?"DATA? · DAILY SIP / 20 SESSIONS":dailyGate!=="PASS"?"DATA? · DAILY METRICS":!catalyst||catalyst.coverageComplete!==true||catalystStatus!=="CLEAR_WITH_SOURCE"?"MANUAL REVIEW · CATALYST": "MANUAL REVIEW · 5M / 1M";
  return {...item,onWin,avgOn,medianOn,fiveDay,onMomentum,currentOn,above20,score,history,isExcluded,decision,daily,price,averageVolume,dailyGate,catalystLabel,live};
 }).sort((a,b)=>(metric(b.score)??-Infinity)-(metric(a.score)??-Infinity)||String(a.symbol).localeCompare(String(b.symbol)));
 const cell=value=>{const td=document.createElement("td");td.textContent=value===null||value===undefined?"DATA?":String(value);return td;};
 body.replaceChildren(...evaluated.map(item=>{
  const tr=document.createElement("tr");
  tr.append(cell(item.symbol),cell(item.onWin),cell(item.avgOn),cell(item.medianOn),cell(item.fiveDay),cell(item.onMomentum),cell(item.currentOn),cell(item.above20===null?null:item.above20===1?"YES":"NO"),cell(item.score),cell(item.history),cell(exclusionError?"DATA?":item.isExcluded?"EXCLUDED":"NO"),cell(item.price===null?(item.daily?.feedCoverage==="IEX_PARTIAL"?"DATA? · IEX PARTIAL":item.live.dailyError?"ERROR · "+item.live.dailyError:null):fmt(item.price)),cell(item.averageVolume===null?(item.live.dailyError?"ERROR · "+item.live.dailyError:null):fmt(item.averageVolume)),cell(item.catalystLabel),cell(item.decision));
  tr.className=item.decision.startsWith("BLOCKED")?"qualification-blocked":"qualification-pending";
  return tr;
 }));
 setText("overnightQualPass",passed);setText("overnightQualFail",failed);setText("overnightQualUnknown",unknown);setText("overnightQualExcluded",exclusionError?"DATA?":excluded);setText("overnightQualReady","0");
 const liveCount=overnightLiveEvidence.size;
 setText("overnightQualificationStatus",`Imported ${rows.length} rows · historical gates: ${passed} PASS / ${failed} FAIL / ${unknown} DATA? · exclusions: ${exclusionError?"DATA? ("+exclusionError+")":exclusionCount+" loaded, "+excluded+" matches"} · Daily/catalyst queried for ${liveCount} symbols only. SIP entitlement and catalyst clearance are not assumed; READY remains 0.`);
}
$("overnightQualRefreshMarket")?.addEventListener("click",()=>void fetchOvernightTopFourEvidence());

function readWatchlist(){
 try{return JSON.parse(localStorage.getItem("mcc.watchlist")||"[]").filter(item=>typeof item.symbol==="string");}
 catch{return []}
}

function writeWatchlist(items){localStorage.setItem("mcc.watchlist",JSON.stringify(items));renderWatchlist();}

function addWatch(symbol){
 const normalized=symbol.trim().toUpperCase();if(!/^[A-Z][A-Z0-9.-]{0,7}$/.test(normalized))return;
 const items=readWatchlist();if(!items.some(item=>item.symbol===normalized)){items.push({symbol:normalized,addedAt:new Date().toISOString()});writeWatchlist(items);}
}

function removeWatch(symbol){writeWatchlist(readWatchlist().filter(item=>item.symbol!==symbol));}

function renderWatchlist(){
 const list=$("watchlistRows"),items=readWatchlist();
 list.replaceChildren(...(items.length?items.map(item=>{
  const li=document.createElement("li"),label=document.createElement("span"),button=document.createElement("button");
  label.innerHTML=`<span class="watch-symbol">${item.symbol}</span><br><span class="watch-meta">Local watchlist</span>`;
  button.type="button";button.className="row-action";button.textContent="Remove";button.addEventListener("click",()=>removeWatch(item.symbol));li.append(label,button);return li;
 }):[Object.assign(document.createElement("li"),{textContent:"No candidates added yet."})]));
}

function detectCsvDelimiter(line){
 const candidates=[",",";","\t"],counts={",":0,";":0,"\t":0};let quoted=false;
 for(let i=0;i<line.length;i++){const char=line[i];if(char==='"'){if(quoted&&line[i+1]==='"'){i++;}else quoted=!quoted;}else if(!quoted&&Object.prototype.hasOwnProperty.call(counts,char))counts[char]++;}
 return candidates.reduce((best,item)=>counts[item]>counts[best]?item:best,",");
}
function parseCsvLine(line,delimiter=","){
 const fields=[],buffer=[];let quoted=false;
 for(let i=0;i<line.length;i++){const char=line[i];if(char==='"'){if(quoted&&line[i+1]==='"'){buffer.push('"');i++;}else quoted=!quoted;}else if(char===delimiter&&!quoted){fields.push(buffer.join(""));buffer.length=0;}else buffer.push(char);}
 fields.push(buffer.join(""));return fields;
}
/// PURPOSE: Report scanner custom-field availability for an imported Watchlist Scanner CSV.
/// WHEN CALLED: After a scanner import or a restored import.
/// IMPORTANT: Missing/placeholder/non-numeric custom-expression output (e.g. a subscription-limit message)
/// counts as unavailable. Denominators are the rows in THIS import only; earlier counts are not reused.
const scannerAvailabilityFields=[["ON Win %","onWin"],["AVG ON %","avgOn"],["Median ON %","medianOn"],["5D ON %","fiveDayOn"],["ON Momentum","onMomentum"],["Current ON %","currentOn"],["Above 20 SMA","above20Sma"],["Overnight Score","score"]];
function scannerFieldValue(row,key){return key==="score"?row?.score:row?.overnightMetrics?.[key];}
function isScannerFieldAvailable(value){const raw=String(value??"").trim();if(!raw||/^(loading|data\?|—|n\/a)$/i.test(raw))return false;return Number.isFinite(Number(raw.replace("%","").replace(/,/g,"").trim()));}
function computeScannerFieldAvailability(rows,source){
 const list=Array.isArray(rows)?rows:[];
 const fields=scannerAvailabilityFields.map(([label,key])=>{const available=list.filter(row=>isScannerFieldAvailable(scannerFieldValue(row,key))).length;return {label,key,available,total:list.length,missing:list.length-available,pct:list.length?available/list.length*100:null};});
 const symbols=list.map(row=>({symbol:String(row?.symbol||"").toUpperCase(),missing:scannerAvailabilityFields.filter(([,key])=>!isScannerFieldAvailable(scannerFieldValue(row,key))).map(([label])=>label)}));
 const complete=symbols.filter(x=>!x.missing.length).length;
 return {sourceFile:source?.filename||"UNKNOWN",sourceFeed:"THINKORSWIM_WATCHLIST_SCANNER_CSV",importedAtUtc:source?.importedAtUtc||null,rowCount:list.length,completeRowCount:complete,incompleteRowCount:list.length-complete,fields,symbolsWithMissingFields:symbols.filter(x=>x.missing.length)};
}
function renderScannerFieldAvailability(rows,source){
 const host=$("scannerFieldAvailability");if(!host)return null;
 const report=computeScannerFieldAvailability(rows,source);
 const stamp=report.importedAtUtc?new Date(report.importedAtUtc).toLocaleString("en-US",{timeZone:"America/Phoenix"})+" AZ":"UNKNOWN";
 const summary=document.createElement("summary");summary.textContent="Field availability: "+report.completeRowCount+"/"+report.rowCount+" rows complete · "+report.sourceFile+" · imported "+stamp;
 const table=document.createElement("table");table.className="field-availability-table";
 const head=document.createElement("tr");for(const text of ["Field","Available","Missing","Denominator","%"]){const th=document.createElement("th");th.textContent=text;head.append(th);}
 table.append(head);
 for(const field of report.fields){const tr=document.createElement("tr");for(const text of [field.label,field.available,field.missing,field.total,field.pct==null?"DATA?":field.pct.toFixed(1)+"%"]){const td=document.createElement("td");td.textContent=String(text);tr.append(td);}table.append(tr);}
 const note=document.createElement("p");note.className="muted small";note.textContent="Source "+report.sourceFeed+". Denominator = rows in this import. Missing custom-expression output (blank, DATA?, n/a or non-numeric text such as a subscription-limit message) is unavailable, never a failed gate.";
 const missing=document.createElement("p");missing.className="small";missing.textContent=report.symbolsWithMissingFields.length?"Rows with missing fields: "+report.symbolsWithMissingFields.map(x=>x.symbol+" ("+x.missing.join(", ")+")").join(" · "):"No rows have missing fields.";
 const exportButton=document.createElement("button");exportButton.type="button";exportButton.className="quiet-button";exportButton.textContent="Export availability JSON";
 exportButton.addEventListener("click",()=>{const blob=new Blob([JSON.stringify({...report,generatedAtUtc:new Date().toISOString()},null,2)],{type:"application/json"}),url=URL.createObjectURL(blob),a=document.createElement("a");a.href=url;a.download="mcc-scanner-field-availability.json";a.click();URL.revokeObjectURL(url);});
 host.replaceChildren(summary,table,note,missing,exportButton);host.hidden=false;
 return report;
}
function normalizeCsvHeader(value){
 return String(value??"").replace(/^\uFEFF/,"").trim().replace(/^"(.*)"$/,"$1").trim().toLowerCase().replace(/\s+/g,"").replace(/[^a-z0-9/]/g,"");
}

$("scannerGroup").addEventListener("change",renderScanner);
$("watchlistForm").addEventListener("submit",event=>{event.preventDefault();addWatch($("watchSymbol").value);$("watchSymbol").value="";});
$("clearWatchlist").addEventListener("click",()=>writeWatchlist([]));
$("scannerFile").addEventListener("change",event=>{
 const file=event.target.files[0];if(!file)return;
 const reader=new FileReader();reader.onload=()=>{
  const text=String(reader.result).replace(/^\uFEFF/,"");
  const lines=text.split(/\r?\n/).filter(line=>line.trim().length);
  if(lines[0]&&/^sep=./i.test(lines[0]))lines.shift();
  if(!lines.length){$("scannerSource").textContent="Import rejected: CSV is empty";return;}
  const symbolHeaders=["symbol","ticker","symbol/ticker","symbolticker","tickersymbol"];
  let headerIndex=-1,delimiter=",",headers=[],symbolIndex=-1;
  for(let i=0;i<Math.min(lines.length,25);i++){
   const candidateDelimiter=detectCsvDelimiter(lines[i]);
   const candidateHeaders=parseCsvLine(lines[i],candidateDelimiter).map(normalizeCsvHeader);
   const candidateSymbolIndex=candidateHeaders.findIndex(value=>symbolHeaders.includes(value));
   if(candidateSymbolIndex>=0){headerIndex=i;delimiter=candidateDelimiter;headers=candidateHeaders;symbolIndex=candidateSymbolIndex;break;}
  }
  if(headerIndex<0){const detected=lines.slice(0,10).map(line=>parseCsvLine(line,detectCsvDelimiter(line)).map(normalizeCsvHeader).join(", ")).filter(Boolean).join(" | ");$("scannerSource").textContent="Import rejected: Symbol/Ticker header row not found in first 25 lines. Detected rows: "+detected;return;}
  const imported=lines.slice(headerIndex+1).map(line=>{
   const values=parseCsvLine(line,delimiter),field=(...names)=>{const i=names.map(name=>headers.indexOf(name)).find(index=>index>=0);return i===undefined?"":(values[i]||"").trim();};
   const overnightMetrics={
    onWin:field("onwin")||"DATA?",
    avgOn:field("avgon")||"DATA?",
    medianOn:field("medianon")||"DATA?",
    fiveDayOn:field("5don")||"DATA?",
    onMomentum:field("onmomentum")||"DATA?",
    currentOn:field("currenton")||"DATA?",
    above20Sma:field("above20sma")||"DATA?",
    // Kept for the archived scan only (forward test); no MCC rule reads them.
    v3Edge:field("v3edge")||"DATA?",
    v3Boringness:field("v3boringness")||"DATA?",
    v3Status:field("v3status")||"DATA?"
   };
   const metricSummary="ON win "+overnightMetrics.onWin+" · 20D avg "+overnightMetrics.avgOn+" · median "+overnightMetrics.medianOn+" · 5D "+overnightMetrics.fiveDayOn+" · momentum "+overnightMetrics.onMomentum+" · current ON "+overnightMetrics.currentOn+" · above 20 SMA "+overnightMetrics.above20Sma;
   return {
    symbol:(values[symbolIndex]||"").trim().toUpperCase(),
    score:field("score","overnightscore")||"—",
    status:field("status")||"IMPORTED",
    extension:field("extension","ext")||"DATA?",
    freshness:field("freshness","data_as_of","dataasof")||"UNKNOWN",
    reason:field("reason")||metricSummary,
    overnightMetrics
   };
  }).filter(item=>item.symbol);
  if(!imported.length){$("scannerSource").textContent="Import rejected: header found, but no rows with a Symbol/Ticker value were present.";return;}
  scannerData.imported=imported;
  if($("mode")?.value!=="overnight")void recordAutoScanComparison(imported.map(item=>item.symbol),file.name);
  const importStatus=$("overnightImportStatus");if(importStatus)importStatus.textContent="Imported "+imported.length+" symbols from "+file.name+" at "+new Date().toLocaleTimeString("en-US",{timeZone:"America/Phoenix",hour:"numeric",minute:"2-digit"})+" AZ ("+($("mode")?.value==="overnight"?"BORING OVERNIGHT":"INTRADAY MOMENTUM")+" workspace). Red Zone, quality-ranking pool, Boring shortlist and Daily audit symbols updated.";
  // 2026-11-17: an Overnight export without the ON columns imports, but every historical gate is DATA? and Boring Top 4 is empty. Say so at import.
  scannerData.importedHasOvernightColumns=headers.includes("onwin");
  if(importStatus){importStatus.classList.toggle("import-warning",!scannerData.importedHasOvernightColumns&&$("mode")?.value==="overnight");if(!scannerData.importedHasOvernightColumns&&$("mode")?.value==="overnight")importStatus.textContent+=" ⚠ This CSV has no Overnight columns (ON Win %, AVG ON %, Median ON %, 5D ON %, ON Momentum, Current ON %, Above 20 SMA, and Overnight Score), so Boring Top 4 stays empty. Re-export with those columns showing, or use My Top 4, or go straight to 4 READY check (it fetches its own 20-session Daily history).";}
  overnightLiveEvidence.clear();
  populateDailyAuditFromOvernightTop20();
  const importedSymbols=new Set(imported.map(item=>String(item.symbol||"").toUpperCase()).filter(Boolean));
  const redZoneState=readRedZoneState();
  const previouslyDismissed=redZoneState.dismissed.length;
  redZoneState.dismissed=redZoneState.dismissed.filter(symbol=>!importedSymbols.has(String(symbol).toUpperCase()));
  // A fresh scanner import should repopulate the automatic candidate view.
  // Preserve saved pins so the operator can still switch to Manual afterwards.
  redZoneState.mode="automatic";
  const dismissalResetCount=previouslyDismissed-redZoneState.dismissed.length;
  writeRedZoneState(redZoneState);
  let persistenceNote="";
  const importedAtUtc=new Date().toISOString();
  const fileModifiedUtc=Number.isFinite(file.lastModified)&&file.lastModified>0?new Date(file.lastModified).toISOString():null;
  scannerData.importedMeta={filename:file.name,importedAtUtc,fileModifiedUtc};
  // 2026-11-29: an old scan re-imported (or kept) on a later day adds no new snapshot. Say so at import.
  const scanCheck=scanFreshness(scannerData.importedMeta);
  if(importStatus&&scanCheck.stale){importStatus.classList.add("import-warning");importStatus.textContent+=" ⚠ "+scanCheck.message;}
  const loadingNote=loadingColumnsNote(imported);
  if(importStatus&&loadingNote){importStatus.classList.add("import-warning");importStatus.textContent+=loadingNote;}
  try{localStorage.setItem("mcc.scannerImport.v1",JSON.stringify({filename:file.name,importedAtUtc,fileModifiedUtc,rows:imported}));}
  catch(error){persistenceNote=" · browser storage unavailable: "+error.message;}
  renderScannerFieldAvailability(imported,{filename:file.name,importedAtUtc});
  const groupSelect=$("scannerGroup");const option=groupSelect.querySelector('option[value="imported"]')||document.createElement("option");option.value="imported";option.textContent="Imported local CSV";if(!option.parentElement)groupSelect.append(option);groupSelect.value="imported";renderScanner();renderMorningReport();
  // The latest import wins: the Red Zone stops reading the automatic scan until Feed Red Zone is turned on again.
  try{localStorage.setItem("mcc.autoScanFeedsRedZone.v1","false");}catch{/* preference lasts until reload */}
  if(typeof syncAutoScanFeedButton==="function")syncAutoScanFeedButton();
  const renderedRows=$("scannerRows")?.querySelectorAll("tr").length??0;
  const redZoneCards=$("redZoneGrid")?.querySelectorAll(".redzone-card").length??0;
  const redZoneSymbols=[...($("redZoneGrid")?.querySelectorAll(".redzone-card h3")??[])].map(node=>node.textContent).filter(Boolean);
  $("scannerSource").textContent=`Imported ${imported.length} local rows · scanner table rendered ${renderedRows} · Red Zone rendered ${redZoneCards}/4: ${redZoneSymbols.join(", ")||"none"} · reset ${dismissalResetCount} matching old dismissals${persistenceNote}`;
  void renderOvernightQualification();
  renderHistoryButton();
 };reader.readAsText(file);
});
renderScanner();renderWatchlist();
if(restoredScannerImport?.rows?.length){
 scannerData.imported=restoredScannerImport.rows;
 populateDailyAuditFromOvernightTop20();
 const option=document.querySelector('#scannerGroup option[value="imported"]')||document.createElement("option");
 option.value="imported";option.textContent="Imported local CSV";if(!option.parentElement)$("scannerGroup").append(option);
 $("scannerGroup").value="imported";renderScanner();renderMorningReport();void renderOvernightQualification();
 const stamp=restoredScannerImport.importedAtUtc?new Date(restoredScannerImport.importedAtUtc).toLocaleString():"previous session";
 renderScannerFieldAvailability(restoredScannerImport.rows,restoredScannerImport);
 $("scannerSource").textContent=`Restored ${restoredScannerImport.rows.length} local rows from ${restoredScannerImport.filename||"CSV"} · imported ${stamp}`;
 scannerData.importedMeta={filename:restoredScannerImport.filename||null,importedAtUtc:restoredScannerImport.importedAtUtc||null,fileModifiedUtc:restoredScannerImport.fileModifiedUtc||null};
 const restoredCheck=scanFreshness(scannerData.importedMeta);
 const restoredStatus=$("overnightImportStatus");if(restoredStatus){restoredStatus.textContent=`Current import: ${restoredScannerImport.rows.length} symbols from ${restoredScannerImport.filename||"CSV"} (imported ${stamp}). Import a new file to replace it.`+(restoredCheck.stale?" ⚠ "+restoredCheck.message:"");const restoredLoading=loadingColumnsNote(restoredScannerImport.rows);restoredStatus.textContent+=restoredLoading;restoredStatus.classList.toggle("import-warning",restoredCheck.stale||!!restoredLoading);}
}


// Feedback notes stay in browser local storage; no network calls are made.
function readFeedback(){
 try { const value=JSON.parse(localStorage.getItem(feedbackKey)||"[]"); return Array.isArray(value)?value:[]; }
 catch { return []; }
}
function renderFeedback(){
 const list=$("feedbackRows"); if(!list)return;
 const items=readFeedback();
 list.replaceChildren(...(items.length?items.slice().reverse().map(item=>{
  const li=document.createElement("li"),body=document.createElement("div"),meta=document.createElement("div"),note=document.createElement("p"),remove=document.createElement("button");
  meta.className="feedback-meta";meta.textContent=item.area+" · "+item.priority+" · "+new Date(item.createdAt).toLocaleString();
  note.textContent=item.text;body.append(meta,note);remove.type="button";remove.className="row-action";remove.textContent="Delete";
  remove.addEventListener("click",()=>{localStorage.setItem(feedbackKey,JSON.stringify(readFeedback().filter(x=>x.id!==item.id)));renderFeedback();});
  li.append(body,remove);return li;
 }):[Object.assign(document.createElement("li"),{textContent:"No feedback notes saved yet."})]));
}
$("feedbackForm")?.addEventListener("submit",event=>{
 event.preventDefault();const note=$("feedbackText").value.trim();if(!note)return;
 const items=readFeedback();items.push({id:Date.now().toString(36),area:$("feedbackArea").value,priority:$("feedbackPriority").value,text:note,createdAt:new Date().toISOString(),symbol:$("symbol").value,snapshot:$("snapshot").value});
 localStorage.setItem(feedbackKey,JSON.stringify(items));$("feedbackText").value="";renderFeedback();
});
$("clearFeedback")?.addEventListener("click",()=>{localStorage.removeItem(feedbackKey);renderFeedback();});
$("exportFeedback")?.addEventListener("click",()=>{
 const blob=new Blob([JSON.stringify(readFeedback(),null,2)],{type:"application/json"}),url=URL.createObjectURL(blob),a=document.createElement("a");
 a.href=url;a.download="mcc-dashboard-feedback.json";a.click();URL.revokeObjectURL(url);
});
renderFeedback();


/// MODULE: Morning Report Preview
/// PURPOSE: Presents a transparent, locally derived report preview from demo/import rows.
/// IMPORTANT: This is NOT a market-data collector, live scanner, or validated opportunity ranker.
function readRedZoneState(){
 try{
  const value=JSON.parse(localStorage.getItem("mcc.redZoneState.v1")||"{}");
  return {
   pinned:Array.isArray(value.pinned)?value.pinned.filter(x=>typeof x==="string"):[],
   dismissed:Array.isArray(value.dismissed)?value.dismissed.filter(x=>typeof x==="string"):[],
   mode:value.mode==="manual"?"manual":"automatic"
  };
 }catch{return {pinned:[],dismissed:[],mode:"automatic"};}
}
function writeRedZoneState(state){localStorage.setItem("mcc.redZoneState.v1",JSON.stringify(state));renderMorningReport();}

/// <summary>Plays a short tone pattern: prepare = one soft tone, ready (EXECUTION READY) = rising pair twice, waning = falling pair, sell = low alternating, hot (Hot 70+, 2026-12-01) = three quick rising notes, newSymbol (a new stock in the Red Zone) = soft low pair. Called by observeRedZoneState, observeRedZoneHot, the new-symbol check and the sound toggle.</summary>
function playRedZoneAlert(kind="ready"){
 if(!redZoneSoundEnabled)return;
 const patterns={prepare:{type:"sine",notes:[660]},ready:{type:"sine",notes:[880,1175,880,1175]},waning:{type:"triangle",notes:[784,523]},sell:{type:"square",notes:[440,330,440,330]},hot:{type:"triangle",notes:[1047,1319,1568]},extended:{type:"triangle",notes:[880,698,554,698]},newSymbol:{type:"sine",notes:[523,659]}};
 const pattern=patterns[kind]||patterns.ready;
 const AudioContextType=window.AudioContext||window.webkitAudioContext;
 if(!AudioContextType)return;
 try{
  redZoneAudioContext=redZoneAudioContext||new AudioContextType();
  if(redZoneAudioContext.state!=="running"){
   // The browser has not unlocked audio yet. Play only if it unlocks right away; never replay an old alert later.
   const asked=Date.now();
   void redZoneAudioContext.resume().then(()=>{if(Date.now()-asked<2000&&redZoneAudioContext.state==="running")playRedZoneAlert(kind);});
   syncRedZoneSoundButton();return;
  }
  const now=redZoneAudioContext.currentTime;
  pattern.notes.forEach((frequency,index)=>{
   const oscillator=redZoneAudioContext.createOscillator(),gain=redZoneAudioContext.createGain(),start=now+index*.18;
   oscillator.type=pattern.type;oscillator.frequency.value=frequency;
   gain.gain.setValueAtTime(.0001,start);gain.gain.exponentialRampToValueAtTime(.16,start+.015);gain.gain.exponentialRampToValueAtTime(.0001,start+.13);
   oscillator.connect(gain);gain.connect(redZoneAudioContext.destination);oscillator.start(start);oscillator.stop(start+.14);
  });
 }catch(error){const button=$("toggleRedZoneSound");if(button)button.title="Sound unavailable: "+error.message;}
}
/// <summary>
/// Red Zone sound is ON by default (operator request 2026-12-03, after a missed EXECUTION READY); turning it off is
/// remembered in this browser. Browsers keep audio locked until the page gets a click or key press, so the button says
/// so until then. Called at page load, on audio state changes and by the toggle.
/// </summary>
function syncRedZoneSoundButton(){
 const button=$("toggleRedZoneSound");if(!button)return;
 const locked=redZoneSoundEnabled&&redZoneAudioContext?.state!=="running";
 button.textContent=!redZoneSoundEnabled?"Enable sound alerts":locked?"Sound alerts: ON (click page to unlock)":"Sound alerts: ON";
 button.setAttribute("aria-pressed",String(redZoneSoundEnabled));
}
/// <summary>Creates the audio context and asks the browser to start it. Called at page load, on the first click or key press, and by the toggle.</summary>
function unlockRedZoneAudio(){
 const AudioContextType=window.AudioContext||window.webkitAudioContext;
 if(!AudioContextType||!redZoneSoundEnabled)return Promise.resolve();
 if(!redZoneAudioContext)redZoneAudioContext=new AudioContextType();
 redZoneAudioContext.onstatechange=syncRedZoneSoundButton;
 return redZoneAudioContext.state==="running"?Promise.resolve():redZoneAudioContext.resume().then(syncRedZoneSoundButton);
}
["pointerdown","keydown"].forEach(type=>document.addEventListener(type,event=>{
 // The sound button handles its own click, so unlocking there never turns the sound off.
 if(event.target?.id!=="toggleRedZoneSound")void unlockRedZoneAudio();
},true));
$("toggleRedZoneSound")?.addEventListener("click",async()=>{
 const AudioContextType=window.AudioContext||window.webkitAudioContext;
 if(!AudioContextType){redZoneSoundEnabled=false;const button=$("toggleRedZoneSound");if(button){button.textContent="Sound unavailable";button.setAttribute("aria-pressed","false");}return;}
 const locked=redZoneSoundEnabled&&redZoneAudioContext?.state!=="running";
 if(!locked){
  redZoneSoundEnabled=!redZoneSoundEnabled;
  try{localStorage.setItem("mcc.redZoneSound.v1",redZoneSoundEnabled?"on":"off");}catch{}
 }
 syncRedZoneSoundButton();
 if(redZoneSoundEnabled){await unlockRedZoneAudio();syncRedZoneSoundButton();playRedZoneAlert();}
});
void unlockRedZoneAudio();
syncRedZoneSoundButton();
async function updateRedZoneCardAssessment(symbol,statusNode,scoreNode,extensionNode,freshnessNode,participationNode,reasonNode,gateNode,chartNode){
 if($("mode")?.value!=="overnight")void ensureMinuteBarSubscription(symbol);
 try{
  if($("mode")?.value==="overnight"){
   statusNode.textContent="BORING OVERNIGHT · RESEARCH";scoreNode.textContent="Intraday V2 permission: NOT USED";scoreNode.className="redzone-score score-unknown";
   extensionNode.hidden=true;freshnessNode.hidden=true;participationNode.hidden=true;
   setRedZoneReasonParts(reasonNode,[{text:"Reviewed under Boring Overnight rules. Intraday EXECUTION READY is not evaluated in this mode.",tone:"reason-note"}]);
   gateNode.textContent="Intraday 5M Permission / 1M execution: NOT USED · Overnight qualification is separate.";
   const q=new URLSearchParams({symbol,timeframe:"5m",from:new Date(Date.now()-5*86400000).toISOString(),to:new Date().toISOString(),providerName:"Alpaca"}),r=await fetch("/api/market-data/bars?"+q,{cache:"no-store"}),d=await r.json();if(!r.ok)throw Error(d.detail||d.error||("HTTP "+r.status));
   drawPriceLine(chartNode,(d.bars||[]).filter(b=>Number.isFinite(Number(b.close))).sort((x,y)=>new Date(x.timestamp)-new Date(y.timestamp)),symbol);return;
  }
  const data=await fetchLiveAssessment(symbol),one=data.oneMinute||{},five=data.fiveMinute||{},decision=data.decision||null;
  extensionNode.hidden=false;freshnessNode.hidden=false;participationNode.hidden=false;
  applyRedZoneCardState(symbol,statusNode,liveStateView(symbol,data));
  trackRedZoneExtended(symbol,data);
  setV2ScoreDisplay(scoreNode,five.scoreBreakdown,decision,data.evaluationStatus);
  const money=value=>value!==null&&value!==undefined&&Number.isFinite(Number(value))?"$"+Number(value).toFixed(3):"DATA?";
  extensionNode.textContent="1M close "+money(one.close)+" · Daily VWAP "+money(one.vwap)+" · ATR14 "+money(one.atr)+" · Extension "+(one.extensionAtr!==null&&one.extensionAtr!==undefined&&Number.isFinite(Number(one.extensionAtr))?Number(one.extensionAtr).toFixed(2)+" ATR":"DATA?");
  freshnessNode.textContent="Freshness: 1M "+sourceFreshness(one.freshness,one.ageSeconds)+" · 5M "+sourceFreshness(five.freshness,five.ageSeconds)+coverageText(one.coverageLast15);
  freshnessNode.classList.toggle("coverage-thin",!!one.coverageLast15?.thin);
  const relativeVolume=Number(five.relativeVolume);
  const rvolCriterion=five.scoreBreakdown?.criteria?.find(item=>item.key==="rvolSupportive");
  const participationKnown=Number.isFinite(relativeVolume)&&typeof rvolCriterion?.passed==="boolean";
  const lowParticipation=participationKnown&&rvolCriterion.passed===false;
  const baselineSamples=Number(five.relativeVolumeBaselineSamples);
  participationNode.textContent=participationKnown
   ? "5M participation: "+relativeVolume.toFixed(2)+"x same-slot RVOL · "+(lowParticipation?"BELOW V2 THRESHOLD":"V2 THRESHOLD MET")+" · "+(Number.isFinite(baselineSamples)?baselineSamples:"?")+" samples"
   : "5M participation: DATA? · same-slot RVOL baseline unavailable";
  participationNode.className="redzone-participation "+(participationKnown?(lowParticipation?"low":"ok"):"unknown");
  const decisionReason=decision?.reason||data.evaluationReason||"Decision not evaluated.";
  const quality=data.opportunityQuality||{};
  const qualityMetrics=quality.metrics||{};
  const qualitySummary=quality.status==="DATA?"
   ?"Opportunity quality: DATA? · required live inputs missing or stale."
   :"Opportunity quality (diagnostic): "+String(quality.displayLabel||quality.classification||"UNKNOWN")+
    " · RVOL "+formatMetric(qualityMetrics.relativeVolume,2,"x")+
    " · range "+formatMetric(qualityMetrics.recentRangeInAtr,2," ATR")+
    " · extension "+formatMetric(qualityMetrics.atrExtension,2," ATR")+
    " · "+(Array.isArray(quality.reasons)?quality.reasons.join(", "):"No reason codes");
  // 2026-11-30 (operator request): the reason line is colour-coded part by part; the words are unchanged.
  const qualityLabel=quality.status==="DATA?"?"DATA?":String(quality.displayLabel||quality.classification||"UNKNOWN");
  setRedZoneReasonParts(reasonNode,[
   {text:decisionReason,tone:redZoneDecisionTone(liveStateView(symbol,data).tone),title:"Colour follows the card's state."},
   lowParticipation?{text:"Low participation: 5M same-time-of-day RVOL is below the existing V2 threshold.",tone:"reason-caution"}:null,
   {text:quality.status==="DATA?"?"Opportunity quality: DATA? · required live inputs missing or stale.":"Opportunity quality (diagnostic): "+qualityLabel,tone:redZoneQualityTone(qualityLabel),title:"HIGH green · MODERATE/DEVELOPING amber · LOW/EXTENDED/BLOCKED red · DATA? grey."},
   quality.status==="DATA?"?null:{text:qualitySummary.slice(("Opportunity quality (diagnostic): "+qualityLabel+" · ").length)},
   {text:"Provisional diagnostic only; does not override V2 Permission/entry state.",tone:"reason-note"}
  ]);
  gateNode.textContent="5M Permission: "+permissionLatchText(five,decision)+
   " · 1M execution: "+(decision?.oneMinuteExecution||"UNKNOWN");
  drawPriceLine(chartNode,one.chartBars||[],symbol);
 }catch(error){
  applyRedZoneCardState(symbol,statusNode,{label:"DATA UNAVAILABLE",tone:"data",held:readHeldSymbols().has(String(symbol||"").toUpperCase()),decision:null,hint:"Live request failed · "+error.message});
  setV2ScoreDisplay(scoreNode,null,null,"REQUEST FAILED");
  extensionNode.textContent="Extension: DATA? · live request failed";
  freshnessNode.textContent="Freshness: UNKNOWN · "+error.message;
  participationNode.textContent="5M participation: DATA? · live assessment unavailable";
  participationNode.className="redzone-participation unknown";
  setRedZoneReasonParts(reasonNode,[{text:"Live market assessment unavailable. No prior status is being represented as current.",tone:"reason-unknown"}]);
  gateNode.textContent="5M Permission: UNKNOWN · 1M execution: UNKNOWN";
  chartNode.textContent="Live price unavailable";
 }
}
/// <summary>Colours one Red Zone card, its state banner and chip from a state view, and pulses the card on a transition. Called by updateRedZoneCardAssessment.</summary>
function applyRedZoneCardState(symbol,statusNode,view){
 const card=statusNode.closest(".redzone-card");
 statusNode.textContent=view.held?"HOLDING":"WATCHING";
 statusNode.className="chip state-chip "+(view.held?"state-tone-runner":"state-tone-wait");
 if(!card)return;
 card.classList.toggle("is-held",!!view.held);
 for(const name of [...card.classList])if(name.startsWith("card-tone-"))card.classList.remove(name);
 card.classList.add("card-tone-"+view.tone);
 const banner=card.querySelector(".redzone-state-banner");
 if(banner){banner.className="redzone-state-banner state-tone-"+view.tone+(view.quality?" quality-"+view.quality.kind:"");banner.querySelector("strong").textContent=view.label;banner.querySelector("span").textContent=view.hint;}
 if(observeRedZoneState(symbol,view)){card.classList.remove("state-changed");void card.offsetWidth;card.classList.add("state-changed");}
 orderRedZoneCards();
}
async function refreshRedZoneAssessments(){
 await Promise.allSettled(redZoneAssessmentRefreshers.map(refresh=>refresh()));
 if($("mode")?.value!=="overnight"&&redZoneExtended.size)await Promise.allSettled([...redZoneExtended.keys()].map(async s=>{try{trackRedZoneExtended(s,await fetchLiveAssessment(s));}catch{/* unknown data keeps the symbol listed */}}));
 const state=readRedZoneState();
 if(state.mode==="automatic"&&$("mode")?.value!=="overnight"){
  const shown=new Set((scannerData[$("scannerGroup")?.value||"momentum"]||[]).slice(0,4).map(x=>String(x.symbol||"").toUpperCase()));
  await Promise.allSettled(state.pinned.filter(s=>!shown.has(String(s).toUpperCase())).map(async s=>{try{const d=await fetchLiveAssessment(s);observeRedZoneState(s,liveStateView(s,d));}catch{/* unknown data does not alert */}}));
 }
}
function boringMetric(value){const raw=String(value??"").trim();if(!raw||/^(loading|data\?|—|n\/a)$/i.test(raw))return null;const parsed=Number(raw.replace(/,/g,"").replace("%","").trim());return Number.isFinite(parsed)?parsed:null;}
/// <summary>The imported Boring Overnight candidates that pass the historical gates, best first, with nobody removed. Called by getBoringOvernightCandidateRows and the blocked-candidate note.</summary>
function getBoringOvernightRankedRows(){
 const rows=Array.isArray(scannerData.imported)?scannerData.imported:[];
 const eligible=rows.filter(item=>{const m=item.overnightMetrics||{},win=boringMetric(m.onWin),avg=boringMetric(m.avgOn),median=boringMetric(m.medianOn),five=boringMetric(m.fiveDayOn),momentum=boringMetric(m.onMomentum),current=boringMetric(m.currentOn),above=boringMetric(m.above20Sma);return [win,avg,median,five,momentum,current,above,boringMetric(item.score)].every(x=>x!==null)&&win>=60&&avg>=0.10&&median>=avg&&five>avg&&Math.abs(current)<3&&above===1;});
 return eligible.sort((a,b)=>{const x=a.overnightMetrics||{},y=b.overnightMetrics||{};const win=boringMetric(y.onWin)-boringMetric(x.onWin);if(win)return win;const median=boringMetric(y.medianOn)-boringMetric(x.medianOn);if(median)return median;const consistency=Math.abs(boringMetric(x.avgOn)-boringMetric(x.medianOn))-Math.abs(boringMetric(y.avgOn)-boringMetric(y.medianOn));if(consistency)return consistency;const momentum=Math.abs(boringMetric(x.onMomentum))-Math.abs(boringMetric(y.onMomentum));if(momentum)return momentum;return String(a.symbol).localeCompare(String(b.symbol));});
}
/// <summary>
/// The Boring Overnight candidates, best first, WITHOUT any symbol the READY check found BLOCKED by today's catalyst
/// (operator request 2026-12-01): the next-highest candidate takes its place. Called for the Boring Top 4, the Red Zone
/// shortlist and the READY box fill. Pass limit to cap the list.
/// </summary>
function getBoringOvernightCandidateRows(limit=4){
 const blocked=catalystBlockedSymbols();
 return getBoringOvernightRankedRows().filter(item=>{const sym=String(item.symbol||"").trim().toUpperCase();return !blocked.has(sym)&&!(excludedSymbolsCache&&excludedSymbolsCache.has(sym));}).slice(0,limit);
}
/// <summary>
/// The symbols on your Exclusions list (GET /api/watchlists/exclusions), cached so the Boring Top 4 can skip them
/// (operator report 2026-12-02: excluded LYSDY still appeared). Updated by setExcludedSymbols, which refreshExclusions calls at page load and after every change to the list.
/// </summary>
/// Declared with a guard at every early use: this runs before page start-up code that already calls getBoringOvernightCandidateRows (a var hoisted but not yet assigned broke the page on 2026-12-02).
var excludedSymbolsCache=new Set();
/// <summary>Replaces the cached exclusion set; when it changed, rebuilds the Top 4 group, the READY box and the Morning report. Called at load and after the Exclusions dialog refreshes.</summary>
function setExcludedSymbols(symbols){
 const next=new Set((symbols||[]).map(x=>String(x||"").trim().toUpperCase()).filter(Boolean));
 const prior=excludedSymbolsCache||new Set();
 const changed=next.size!==prior.size||[...next].some(x=>!prior.has(x));
 excludedSymbolsCache=next;if(!changed)return;
 try{renderOvernightShortlistPicker(Array.isArray(scannerData.imported)?scannerData.imported:[]);}catch{}
 try{updateOvernightShortlistMode();syncReadySymbolsFromTopFour();tidyReadyCards();if($("mode")?.value==="overnight")renderMorningReport();}catch{}
}
var CATALYST_BLOCKED_KEY="mcc.overnightCatalystBlocked.v1";
/// <summary>Reads the saved catalyst blocks ({SYMBOL:{date,reason}}), dropping any whose buy-session date has passed (America/New_York). Called by the Top 4 builders and the note.</summary>
function readCatalystBlocked(){
 let saved={};try{saved=JSON.parse(localStorage.getItem(CATALYST_BLOCKED_KEY)||"{}")||{};}catch{saved={};}
 let today="";try{today=new Intl.DateTimeFormat("en-CA",{timeZone:"America/New_York",year:"numeric",month:"2-digit",day:"2-digit"}).format(new Date());}catch{}
 const active={};
 for(const [symbol,entry] of Object.entries(saved)){if(entry&&typeof entry.date==="string"&&(!today||entry.date>=today))active[symbol]=entry;}
 return active;
}
function catalystBlockedSymbols(){return new Set(Object.keys(readCatalystBlocked()));}
/// <summary>
/// Records or lifts a catalyst block from one READY result: catalystState BLOCKED adds the symbol for that buy-session
/// day, any other catalystState lifts it (for example after the article was relabelled NON_MATERIAL). Returns true when
/// the saved set changed. Called by handleReadyResult.
/// </summary>
/// <summary>
/// Sends one block event (SET or LIFT) to the server log (POST /api/boring-overnight/operator-blocks), so blocks and their
/// reasons survive a browser reset and can be compared with Day 2 outcomes later (operator request 2026-12-02). Fire and
/// forget: a failure never changes the Top 4 and is only written to the console. Called by recordCatalystBlock and setManualCatalystBlock.
/// </summary>
function logBlockEvent(symbol,action,kind,source,buySessionDate,reason){
 const text=String(reason||"").slice(0,590);
 try{
  fetch("/api/boring-overnight/operator-blocks",{method:"POST",headers:{"Content-Type":"application/json",Accept:"application/json"},body:JSON.stringify({symbol,action,kind,source,buySessionDate,reason:text})})
   .then(response=>{if(!response.ok){console.warn("Block log not saved: HTTP "+response.status);return;}if(action==="SET")markBlockLogged(symbol,buySessionDate);})
   .catch(error=>console.warn("Block log not saved: "+error.message));
 }catch(error){console.warn("Block log not saved: "+error.message);}
}
/// <summary>Marks a saved block as written to the server log, so the page-load backfill does not send it again. Called by logBlockEvent after the server accepted a SET.</summary>
function markBlockLogged(symbol,buySessionDate){
 try{
  const all=JSON.parse(localStorage.getItem(CATALYST_BLOCKED_KEY)||"{}")||{};
  const entry=all[symbol];if(!entry||entry.date!==buySessionDate||entry.logged)return;
  entry.logged=true;localStorage.setItem(CATALYST_BLOCKED_KEY,JSON.stringify(all));
 }catch{}
}
/// <summary>
/// Sends every active block that was saved before the server log existed (or whose send failed) once, as source BACKFILL
/// (operator report 2026-12-02: the log was empty because earlier blocks never changed state). Called at page load.
/// </summary>
function backfillBlockLog(){
 const all=readCatalystBlocked();
 for(const [symbol,entry] of Object.entries(all)){
  if(entry.logged)continue;
  const kind=entry.manual?(entry.kind==="QUALIFICATION"?"OPERATOR_QUALIFICATION":"OPERATOR_NEGATIVE"):(entry.kind==="QUALIFICATION"?"QUALIFICATION":"CATALYST");
  logBlockEvent(symbol,"SET",kind,"BACKFILL",entry.date,entry.reason);
 }
}
function recordCatalystBlock(result){
 // 2026-12-02 (operator request, "Yes, remove WATCH"): a Qualification WATCH (gate state FAIL, for example "overnight move 3%+, too hot") leaves the Top 4 too.
 // 2026-12-02 (operator request): a Qualification BLOCKED symbol (for example price not above the 20-day SMA) also leaves
 // the Boring Top 4. It is stored with kind "QUALIFICATION" and lifts as soon as a re-check no longer shows it BLOCKED.
 const symbol=String(result?.symbol||"").toUpperCase();if(!symbol||!result?.buySessionDate)return false;
 const all=readCatalystBlocked();const had=all[symbol];
 // 2026-12-02: an operator "Mark catalyst negative" block is only lifted by the operator (Lift block), never by a re-check.
 if(had&&had.manual)return false;
 if(result.catalystState==="BLOCKED"){
  const gate=(result.gates||[]).find(g=>g.code==="CATALYST");
  const reason=String(gate?.detail||"catalyst check").slice(0,300);
  if(had&&had.date===result.buySessionDate&&had.reason===reason)return false;
  all[symbol]={date:result.buySessionDate,reason};
 }else if((result.gates||[]).some(g=>g.code==="QUALIFICATION"&&(g.state==="BLOCKED"||g.state==="FAIL"))){
  const gate=(result.gates||[]).find(g=>g.code==="QUALIFICATION");
  const reason=String(gate?.detail||"qualification check").replace(/^Qualification status (BLOCKED|WATCH)\.\s*/,"").slice(0,300);
  if(had&&had.date===result.buySessionDate&&had.reason===reason&&had.kind==="QUALIFICATION")return false;
  all[symbol]={date:result.buySessionDate,reason,kind:"QUALIFICATION"};
 }else{
  if(!had)return false;
  delete all[symbol];
 }
 try{localStorage.setItem(CATALYST_BLOCKED_KEY,JSON.stringify(all));}catch{}
 const now=all[symbol];
 if(now)logBlockEvent(symbol,"SET",now.kind==="QUALIFICATION"?"QUALIFICATION":"CATALYST","AUTO_READY_CHECK",now.date,now.reason);
 else if(had)logBlockEvent(symbol,"LIFT",had.kind==="QUALIFICATION"?"QUALIFICATION":"CATALYST","AUTO_READY_CHECK",had.date,"");
 return true;
}
/// <summary>
/// Writes "X looks like a Top 4, but it is BLOCKED due to today's catalyst(s)" for every blocked symbol that the plain
/// ranking would have put in the Top 4 (or that is in My Top 4), and which symbols fill the Top 4 now. Shown under the
/// Top 4 list, above the READY cards and in the Red Zone status line. Called after a block changes and after an import.
/// </summary>
function renderCatalystBlockedNote(){
 const blocked=readCatalystBlocked();
 const ranked=getBoringOvernightRankedRows().map(x=>String(x.symbol||"").trim().toUpperCase());
 const now=getBoringOvernightCandidateRows(4).map(x=>String(x.symbol||"").trim().toUpperCase());
 const lastIndex=now.length?ranked.indexOf(now[now.length-1]):ranked.length;
 const lines=[];
 for(const [symbol,entry] of Object.entries(blocked)){
  const index=ranked.indexOf(symbol);
  const manualMember=overnightShortlistMode==="manual"&&overnightManualSymbols.includes(symbol);
  if(!manualMember&&(index<0||index>lastIndex))continue;
  lines.push(symbol+" looks like a Top 4, but it is BLOCKED "+(entry.kind==="QUALIFICATION"?"by Qualification":"due to today's catalyst(s)")+" ("+entry.date+"): "+entry.reason);
 }
 for(const symbol of (excludedSymbolsCache||[])){const index=ranked.indexOf(symbol);if(index>=0&&index<=lastIndex+excludedSymbolsCache.size)lines.push(symbol+" looks like a Top 4, but it is on your Exclusions list");}
 let text=lines.join(" · ");
 if(text)text+=(overnightShortlistMode==="manual"?" My Top 4 is your own list, so nothing was replaced: change it yourself.":" Boring Top 4 now: "+(now.join(", ")||"none")+". Re-check to lift a block once the cause is gone (for a catalyst block, label the article NON_MATERIAL or IRRELEVANT first).");
 const placeAt=(id,after)=>{let node=$(id);if(!node&&after){node=document.createElement("p");node.id=id;node.className="notice overnight-blocked-note";node.setAttribute("role","status");after.insertAdjacentElement("afterend",node);}if(node){node.textContent=text;node.hidden=!text;}};
 placeAt("overnightBlockedNote",null);
 const top=$("overnightMccTopFourDisplay");if(top)placeAt("overnightBlockedNoteTop",top);
 return text;
}
function renderOvernightRedZone(){
 const grid=$("redZoneGrid");if(!grid)return;const state=readRedZoneState(),rows=Array.isArray(scannerData.imported)?scannerData.imported:[],bySymbol=new Map(rows.map(item=>[String(item.symbol||"").toUpperCase(),item])),dismissed=new Set(state.dismissed||[]);
 const automatic=getBoringOvernightCandidateRows(20).filter(item=>!dismissed.has(String(item.symbol||"").toUpperCase())).slice(0,4),selected=state.mode==="manual"?state.pinned.map(symbol=>bySymbol.get(symbol)||{symbol,score:"DATA?",overnightMetrics:{}}):automatic;
 const ranked=selected.filter((item,index,all)=>all.findIndex(x=>String(x.symbol||"").toUpperCase()===String(item.symbol||"").toUpperCase())===index).slice(0,4);
 const title=$("mcc-static-0072-h2");if(title)title.textContent="Boring Overnight Shortlist";const subtitle=$("reportSubtitle");if(subtitle)subtitle.textContent=state.mode==="manual"?"Manual shortlist · pinned symbols in saved order. Missing historical metrics remain DATA?.":"Automatic shortlist · existing historical scanner checks, ranked by median ON, then win rate and distribution consistency. Extreme current gaps are excluded from this display shortlist. Research only; not trade permission.";
 const eyebrow=document.querySelector("#red-zone .eyebrow");if(eyebrow)eyebrow.textContent="BORING OVERNIGHT · HISTORICAL SHORTLIST";const modeButton=$("toggleRedZoneMode");if(modeButton){modeButton.textContent=state.mode==="manual"?"Mode: Manual":"Mode: Automatic";modeButton.setAttribute("aria-pressed",String(state.mode==="manual"));modeButton.title="Automatic mode shows the boring-profile shortlist; manual mode shows pinned symbols.";}
 const topCount=$("morningTopCount");if(topCount)topCount.textContent=String(ranked.length);
 const cards=ranked.map((item,index)=>{const m=item.overnightMetrics||{},card=document.createElement("article");card.className="redzone-card overnight-redzone-card";const top=document.createElement("div");top.className="redzone-card-top";const rank=document.createElement("span");rank.className="rank-pill";rank.textContent="#"+(index+1);const status=document.createElement("span");status.className="chip";status.textContent=state.mode==="manual"?"MANUAL · REVIEW":"SHORTLISTED · REVIEW";top.append(rank,status);const symbol=document.createElement("h3");symbol.textContent=item.symbol;const score=document.createElement("div");score.className="redzone-score";score.textContent="Overnight Score: "+(item.score??"DATA?");const metrics=document.createElement("dl");metrics.className="overnight-redzone-metrics";for(const [label,value] of [["ON Win",m.onWin],["20D Avg ON",m.avgOn],["Median ON",m.medianOn],["5D ON",m.fiveDayOn],["ON Momentum",m.onMomentum],["Current ON",m.currentOn],["Above 20 SMA",m.above20Sma]]){const wrap=document.createElement("div"),dt=document.createElement("dt"),dd=document.createElement("dd");dt.textContent=label;dd.textContent=value??"DATA?";wrap.append(dt,dd);metrics.append(wrap);}const actions=document.createElement("div");actions.className="redzone-actions";const focus=document.createElement("button");focus.type="button";focus.className="quiet-button";focus.textContent="Open in Main Chart";focus.addEventListener("click",()=>{const input=$("symbol");if(input){input.value=item.symbol;input.dispatchEvent(new Event("change",{bubbles:true}));input.scrollIntoView({behavior:"smooth",block:"center"});}});const manage=document.createElement("button");manage.type="button";manage.className="quiet-button";manage.textContent=state.mode==="manual"?"Remove pin":"Dismiss";manage.addEventListener("click",()=>{const current=readRedZoneState(),ticker=String(item.symbol).toUpperCase();if(current.mode==="manual")current.pinned=current.pinned.filter(x=>x!==ticker);else current.dismissed=[...new Set([...current.dismissed,ticker])];writeRedZoneState(current);});actions.append(focus,manage);card.append(top,symbol,score,metrics,actions);return card;});
 grid.replaceChildren(...(cards.length?cards:[Object.assign(document.createElement("article"),{className:"redzone-empty",textContent:rows.length?"No candidates meet the boring-profile shortlist rules. Review imported metrics and qualification.":"Import an Overnight Scanner CSV above to populate this shortlist."})]));previousRedZoneSymbols=new Set(ranked.map(x=>String(x.symbol||"").toUpperCase()));const status=$("redZoneManageStatus");if(status)status.textContent=ranked.length?"Boring Overnight shortlist: "+ranked.map(x=>x.symbol).join(", ")+". Intraday V2 permission and 5M/1M execution are not used in this workspace.":"No boring-profile candidates currently meet the shortlist display rules.";if(status){const blockedNote=renderCatalystBlockedNote();if(blockedNote)status.textContent+=" "+blockedNote;}
}
function renderMorningReport(){
 if($("mode")?.value==="overnight"){renderOvernightRedZone();renderRedZoneExtendedNote();return;}
 const grid=$("redZoneGrid");if(!grid)return;
 // Restore the intraday Red Zone heading; renderOvernightRedZone() rewrites it when the Overnight workspace is shown.
 const intradayEyebrow=document.querySelector("#red-zone .eyebrow");if(intradayEyebrow)intradayEyebrow.textContent="TOP CANDIDATES · MULTI-PANE MONITOR";
 const intradayTitle=$("mcc-static-0072-h2");if(intradayTitle)intradayTitle.textContent="Red Zone";
 const intradayStatus=$("redZoneManageStatus");if(intradayStatus&&/boring/i.test(intradayStatus.textContent))intradayStatus.textContent="Red Zone shows up to four symbols from your imported TOS watchlist or pins. Technical card assessments refresh every 15 seconds.";
 redZoneAssessmentRefreshers=[];
 const group=$("scannerGroup")?.value||"momentum";
 const sourceRows=Array.isArray(scannerData[group])?scannerData[group]:[];
 const state=readRedZoneState();
 const bySymbol=new Map(sourceRows.filter(x=>x&&x.symbol).map(x=>[String(x.symbol).toUpperCase(),x]));
 const pinnedRows=state.pinned.map(symbol=>bySymbol.get(symbol)||({symbol,score:"DATA?",status:"MANUAL — REVIEW",extension:"DATA?",freshness:"UNKNOWN",reason:"Manually pinned candidate. Source data, 5M Permission, and 1M execution are not established."}));
 // INTRADAY MOMENTUM (2026-11-16): imported rows are the operator's TOS watchlist. They are NOT filtered by the
 // Boring Overnight historical rules (that filter left the intraday Red Zone empty for a normal watchlist export).
 // Rows with a numeric Score column sort first by score; rows without one keep the TOS watchlist order.
 const originalIndex=new Map(sourceRows.map((row,index)=>[row,index]));
 const sortedRows=sourceRows.slice().sort((a,b)=>{
  // Phase-aware feed (opt-in): BACK IN RANGE Morning leaders first.
  const pa=Number(a.phasePriority)||0,pb=Number(b.phasePriority)||0;
  if(pa!==pb)return pb-pa;
  const sa=Number(a.score),sb=Number(b.score);
  if(Number.isFinite(sa)!==Number.isFinite(sb))return Number.isFinite(sb)-Number.isFinite(sa);
  const av=Number.isFinite(sa)?(group==="live"?Math.abs(sa):sa):-Infinity;
  const bv=Number.isFinite(sb)?(group==="live"?Math.abs(sb):sb):-Infinity;
  return bv-av||(originalIndex.get(a)-originalIndex.get(b));
 });
 const dismissed=new Set(state.dismissed);
 const pinnedSet=new Set(state.pinned);
 const automaticRows=sortedRows.filter(item=>{const sym=String(item.symbol||"").toUpperCase();return !dismissed.has(sym)&&(!redZoneExtended.has(sym)||pinnedSet.has(sym));});
 renderRedZoneExtendedNote();
 const ranked=(state.mode==="manual"
  ? pinnedRows
  : automaticRows)
  .filter((item,index,all)=>all.findIndex(x=>String(x.symbol||"").toUpperCase()===String(item.symbol||"").toUpperCase())===index)
  .slice(0,4);
 const modeButton=$("toggleRedZoneMode");
 if(modeButton){
  modeButton.textContent=state.mode==="manual"?"Mode: Manual":"Mode: Automatic";
  modeButton.setAttribute("aria-pressed",String(state.mode==="manual"));
  modeButton.title=state.mode==="manual"?"Showing pinned symbols in saved order.":"Showing top scanner-score preview; this is not a calibrated Opportunity Quality ranking.";
 }
 const currentSymbols=new Set(ranked.map(item=>String(item.symbol||"").toUpperCase()).filter(Boolean));
 if(previousRedZoneSymbols&&!suppressNextRedZoneAlert&&redZoneSoundEnabled){
  const added=[...currentSymbols].filter(symbol=>!previousRedZoneSymbols.has(symbol));
  if(added.length){playRedZoneAlert("newSymbol");const soundButton=$("toggleRedZoneSound");if(soundButton)soundButton.title="New Red Zone priority stock: "+added.join(", ");}
 }
 previousRedZoneSymbols=currentSymbols;suppressNextRedZoneAlert=false;
 const topCount=$("morningTopCount");if(topCount)topCount.textContent=String(ranked.length);
 $("reportSubtitle").textContent=state.mode==="manual"
  ?"Manual mode · pinned symbols in your saved order · pins and dismissals are preserved when switching modes."
  :(group==="imported"?"Automatic preview · first four of your imported TOS watchlist (by a Score column when the file has one, otherwise in watchlist order) · use 4.1 Rank quality pool for a live ranking · not trade permission.":"Automatic preview · sorted by supplied scanner score · NOT a calibrated live Opportunity Quality rank.");
 grid.replaceChildren(...(ranked.length?ranked.map((item,index)=>{
  const card=document.createElement("article");card.className="redzone-card";
  card.dataset.symbol=String(item.symbol||"").toUpperCase();card.dataset.baseIndex=String(index);
  const top=document.createElement("div");top.className="redzone-card-top";
  const rank=document.createElement("span");rank.className="rank-pill";rank.textContent="#"+(index+1);
  const status=document.createElement("span");status.className="chip";status.textContent=item.status||"DATA?";
  // 2026-11-30: the 2.a Hot score for this symbol, shown only (the card order does not use it).
  const hotNow=autoScanCandidateFor(item.symbol)?.hot,hotChip=hotScoreChip(hotNow);hotChip.dataset.symbol=String(item.symbol||"").toUpperCase();
  observeRedZoneHot(item.symbol,hotNow);
  top.append(rank,status,hotChip);
  const symbol=document.createElement("h3");symbol.textContent=item.symbol||"UNKNOWN";
  const banner=document.createElement("div");banner.className="redzone-state-banner state-tone-data";banner.setAttribute("aria-live","polite");
  const bannerLabel=document.createElement("strong");bannerLabel.textContent="LOADING STATE…";const bannerHint=document.createElement("span");bannerHint.textContent="Requesting live 1M/5M assessment.";banner.append(bannerLabel,bannerHint);
  card.classList.add("card-tone-data");
  const score=document.createElement("div");score.className="redzone-score score-unknown";score.textContent="V2 5M score: LOADING live assessment…";
  const ext=document.createElement("p");ext.textContent="Extension: loading live 1M bars…";
  const fresh=document.createElement("p");fresh.textContent="Freshness: requesting 1M/5M source timestamps…";
  const participation=document.createElement("p");participation.className="redzone-participation unknown";participation.textContent="5M participation: loading same-slot RVOL…";
  const reason=document.createElement("p");reason.className="redzone-reason";renderRedZoneReason(reason,item);
  const gate=document.createElement("div");gate.className="gate-warning";gate.textContent="5M Permission: loading · 1M execution: loading";
  const chart=document.createElement("div");chart.className="redzone-sparkline";chart.textContent="Loading 1M price…";
  const actions=document.createElement("div");actions.className="redzone-actions";
  const focusButton=document.createElement("button");focusButton.type="button";focusButton.className="quiet-button";focusButton.textContent="Open in Main Chart";
  const manageButton=document.createElement("button");manageButton.type="button";manageButton.className="quiet-button";manageButton.textContent=state.mode==="manual"?"Remove pin":"Dismiss";
  manageButton.addEventListener("click",event=>{
   event.stopPropagation();
   const current=readRedZoneState(),ticker=String(item.symbol||"").toUpperCase();
   if(current.mode==="manual")current.pinned=current.pinned.filter(x=>x!==ticker);
   else current.dismissed=[...new Set([...current.dismissed,ticker])];
   writeRedZoneState(current);
  });
  const heldButton=document.createElement("button");heldButton.type="button";heldButton.className="quiet-button held-toggle";
  const heldNow=readHeldSymbols().has(String(item.symbol||"").toUpperCase());
  heldButton.textContent=heldNow?"HOLDING · click to clear":"Mark holding";heldButton.setAttribute("aria-pressed",String(heldNow));
  heldButton.title="Tell MCC you hold this stock so the card shows sell-side states (RUNNER, RUNNER WANING, PREPARE TO SELL, SELL). Stored in this browser only; MCC has no broker position data.";
  heldButton.addEventListener("click",event=>{
   event.stopPropagation();
   const next=heldButton.getAttribute("aria-pressed")!=="true";
   setHeldSymbol(item.symbol,next);
   heldButton.textContent=next?"HOLDING · click to clear":"Mark holding";heldButton.setAttribute("aria-pressed",String(next));
   void updateRedZoneCardAssessment(item.symbol,status,score,ext,fresh,participation,reason,gate,chart);
  });
  actions.append(heldButton,focusButton,manageButton);
  card.append(top,symbol,banner,score,ext,fresh,participation,reason,chart,gate,actions);
  redZoneAssessmentRefreshers.push(()=>updateRedZoneCardAssessment(item.symbol,status,score,ext,fresh,participation,reason,gate,chart));
  void updateRedZoneCardAssessment(item.symbol,status,score,ext,fresh,participation,reason,gate,chart);
  card.tabIndex=0;card.setAttribute("role","button");card.setAttribute("aria-label","Focus "+(item.symbol||"candidate")+" price chart");
  const focus=()=>{const selector=$("symbol");if(selector&&item.symbol){if(selector.tagName==="SELECT"){let option=[...selector.options].find(o=>o.value===item.symbol);if(!option){option=document.createElement("option");option.value=item.symbol;option.textContent=item.symbol;selector.append(option);}}selector.value=item.symbol;render();refreshFocusedPriceChart();}};
  focusButton.addEventListener("click",event=>{event.stopPropagation();focus();});
  card.addEventListener("click",focus);card.addEventListener("keydown",event=>{if(event.key==="Enter"||event.key===" "){event.preventDefault();focus();}});
  return card;
 }):[Object.assign(document.createElement("article"),{className:"redzone-empty",textContent:"No candidate rows available. Import a CSV or select a demo scanner group."})]));
 orderRedZoneCards();
}
$("toggleRedZoneMode")?.addEventListener("click",()=>{
 const state=readRedZoneState();
 state.mode=state.mode==="manual"?"automatic":"manual";
 suppressNextRedZoneAlert=true;
 writeRedZoneState(state);
 const status=$("redZoneManageStatus");
 if(status)status.textContent=state.mode==="manual"
  ?"Manual mode enabled. Red Zone now shows only your pinned symbols in saved order. Add a ticker with Pin to Red Zone."
  :"Automatic mode enabled. Red Zone shows the top four supplied scanner-score candidates after historical gates; live Opportunity Quality is diagnostic and not yet the ranker.";
});
$("populateScannerTop20")?.addEventListener("click",()=>{
 const symbols=getOvernightTopSymbols(20),input=$("apiScanSymbols");if(input&&symbols.length)input.value=symbols.join(",");
 const status=$("scannerSource");if(status)status.textContent=symbols.length?"Scanner Workbench populated with "+symbols.length+" unique symbols sorted by Overnight Score.":"Import an Overnight Scanner CSV first.";
});
$("scannerGroup")?.addEventListener("change",()=>{suppressNextRedZoneAlert=true;renderMorningReport();});
$("redZoneAddForm")?.addEventListener("submit",event=>{
 event.preventDefault();
 const input=$("redZoneAddSymbol"),ticker=(input?.value||"").trim().toUpperCase();
 if(!/^[A-Z][A-Z0-9.-]{0,7}$/.test(ticker)){ $("redZoneManageStatus").textContent="Enter a valid ticker symbol."; return; }
 const state=readRedZoneState();
 state.pinned=[...new Set([...state.pinned,ticker])];
 state.dismissed=state.dismissed.filter(x=>x!==ticker);
 writeRedZoneState(state);
 input.value="";
 $("redZoneManageStatus").textContent=ticker+" pinned to Red Zone. Missing evidence remains DATA? until supplied.";
});
$("restoreRedZone")?.addEventListener("click",()=>{
 const state=readRedZoneState();const restored=state.dismissed.length;state.dismissed=[];writeRedZoneState(state);
 $("redZoneManageStatus").textContent="Restored "+restored+" dismissed symbols. Red Zone repopulated from the selected scanner group.";
});
$("clearRedZoneCandidates")?.addEventListener("click",()=>{
 const group=$("scannerGroup")?.value||"momentum";
 const rows=Array.isArray(scannerData[group])?scannerData[group]:[];
 const symbols=[...new Set(rows.map(item=>String(item?.symbol||"").trim().toUpperCase()).filter(Boolean))];
 const state=readRedZoneState();
 state.dismissed=[...new Set([...state.dismissed,...symbols])];
 state.pinned=state.pinned.filter(symbol=>!symbols.includes(String(symbol).toUpperCase()));
 writeRedZoneState(state);
 $("redZoneManageStatus").textContent="Cleared "+symbols.length+" symbols from this scanner group. Use Restore dismissed / repopulate to bring eligible candidates back.";
});
$("refreshRedZone")?.addEventListener("click",()=>{
 renderMorningReport();refreshFocusedPriceChart();
 $("redZoneManageStatus").textContent="Red Zone refreshed from the currently selected scanner group. Use Refresh Alpaca market movers to retrieve new provider discoveries.";
});
/// <summary>
/// A "Back to the Red Zone 4" button: closes the 4.1 ranking box (results are kept; click its title to reopen) and
/// scrolls to the four Red Zone cards. Called twice per ranking (top and bottom of the list).
/// </summary>
function poolRankingBackButton(){
 const b=document.createElement("button");b.type="button";b.className="quiet-button pool-ranking-back";b.textContent="↓ Back to the Red Zone 4 (hide ranking)";
 // Instant scroll after the box closes, to the closed box's title (the 4 cards sit just below it); the 160 px offset
 // keeps it clear of the sticky header.
 b.addEventListener("click",()=>{const d=$("opportunityPoolRankingDetails");if(d)d.open=false;const anchor=d||$("redZoneGrid");if(anchor)window.scrollTo({top:Math.max(0,anchor.getBoundingClientRect().top+window.scrollY-160),behavior:"auto"});});
 return b;
}
$("opportunityPoolRankingDetails")?.addEventListener("toggle",event=>{
 const summary=$("opportunityPoolRankingSummary");if(!summary||!/click to (hide|show)$/.test(summary.textContent))return;
 summary.textContent=summary.textContent.replace(/click to (hide|show)$/,event.currentTarget.open?"click to hide":"click to show");
});
$("rankOpportunityPool")?.addEventListener("click",async()=>{
 const status=$("opportunityPoolRankingStatus"),host=$("opportunityPoolRanking"),button=$("rankOpportunityPool");
 const imported=Array.isArray(scannerData.imported)?scannerData.imported:[];
 if(!imported.length){if(status)status.textContent="Import a Thinkorswim scanner CSV before ranking the explicit candidate pool.";return;}
 const ordered=imported.slice().sort((a,b)=>{
  const av=Number(a.score),bv=Number(b.score);
  return (Number.isFinite(bv)?bv:-Infinity)-(Number.isFinite(av)?av:-Infinity);
 });
 const symbols=[...new Set(ordered.map(row=>String(row.symbol||"").trim().toUpperCase()).filter(Boolean))].slice(0,50);
 if(!symbols.length){if(status)status.textContent="No valid symbols were found in the imported scanner pool.";return;}
 if(button)button.disabled=true;
 if(status)status.textContent="Assessing "+symbols.length+" candidate(s) with bounded API concurrency. This may take a while.";
 if(host)host.replaceChildren();
 // 2026-11-30 (operator request): the ranking sits in a collapsible box so the 4 Red Zone cards are one click away.
 const details=$("opportunityPoolRankingDetails"),summary=$("opportunityPoolRankingSummary");
 if(details){details.hidden=false;details.open=true;}
 if(summary)summary.textContent="4.1 Quality ranking · running…";
 try{
  const response=await fetch("/api/market-data/opportunity-quality/rank?symbols="+encodeURIComponent(symbols.join(",")),{cache:"no-store",headers:{Accept:"application/json"}});
  const payload=await response.json();
  if(!response.ok)throw new Error(payload.detail||payload.title||payload.error||("HTTP "+response.status));
  const ranked=Array.isArray(payload.ranked)?payload.ranked:[];
  const cards=ranked.map(item=>{
   const card=document.createElement("article");card.className="catalyst-review-card";
   const title=document.createElement("strong");title.textContent="#"+item.rank+" · "+item.symbol+" · "+(item.displayLabel||item.classification||"QUALITY — UNKNOWN");
   const metrics=document.createElement("p");metrics.className="muted small";
   const value=x=>x==null?"DATA?":Number(x).toFixed(2);
   metrics.textContent="RVOL "+value(item.relativeVolume)+" · 30×1M range/ATR "+value(item.recentRangeInAtr)+" · prior-high distance/ATR "+value(item.resistanceDistanceInAtr)+" · 1M entry "+(item.entryAllowed==null?"UNKNOWN":item.entryAllowed?"READY":"NOT READY");
   // Reason codes as colour-coded chips: red = blocks the candidate, grey = data missing/stale/after hours,
   // amber = caution (weakens the setup), green = supportive. Unknown codes stay neutral.
   const reasons=document.createElement("p");reasons.className="small reason-chips";
   const reasonList=item.reasons||[];
   if(!reasonList.length)reasons.textContent="No reason codes returned.";
   reasonList.forEach(code=>{const chip=document.createElement("span");chip.className="reason-chip reason-"+qualityReasonTone(code);chip.textContent=code;chip.title=qualityReasonTitle(code);reasons.append(chip);});
   title.classList.add("quality-title","quality-"+String(item.status||item.classification||"UNKNOWN").replace(/[^A-Za-z]/g,"").toUpperCase());
   const stamp=x=>x?new Date(x).toLocaleTimeString("en-US",{timeZone:"America/Phoenix",hour:"numeric",minute:"2-digit",second:"2-digit"})+" AZ":"UNKNOWN";
   const provenance=document.createElement("p");provenance.className="muted small";
   provenance.textContent="Source "+(item.provider||"UNKNOWN")+" / "+(item.feed||"UNKNOWN")+" · 1M bar "+stamp(item.oneMinuteSourceTimestampUtc)+" · 5M bar "+stamp(item.fiveMinuteSourceTimestampUtc)+" · evaluated "+stamp(item.evaluatedAtUtc)+(item.excluded?" · EXCLUSION WATCHLIST — BLOCKED":"");
   card.append(title,metrics,reasons,provenance);return card;
  });
  const legend=document.createElement("p");legend.className="small reason-chips reason-legend";
  [["blocked","Blocks"],["data","Data missing / stale / after hours"],["caution","Caution"],["good","Supportive"]].forEach(([tone,label])=>{const chip=document.createElement("span");chip.className="reason-chip reason-"+tone;chip.textContent=label;legend.append(chip);});
  const backTop=poolRankingBackButton(),backBottom=poolRankingBackButton();
  if(host)host.replaceChildren(backTop,...(cards.length?[legend,...cards]:[Object.assign(document.createElement("p"),{className:"muted small",textContent:"No ranking results returned."})]),backBottom);
  if(summary)summary.textContent="4.1 Quality ranking · "+ranked.length+" ranked at "+new Date().toLocaleTimeString("en-US",{timeZone:"America/Phoenix",hour:"numeric",minute:"2-digit"})+" AZ · click to "+(details?.open===false?"show":"hide");
  if(status)status.textContent="Ranked "+ranked.length+" of "+imported.length+" imported symbols ("+(payload.excludedCount??0)+" excluded, "+(payload.dataUnknownCount??0)+" DATA?"+(payload.exclusionListChecked===false?"; EXCLUSION LIST NOT CHECKED: "+(payload.exclusionError||"unknown error"):"")+"). Pool scope: top "+symbols.length+" by imported Overnight Score. Diagnostic ordering only; not calibrated, not market-wide, and never overrides 5M/1M eligibility. DATA? candidates remain visible.";
 }catch(error){if(status)status.textContent="Opportunity Quality ranking failed: "+error.message;if(summary)summary.textContent="4.1 Quality ranking · failed (see the line above)";}
 finally{if(button)button.disabled=false;}
});
/// PURPOSE: Colour tone for an Opportunity Quality reason code (blocked, data, caution, good, neutral).
/// WHEN CALLED: Rendering each ranking card's reason chips.
function qualityReasonTone(code){
 const c=String(code||"");
 if(c==="EXCLUDED_WATCHLIST"||c==="EntryNotEligible")return "blocked";
 if(c==="DataMissing"||c==="DataStale"||c==="OutsideRegularSession")return "data";
 if(["LowRelativeVolume","MomentumNotConfirmed","LimitedRecentRange","ResistanceTooClose","EntryExtended","ExecutionEventInactive"].includes(c))return "caution";
 if(["StrongParticipation","MomentumConfirmed","AdequateMovementCapacity"].includes(c))return "good";
 return "neutral";
}
/// PURPOSE: Plain-English tooltip for a reason code.
/// WHEN CALLED: Rendering each reason chip.
function qualityReasonTitle(code){
 return ({EXCLUDED_WATCHLIST:"On your exclusion watchlist — blocked",EntryNotEligible:"V2 entry not eligible",DataMissing:"Required bars or metrics missing",DataStale:"Latest bars are too old",OutsideRegularSession:"Outside the regular session",LowRelativeVolume:"Relative volume below the threshold",MomentumNotConfirmed:"1M momentum not confirmed",LimitedRecentRange:"Little recent range relative to ATR",ResistanceTooClose:"Prior high is close above",EntryExtended:"Price is extended from its base",ExecutionEventInactive:"No active 1M execution event",StrongParticipation:"Strong relative volume",MomentumConfirmed:"1M momentum confirmed",AdequateMovementCapacity:"Room to move relative to ATR"})[code]||"Reason code";
}
renderMorningReport();


// Provider comparison now calls the same-origin API. Keys never enter browser code.
// Initialize the date before other dashboard rendering can fail. A date input accepts YYYY-MM-DD,
// not the datetime-local value returned by phoenixLocalInput().
const providerDateInput = $("providerDate");
if (providerDateInput && !providerDateInput.value) {
 const p = phoenixParts(new Date());
 providerDateInput.value = p.year + "-" + p.month + "-" + p.day;
}
const providerCompareButton = $("providerCompareRun");
const formatBar = bar => bar ? new Date(bar.timestamp).toLocaleString("en-US", {timeZone:"America/Phoenix", hour12:false}) + " Arizona · O " + bar.open + " H " + bar.high + " L " + bar.low + " C " + bar.close + " · V " + bar.volume : "DATA?";
function renderProviderResult(prefix, result) {
 const connection = $(prefix + "Connection"), latest = $(prefix + "Latest"), coverage = $(prefix + "Coverage"), recovery = $(prefix + "Recovery");
 if (!result) { connection.textContent = "NO RESPONSE"; latest.textContent = "DATA?"; coverage.textContent = "UNKNOWN"; recovery.textContent = "NOT TESTED"; return; }
 connection.textContent = result.configured ? (result.error ? "REQUEST FAILED" : "REQUEST COMPLETED") : "NOT CONFIGURED";
 latest.textContent = result.latestBar ? formatBar(result.latestBar) : (result.error || "DATA?");
 coverage.textContent = result.barCount + " bars · " + result.gapCount + " observed timestamp gaps · " + result.duplicateTimestampCount + " duplicate timestamps";
 recovery.textContent = result.error ? "NOT VERIFIED: " + result.error : "Historical REST request only; reconnect/backfill not tested";
}
providerCompareButton?.addEventListener("click", async () => {
 const symbol = ($("providerSymbol")?.value || "").trim().toUpperCase();
 const interval = $("providerInterval")?.value || "1m";
 const date = $("providerDate")?.value || "";
 if (!/^[A-Z][A-Z0-9.-]{0,7}$/.test(symbol) || !/^\d{4}-\d{2}-\d{2}$/.test(date)) {
  $("providerCompareNotice").textContent = "Invalid test inputs. Enter a valid ticker and date.";
  return;
 }
 const from = new Date(date + "T00:00:00-07:00"), to = new Date(date + "T23:59:59.999-07:00");
 const params = new URLSearchParams({symbol, timeframe: interval, from: from.toISOString(), to: to.toISOString()});
 $("providerCompareNotice").textContent = "Requesting the same UTC window from configured providers…";
 providerCompareButton.disabled = true;
 try {
  const response = await fetch("/api/market-data/compare?" + params.toString(), {headers: {Accept:"application/json"}});
  const data = await response.json();
  if (!response.ok) throw new Error(data.error || ("HTTP " + response.status));
  const alpaca = data.results.find(item => item.provider === "Alpaca");
  const massive = data.results.find(item => item.provider === "Massive");
  renderProviderResult("alpaca", alpaca); renderProviderResult("massive", massive);
  const rows = [
   ["Request", symbol + " · " + interval + " · " + date, symbol + " · " + interval + " · " + date],
   ["Connection / request", alpaca?.error || (alpaca?.configured ? "REQUEST COMPLETED" : "NOT CONFIGURED"), massive?.error || (massive?.configured ? "REQUEST COMPLETED" : "NOT CONFIGURED")],
   ["Bars received", String(alpaca?.barCount ?? "DATA?"), String(massive?.barCount ?? "DATA?")],
   ["New raw observations persisted", String(alpaca?.persistedObservationCount ?? "DATA?"), String(massive?.persistedObservationCount ?? "DATA?")],
   ["First observation", formatBar(alpaca?.firstBar), formatBar(massive?.firstBar)],
   ["Latest observation", formatBar(alpaca?.latestBar), formatBar(massive?.latestBar)],
   ["Observed timestamp gaps", String(alpaca?.gapCount ?? "DATA?"), String(massive?.gapCount ?? "DATA?")],
   ["Duplicate timestamps", String(alpaca?.duplicateTimestampCount ?? "DATA?"), String(massive?.duplicateTimestampCount ?? "DATA?")],
   ["Reconnect / backfill", "NOT TESTED", "NOT TESTED"],
   ["Source entitlement / license", "NOT VERIFIED", "NOT VERIFIED"]
  ];
  $("providerComparisonRows").replaceChildren(...rows.map(([field,a,b]) => {
   const tr = document.createElement("tr");
   for (const value of [field,a,b]) { const td = document.createElement("td"); td.textContent = value; tr.append(td); }
   return tr;
  }));
  $("providerCompareNotice").textContent = data.interpretation + " Window: " + data.from + " to " + data.to + ".";
 } catch (error) {
  $("providerCompareNotice").textContent = "API comparison failed: " + error.message + ". Check that the dashboard is served by MomentumCommandCenterV2.API and inspect /api/providers/status.";
 } finally { providerCompareButton.disabled = false; }
});

async function loadProviderStatus() {
 const setText = (id, value) => { const node = $(id); if (node) node.textContent = value; };
 try {
  const response = await fetch("/api/providers/status", {cache:"no-store",headers:{Accept:"application/json"}});
  if (!response.ok) throw new Error("HTTP " + response.status);
  const data = await response.json();
  const alpaca = data.find(item => item.provider === "Alpaca"), massive = data.find(item => item.provider === "Massive");
  for (const [prefix, provider] of [["alpaca", alpaca], ["massive", massive]]) {
   if (!provider) continue;
   setText(prefix + "Connection", provider.validated ? "CONNECTED · DATA RETURNED" : (provider.configured ? "CONFIGURED · NOT YET VALIDATED" : "NOT CONFIGURED"));
   const validation = provider.lastSuccessfulDataValidationUtc
    ? new Date(provider.lastSuccessfulDataValidationUtc).toLocaleString("en-US", {timeZone:"America/Phoenix"})
    : "No successful non-empty response in this API process";
   const bars = provider.lastSuccessfulDataValidationBarCount ?? 0;
   setText(prefix + "Latest", provider.validated
    ? bars + " bars returned · last validated " + validation
    : "No successful non-empty response · " + validation);
   setText(prefix + "Coverage", "Not measured by status endpoint; run a date-window comparison");
   setText(prefix + "Recovery", "Historical REST only · collector/restart state loading…");
   const caps = (provider.capabilities || []).join("; ");
   const feedMatch = caps.match(/Configured feed: ([^;]+)/i);
   const configuredFeed = provider.configuredFeed || feedMatch?.[1];
   if (prefix === "alpaca" && configuredFeed) {
    const feedNode = document.querySelector("#alpacaTitle")?.closest(".provider-card")?.querySelector(".provider-card-heading .chip");
    if (feedNode) feedNode.textContent = "Configured feed: " + configuredFeed.toUpperCase();
   }
  }
  try {
   const collectorResponse = await fetch("/api/market-data/collector/status", {cache:"no-store",headers:{Accept:"application/json"}});
   if (collectorResponse.ok) {
    const collector = await collectorResponse.json();
    const summary = collector.enabled
     ? "Collector cycles " + collector.cycles + " · new observations " + collector.newlyPersistedObservations + " · last-cycle errors " + collector.lastCycleErrors
     : "Collector disabled · configure MarketData:Collector:Symbols";
    setText("alpacaRecovery", summary + " · restart recovery still needs a controlled test");
   }
  } catch { setText("alpacaRecovery", "Collector status unavailable"); }
 } catch {
  setText("alpacaConnection", "API NOT CONNECTED (static preview or API unavailable)");
  setText("alpacaLatest", "DATA NOT LOADED");
  setText("alpacaCoverage", "Not measured");
  setText("alpacaRecovery", "Not run");
  setText("massiveConnection", "API NOT CONNECTED (static preview or API unavailable)");
  setText("massiveLatest", "DATA NOT LOADED");
  setText("massiveCoverage", "Not measured");
  setText("massiveRecovery", "Not run");
 }
}
loadProviderStatus();

async function ensureMinuteBarSubscription(symbol){
 const ticker=String(symbol||"").trim().toUpperCase();
 if(!/^[A-Z0-9.-]{1,8}$/.test(ticker)||requestedMinuteBarSymbols.has(ticker))return;
 requestedMinuteBarSymbols.add(ticker);
 try{
  const response=await fetch("/api/market-data/stream/subscribe?symbol="+encodeURIComponent(ticker),{method:"POST",cache:"no-store",headers:{Accept:"application/json"}});
  if(!response.ok)throw new Error("HTTP "+response.status);
  const result=await response.json();
  if(!result.accepted&&result.state!=="DISABLED"&&result.state!=="MISCONFIGURED")requestedMinuteBarSymbols.delete(ticker);
 }catch(error){/* REST assessment remains the fallback when streaming is unavailable. */}
}
async function loadMinuteBarStreamStatus(){
 const node=$("streamStatus");if(!node)return;
 try{
  const response=await fetch("/api/market-data/stream/status",{cache:"no-store",headers:{Accept:"application/json"}});
  if(!response.ok)throw new Error("HTTP "+response.status);
  const state=await response.json();
  const selected=$("symbol")?.value;
  if(state.enabled&&selected)void ensureMinuteBarSubscription(selected);
  const subscribed=state.subscribedSymbols||[],barStats=state.barsBySymbol||{};
  node.textContent=!state.enabled?"WS OFF":state.connected
   ?"WS OK · "+(state.feed||"feed")+" · "+subscribed.length+" subs · "+(state.persistedBars??0)+" bars"
   :"WS "+(state.state||"UNKNOWN");
  const perSymbol=Object.entries(barStats).map(([ticker,info])=>ticker+" "+info.barCount+" bars · "+(info.lastBarUtc||"no bar")).join("; ");
  node.title="MCC dynamically subscribes the selected symbol and Red Zone candidates. Configured symbols are only the initial seed. Acknowledged: "+(subscribed.join(", ")||"none")+" · Per-symbol bars: "+(perSymbol||"none yet")+" · Last stream bar: "+(state.lastBarUtc||"none")+(state.lastError?" · Last error: "+state.lastError:"");
 }catch(error){node.textContent="WS minute bars: STATUS UNAVAILABLE";node.title=error.message;}
}
void loadMinuteBarStreamStatus();

let morningBriefCache=null,morningBriefLoadedAt=0,morningBriefRequest=null;
async function loadMorningBrief(force=false) {
 if(!force&&morningBriefCache&&Date.now()-morningBriefLoadedAt<60000)return morningBriefCache;
 if(morningBriefRequest)return morningBriefRequest;
 morningBriefRequest=(async()=>{
  try {
   const response = await fetch("/api/morning-brief", {headers:{Accept:"application/json"},cache:"no-store"});
   if (!response.ok) throw new Error("HTTP " + response.status);
   const report = await response.json();
   morningBriefCache=report;morningBriefLoadedAt=Date.now();
   // 2026-11-16: the brief now renders straight into its modal. It no longer writes #reportSubtitle, which was a
   // duplicate id and overwrote the Red Zone subtitle whenever the brief loaded.
   const serviceState=$("overnightServiceState"),serviceDetail=$("overnightServiceDetail");
   if(serviceState)serviceState.textContent = "Morning Brief API: " + report.status;
   if(serviceDetail)serviceDetail.textContent = "Generated " + new Date(report.generatedAtUtc).toLocaleString("en-US",{timeZone:"America/Phoenix"}) + " Arizona. Benchmark bars, Alpaca mover observations, sector ETF proxies, and unclassified news headlines are source data only; no trading decision is inferred.";
   const market = report.marketLandscape || [];
   const lines = market.map(item => {
    const obs = (item.observations || []).map(o => o.provider + ": " + (o.latest ? formatBar(o.latest) : (o.status || "DATA?"))).join(" | ");
    const moves = (item.observations || []).map(o => o.changeFromFirstPercent == null ? "" : o.provider + " window change " + o.changeFromFirstPercent + "%").filter(Boolean).join(" | ");
    return item.symbol + " — " + (obs || "DATA? No configured market-data source.") + (moves ? " · " + moves : "");
   });
   const movers = report.movers || {};
   lines.push("Movers: " + (movers.status || "UNKNOWN") + " · " + (movers.recentDiscoveryCount ?? 0) + " recent persisted observations · " + (movers.source || "source unknown"));
   const sector = report.sectorFlow || {};
   lines.push("Sector proxies: " + (sector.status || "DATA?") + " · " + ((sector.proxySymbols || []).join(", ") || "DATA NOT FOUND"));
   const breadth = report.breadth || {};
   lines.push("Breadth: " + (breadth.status || "DATA NOT FOUND IN SOURCES") + " · " + (breadth.note || "Full-market advancing/declining breadth is not validated."));
   const headlines = report.newsHeadlines || {};
   lines.push("News: " + (headlines.status || "UNKNOWN") + " · source " + (headlines.source || "unknown"));
   const snapshot=$("morningApiSnapshot");
   if(snapshot){
    const nodes=lines.map(line=>{const p=document.createElement("p");p.textContent=line;return p;});
    (headlines.items||[]).slice(0,8).forEach(item=>{
     const p=document.createElement("p");
     p.append(document.createTextNode((item.headline||"Headline unavailable")+" · "+(item.symbols||[]).join(", ")+" · published "+(item.publishedAtUtc?new Date(item.publishedAtUtc).toLocaleString("en-US",{timeZone:"America/Phoenix"})+" Arizona":"UNKNOWN")+" · "));
     if(item.url){const a=document.createElement("a");a.href=item.url;a.target="_blank";a.rel="noopener noreferrer";a.textContent="News Link";a.title=item.url;p.append(a);}else{p.append(document.createTextNode("News Link unavailable"));}
     nodes.push(p);
    });
    snapshot.replaceChildren(...nodes);
   }
   return report;
  } catch(error) {
   const serviceState=$("overnightServiceState"),serviceDetail=$("overnightServiceDetail");
   if(serviceState)serviceState.textContent = "Morning Brief API: NOT CONNECTED";
   if(serviceDetail)serviceDetail.textContent = "Morning Brief request failed: "+error.message+".";
   return null;
  }
 })();
 try{return await morningBriefRequest;}finally{morningBriefRequest=null;}
}
// Morning Brief loads on demand from its modal; it must not block dashboard startup.

/// MODULE: Morning Command Brief modal
/// PURPOSE: Opens the modal and shows the live API brief. Works with either markup: when the page still has the
/// #morning-brief panel (operator commit 528aa1d restored it), the brief renders there and is copied into the modal
/// without ids; when the panel is absent, the brief renders straight into the modal. Export downloads the API brief as JSON.
/// SAFETY: Read-only market snapshot; no trading decision is inferred.
const morningBriefDialog=$("morningBriefDialog");
/// <summary>Copies the page panel's brief into the modal when the panel exists. Called on open and after each load.</summary>
function renderMorningBriefModal(){
 const source=$("morning-brief"),host=$("morningBriefModalContent");
 if(!source||!host)return;
 const clone=source.cloneNode(true);
 clone.removeAttribute("id");
 clone.querySelector(".section-heading")?.remove();
 clone.querySelectorAll("[id]").forEach(node=>node.removeAttribute("id"));
 clone.querySelectorAll("button").forEach(button=>button.remove());
 host.replaceChildren(clone);
}
$("openMorningBrief")?.addEventListener("click",()=>{
 if(!morningBriefDialog||morningBriefDialog.open)return;
 renderMorningBriefModal();
 morningBriefDialog.showModal();
 if(!morningBriefCache||Date.now()-morningBriefLoadedAt>=60000)void loadMorningBrief(true).then(renderMorningBriefModal);
});
$("closeMorningBrief")?.addEventListener("click",()=>morningBriefDialog?.close());
$("exportMorningReportModal")?.addEventListener("click",async()=>{
 const report=morningBriefCache||await loadMorningBrief(true);
 if(!report){const d=$("overnightServiceDetail");if(d)d.textContent="Nothing to export: the Morning Brief API did not return a report.";return;}
 const blob=new Blob([JSON.stringify(report,null,2)],{type:"application/json"}),url=URL.createObjectURL(blob),a=document.createElement("a");
 a.href=url;a.download="mcc-morning-brief-"+new Date().toISOString().slice(0,10)+".json";a.click();URL.revokeObjectURL(url);
});

/// MODULE: Exclusions modal (2026-11-16: moved from a page panel to the left dock)
/// PURPOSE: The dock button opens the API-backed exclusion list in a modal; its badge shows how many symbols are excluded.
const exclusionsDialog=$("exclusionsDialog");
$("openExclusions")?.addEventListener("click",()=>{if(!exclusionsDialog||exclusionsDialog.open)return;exclusionsDialog.showModal();void refreshExclusions();$("exclusionSymbol")?.focus();});
$("closeExclusions")?.addEventListener("click",()=>exclusionsDialog?.close());

/* API-backed exclusion watchlist and StrategyReport upload. */
let latestStrategyReportJson = null;
async function refreshExclusions() {
 const status = $("exclusionStatus"), list = $("exclusionRows");
 if (!status || !list) return;
 status.textContent = "Loading exclusions from MCC API…";
 try {
  const response = await fetch("/api/watchlists/exclusions", {headers:{Accept:"application/json"}});
  if (!response.ok) throw new Error("HTTP " + response.status);
  const data = await response.json();
  list.replaceChildren(...(data.symbols || []).map(entry => {
   const li = document.createElement("li");
   const detail = document.createElement("span");
   detail.textContent = entry.symbol + " — " + entry.reason;
   const remove = document.createElement("button");
   remove.type = "button"; remove.className = "quiet-button"; remove.textContent = "Remove";
   remove.addEventListener("click", async () => {
    remove.disabled = true;
    try {
     const res = await fetch("/api/watchlists/exclusions/" + encodeURIComponent(entry.symbol), {method:"DELETE"});
     if (!res.ok) throw new Error("HTTP " + res.status);
     await refreshExclusions();
    } catch (e) { status.textContent = "Could not remove symbol: " + e.message; remove.disabled = false; }
   });
   li.append(detail, remove);
   return li;
  }));
  status.textContent = data.count + " excluded symbol(s) · API-backed MCC list";
  setExcludedSymbols((data.symbols || []).map(entry => entry.symbol));
  const badge=$("exclusionCountBadge");if(badge)badge.textContent=String(data.count);
 } catch (e) {
  status.textContent = "Exclusion API unavailable: " + e.message + ". Serve this page through the MCC API.";
  const badge=$("exclusionCountBadge");if(badge)badge.textContent="?";
 }
}
$("refreshExclusions")?.addEventListener("click", refreshExclusions);
$("exclusionForm")?.addEventListener("submit", async event => {
 event.preventDefault();
 const symbol = $("exclusionSymbol").value.trim().toUpperCase();
 const reason = $("exclusionReason").value.trim();
 const status = $("exclusionStatus");
 try {
  const response = await fetch("/api/watchlists/exclusions", {
   method:"POST", headers:{"Content-Type":"application/json","Accept":"application/json"},
   body:JSON.stringify({symbol,reason:reason || null})
  });
  const body = await response.json();
  if (!response.ok) throw new Error(body.error || ("HTTP " + response.status));
  $("exclusionSymbol").value = ""; $("exclusionReason").value = "";
  await refreshExclusions();
 } catch (e) { status.textContent = "Could not add exclusion: " + e.message; }
});
// Restore the ATR provenance controls when an older/mismatched Dashboard HTML
// document is paired with this newer script. These defaults are the operator's
// confirmed V2.1 chart settings; controls remain editable when present.
(function ensureAtrImportControls() {
 const form = $("strategyReportForm");
 if (!form) return;
 const ids = ["atrImportPeriod", "atrImportAverage", "atrImportTimezone", "atrImportExtendedHours", "atrImportAdjustment"];
 if (ids.every(id => $(id))) return;
 let fieldset = form.querySelector("fieldset.atr-import-metadata");
 if (!fieldset) {
  fieldset = document.createElement("fieldset");
  fieldset.className = "atr-import-metadata";
  const legend = document.createElement("legend");
  legend.textContent = "ATR V2 chart provenance";
  fieldset.append(legend);
  const submit = form.querySelector('button[type="submit"]');
  form.insertBefore(fieldset, submit || null);
 }
 const addField = (id, labelText, type, value) => {
  if ($(id)) return;
  const label = document.createElement("label");
  label.htmlFor = id;
  if (type === "checkbox") {
   const input = document.createElement("input");
   input.id = id; input.type = type; input.checked = true;
   label.append(input, document.createTextNode(" " + labelText));
  } else if (type === "select") {
   const select = document.createElement("select"); select.id = id;
   const option = document.createElement("option");
   option.value = "Wilder"; option.textContent = "Wilder"; option.selected = true;
   select.append(option); label.append(labelText + " ", select);
  } else {
   const input = document.createElement("input");
   input.id = id; input.type = type; input.value = value; input.required = true;
   if (type === "number") { input.min = "1"; input.max = "200"; }
   label.append(labelText + " ", input);
  }
  fieldset.append(label);
 };
 addField("atrImportPeriod", "ATR length", "number", "14");
 addField("atrImportAverage", "Average type", "select", "Wilder");
 addField("atrImportTimezone", "Chart timezone", "text", "America/Phoenix");
 addField("atrImportExtendedHours", "Extended hours ON", "checkbox");
 addField("atrImportAdjustment", "Corporate-action adjustment ON", "checkbox");
})();

$("strategyReportForm")?.addEventListener("submit", async event => {
 event.preventDefault();
 const file = $("strategyReportFile").files?.[0];
 const status = $("strategyReportStatus"), summary = $("strategyReportSummary"), download = $("downloadStrategyReportJson"), parityDownload = $("downloadParityCsv");
 if (!file) { status.textContent = "Choose a CSV file first."; return; }
 status.textContent = "Reading and validating " + file.name + "…";
 summary.classList.add("hidden"); download.classList.add("hidden"); parityDownload?.classList.add("hidden"); latestStrategyReportJson = null;
 try {
  const sourceText = await file.text();
  const isAtrV2 = sourceText.includes("MCC_OHLCV_ATR|v2");
  const form = new FormData(); form.append("file", file, file.name);
  const endpoint = isAtrV2 ? "/api/strategy-report/atr-import" : "/api/strategy-report/upload";
  if (isAtrV2) {
   // HTML and JS can be served from different browser-cache generations. Validate
   // every required control before reading it so a stale/mismatched page cannot
   // throw "Cannot read properties of null (reading 'value')" before upload.
   const metadataIds = [
    "atrImportPeriod", "atrImportAverage", "atrImportTimezone",
    "atrImportExtendedHours", "atrImportAdjustment"
   ];
   const missingControls = metadataIds.filter(id => !$(id));
   if (missingControls.length) {
    throw new Error("ATR import controls are missing from this Dashboard page: " +
     missingControls.join(", ") + ". Reload the page without cache (Ctrl+F5) and try again. The CSV was not uploaded.");
   }
   const period = $("atrImportPeriod").value.trim();
   const average = $("atrImportAverage").value.trim();
   const timezone = $("atrImportTimezone").value.trim();
   if (!period || !average || !timezone) {
    throw new Error("ATR import metadata is incomplete. Supply ATR length, average type and chart timezone.");
   }
   form.append("atrPeriod", period);
   form.append("atrAverageType", average);
   form.append("chartTimezone", timezone);
   form.append("extendedHours", String($("atrImportExtendedHours").checked));
   form.append("corporateActionAdjustment", String($("atrImportAdjustment").checked));
  }
  status.textContent = (isAtrV2 ? "Importing and saving ATR V2 observations…" : "Uploading and parsing StrategyReport…");
  const response = await fetch(endpoint, {method:"POST",body:form,headers:{Accept:"application/json"}});
  const body = await response.json();
  if (!response.ok) throw new Error(body.error || ("HTTP " + response.status));
  latestStrategyReportJson = body;
  summary.replaceChildren();
  if (isAtrV2) {
   const intro = document.createElement("p");
   intro.textContent = body.symbol + " · " + body.timeframe + " · " + body.atrObservationCount + " ATR observations · " + body.gapCount + " timestamp gap(s)";
   summary.append(intro);
   const details = document.createElement("p");
   details.textContent = "Source window: " + body.firstTimestampUtc + " through " + body.lastTimestampUtc +
    " · appended " + body.persistence.appendedCount + " · identical skipped " + body.persistence.identicalSkippedCount +
    " · corrections " + body.persistence.correctionCount;
   summary.append(details);
   if (body.gapCount > 0) {
    const warning = document.createElement("p"); warning.className = "upload-warning";
    warning.textContent = "Gaps are retained as gaps; no bars were synthesized. Inspect the returned gap samples before using this data for continuous ATR calculations.";
    summary.append(warning);
   }
   let parity = null;
   try {
    const parityResponse = await fetch("/api/strategy-report/atr-parity?symbol=" +
     encodeURIComponent(body.symbol) + "&timeframe=" + encodeURIComponent(body.timeframe) +
     "&studyVersion=" + encodeURIComponent("MCC_OHLCV_ATR_V2.1") + "&windowBars=119", {headers:{Accept:"application/json"}});
    const parityBody = await parityResponse.json();
    if (parityResponse.ok) parity = parityBody;
    else parity = {status:"UNAVAILABLE",explanation:parityBody.error || ("HTTP " + parityResponse.status)};
   } catch (parityError) {
    parity = {status:"UNAVAILABLE",explanation:parityError.message};
   }
   const parityLine = document.createElement("p");
   parityLine.textContent = "Server Wilder ATR parity: " + parity.status +
    (parity.comparedBarCount != null ? " · " + parity.comparedBarCount + " matched timestamps · mean abs error " +
     (parity.meanAbsoluteError == null ? "DATA?" : Number(parity.meanAbsoluteError).toFixed(6)) +
     " · max abs error " + (parity.maximumAbsoluteError == null ? "DATA?" : Number(parity.maximumAbsoluteError).toFixed(6)) : "") +
    (parity.explanation ? " · " + parity.explanation : "");
   if (parity.status !== "MATCH") parityLine.className = "upload-warning";
   summary.append(parityLine);
   const provenance = document.createElement("pre");
   provenance.textContent = JSON.stringify(body.metadata, null, 2);
   summary.append(provenance);
   status.textContent = "ATR V2 import saved. " + body.atrObservationCount + " observations parsed; " +
    body.persistence.appendedCount + " new records, " + body.persistence.identicalSkippedCount + " unchanged, " +
    body.persistence.correctionCount + " corrections. ATR parity: " + parity.status +
    ". A numeric sell limit remains withheld unless all independent gates pass.";
  } else {
   const parsed = body.parsed;
   const intro = document.createElement("p");
   intro.textContent = body.fileName + " · " + parsed.parsedRowCount + " parsed rows · " + parsed.headers.length + " columns";
   summary.append(intro);
   const headers = document.createElement("p");
   headers.textContent = "Columns: " + parsed.headers.join(", ");
   summary.append(headers);
   if (parsed.warnings?.length) {
    const warning = document.createElement("p"); warning.className = "upload-warning";
    warning.textContent = "Warnings: " + parsed.warnings.slice(0,8).join(" | ");
    summary.append(warning);
   }
   const preview = document.createElement("pre");
   preview.textContent = JSON.stringify(parsed.previewRows || [], null, 2);
   summary.append(preview);
   status.textContent = "Parse complete. " + (parsed.parityRows || []).length + " MCC OHLCV V1 row(s) converted to the Chart Parity Template.";
   if ((parsed.parityRows || []).length > 0) parityDownload?.classList.remove("hidden");
  }
  summary.classList.remove("hidden"); download.classList.remove("hidden");
 } catch (e) {
  status.textContent = "StrategyReport import failed: " + e.message;
 }
});

$("downloadStrategyReportJson")?.addEventListener("click", () => {
 if (!latestStrategyReportJson) return;
 const blob = new Blob([JSON.stringify(latestStrategyReportJson, null, 2)], {type:"application/json"});
 const url = URL.createObjectURL(blob);
 const link = document.createElement("a"); link.href = url; link.download = "strategy-report-parsed.json";
 document.body.append(link); link.click(); link.remove(); URL.revokeObjectURL(url);
});
refreshExclusions();
backfillBlockLog();

$("downloadParityCsv")?.addEventListener("click", () => {
 const rows = latestStrategyReportJson?.parsed?.parityRows || [];
 if (!rows.length) return;
 const headers = ["SourceRow","Symbol","Timeframe","PayloadTimestampUtc","PayloadOpen","PayloadHigh","PayloadLow","PayloadClose","PayloadVolume","ChartTimestamp","ChartOpen","ChartHigh","ChartLow","ChartClose","ChartVolume","ChartTimestampMeaning","Finding"];
 const quote = value => '"' + String(value ?? "").replace(/"/g, '""') + '"';
 const csv = [headers, ...rows.map(row => headers.map(header => row[header] ?? ""))]
   .map(row => row.map(quote).join(",")).join("\r\n");
 const blob = new Blob(["\uFEFF", csv], {type:"text/csv;charset=utf-8"});
 const url = URL.createObjectURL(blob);
 const link = document.createElement("a"); link.href = url; link.download = "mcc-chart-parity-template.csv";
 document.body.append(link); link.click(); link.remove(); URL.revokeObjectURL(url);
});



/*
/// MODULE: Scan & Analyze (Arizona-local input, Alpaca 1M + 5M bars)
/// PURPOSE: Fetch both supported timeframes for each user-supplied symbol and summarize returned bars.
/// WHEN CALLED: Submits the Scan & Analyze form on the API-served dashboard.
/// SAFETY: Descriptive OHLCV only; never fabricates Thinkorswim states or a Boring Overnight qualification.
*/
function phoenixParts(date) {
 const parts = new Intl.DateTimeFormat("en-CA", {timeZone:"America/Phoenix",year:"numeric",month:"2-digit",day:"2-digit",hour:"2-digit",minute:"2-digit",hourCycle:"h23"}).formatToParts(date);
 return Object.fromEntries(parts.filter(p=>p.type!=="literal").map(p=>[p.type,p.value]));
}
function phoenixLocalInput(date) {
 const p=phoenixParts(date);
 return p.year+"-"+p.month+"-"+p.day+"T"+p.hour+":"+p.minute;
}
function phoenixLocalToUtc(value) {
 const match=/^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2})$/.exec(value);
 if(!match) throw new Error("Enter a valid Arizona local date and time.");
 const target={year:+match[1],month:+match[2],day:+match[3],hour:+match[4],minute:+match[5]};
 const targetAsUtc=Date.UTC(target.year,target.month-1,target.day,target.hour,target.minute);
 let guess=targetAsUtc;
 for(let i=0;i<4;i++){
  const p=phoenixParts(new Date(guess));
  const represented=Date.UTC(+p.year,+p.month-1,+p.day,+p.hour,+p.minute);
  const delta=targetAsUtc-represented;
  if(delta===0) return new Date(guess).toISOString();
  guess+=delta;
 }
 const p=phoenixParts(new Date(guess));
 if(+p.year!==target.year||+p.month!==target.month||+p.day!==target.day||+p.hour!==target.hour||+p.minute!==target.minute)
  throw new Error("Could not resolve that Arizona local time.");
 return new Date(guess).toISOString();
}
function summarizeBars(payload) {
 const bars=(Array.isArray(payload.bars)?payload.bars:[]).filter(b=>b&&Number.isFinite(new Date(b.timestamp).getTime())).sort((a,b)=>new Date(a.timestamp)-new Date(b.timestamp));
 if(!bars.length) return {count:0,latestAge:null,change:null,range:null,volume:null,first:null,last:null,feed:payload.feed||"unknown",provider:payload.provider||"Alpaca"};
 const first=bars[0],last=bars[bars.length-1];
 const enoughBars=bars.length>=2;
 const highs=bars.filter(b=>b.high!==null&&b.high!==undefined).map(b=>Number(b.high)).filter(Number.isFinite),lows=bars.filter(b=>b.low!==null&&b.low!==undefined).map(b=>Number(b.low)).filter(Number.isFinite);
 const max=highs.length?Math.max(...highs):null,min=lows.length?Math.min(...lows):null;
 const volume=bars.reduce((sum,b)=>sum+(Number(b.volume)||0),0);
 return {
  count:bars.length,latestAge:Math.max(0,(Date.now()-new Date(last.timestamp).getTime())/60000),
  change:enoughBars&&Number.isFinite(Number(first.close))&&Number.isFinite(Number(last.close))&&Number(first.close)!==0?(Number(last.close)/Number(first.close)-1)*100:null,
  range:enoughBars&&min!==null&&max!==null&&Number(first.close)!==0?(max-min)/Number(first.close)*100:null,
  volume,first:first.timestamp,last:last.timestamp,feed:payload.feed||"unknown",provider:payload.provider||"Alpaca"
 };
}
async function getBarsForScan(symbol,timeframe,fromUtc,toUtc) {
 const params=new URLSearchParams({symbol,timeframe,from:fromUtc,to:toUtc,providerName:"Alpaca"});
 const response=await fetch("/api/market-data/bars?"+params.toString(),{cache:"no-store",headers:{Accept:"application/json"}});
 const body=await response.json();
 if(!response.ok) throw new Error(body.detail||body.error||("HTTP "+response.status));
 return summarizeBars(body);
}
const scanAnalyzeForm=$("scanAnalyzeForm");
if(scanAnalyzeForm) {
 const runButton=$("apiScanRun");
 if(runButton) runButton.textContent="Scan & Analyze (1M + 5M)";
 const fromInput=$("apiScanFrom"),toInput=$("apiScanTo");
 if(fromInput&&toInput) {
  const now=new Date();
  fromInput.value=phoenixLocalInput(new Date(now.getTime()-6*60*60*1000));
  toInput.value=phoenixLocalInput(now);
  fromInput.setAttribute("aria-label","From time in Arizona local time");
  toInput.setAttribute("aria-label","To time in Arizona local time");
 }
 scanAnalyzeForm.addEventListener("submit",async event=>{
  event.preventDefault();
  const button=$("apiScanRun"),source=$("scannerSource"),rows=$("scannerRows");
  const symbols=[...new Set($("apiScanSymbols").value.trim().split(/[\s,;]+/).filter(Boolean).map(s=>s.toUpperCase()))];
  if(!symbols.length||symbols.length>25){source.textContent="Enter 1–25 unique symbols. Scan & Analyze retrieves two timeframes per symbol.";return;}
  if(symbols.some(s=>!/^[A-Z0-9.-]{1,8}$/.test(s))){source.textContent="One or more symbols contain invalid characters.";return;}
  let fromUtc,toUtc;
  try {fromUtc=phoenixLocalToUtc(fromInput.value);toUtc=phoenixLocalToUtc(toInput.value);}
  catch(error){source.textContent=error.message;return;}
  if(new Date(fromUtc)>=new Date(toUtc)||new Date(toUtc)-new Date(fromUtc)>31*86400000){source.textContent="Require From before To and a maximum 31-day window.";return;}
  button.disabled=true;rows.replaceChildren();source.textContent="Scanning "+symbols.length+" symbols on Alpaca 1M and 5M…";
  const results=[];
  try {
   for(let offset=0;offset<symbols.length;offset+=3) {
    const batch=symbols.slice(offset,offset+3);
    const batchResults=await Promise.all(batch.map(async symbol=>{
     const [one,five]=await Promise.all([
      getBarsForScan(symbol,"1m",fromUtc,toUtc).catch(error=>({error:error.message,count:0})),
      getBarsForScan(symbol,"5m",fromUtc,toUtc).catch(error=>({error:error.message,count:0}))
     ]);
     return {symbol,one,five};
    }));
    results.push(...batchResults);
    source.textContent="Scanned "+results.length+" / "+symbols.length+" symbols…";
   }
   rows.replaceChildren(...results.map(item=>{
    const tr=document.createElement("tr"),cell=value=>{const td=document.createElement("td");td.textContent=value??"DATA?";return td;};
    const bothPresent=item.one.count>=2&&item.five.count>=2;
     const errors=[item.one.error?"1M: "+item.one.error:"",item.five.error?"5M: "+item.five.error:""].filter(Boolean);
     const sparse=[item.one.count===1?"1M returned only 1 bar; change/range unavailable":item.one.count===0?"1M returned no bars":"",item.five.count===1?"5M returned only 1 bar; change/range unavailable":item.five.count===0?"5M returned no bars":""].filter(Boolean);
     const status=bothPresent?"OBSERVED · NOT QUALIFIED":"INSUFFICIENT DATA";
    const formatArizonaTimestamp=value=>{const date=new Date(value);return Number.isNaN(date.getTime())?"DATA?":new Intl.DateTimeFormat("en-US",{timeZone:"America/Phoenix",year:"numeric",month:"2-digit",day:"2-digit",hour:"2-digit",minute:"2-digit",second:"2-digit",hour12:false}).format(date)+" Arizona";};
     const summary=s=>s.count?(s.count+" bars from "+(s.provider||"provider")+"/"+String(s.feed||"unknown").toUpperCase()+"; "+(s.change===null?"change unavailable (need ≥2 valid bars)":s.change.toFixed(2)+"% change")+"; "+(s.range===null?"range unavailable (need ≥2 valid bars)":s.range.toFixed(2)+"% range")+"; vol "+Math.round(s.volume)+"; latest "+formatArizonaTimestamp(s.last)):(s.error||("No bars returned from "+(s.provider||"provider")+"/"+String(s.feed||"unknown").toUpperCase()+" in requested window; this is not proof of no market activity"));
     tr.append(cell(item.symbol),cell(item.five.change===null||item.five.change===undefined?"— (insufficient bars)":(item.five.change>=0?"+":"")+item.five.change.toFixed(2)+"% (5M)"),cell(status),cell("5M "+(item.five.range==null?"DATA? (need ≥2 bars)":item.five.range.toFixed(2)+"%")+" · 1M "+(item.one.range==null?"DATA? (need ≥2 bars)":item.one.range.toFixed(2)+"%")),cell("5M "+(item.five.latestAge==null?"UNKNOWN":item.five.latestAge.toFixed(1)+"m")+" · 1M "+(item.one.latestAge==null?"UNKNOWN":item.one.latestAge.toFixed(1)+"m")),cell("5M: "+summary(item.five)+" | 1M: "+summary(item.one)+(sparse.length?" | COVERAGE WARNING: "+sparse.join("; "):"")+(errors.length?" | Errors: "+errors.join("; "):"")),document.createElement("td"));
    const watch=document.createElement("button");watch.type="button";watch.className="row-action";watch.textContent="Watch";watch.addEventListener("click",()=>addWatch(item.symbol));tr.lastElementChild.append(watch);return tr;
   }));
   const errors=results.reduce((n,r)=>n+Number(Boolean(r.one.error))+Number(Boolean(r.five.error)),0);
   const feeds=[...new Set(results.flatMap(x=>[x.one.feed,x.five.feed]).filter(Boolean))];
    source.textContent="Scan complete · "+results.length+" symbols · 1M + 5M · Alpaca/"+(feeds.join(",")||"feed unknown").toUpperCase()+" · "+errors+" timeframe request errors · Arizona "+fromInput.value+" → "+toInput.value+" ("+fromUtc+" → "+toUtc+" UTC). IEX is partial exchange coverage; zero bars means no observations were returned on that feed/window, not that the symbol had no trading. OHLCV summaries only; qualification gates are not connected.";
   let option=document.querySelector('#scannerGroup option[value="scanAnalyze"]');
   if(!option){option=document.createElement("option");option.value="scanAnalyze";option.textContent="Scan & Analyze results";$("scannerGroup").append(option);}
   $("scannerGroup").value="scanAnalyze";
  } catch(error) {source.textContent="Scan & Analyze failed: "+error.message;}
  finally {button.disabled=false;}
 });
}


/*
/// MODULE: Boring Overnight bar retrieval and audit view
/// PURPOSE: Fetch user-selected 1m/5m bars through the API and display persisted evaluation snapshots.
/// WHEN CALLED: User switches to Overnight mode and submits the Overnight form.
/// IMPORTANT: This does not synthesize session boundaries or qualify a candidate. Provider coverage is reported as returned.
*/
function overnightArizonaTimestamp(value) {
 const date = new Date(value);
 if (!Number.isFinite(date.getTime())) return "DATA?";
 return new Intl.DateTimeFormat("en-US", {
  timeZone:"America/Phoenix", year:"numeric", month:"2-digit", day:"2-digit",
  hour:"2-digit", minute:"2-digit", second:"2-digit", hour12:false
 }).format(date) + " Arizona";
}
function resetOvernightSellLimit(reason) {
 const price=$("overnightSellLimitPrice"), close=$("overnightSellLimitClose"), method=$("overnightSellLimitMethod"), validation=$("overnightSellLimitValidation"), note=$("overnightSellLimitReason");
 if(price)price.textContent="DATA? — NOT CALCULATED";
 if(close)close.textContent="DATA?";
 if(method)method.textContent="Historical eligible-window target distribution + ATR context";
 if(validation)validation.textContent="NOT VERIFIED";
 if(note)note.textContent=reason||"No numeric sell limit is issued until source-backed historical target-touch data, a fresh reference close, and ATR parity/context are available. A bar high touching a limit is not an actual fill.";
}
resetOvernightSellLimit();
function initializeOvernightWindow() {
 const from = $("overnightFrom"), to = $("overnightTo");
 if (!from || !to || (from.value && to.value)) return;
 const now = new Date(), p = phoenixParts(now);
 const hour = Number(p.hour), minute = Number(p.minute);
 const start = new Date(now.getTime());
 if (hour < 13 || (hour === 13 && minute === 0)) start.setDate(start.getDate() - 1);
 const startParts = phoenixParts(start);
 from.value = startParts.year+"-"+startParts.month+"-"+startParts.day+"T13:00";
 to.value = phoenixLocalInput(now);
}
async function overnightFetchJson(url, options) {
 const response = await fetch(url, {cache:"no-store", headers:{Accept:"application/json",...(options&&options.headers||{})}, ...(options||{})});
 const body = await response.json().catch(()=>({}));
 if (!response.ok) throw new Error(body.error || body.detail || ("HTTP "+response.status));
 return body;
}
async function refreshOvernightSnapshots() {
 const status = $("overnightSnapshotStatus") || $("overnightStatus"), rows = $("overnightSnapshotRows");
 if (!status || !rows) return;
 status.textContent = "Loading saved Overnight evaluations…";
 try {
  const symbol = $("overnightSymbol").value.trim().toUpperCase();
  const params = new URLSearchParams({limit:"50"});
  if (/^[A-Z0-9.-]{1,8}$/.test(symbol)) params.set("symbol",symbol);
  const data = await overnightFetchJson("/api/boring-overnight/snapshots?"+params.toString());
  const snapshots = Array.isArray(data.snapshots) ? data.snapshots : [];
  const evaluations = Array.isArray(data.evaluations) ? data.evaluations : [];
  const evaluationBySnapshotId = new Map(evaluations.map(item => [item.snapshotId, item.evaluation]));
  rows.replaceChildren(...(snapshots.length ? snapshots.map(snapshot => {
   const evaluation = evaluationBySnapshotId.get(snapshot.snapshotId || snapshot.SnapshotId) || {};
   const tr = document.createElement("tr");
   const request = snapshot.evaluationRequest || snapshot.EvaluationRequest || {};
   const history = snapshot.historicalCompleteness || snapshot.HistoricalCompleteness || {};
   const sourceTimestamps = snapshot.fieldSourceTimestampsUtc || snapshot.FieldSourceTimestampsUtc || {};
   const dailyEvidence = snapshot.dailyEvidence || snapshot.DailyEvidence || {};
   const catalystEvidence = snapshot.catalystEvidence || snapshot.CatalystEvidence || {};
   const validPairs = history.validPairCount ?? history.ValidPairCount;
   const requestedPairs = history.requestedPairCount ?? history.RequestedPairCount;
   const missingPairs = history.missingPairCount ?? history.MissingPairCount;
   const historyLabel = validPairs === undefined
    ? "UNKNOWN"
    : String(validPairs)+"/"+String(requestedPairs)+" valid · "+String(missingPairs)+" missing · "+(history.status || history.Status || "UNKNOWN");
   const fmt = value => value === null || value === undefined ? "UNKNOWN" :
    Number.isFinite(Number(value)) ? Number(value).toLocaleString(undefined,{maximumFractionDigits:4}) : String(value);
   const dailyLabel = [
    "price="+fmt(request.price ?? request.Price),
    "SMA20="+fmt(request.sma20 ?? request.Sma20),
    "avgVol20="+fmt(request.averageDailyVolume20 ?? request.AverageDailyVolume20),
    "feedCoverage="+(dailyEvidence.feedCoverage || dailyEvidence.FeedCoverage || "UNKNOWN"),
    "qualUsable="+(dailyEvidence.qualificationUsable ?? dailyEvidence.QualificationUsable ?? "UNKNOWN"),
    "adjustment="+(dailyEvidence.adjustment || dailyEvidence.Adjustment || "UNKNOWN"),
    "bar="+(sourceTimestamps.price || sourceTimestamps.Price || "UNKNOWN")
   ].join(" · ");
   const catalystArticles = catalystEvidence.articles || catalystEvidence.Articles || [];
   const catalystHeadlines = catalystArticles.slice(0,2).map(item => item.headline || item.Headline || "").filter(Boolean);
   const catalystLabel = [
    "catalyst="+(request.catalystStatus || request.CatalystStatus || "UNKNOWN"),
    "news="+(catalystEvidence.articleCount ?? catalystEvidence.ArticleCount ?? "UNKNOWN"),
    "coverage="+(catalystEvidence.coverageComplete ?? catalystEvidence.CoverageComplete ?? "UNKNOWN"),
    "rules="+(catalystEvidence.ruleSetVersion || catalystEvidence.RuleSetVersion || "UNKNOWN"),
    catalystHeadlines.length ? "headlines="+catalystHeadlines.join(" | ").slice(0,180) : null
   ].filter(Boolean).join(" · ");
   const gateInputs = [
    "dataFresh="+(request.dataFresh ?? request.DataFresh ?? "UNKNOWN"),
    catalystLabel,
    "5M permission="+(request.fiveMinutePermission ?? request.FiveMinutePermission ?? "UNKNOWN"),
    "5M structure="+(request.fiveMinuteStructure || request.FiveMinuteStructure || "UNKNOWN"),
    "1M state="+(request.oneMinuteState || request.OneMinuteState || "UNKNOWN")
   ].join(" · ");
   const values = [
    snapshot.symbol || snapshot.Symbol || "DATA?",
    snapshot.asOfUtc || snapshot.AsOfUtc || "DATA?",
    snapshot.recordedAtUtc || snapshot.RecordedAtUtc || "DATA?",
    (snapshot.provider || snapshot.Provider || "DATA?")+" / "+(snapshot.feed || snapshot.Feed || "DATA?"),
    evaluation.status ? ("EVALUATION · "+evaluation.status+" · eligible="+String(evaluation.eligible===true)) : "EVALUATION NOT RETURNED",
    historyLabel,
    dailyLabel,
    gateInputs
   ];
   for (const value of values) { const td=document.createElement("td"); td.textContent=String(value); tr.append(td); }
   return tr;
  }) : [Object.assign(document.createElement("tr"),{innerHTML:"<td colspan='8'>No saved evaluations found for this query.</td>"})]));
  status.textContent = "Loaded "+snapshots.length+" saved input snapshot(s) and recalculated "+evaluations.length+" current-rule evaluation(s). These are eligibility assessments, not orders. "+(data.note||"");
 } catch(error) {
  status.textContent = "Could not load saved evaluations: "+error.message;
 }
}
/// MODULE: One-click 20-session Overnight close/open capture
/// PURPOSE: Ask the API to retrieve and persist provider 1m bars, generate session boundaries, and calculate 20 close/open pairs.
$("overnightCapture20")?.addEventListener("click", async () => {
 const button=$("overnightCapture20"), status=$("overnightHistoryStatus");
 const symbol=$("overnightSymbol").value.trim().toUpperCase();
 if(!/^[A-Z0-9.-]{1,8}$/.test(symbol)){status.textContent="Enter a valid Overnight candidate symbol first.";return;}
 const fields=["overnightHistoryPairs","overnightHistoryWinRate","overnightHistoryMean20","overnightHistoryMedian20","overnightHistoryMean5","overnightHistoryMissing","overnightHistoryProvider","overnightHistoryBars","overnightHistoryCalendar","overnightHistoryAsOf"];
 for(const id of fields){const el=$(id);if(el)el.textContent="REQUEST IN PROGRESS";}
 const rows=$("overnightHistoryRows"); rows.replaceChildren();
 button.disabled=true; const captureStartedAt=Date.now(); status.textContent="Fetching Alpaca 1-minute bars and calculating 20 completed historical close/open pairs plus the separate current Overnight interval for "+symbol+"…";
 const captureProgressTimer=setInterval(()=>{const elapsed=Math.floor((Date.now()-captureStartedAt)/1000),minutes=Math.floor(elapsed/60),seconds=elapsed%60;status.textContent="Still working · Alpaca 1-minute history capture for "+symbol+" · "+minutes+"m "+String(seconds).padStart(2,"0")+"s elapsed · waiting for provider fetch, persistence and exact-boundary calculation.";},10000);
 try{
  const data=await overnightFetchJson("/api/boring-overnight/capture-history",{method:"POST",headers:{"Content-Type":"application/json"},body:JSON.stringify({symbol,providerName:"Alpaca",requiredWindow:20})});
  const h=data.history||{};
  const calc=data.calculation||h.calculation||{};
  const pct=v=>v===null||v===undefined?"DATA?":Number(v).toFixed(3)+"%";
  $("overnightHistoryPairs").textContent=(h.validPairCount??0)+" / "+(h.requiredWindow??20);
  $("overnightHistoryWinRate").textContent=pct(h.winRatePct20D);
  $("overnightHistoryMean20").textContent=pct(h.averageReturnPct20D);
  $("overnightHistoryMedian20").textContent=pct(h.medianReturnPct);
  $("overnightHistoryMean5").textContent=pct(h.averageReturnPct5D);
  $("overnightHistoryMissing").textContent=String(h.missingPairCount??"DATA?");
  $("overnightHistoryProvider").textContent=(data.provider||"DATA?")+" / "+(data.feed||"FEED UNKNOWN");
  $("overnightHistoryBars").textContent=(data.fetchedBarCount??0)+" fetched / "+(data.newlyPersistedObservationCount??0)+" newly stored";
  $("overnightHistoryCalendar").textContent=data.calendarVersion||"NOT REPORTED";
  $("overnightHistoryAsOf").textContent=h.calculatedAtUtc||data.retrievedAtUtc||"DATA?";
  const current=data.currentInterval||{};
  const currentState=current.state||"UNKNOWN";
  const currentPct=current.returnPct;
  const currentLabel=[
   currentState,
   (current.previousSessionDate||"DATA?")+" close → "+(current.nextSessionDate||"DATA?")+" open",
   "expected open "+(current.nextOpenBarTimestampUtc||"DATA?"),
   "previous close="+(current.previousClose??"DATA?"),
   "next open="+(current.nextOpen??"DATA?"),
   "return="+(currentPct==null?"DATA?":Number(currentPct).toFixed(3)+"%"),
   "reference="+(current.referenceKind||"UNKNOWN")+"; official auction verified="+String(current.officialOpeningAuctionVerified===true)
  ].join(" · ");
  const currentEl=$("overnightCurrentInterval");
  if(currentEl) currentEl.textContent=currentLabel;
  const returns=Array.isArray(h.returns)?h.returns:[];
  for(const item of returns){
   const tr=document.createElement("tr");
   const bw=$("tosDailyBoringWinnerStatus");
   if(bw){
    const state=calc.boringWinnerPass===true?"PASS":calc.boringWinnerPass===false?"FAIL":"DATA? — INSUFFICIENT HISTORY";
    const count=calc.boringWinnerInRangeCount==null?"DATA?":calc.boringWinnerInRangeCount+"/20 in +0.10%…+3.00%";
    const sd=calc.boringWinnerSampleStdDevPct==null?"DATA?":Number(calc.boringWinnerSampleStdDevPct).toFixed(3)+"% sample SD";
    bw.textContent="Boring Winner · RESEARCH ONLY: "+state+" · "+count+" · "+sd+" · requires win ≥60%, mean +0.10%…+3.00%, ≥10 in-range gaps, sample SD ≤3.00%, and close > SMA20. Not a READY gate.";
   }
   const values=[item.nextSessionDate,item.previousClose,item.nextOpen,pct(item.returnPct),item.previousCloseBarTimestampUtc+" → "+item.nextOpenBarTimestampUtc];
   for(const value of values){const td=document.createElement("td");td.textContent=String(value??"DATA?");tr.append(td);}
   rows.append(tr);
  }
  const missing=Array.isArray(h.missing)?h.missing:[];
  for(const item of missing){
   const tr=document.createElement("tr");
   const values=[item.nextSessionDate,"MISSING",item.reasonCode,"DATA?","Expected "+item.missingTimestampUtc];
   for(const value of values){const td=document.createElement("td");td.textContent=String(value??"DATA?");tr.append(td);}
   rows.append(tr);
  }
  if(!rows.children.length){const tr=document.createElement("tr");const td=document.createElement("td");td.colSpan=5;td.textContent="No close/open pairs were returned.";tr.append(td);rows.append(tr);}
  const auditRows=$("overnightBoundaryCoverageRows");if(auditRows){
   auditRows.replaceChildren();
   const audit=Array.isArray(data.boundaryCoverageAudit)?data.boundaryCoverageAudit:[];
   for(const item of audit){
    const tr=document.createElement("tr");
    const values=[item.expectedTimestampUtc?.slice(0,10)||"DATA?",item.boundaryType||"UNKNOWN",item.expectedTimestampUtc||"DATA?",item.providerReturnedExactBar===true?"YES":item.providerReturnedExactBar===false?"NO":"DATA?",item.storeHasExactBar===true?"YES":item.storeHasExactBar===false?"NO":"DATA?",item.nearestProviderBarTimestampUtc?(item.nearestProviderBarTimestampUtc+" ("+(item.nearestProviderBarOffsetMinutes??"UNKNOWN")+" min)"):"NO NEARBY PROVIDER BAR",item.status||"UNKNOWN"];
    for(const value of values){const td=document.createElement("td");td.textContent=String(value);tr.append(td);}auditRows.append(tr);
   }
   if(!audit.length){const tr=document.createElement("tr"),td=document.createElement("td");td.colSpan=7;td.textContent="Data not found in sources: API response did not include boundaryCoverageAudit.";tr.append(td);auditRows.append(tr);}
  }
  const audit=Array.isArray(data.boundaryCoverageAudit)?data.boundaryCoverageAudit:[];
  const providerExact=audit.filter(x=>x.providerReturnedExactBar===true).length;
  const storeExact=audit.filter(x=>x.storeHasExactBar===true).length;
  status.textContent=(h.allPairsComplete&&h.enoughHistory?"20-PAIR HISTORICAL CAPTURE COMPLETE. ":"HISTORICAL WINDOW INCOMPLETE — rolling metrics withheld. ")+(h.provenanceNote||data.note||"")+" Exact boundary audit: provider "+providerExact+"/"+audit.length+", store "+storeExact+"/"+audit.length+". Calendar: "+(data.calendarVersion||"unknown")+". Input snapshot "+(data.snapshot?.snapshotId||"NOT RETURNED")+" saved; evaluator "+(data.evaluation?.status||"UNKNOWN")+". Current price, Daily liquidity, catalyst and chart gates remain UNKNOWN until supplied."; 
  await refreshOvernightSnapshots();
 }catch(error){
  for(const id of fields){const el=$(id);if(el)el.textContent="DATA?";}
  const tr=document.createElement("tr"),td=document.createElement("td");td.colSpan=5;td.textContent="Capture failed: "+error.message;tr.append(td);rows.append(tr);
  status.textContent="20-session capture failed. No calculated metrics are displayed. "+error.message;
 }finally{clearInterval(captureProgressTimer);button.disabled=false;}

});

/// MODULE: 40-session GTC_EXT sell-window history capture
/// PURPOSE: Fetch/persist exact extended-hours 1m observations only when the effective Alpaca feed is SIP.
/// SAFETY: IEX is diagnostic only; no target is calculated from incomplete or partial-exchange coverage.
$("overnightCaptureSellWindow")?.addEventListener("click", async () => {
 const button=$("overnightCaptureSellWindow"),status=$("overnightSellWindowStatus");
 const symbol=($("overnightSymbol")?.value||"").trim().toUpperCase();
 if(!/^[A-Z0-9.-]{1,8}$/.test(symbol)){status.textContent="Enter a valid Overnight candidate symbol first.";return;}
 button.disabled=true;
 status.textContent="Checking the effective Alpaca feed before requesting GTC_EXT history…";
 const started=Date.now();
 const timer=setInterval(()=>{const elapsed=Math.floor((Date.now()-started)/1000);status.textContent="GTC_EXT capture running for "+symbol+" · "+elapsed+"s elapsed · fetching bounded 7-day 1-minute history chunks and auditing exact timestamps.";},10000);
 try{
  const statusResponse=await fetch("/api/providers/status",{cache:"no-store",headers:{Accept:"application/json"}});
  const providers=await statusResponse.json();
  if(!statusResponse.ok)throw new Error(providers.detail||providers.title||("Provider status HTTP "+statusResponse.status));
  const alpaca=Array.isArray(providers)?providers.find(x=>String(x.provider||"").toLowerCase()==="alpaca"):null;
  if(!alpaca)throw new Error("Alpaca provider status was not returned; capture was not started.");
  const effectiveFeed=String(alpaca.configuredFeed||"").trim().toLowerCase();
  const delayedSip=alpaca.delayedHistoricalSipMinutes===true;
  if(effectiveFeed!=="sip"&&!delayedSip){
   status.textContent="NOT RUN — effective Alpaca feed is "+(effectiveFeed.toUpperCase()||"UNKNOWN")+" and delayed historical SIP is disabled. GTC_EXT qualification research requires SIP. No provider history request was made and no bars were persisted.";
   return;
  }
  status.textContent=(effectiveFeed==="sip"?"SIP confirmed as the effective configured feed.":"Using delayed historical SIP (completed windows only, request end at least 16 minutes old).")+" Fetching 40 exact GTC_EXT sell windows for "+symbol+"…";
  const response=await fetch("/api/boring-overnight/capture-sell-window-history",{method:"POST",headers:{"Content-Type":"application/json","Accept":"application/json"},body:JSON.stringify({symbol,providerName:"Alpaca",feed:"sip"})});
  const data=await response.json();
  if(!response.ok)throw new Error(data.detail||data.title||data.error||("HTTP "+response.status));
  const windows=Array.isArray(data.windows)?data.windows:[];
  const missing=windows.reduce((sum,item)=>sum+(Number(item.missingIntervalCount)||0)+(item.referenceClose===null?1:0),0);
  const noTrade=windows.reduce((sum,item)=>sum+(Number(item.noTradeIntervalCount)||0),0);
  const complete=data.completeWindowCount??0,required=data.requiredWindow??40;
  const samples=windows.flatMap(item=>(item.missingIntervalSampleUtc||[]).map(ts=>item.sellSessionDate+": "+ts)).slice(0,5);
  const qualification=data.qualificationUsable===true&&data.allWindowsComplete===true;
  status.textContent="Capture finished for "+symbol+" · "+complete+"/"+required+" complete windows · "+missing+" missing minute/reference observations · "+noTrade+" NO_TRADE minutes (no bar on SIP; counted, never priced) · "+(data.fetchedBarCount??0)+" fetched / "+(data.newlyPersistedBarCount??0)+" newly stored · feed coverage "+(data.feedCoverage||"UNKNOWN")+" · qualification "+(qualification?"USABLE":"NOT USABLE")+". "+(samples.length?"Missing examples: "+samples.join(" | "):"No missing-minute samples were reported.")+" "+(data.note||"");
  const reason=$("overnightSellLimitReason");
  if(reason)reason.textContent=qualification
   ?"GTC_EXT SIP coverage is complete. The numeric target remains NOT CALCULATED until ATR parity is MATCH and walk-forward target-touch/adverse-excursion validation is complete. Coverage is not proof of executable quotes or fills."
   :"Sell target remains DATA? — NOT CALCULATED. Complete 40/40 exact SIP windows (20 training + 20 later test) and ATR parity are required; missing intervals are not imputed.";
 }catch(error){
  status.textContent="GTC_EXT capture failed or was blocked: "+error.message+" No sell target was calculated.";
 }finally{
  clearInterval(timer);
  button.disabled=false;
 }
});

async function runCalculatedSellLimitAssessment() {
 const button=$("overnightCalculateSellLimit");
 const quickButton=$("overnightQuickCalculateSellLimit");
 const status=$("overnightSellLimitAssessmentStatus");
 const gateList=$("overnightSellLimitEvidenceGates");
 const quickGateSummary=$("overnightQuickSellLimitGateSummary");
 const symbol=($("overnightSymbol")?.value||"").trim().toUpperCase();
 const quantile=Number($("overnightSellLimitQuantile")?.value);
 const showValidationError=message=>{
  if(status)status.textContent=message;
  if(quickGateSummary)quickGateSummary.textContent=message;
  if($("overnightQuickSellLimitDetail"))$("overnightQuickSellLimitDetail").textContent=message;
 };
 if(!/^[A-Z0-9.-]{1,8}$/.test(symbol)){showValidationError("Enter a valid Overnight candidate symbol first. No request was sent.");return;}
 if(!Number.isInteger(quantile)||quantile<1||quantile>99){showValidationError("Choose a research target quantile from 1 to 99. No request was sent.");return;}
 if(button)button.disabled=true;
 if(quickButton)quickButton.disabled=true;
 if(gateList)gateList.replaceChildren();
 if(quickGateSummary)quickGateSummary.replaceChildren();
 if(status)status.textContent="Reading effective provider/feed and evaluating persisted sell-limit evidence for "+symbol+"…";
 if(quickGateSummary)quickGateSummary.textContent="Assessment running for "+symbol+" at the "+quantile+"th percentile…";
 if($("overnightQuickSellLimitDetail"))$("overnightQuickSellLimitDetail").textContent="Assessment running · "+quantile+"th percentile";
 try{
  const providerResponse=await fetch("/api/providers/status",{cache:"no-store",headers:{Accept:"application/json"}});
  const providers=await providerResponse.json();
  if(!providerResponse.ok)throw new Error(providers.detail||providers.title||("Provider status HTTP "+providerResponse.status));
  const alpaca=Array.isArray(providers)?providers.find(x=>String(x.provider||"").toLowerCase()==="alpaca"):null;
  if(!alpaca)throw new Error("Alpaca provider status was not returned; no sell-limit assessment was submitted.");
  const configured=String(alpaca.configuredFeed||"").trim().toLowerCase();
  // Historical GTC_EXT evidence is captured on SIP when delayed historical SIP is enabled; evaluate that evidence.
  const feed=alpaca.delayedHistoricalSipMinutes===true?"sip":configured;
  if(!feed)throw new Error("Alpaca effective feed is unknown; no sell-limit assessment was submitted.");
  const response=await fetch("/api/boring-overnight/sell-limit",{method:"POST",headers:{"Content-Type":"application/json","Accept":"application/json"},
   body:JSON.stringify({symbol,providerName:"Alpaca",feed,targetQuantilePct:quantile})});
  const data=await response.json();
  if(!response.ok)throw new Error(data.detail||data.title||data.error||("HTTP "+response.status));
  const calculation=data.calculation;
  if($("overnightSellLimitPrice"))$("overnightSellLimitPrice").textContent=calculation?.calculatedLimitSell!=null?Number(calculation.calculatedLimitSell).toFixed(2):"DATA? — NOT CALCULATED";
  if($("overnightSellLimitClose"))$("overnightSellLimitClose").textContent=data.referenceClose!=null?Number(data.referenceClose).toFixed(2):"DATA?";
  if($("overnightSellLimitMethod"))$("overnightSellLimitMethod").textContent="Historical "+quantile+"th percentile · "+(data.atrParity?.status||"ATR DATA?");
  if($("overnightSellLimitValidation"))$("overnightSellLimitValidation").textContent=data.status+" · "+(data.atrParity?.status||"ATR DATA?");
  if($("overnightSellLimitReason"))$("overnightSellLimitReason").textContent=data.explanation||"No sell-limit explanation was returned.";
  if($("overnightQuickSellLimit"))$("overnightQuickSellLimit").textContent=calculation?.calculatedLimitSell!=null?"$"+Number(calculation.calculatedLimitSell).toFixed(2):"DATA? — NOT CALCULATED";
  if($("overnightQuickSellLimitDetail"))$("overnightQuickSellLimitDetail").textContent=data.status+" · "+quantile+"th percentile · no order submitted";
  const gates=Array.isArray(data.gates)?data.gates:[];
  if(quickGateSummary)quickGateSummary.replaceChildren();
  for(const gate of gates){
   const row=document.createElement("p");
   row.className=gate.passed?"muted":"upload-warning";
   row.textContent=(gate.passed?"PASS":"BLOCKED")+" · "+gate.code+" — "+gate.detail;
   if(gateList)gateList.append(row);
   if(quickGateSummary){const quickRow=document.createElement("p");quickRow.className=row.className;quickRow.textContent=row.textContent;quickGateSummary.append(quickRow);}
  }
  if(quickGateSummary&&!gates.length)quickGateSummary.textContent="The API returned no individual gate records. Check the assessment status below.";
  const timing=data.performanceDiagnostics;
  const timingSummary=timing
   ?" · "+(timing.totalElapsedMs/1000).toFixed(1)+"s total (history "+(timing.historyReadElapsedMs/1000).toFixed(1)+"s; ATR store "+(timing.atrStoreReadElapsedMs/1000)+"s; reference "+(timing.referenceCloseReadElapsedMs/1000)+"s; provider parity "+(timing.providerParityBarsReadElapsedMs/1000)+"s)"
   :"";
  const resultStatus=data.status+" · effective Alpaca feed "+feed.toUpperCase()+" · "+gates.filter(x=>x.passed).length+"/"+gates.length+" evidence gates passed"+timingSummary+" · no order submitted.";
  if(status)status.textContent=resultStatus;
 }catch(error){
  const message="Sell-limit assessment failed: "+error.message+" No numeric limit was calculated.";
  showValidationError(message);
  if($("overnightSellLimitPrice"))$("overnightSellLimitPrice").textContent="DATA? — NOT CALCULATED";
  if($("overnightQuickSellLimit"))$("overnightQuickSellLimit").textContent="DATA? — NOT CALCULATED";
 }finally{
  if(button)button.disabled=false;
  if(quickButton)quickButton.disabled=false;
 }
}

$("overnightCalculateSellLimit")?.addEventListener("click",runCalculatedSellLimitAssessment);
$("overnightQuickCalculateSellLimit")?.addEventListener("click",()=>{
 const chartSymbol=String($("symbol")?.value||"").trim().toUpperCase();
 if(chartSymbol&&$("overnightSymbol"))$("overnightSymbol").value=chartSymbol;
 const disclosure=$("overnightQuickCalculateSellLimit")?.closest("article")?.querySelector(".quick-sell-evidence");
 if(disclosure)disclosure.open=true;
 runCalculatedSellLimitAssessment();
});

$("overnightBarsForm")?.addEventListener("submit", async event => {
 event.preventDefault();
 const button = $("overnightFetch"), status = $("overnightStatus");
 const symbol = $("overnightSymbol").value.trim().toUpperCase();
 if (!/^[A-Z0-9.-]{1,8}$/.test(symbol)) { status.textContent="Enter a valid symbol (1–8 letters, digits, dot, or hyphen)."; return; }
 let fromUtc, toUtc;
 try { fromUtc=phoenixLocalToUtc($("overnightFrom").value); toUtc=phoenixLocalToUtc($("overnightTo").value); }
 catch(error) { status.textContent=error.message; return; }
 if (new Date(fromUtc)>=new Date(toUtc) || new Date(toUtc)-new Date(fromUtc)>31*86400000) {
  status.textContent="Require From before To and a maximum 31-day window."; return;
 }
 button.disabled=true;
 const barsRequestStartedAt=performance.now();
 resetOvernightSellLimit("Current request is descriptive OHLCV only. The API has not returned a validated target distribution or an approved sell-limit calculation.");
 // Clear the previous response before starting a new request so failed requests cannot leave stale bars visible.
 $("overnightProvider").textContent="REQUEST IN PROGRESS";
 $("overnightCount").textContent="—";
 $("overnightFirst").textContent="—";
 $("overnightLatest").textContent="—";
 $("overnightAge").textContent="—";
 $("overnightGaps").textContent="—";
 $("overnightInterpretation").textContent="Waiting for the API response. No prior response is being reused.";
 status.textContent="Requesting "+symbol+" "+$("overnightTimeframe").value+" bars from Alpaca · Arizona "+$("overnightFrom").value+" → "+$("overnightTo").value+" · UTC "+fromUtc+" → "+toUtc+"…";
 try {
  const params = new URLSearchParams({symbol,timeframe:$("overnightTimeframe").value,from:fromUtc,to:toUtc,providerName:"Alpaca"});
  const data = await overnightFetchJson("/api/market-data/bars?"+params.toString());
  $("overnightProvider").textContent=(data.provider||"DATA?")+" / "+(data.feed||"feed not reported");
  $("overnightCount").textContent=String(data.barCount??0);
  $("overnightFirst").textContent=data.firstSourceTimestampUtc?overnightArizonaTimestamp(data.firstSourceTimestampUtc)+" · "+data.firstSourceTimestampUtc:"NO BARS";
  $("overnightLatest").textContent=data.latestSourceTimestampUtc?overnightArizonaTimestamp(data.latestSourceTimestampUtc)+" · "+data.latestSourceTimestampUtc:"NO BARS";
  const latest = data.latestSourceTimestampUtc ? new Date(data.latestSourceTimestampUtc) : null;
  $("overnightAge").textContent=latest?Math.max(0,(Date.now()-latest.getTime())/60000).toFixed(1)+" minutes":"UNKNOWN";
  $("overnightGaps").textContent=String(data.gapCount??"UNKNOWN");
  const bars=Array.isArray(data.bars)?data.bars:[];
  const extended=bars.filter(bar=>{
   const parts=phoenixParts(new Date(bar.timestamp));
   const hour=Number(parts.hour), minute=Number(parts.minute);
   return hour>13 || (hour===13 && minute>=0);
  }).length;
  $("overnightInterpretation").textContent=bars.length
   ? "Retrieved "+bars.length+" "+$("overnightTimeframe").value+" bars; "+extended+" have Arizona timestamps at or after 1:00 PM. Newly persisted observations: "+(data.newlyPersistedObservationCount??"UNKNOWN")+". Returned bars are source evidence only; inspect session coverage and feed before evaluating."
   : "The API returned zero bars for this symbol and time window. This is not proof of zero trading; verify provider status, symbol entitlement, feed and requested timestamps.";
  status.textContent="Bar request complete · "+symbol+" · "+$("overnightTimeframe").value+" · "+(data.barCount??0)+" bars · "+((performance.now()-barsRequestStartedAt)/1000).toFixed(1)+"s · Arizona "+$("overnightFrom").value+" → "+$("overnightTo").value+" · UTC "+fromUtc+" → "+toUtc+".";
  await refreshOvernightSnapshots();
 } catch(error) {
  $("overnightProvider").textContent="REQUEST FAILED · NO NEW DATA";
  $("overnightCount").textContent="NOT AVAILABLE";
  $("overnightFirst").textContent="NOT AVAILABLE";
  $("overnightLatest").textContent="NOT AVAILABLE";
  $("overnightAge").textContent="NOT AVAILABLE";
  $("overnightGaps").textContent="NOT CALCULATED";
  status.textContent="Overnight bar request failed: "+error.message+" · Requested Arizona "+$("overnightFrom").value+" → "+$("overnightTo").value+" · UTC "+fromUtc+" → "+toUtc+". Check provider configuration and API logs.";
  $("overnightInterpretation").textContent="No successful response for this request. Previous results were cleared. Do not infer missing bars or Overnight qualification.";
 } finally { button.disabled=false; }
});
/*
/// MODULE: Overnight provider coverage control
/// PURPOSE: Compare selected symbol and SPY over the same explicit UTC window.
/// SAFETY: Descriptive coverage only; no inference of no-trade, entitlement, or qualification from empty/sparse responses.
*/
$("overnightCoverageForm")?.addEventListener("submit", async event => {
 event.preventDefault();
 const status=$("overnightCoverageStatus"), rows=$("overnightCoverageRows"), button=$("overnightCoverageRun");
 const symbol=$("overnightSymbol").value.trim().toUpperCase();
 const fromValue=$("overnightCoverageFrom").value, toValue=$("overnightCoverageTo").value;
 const fromUtc=new Date(fromValue+"Z"), toUtc=new Date(toValue+"Z");
 if(!/^[A-Z0-9.-]{1,8}$/.test(symbol)){status.textContent="Enter a valid Overnight symbol first.";return;}
 if(!Number.isFinite(fromUtc.getTime())||!Number.isFinite(toUtc.getTime())||fromUtc>=toUtc||toUtc-fromUtc>31*86400000){status.textContent="Enter a valid UTC window (From before To; maximum 31 days).";return;}
 const symbols=[...new Set([symbol,"SPY"])];
 button.disabled=true; rows.replaceChildren(); status.textContent="Requesting "+symbols.join(" and ")+" over the same UTC window…";
 try {
  const results=await Promise.all(symbols.map(async ticker=>{
   const params=new URLSearchParams({symbol:ticker,timeframe:$("overnightTimeframe").value,from:fromUtc.toISOString(),to:toUtc.toISOString(),providerName:"Alpaca"});
   try{return {symbol:ticker,data:await overnightFetchJson("/api/market-data/bars?"+params.toString())};}
   catch(error){return {symbol:ticker,error:error.message};}
  }));
  for(const result of results){
   const tr=document.createElement("tr");
   const data=result.data||{}, count=Number(data.barCount??(data.bars||[]).length)||0;
   const first=data.firstSourceTimestampUtc||"—", latest=data.latestSourceTimestampUtc||"—";
   const interpretation=result.error?"REQUEST FAILED":count===0?"EMPTY RESPONSE · CAUSE UNKNOWN":count<5?"SPARSE SOURCE COVERAGE · NOT COMPLETE SESSION COVERAGE":"BARS RETURNED · COVERAGE STILL REQUIRES REVIEW";
   const values=[result.symbol,result.error?"Alpaca · unavailable":(data.provider||"Alpaca")+" / "+(data.feed||"feed unknown"),result.error?"—":String(count),result.error?"—":first+" / "+latest,interpretation+(result.error?": "+result.error:"")];
   for(const value of values){const td=document.createElement("td");td.textContent=String(value);tr.append(td);} rows.append(tr);
  }
  const spy=results.find(x=>x.symbol==="SPY"), selected=results.find(x=>x.symbol===symbol);
  const spyCount=Number(spy?.data?.barCount??0), selectedCount=Number(selected?.data?.barCount??0);
  status.textContent="Control complete · "+(spyCount>0?"SPY returned "+spyCount+" post-market observation(s); IEX delivered some data in this window.":"SPY returned no bars; feed coverage remains unresolved.")+" "+(symbol==="SPY"?"Selected ticker is the control symbol.":symbol+" returned "+selectedCount+" bar(s). Sparse results are not proof of complete coverage.");
 } catch(error){status.textContent="Coverage comparison failed: "+error.message;}
 finally{button.disabled=false;}
});

$("overnightRefreshSnapshots")?.addEventListener("click",refreshOvernightSnapshots);
$("mode")?.addEventListener("change",()=>{ if($("mode").value==="overnight"){initializeOvernightWindow();refreshOvernightSnapshots();} });
initializeOvernightWindow();


/// MODULE: Historical V2 decision replay
/// PURPOSE: Requests deterministic point-in-time decisions from persisted bars using the same V2 engine.
/// SAFETY: Requires an explicit UTC as-of timestamp and feed; server excludes bars whose close occurs after that time.
const replayAsOfLocal=$("replayAsOfLocal");
if(replayAsOfLocal&&!replayAsOfLocal.value)replayAsOfLocal.value=phoenixLocalInput(new Date());
$("historicalReplayForm")?.addEventListener("submit",async event=>{
 event.preventDefault();
 const symbol=($("replaySymbol")?.value||"").trim().toUpperCase();
 const feed=$("replayFeed")?.value||"";
 const localAsOf=($("replayAsOfLocal")?.value||"").trim();
 const hasPosition=$("replayHasPosition")?.checked===true;
 const status=$("replayStatus"),host=$("replayResult"),button=$("replayRun");
 if(!/^[A-Z0-9.-]{1,8}$/.test(symbol)){status.textContent="Enter a valid ticker symbol.";return;}
 let asOfUtc;
 try{asOfUtc=phoenixLocalToUtc(localAsOf);}catch(error){status.textContent=error.message;return;}
 const params=new URLSearchParams({symbol,providerName:"Alpaca",feed,asOfUtc,hasPosition:String(hasPosition)});
 button.disabled=true;status.textContent="Replaying persisted bars through V2SignalEngine… Arizona "+localAsOf+" ("+asOfUtc+" UTC).";host.replaceChildren();
 try{
  const response=await fetch("/api/market-data/replay?"+params.toString(),{cache:"no-store",headers:{Accept:"application/json"}});
  const data=await response.json();if(!response.ok)throw new Error(data.detail||data.error||("HTTP "+response.status));
  const decision=data.decision||{};
  const summary=document.createElement("p");
  summary.textContent=data.status==="REPLAYED"
   ? "REPLAYED · "+symbol+" · "+feed.toUpperCase()+" · Arizona "+localAsOf+" · "+(decision.state||"UNKNOWN")+" / "+(decision.action||"UNKNOWN")+" · score "+(decision.score??"DATA?")+" · hasPosition="+hasPosition+" · "+(decision.reason||"No reason returned.")
   : data.status+" · "+symbol+" · 1M bars "+(data.oneMinuteBars??"DATA?")+" · 5M bars "+(data.fiveMinuteBars??"DATA?")+" · "+(data.note||"No decision returned.");
  host.append(summary);
  const audit=document.createElement("pre");audit.className="replay-audit";audit.textContent=JSON.stringify(data,null,2);host.append(audit);
  status.textContent="Replay complete. Arizona local time was converted to UTC. No order was submitted. Historical position state is simulated only; broker positions are not connected.";
 }catch(error){status.textContent="Replay failed: "+error.message;host.textContent="No decision returned. Check that the API is current and stored-bar history exists.";}
 finally{button.disabled=false;}
});


/// MODULE: Boring Overnight READY signal (decision record docs/Engineering/Boring-Overnight-READY-Semantics-20261114.md)
/// PURPOSE: For each symbol: run the 20-session capture (fresh qualification snapshot), then POST /ready/evaluate and
/// render the signal, the limit, every gate, warnings, required actions and the catalyst sign-off form.
/// SAFETY: Decision support only. Sound plays only in effective LIVE mode, only on a new READY, and only after the
/// operator enabled it with a click. No order is submitted.
const readyState={soundEnabled:false,audio:null,lastStatus:{},autoTimer:null,running:false,operatorPrices:{}};
function readyEl(tag,cls,text){const node=document.createElement(tag);if(cls)node.className=cls;if(text!==undefined&&text!==null)node.textContent=String(text);return node;}
function readyAz(iso){if(!iso)return "DATA?";try{return new Date(iso).toLocaleString("en-US",{timeZone:"America/Phoenix",month:"short",day:"numeric",hour:"2-digit",minute:"2-digit"})+" AZ";}catch{return String(iso);}}
function readySymbols(){
 // 2026-11-17: no fallback to the focused symbol (it is SPY by default, so an empty box checked SPY). Empty box = active Top 4 group.
 const box=$("overnightReadySymbols");if(box&&!box.value.trim())syncReadySymbolsFromTopFour(true);
 const raw=(box?.value||"").trim();
 return [...new Set(raw.split(/[\s,;]+/).map(x=>x.trim().toUpperCase()).filter(x=>/^[A-Z0-9.-]{1,8}$/.test(x)))].slice(0,12);
}
/// <summary>The active Top 4 group's symbols (Boring Top 4, or My Top 4 when selected and complete). Called by the READY box sync.</summary>
function activeTopFourSymbols(){
 if(overnightShortlistMode==="manual"&&overnightManualSymbols.length===4)return overnightManualSymbols.slice();
 return getBoringOvernightCandidateRows(4).map(x=>String(x.symbol||"").trim().toUpperCase()).filter(Boolean);
}
var readyAutoFilledValue="";
/// <summary>True only after the operator types in the Symbols box. A value the browser restored on refresh is not typing, so a new import may replace it (operator report 2026-12-02). Set by the input listener, cleared by MCC's own fill.</summary>
var readyBoxTyped=false;
$("overnightReadySymbols")?.addEventListener("input",event=>{if(event.isTrusted)readyBoxTyped=true;});
/// <summary>Fills the READY symbol box from the active Top 4 group when it is empty or still holds MCC's own last fill (never overwrites typed symbols unless force). Called after import, group switch, the Use Top 4 button, and an empty Check READY.</summary>
function syncReadySymbolsFromTopFour(force=false){
 const box=$("overnightReadySymbols");if(!box)return;
 const current=box.value.trim();if(!force&&current&&readyBoxTyped&&current!==readyAutoFilledValue)return;
 const symbols=activeTopFourSymbols();if(!symbols.length)return;
 box.value=readyAutoFilledValue=symbols.join(", ");readyBoxTyped=false;
}
$("overnightReadyUseTopFour")?.addEventListener("click",()=>{syncReadySymbolsFromTopFour(true);tidyReadyCards();void postOvernightWatchList(readySymbols());});
/// MODULE: Wider shadow pool (operator "Yes, build it" 2026-12-16).
/// PURPOSE: More READY checks per night means more Stage 0 trades per night. Use shortlist fills the box with up to 12 symbols that pass the
/// Boring shortlist rules (the Top 4 first, then the next ranked), minus catalyst-blocked and Exclusions symbols. Each check is tagged TOP4,
/// SHORTLIST or MANUAL (typed, not in the shortlist) so the Top 4 rule stays measurable on its own. Shadow only: no order is sent.
function shortlistSymbols(){return getBoringOvernightCandidateRows(12).map(x=>String(x.symbol||"").trim().toUpperCase()).filter(Boolean);}
function overnightPoolOf(symbol){
 const s=String(symbol||"").toUpperCase();
 if(activeTopFourSymbols().includes(s))return "TOP4";
 return shortlistSymbols().includes(s)?"SHORTLIST":"MANUAL";
}
$("overnightReadyUseShortlist")?.addEventListener("click",()=>{
 const box=$("overnightReadySymbols"),symbols=shortlistSymbols();if(!box)return;
 if(!symbols.length){const st=$("overnightReadyStatus");if(st)st.textContent="No symbols pass the Boring shortlist rules in the current import. Import today's Overnight scan first.";return;}
 const top=activeTopFourSymbols();const ordered=[...top,...symbols.filter(s=>!top.includes(s))].slice(0,12);
 box.value=ordered.join(", ");readyAutoFilledValue="";readyBoxTyped=true;tidyReadyCards();void postOvernightWatchList(readySymbols());
 const st=$("overnightReadyStatus");if(st)st.textContent="Shortlist loaded: "+ordered.length+" symbol(s) ("+Math.min(4,top.length)+" Top 4, "+Math.max(0,ordered.length-top.length)+" more). Click Check READY now. Shadow only: no order is sent.";
});
/// MODULE: Server-side Overnight READY watcher (operator "Yes, build it" 2026-12-15).
/// PURPOSE: The server re-checks today's symbols in the buy windows even with this tab closed, but only for the list the Dashboard hands it (the Top 4 is worked out here).
/// Posts the READY symbols only on an operator action (Use Top 4, a typed change, a check): never on page load, because the box can hold yesterday's symbols the browser restored. Shows what the watcher last did. History only: no order is ever sent.
async function postOvernightWatchList(symbols){
 const list=(symbols||[]).filter(Boolean);if(!list.length)return;
 try{await readyPost("/api/boring-overnight/ready/watch-list",{symbols:list,scanDate:scanFreshness(scannerData.importedMeta).date||null,topFour:activeTopFourSymbols()});}catch{/* the status line below reports a missing list */}
}
async function loadOvernightWatcherStatus(){
 const line=$("overnightWatcherStatus");if(!line)return;
 try{
  const r=await fetch("/api/boring-overnight/ready/watcher-status",{cache:"no-store",headers:{Accept:"application/json"}});
  if(!r.ok){line.textContent="Server watcher: status unavailable (restart MCC).";return;}
  const s=await r.json();
  const per=(s.perSymbol||[]).map(p=>p.symbol+" "+p.result+(p.checkedAtUtc?" "+readyAz(p.checkedAtUtc):"")).join(" · ");
  line.textContent="Server watcher: "+s.status+(per?" Last: "+per+".":"");
 }catch{line.textContent="Server watcher: status unavailable.";}
}
$("overnightReadySymbols")?.addEventListener("change",()=>void postOvernightWatchList(readySymbols()));
setInterval(()=>{if(!document.hidden&&$("mode")?.value==="overnight")void loadOvernightWatcherStatus();},30000);
void loadOvernightWatcherStatus();
function playReadyAlert(){
 if(!readyState.soundEnabled)return;
 try{
  const AudioContextType=window.AudioContext||window.webkitAudioContext;if(!AudioContextType)return;
  readyState.audio=readyState.audio||new AudioContextType();if(readyState.audio.state==="suspended")void readyState.audio.resume();
  const now=readyState.audio.currentTime;
  [660,880,1320].forEach((frequency,index)=>{const osc=readyState.audio.createOscillator(),gain=readyState.audio.createGain(),start=now+index*.2;osc.type="sine";osc.frequency.value=frequency;gain.gain.setValueAtTime(.0001,start);gain.gain.exponentialRampToValueAtTime(.18,start+.02);gain.gain.exponentialRampToValueAtTime(.0001,start+.16);osc.connect(gain);gain.connect(readyState.audio.destination);osc.start(start);osc.stop(start+.18);});
 }catch(error){const b=$("overnightReadySound");if(b)b.title="Sound unavailable: "+error.message;}
}
$("overnightReadySound")?.addEventListener("click",async()=>{
 readyState.soundEnabled=!readyState.soundEnabled;
 const b=$("overnightReadySound");
 if(b){b.textContent=readyState.soundEnabled?"READY sound: ON (live mode only)":"Enable READY sound";b.setAttribute("aria-pressed",String(readyState.soundEnabled));}
 if(readyState.soundEnabled){const A=window.AudioContext||window.webkitAudioContext;if(A){readyState.audio=readyState.audio||new A();if(readyState.audio.state==="suspended")await readyState.audio.resume();}}
});
async function readyPost(url,body){
 const response=await fetch(url,{method:"POST",headers:{"Content-Type":"application/json",Accept:"application/json"},body:JSON.stringify(body)});
 let data=null;try{data=await response.json();}catch{data=null;}
 if(!response.ok)throw new Error((data&&(data.error||data.detail||data.title))||("HTTP "+response.status));
 return data;
}
/// <summary>
/// One glanceable line with the snapshot's history and Daily inputs (2026-11-17, operator request), so a DATA? card still
/// shows what is known. ✓/✗ marks use the published hard-gate thresholds (win >= 60%, 20D avg >= 0.10%, 5D > 20D,
/// close > SMA20 and >= $5, 20D avg volume >= 500,000); display only, the server's gates decide. Missing values read DATA?.
/// Called by renderReadyCard.
/// </summary>
function readyHistoryLine(h){
 if(!h)return null;
 const num=v=>typeof v==="number"&&Number.isFinite(v);
 const pct=v=>num(v)?(v>=0?"+":"")+v.toFixed(2)+"%":"DATA?";
 const mark=(ok,v)=>num(v)?(ok?" ✓":" ✗"):"";
 const vol=v=>!num(v)?"DATA?":v>=1e6?(v/1e6).toFixed(2)+"M":Math.round(v/1e3)+"K";
 const parts=[
  "Win "+(num(h.winRatePct)?h.winRatePct.toFixed(0)+"%":"DATA?")+mark(h.winRatePct>=60,h.winRatePct),
  "20D "+pct(h.averagePct20)+mark(h.averagePct20>=0.10,h.averagePct20),
  "5D "+pct(h.averagePct5)+mark(num(h.averagePct20)&&h.averagePct5>h.averagePct20,h.averagePct5),
  "median "+pct(h.medianPct20),
  "close "+(num(h.close)?h.close.toFixed(2):"DATA?")+" vs SMA20 "+(num(h.sma20)?h.sma20.toFixed(2):"DATA?")+mark(num(h.sma20)&&h.close>h.sma20&&h.close>=5,h.close),
  "avg vol "+vol(h.averageDailyVolume20)+mark(h.averageDailyVolume20>=500000,h.averageDailyVolume20)
 ];
 const pairs=num(h.validPairs)?h.validPairs+"/"+(h.requiredPairs??20)+" nights":"nights DATA?";
 const p=readyEl("p","ready-history","History ("+pairs+", as of "+readyAz(h.asOfUtc)+"): "+parts.join(" · "));
 p.title="From the 20-night capture snapshot (SIP). ✓/✗ use the published thresholds for display; the READY gates decide. This describes the last 20 nights; in MCC's 2-year research history (49 symbols) a stock's trailing overnight statistics did not predict its next night (docs/Research/Overnight-Prior-Gap-And-History-Predictiveness-20261202.md).";
 p.append(readyEl("span","muted small"," · last 20 nights, not a forecast"));
 return p;
}
var similarNightsCache=new Map();
/// <summary>
/// Builds the research-only "Similar past nights" line (operator "Yes" 2026-12-02): what happened on past nights with the
/// same previous-overnight-move band and the same READY history-gate state, from the newest History export
/// (GET /api/research/similar-nights). It fills in after the card is drawn, is cached 10 minutes per query, and is history,
/// never a forecast, READY, a quote or a trade instruction. Called by renderReadyCard.
/// </summary>
function readySimilarNightsLine(h){
 if(!h)return null;
 const num=v=>typeof v==="number"&&Number.isFinite(v);
 const p=readyEl("p","ready-similar muted small","Similar past nights (research): loading…");
 if(![h.winRatePct,h.averagePct20,h.averagePct5].every(num)||!num(h.currentOvernightPct)){p.textContent="Similar past nights (research): Data not found in sources (needs the 20-night history and the previous overnight move).";return p;}
 const query="winRatePct="+h.winRatePct+"&avg20="+h.averagePct20+"&avg5="+h.averagePct5+"&prevPct="+h.currentOvernightPct;
 const show=data=>{
  if(!data){p.textContent="Similar past nights (research): Data not found in sources (run History export first).";return;}
  const f=(v,d)=>num(v)?(v>=0?"+":"")+v.toFixed(d)+"%":"n/a";
  const g=data.similar,a=data.all;
  p.textContent="Similar past nights (research, "+data.symbolCount+" symbols, "+(data.firstBuyDate||"?")+" to "+(data.lastBuyDate||"?")+"): "+data.pattern+" · "+g.nights+" nights · win "+(num(g.winPct)?g.winPct.toFixed(1)+"%":"n/a")+" · mean "+f(g.meanPct,2)+(num(g.meanLowPct)?" (95% range "+f(g.meanLowPct,2)+" to "+f(g.meanHighPct,2)+")":"")+" · median "+f(g.medianPct,2)+" · all nights: win "+(num(a.winPct)?a.winPct.toFixed(1)+"%":"n/a")+", mean "+f(a.meanPct,2)+". "+(data.warning?data.warning+" ":"")+data.disclaimer;
 };
 const cached=similarNightsCache.get(query);
 if(cached&&Date.now()-cached.at<600000){show(cached.data);return p;}
 fetch("/api/research/similar-nights?"+query,{cache:"no-store",headers:{Accept:"application/json"}})
  .then(async response=>{const data=response.ok?await response.json():null;similarNightsCache.set(query,{at:Date.now(),data});show(data);})
  .catch(error=>{p.textContent="Similar past nights (research): unavailable ("+error.message+").";});
 return p;
}
/// <summary>True when the result is for a buy session other than the check's own Eastern date (after the late deadline,
/// a weekend, or a holiday). Mirrors the server's sign-off rule. Called by renderReadyCard.</summary>
function readyIsNextSession(result){
 if(!result?.buySessionDate||!result?.evaluatedAtUtc)return false;
 try{const eastern=new Intl.DateTimeFormat("en-CA",{timeZone:"America/New_York",year:"numeric",month:"2-digit",day:"2-digit"}).format(new Date(result.evaluatedAtUtc));return eastern!==String(result.buySessionDate);}catch{return false;}
}
/// <summary>
/// Builds the label form for one article on a READY card: choose a label, write 40+ characters of facts, Save label
/// (POST /api/market-data/catalyst-reviews, then re-check). Used for unlabelled articles and, since 2026-11-17, for
/// "Change label" on articles that already carry a label (labels are append-only; the newest one counts).
/// Called by renderReadyCard.
/// </summary>
function readyReviewForm(result,article){
  const f=readyEl("form","ready-review");
  const head=readyEl("div","ready-review-head");
  const link=document.createElement("a");link.textContent=article.headline;link.target="_blank";link.rel="noopener noreferrer";if(article.url)link.href=article.url;
  head.append(readyEl("strong",null,"Label this article: "),link,readyEl("span","muted small"," · "+(article.source||"source unknown")+" · "+(article.publishedAtUtc?readyAz(article.publishedAtUtc):"time unknown")+" · triage "+(article.severity||"?")+(article.currentLabel?" · current label "+article.currentLabel:"")));
  const select=document.createElement("select");
  [["","Choose a label…"],["NON_MATERIAL","NON_MATERIAL — routine, unlikely to matter overnight"],["IRRELEVANT","IRRELEVANT — not about this company"],["DUPLICATE","DUPLICATE — repeat of a reviewed article"],["MATERIAL_EVENT","MATERIAL_EVENT — significant but not adverse"],["MATERIAL_RISK","MATERIAL_RISK — specifically adverse"],["UNCERTAIN","UNCERTAIN — cannot tell from the source"]].forEach(([v,t])=>{const o=document.createElement("option");o.value=v;o.textContent=t;select.append(o);});
  const notes=document.createElement("textarea");notes.rows=2;notes.maxLength=2000;notes.placeholder="What the article says and why that supports the label (at least 40 characters). Open and read the source first.";notes.className="ready-review-notes";
  const save=readyEl("button",null,"Save label");save.type="submit";
  const msg=readyEl("span","muted small","");
  f.append(head,select,notes,save,msg);
  f.addEventListener("submit",async event=>{
   event.preventDefault();
   if(!select.value){msg.textContent=" Choose a label.";return;}
   if(notes.value.trim().length<40){msg.textContent=" Notes need at least 40 characters of article facts.";return;}
   if(!article.url){msg.textContent=" This article has no URL, so it cannot be reviewed here.";return;}
   save.disabled=true;msg.textContent=" Saving…";
   try{
    await readyPost("/api/market-data/catalyst-reviews",{symbol:result.symbol,articleId:article.id,headline:article.headline,url:article.url,publishedAtUtc:article.publishedAtUtc,source:article.source,label:select.value,ruleSetVersion:article.ruleSetVersion,notes:notes.value.trim(),predictedSeverity:["RISK","MATERIAL","UNCLASSIFIED"].includes(String(article.severity||"").toUpperCase())?String(article.severity).toUpperCase():null,predictedCategories:article.categories&&article.categories.length?article.categories:null});
    msg.textContent=" Saved. Re-checking…";
    const updated=await readyPost("/api/boring-overnight/ready/evaluate",{symbol:result.symbol,operatorPrice:readyState.operatorPrices[result.symbol]??null});
    handleReadyResult(updated,"label saved");
   }catch(error){msg.textContent=" Not saved: "+error.message;save.disabled=false;}
  });
  return f;
}
/// <summary>
/// Saves or lifts an operator "Mark catalyst negative" block for one symbol (stored per browser with the Boring Top 4
/// catalyst blocks, {date,reason,manual:true}). Called by the negative-catalyst form and its Lift block button.
/// </summary>
function setManualCatalystBlock(result,reason,kind){
 const symbol=String(result.symbol||"").toUpperCase();
 let all={};try{all=JSON.parse(localStorage.getItem(CATALYST_BLOCKED_KEY)||"{}")||{};}catch{all={};}
 const hadBlock=all[symbol];
 if(reason)logBlockEvent(symbol,"SET",kind==="QUALIFICATION"?"OPERATOR_QUALIFICATION":"OPERATOR_NEGATIVE","OPERATOR_FORM",result.buySessionDate,reason);
 else if(hadBlock)logBlockEvent(symbol,"LIFT",hadBlock.kind==="QUALIFICATION"?"OPERATOR_QUALIFICATION":"OPERATOR_NEGATIVE","OPERATOR_LIFT",hadBlock.date,"");
 if(reason)all[symbol]={date:result.buySessionDate,reason:String(reason).slice(0,400),manual:true,...(kind?{kind}:{})};else delete all[symbol];
 try{localStorage.setItem(CATALYST_BLOCKED_KEY,JSON.stringify(all));}catch{}
 try{renderOvernightShortlistPicker(Array.isArray(scannerData.imported)?scannerData.imported:[]);}catch{}
 updateOvernightShortlistMode();syncReadySymbolsFromTopFour();
 if($("mode")?.value==="overnight")renderMorningReport();
}
/// <summary>
/// Builds the "Mark catalyst negative" form for a READY card: choose the adverse reason, write 40+ characters of facts,
/// optional source link. Needed when MCC found no article to label (for example news seen in Schwab or TOS). It never
/// calls the server and never creates READY; it blocks the symbol for the buy-session day in this browser and removes
/// it from the Boring Top 4. Called by renderReadyCard.
/// </summary>
function readyNegativeCatalystForm(result){
 const f=readyEl("form","ready-review ready-negative");
 f.append(readyEl("strong",null,"Mark catalyst negative or Qualification concern (blocks "+result.symbol+" for "+result.buySessionDate+"): "));
 const select=document.createElement("select");
 [["","Select the negative catalyst reason…"],["LEGAL_REGULATORY","Legal or regulatory action"],["OFFERING_DILUTION","Offering, dilution or financing"],["EARNINGS_GUIDANCE","Earnings miss or guidance cut"],["DOWNGRADE","Analyst downgrade"],["LIQUIDITY_SOLVENCY","Liquidity, solvency or listing threat"],["PRODUCT_SAFETY","Product, safety or recall issue"],["OTHER_ADVERSE","Other adverse news (explain in the notes)"],["QUALIFICATION","Qualification concern, not news (write the specific one in the notes)"]].forEach(([v,t])=>{const o=document.createElement("option");o.value=v;o.textContent=t;select.append(o);});
 const notes=document.createElement("textarea");notes.rows=2;notes.maxLength=1000;notes.className="ready-review-notes";notes.placeholder="What the news says and why it is adverse (at least 40 characters). A price drop alone is not a catalyst.";
 const link=document.createElement("input");link.type="url";link.className="ready-note";link.placeholder="Source link (optional)";
 const save=readyEl("button",null,"Mark negative and block");save.type="submit";
 const msg=readyEl("span","muted small","");
 f.append(select,notes,link,save,msg);
 f.addEventListener("submit",event=>{
  event.preventDefault();
  if(!select.value){msg.textContent=" Select the negative catalyst reason.";return;}
  if(notes.value.trim().length<40){msg.textContent=" Notes need at least 40 characters of facts.";return;}
  const text=select.options[select.selectedIndex].textContent+" — "+notes.value.trim()+(link.value.trim()?" ("+link.value.trim()+")":"");
  setManualCatalystBlock(result,(select.value==="QUALIFICATION"?"Marked by you (Qualification): ":"Marked negative by you: ")+text,select.value==="QUALIFICATION"?"QUALIFICATION":null);
  handleReadyResult(result,"marked negative");
 });
 return f;
}
function renderReadyCard(result,captureNote){
 // 2026-11-17: a late-window READY is observe-only, so it must not look like a green buy signal.
 const lateObserve=result.status==="READY"&&result.entryWindow==="LATE";
 // 2026-11-17: "WAITING FOR BUY WINDOW" (DATA? only from session-only inputs) gets a calm style, not the DATA? one.
 const waiting=result.signalLabel==="WAITING FOR BUY WINDOW";
 const card=readyEl("article","ready-card "+(lateObserve?"ready-late-observe":waiting?"ready-waiting":"ready-"+String(result.status||"DATA").replace(/[^A-Z_]/gi,"")));
 card.dataset.symbol=result.symbol;
 const head=readyEl("div","ready-head");
 head.append(readyEl("strong","ready-symbol",result.symbol),readyEl("span","ready-label",result.signalLabel||result.status));
 card.append(head);
 const untested=result.limitBasis==="UNTESTED_HEURISTIC";
 const limit=result.calculatedLimitSell!=null
  ?"Limit sell (GTC_EXT): $"+Number(result.calculatedLimitSell).toFixed(2)+(untested?" · LIMIT UNTESTED — your +"+Number(result.targetReturnPct).toFixed(2)+"% heuristic":" · tested target +"+Number(result.targetReturnPct).toFixed(2)+"%")+" on entry price $"+Number(result.referencePrice).toFixed(2)+" (see SELL_LIMIT for its source) · re-check against your fill"
  :"Limit sell: DATA? — not issued";
 card.append(readyEl("p","ready-limit"+(untested?" ready-limit-untested":""),limit));
 const late=result.entryWindow==="LATE";
 card.append(readyEl("p","muted small","Buy session "+result.buySessionDate+" · final hour "+readyAz(result.buyWindowStartUtc)+" – "+readyAz(result.buyDeadlineUtc)+" · late window (after-hours, LMT EXT) until "+readyAz(result.lateBuyDeadlineUtc)+(late?" · NOW IN LATE WINDOW":"")+" · sell session "+result.sellSessionDate+" · checked "+readyAz(result.evaluatedAtUtc)+(captureNote?" · "+captureNote:"")));
 const historyLine=readyHistoryLine(result.history);if(historyLine)card.append(historyLine);
 const similarLine=readySimilarNightsLine(result.history);if(similarLine)card.append(similarLine);
 // 2026-11-17: after the late deadline (or on a non-session day) MCC evaluates the NEXT buy session. The server only
 // accepts a sign-off on the buy-session day itself, so say so up front and hide the form instead of failing on click.
 const nextSession=readyIsNextSession(result);
 if(nextSession){
  const weekday=(()=>{try{return new Date(result.buySessionDate+"T12:00:00Z").toLocaleDateString("en-US",{weekday:"long",timeZone:"UTC"});}catch{return "";}})();
  card.append(readyEl("p","ready-next-session","⏭ Today's buy windows are closed. This check is for the next buy session, "+weekday+" "+result.buySessionDate+": final hour "+readyAz(result.buyWindowStartUtc)+" – "+readyAz(result.buyDeadlineUtc)+", late window until "+readyAz(result.lateBuyDeadlineUtc)+". Catalyst sign-off opens that day. Come back after that day's Overnight scan and click Check READY now again."));
 }
 const gates=readyEl("ul","ready-gates");
 (result.gates||[]).forEach(g=>{const li=readyEl("li","ready-gate gate-"+String(g.state).replace(/[^A-Z_]/gi,""));li.append(readyEl("span","gate-state",g.state),readyEl("span","gate-code",g.code),readyEl("span","gate-detail",g.detail));gates.append(li);});
 card.append(gates);
 if((result.warnings||[]).length){const w=readyEl("ul","ready-warnings");result.warnings.forEach(x=>w.append(readyEl("li",null,"⚠ "+x)));card.append(w);}
 if((result.qualificationNotes||[]).length){const n=readyEl("ul","ready-notes muted small");result.qualificationNotes.forEach(x=>n.append(readyEl("li",null,"ℹ "+x)));card.append(n);}
 // Late window: the free IEX feed has no after-hours trades, so the operator types the after-hours price from TOS/Schwab.
 if(result.entryWindow==="LATE"){
  const pf=readyEl("form","ready-operator-price");
  pf.append(readyEl("strong",null,"Your after-hours price (from TOS/Schwab): "));
  const input=document.createElement("input");input.type="number";input.step="0.01";input.min="0.01";input.placeholder="e.g. 122.85";input.value=readyState.operatorPrices[result.symbol]??"";input.className="ready-price";
  const go=readyEl("button",null,"Re-check with this price");go.type="submit";
  const pm=readyEl("span","muted small"," The free data feed has no after-hours trades. Re-checks reuse this price until you change it.");
  pf.append(input,go,pm);
  pf.addEventListener("submit",async event=>{
   event.preventDefault();
   const price=Number(input.value);
   if(!Number.isFinite(price)||price<=0){pm.textContent=" Enter a positive price.";return;}
   readyState.operatorPrices[result.symbol]=price;go.disabled=true;pm.textContent=" Re-checking…";
   try{const updated=await readyPost("/api/boring-overnight/ready/evaluate",{symbol:result.symbol,operatorPrice:price});handleReadyResult(updated,"operator price "+price.toFixed(2));}
   catch(error){pm.textContent=" Not checked: "+error.message;go.disabled=false;}
  });
  card.append(pf);
 }
 const actions=(result.requiredActions||[]).filter(x=>!(nextSession&&/^sign off/i.test(String(x))));
 if(actions.length){const a=readyEl("ul","ready-actions");actions.forEach(x=>a.append(readyEl("li",null,"→ "+x)));card.append(a);}
 // Inline catalyst review (2026-11-16): label each unreviewed article here instead of the 2.6 queue,
 // which only lists articles for the active top-four group. Labels are append-only research data.
 (result.articlesToReview||[]).forEach(article=>card.append(readyReviewForm(result,article)));
 // 2026-11-17 (operator request): already-labelled articles can be relabelled here (e.g. a MATERIAL_RISK slip).
 (result.labelledArticles||[]).forEach(article=>{
  const d=readyEl("details","ready-change-label");
  const sum=readyEl("summary",null,"Change label · "+(article.currentLabel||"?")+" · "+(article.headline.length>90?article.headline.slice(0,90)+"…":article.headline));
  d.append(sum,readyReviewForm(result,article));card.append(d);
 });
 const manualBlock=readCatalystBlocked()[String(result.symbol||"").toUpperCase()];
 if(manualBlock&&manualBlock.manual){
  const box=readyEl("div","ready-review ready-negative");
  box.append(readyEl("strong",null,"BLOCKED by you ("+manualBlock.date+"): "),document.createTextNode(manualBlock.reason+" "));
  const lift=readyEl("button",null,"Lift block");lift.type="button";
  lift.addEventListener("click",()=>{setManualCatalystBlock(result,null);handleReadyResult(result,"block lifted");});
  box.append(lift,readyEl("span","muted small"," Saved in this browser only; the server still shows its own catalyst result above."));
  card.append(box);
 }else if(!nextSession&&result.catalystState!=="BLOCKED")card.append(readyNegativeCatalystForm(result));
 // 2026-12-31 (operator "Yes, build that"): when the earnings calendar cannot answer, the operator confirms earnings here.
 if(!nextSession&&(result.gates||[]).some(g=>g.code==="EARNINGS"&&g.state==="DATA?"))card.append(readyEarningsForm(result));
 if(!nextSession&&result.catalystState!=="OPERATOR_ATTESTED"&&result.catalystState!=="BLOCKED"&&!(manualBlock&&manualBlock.manual)){
  const form=readyEl("form","ready-signoff");
  form.append(readyEl("strong",null,"Catalyst sign-off for "+result.buySessionDate+" — tick what you checked:"));
  [["SCHWAB_NEWS","Schwab news"],["SEC_EDGAR","SEC EDGAR filings"],["COMPANY_IR","Company investor relations"],["OTHER","Other (name it in the note)"]].forEach(([value,label])=>{
   const l=readyEl("label","inline-check");const box=document.createElement("input");box.type="checkbox";box.value=value;l.append(box,document.createTextNode(" "+label));form.append(l);});
  const note=document.createElement("input");note.placeholder="Note (optional; required for Other), e.g. good news you saw";note.maxLength=300;note.className="ready-note";
  const submit=readyEl("button",null,"Sign off: nothing blocking");submit.type="submit";
  const msg=readyEl("span","muted small","");
  form.append(note,submit,msg);
  form.addEventListener("submit",async event=>{
   event.preventDefault();
   const sources=[...form.querySelectorAll("input[type=checkbox]:checked")].map(x=>x.value);
   submit.disabled=true;msg.textContent="Saving sign-off…";
   try{
    await readyPost("/api/boring-overnight/catalyst-attestations",{symbol:result.symbol,sourcesChecked:sources,note:note.value});
    msg.textContent="Saved. Re-checking…";
    const updated=await readyPost("/api/boring-overnight/ready/evaluate",{symbol:result.symbol,operatorPrice:readyState.operatorPrices[result.symbol]??null});
    handleReadyResult(updated,"sign-off saved");
   }catch(error){msg.textContent="Not saved: "+error.message;submit.disabled=false;}
  });
  card.append(form);
 }
 card.append(readyEl("p","muted small",result.modeNote||""));
 return card;
}
/// <summary>
/// Earnings confirmation for one card (2026-12-31). Shown only while the EARNINGS gate is DATA?; the server still blocks
/// any report the calendar does list. Called by renderReadyCard.
/// </summary>
function readyEarningsForm(result){
 const form=readyEl("form","ready-signoff");
 form.append(readyEl("strong",null,"Earnings check for "+result.symbol+": no report before the next open? Tick where you looked:"));
 [["COMPANY_IR","Company investor relations"],["SCHWAB_NEWS","Schwab"],["OTHER","Other (name it in the note)"]].forEach(([value,label])=>{
  const l=readyEl("label","inline-check");const box=document.createElement("input");box.type="checkbox";box.value=value;l.append(box,document.createTextNode(" "+label));form.append(l);});
 const note=document.createElement("input");note.placeholder="Note (required for Other), e.g. next report date";note.maxLength=300;note.className="ready-note";
 const submit=readyEl("button",null,"Confirm: no report before the next open");submit.type="submit";
 const msg=readyEl("span","muted small","");
 form.append(note,submit,msg);
 form.addEventListener("submit",async event=>{
  event.preventDefault();
  const sources=[...form.querySelectorAll("input[type=checkbox]:checked")].map(x=>x.value);
  submit.disabled=true;msg.textContent="Saving confirmation…";
  try{
   await readyPost("/api/boring-overnight/earnings-attestations",{symbol:result.symbol,sourcesChecked:sources,note:note.value});
   msg.textContent="Saved. Re-checking…";
   const updated=await readyPost("/api/boring-overnight/ready/evaluate",{symbol:result.symbol,operatorPrice:readyState.operatorPrices[result.symbol]??null});
   handleReadyResult(updated,"earnings confirmed");
  }catch(error){msg.textContent="Not saved: "+error.message;submit.disabled=false;}
 });
 return form;
}
/// <summary>All READY cards, both the live list and the "Removed from the Top 4" box. Called by handleReadyResult and readyCardBusy.</summary>
function allReadyCards(){return [...document.querySelectorAll("#overnightReadyCards > [data-symbol], #overnightReadyRemoved [data-symbol]")];}
/// <summary>
/// 2026-12-02 (operator report: blocked HUM stayed beside its replacement, 5 cards): moves the card of any symbol that is
/// blocked (catalyst, Qualification or your negative mark) and is no longer in the Symbols box into a collapsed
/// "Removed from the Top 4" box under the cards, and moves it back when the block lifts or the symbol is typed back in.
/// Called after each READY result, each check and Use Top 4.
/// </summary>
function tidyReadyCards(){
 const host=$("overnightReadyCards");if(!host)return;
 let box=$("overnightReadyRemoved");
 if(!box){box=document.createElement("details");box.id="overnightReadyRemoved";box.className="ready-removed";host.insertAdjacentElement("afterend",box);box.append(document.createElement("summary"));}
 const blocked=catalystBlockedSymbols();const inBox=new Set(readySymbols());
 for(const card of allReadyCards()){
  const symbol=String(card.dataset.symbol||"").toUpperCase();const away=blocked.has(symbol)&&!inBox.has(symbol);
  if(away&&card.parentElement===host)box.append(card);
  else if(!away&&card.parentElement===box)host.append(card);
 }
 const moved=[...box.querySelectorAll("[data-symbol]")].map(x=>x.dataset.symbol);
 box.querySelector("summary").textContent="Removed from the Top 4 (blocked): "+moved.join(", ")+" — open to read why or Lift block";
 box.hidden=!moved.length;
}
function handleReadyResult(result,captureNote){
 const host=$("overnightReadyCards");if(!host)return;
 const card=renderReadyCard(result,captureNote);
 const existing=allReadyCards().find(x=>x.dataset.symbol===result.symbol);
 if(existing)existing.replaceWith(card);else host.append(card);
 // 2026-11-17: anything typed into a card (label notes, sign-off note, after-hours price) marks it dirty, so the
 // automatic re-check skips that card instead of re-rendering it and wiping the text. A save re-renders it clean.
 card.addEventListener("input",()=>{card.dataset.dirty="1";});
 const mode=$("overnightReadyMode");
 if(mode)mode.textContent="Mode: "+String(result.effectiveMode||"shadow").toUpperCase()+(result.requestedMode==="live"&&result.effectiveMode!=="live"?" (live requested)":"")+" · "+result.loggedShadowSessions+"/10 shadow sessions logged";
 // 2026-12-01 (operator request): a catalyst BLOCKED symbol leaves the Boring Top 4 and the next-highest takes its place.
 if(recordCatalystBlock(result)){
  try{renderOvernightShortlistPicker(Array.isArray(scannerData.imported)?scannerData.imported:[]);}catch{}
  updateOvernightShortlistMode();syncReadySymbolsFromTopFour();
  if($("mode")?.value==="overnight")renderMorningReport();
 }
 tidyReadyCards();
 const previous=readyState.lastStatus[result.symbol];
 readyState.lastStatus[result.symbol]=result.status;
 if(result.status==="READY"&&previous!=="READY"&&result.effectiveMode==="live"&&!readCatalystBlocked()[String(result.symbol||"").toUpperCase()])playReadyAlert();
}
/// <summary>True when the operator is typing in this symbol's card (focus inside it, or unsaved text). Called by the automatic re-check.</summary>
function readyCardBusy(symbol){
 const card=allReadyCards().find(x=>x.dataset.symbol===symbol);
 return !!card&&(card.dataset.dirty==="1"||card.contains(document.activeElement));
}
async function runReadyCheck(auto=false){
 if(readyState.running)return;
 const symbols=readySymbols();const status=$("overnightReadyStatus");
 if(!symbols.length){if(status)status.textContent="Enter at least one valid symbol.";return;}
 // Stale-scan guard (operator "Yes, build it" 2026-12-16): the symbols come from the imported scan. When that scan is from another day
 // the automatic re-check does nothing, and a manual check is logged as stale-source so it is never counted in Stage 0.
 const scan=scanFreshness(scannerData.importedMeta);
 void postOvernightWatchList(symbols);
 if(auto&&scan.stale){if(status)status.textContent="Auto re-check paused: the imported scan is from "+scan.date+", not today ("+scan.today+"). Nothing is checked or logged. Run the Overnight scan in Thinkorswim, export it and import it.";return;}
 readyState.running=true;const button=$("overnightReadyEvaluate");if(button)button.disabled=true;
 let ready=0;
 try{
  const skipped=[];
  // 2026-12-30 (operator request): when a check blocks a pick and MCC refills the box with the next rank, that
  // replacement is checked in the same run (then the one after it, if it is blocked too). Never for a typed list.
  const box=$("overnightReadySymbols");const mccFilled=!!box&&box.value===readyAutoFilledValue;const startCount=symbols.length;
  for(const symbol of symbols){
   if(symbols.indexOf(symbol)>=startCount&&!readySymbols().includes(symbol))continue;
   if(auto&&readyCardBusy(symbol)){skipped.push(symbol);continue;}
   if(status)status.textContent="Capturing 20-session history and live inputs for "+symbol+"…";
   let captureNote="capture OK";
   try{await readyPost("/api/boring-overnight/capture-history",{symbol,providerName:"Alpaca",requiredWindow:20});}
   catch(error){captureNote="capture failed: "+error.message;}
   if(status)status.textContent="Checking READY for "+symbol+"…";
   try{const result=await readyPost("/api/boring-overnight/ready/evaluate",{symbol,operatorPrice:readyState.operatorPrices[symbol]??null,scanDate:scan.date||null,pool:overnightPoolOf(symbol)});if(result.status==="READY")ready++;handleReadyResult(result,captureNote);}
   catch(error){const host=$("overnightReadyCards");if(host){const c=readyEl("article","ready-card ready-DATA");c.dataset.symbol=symbol;c.append(readyEl("strong",null,symbol+" — check failed: "+error.message));const old=[...host.children].find(x=>x.dataset.symbol===symbol);if(old)old.replaceWith(c);else host.append(c);}}
   if(mccFilled&&box.value===readyAutoFilledValue&&symbols.length<20)for(const next of readySymbols())if(!symbols.includes(next))symbols.push(next);
  }
  if(symbols.length>startCount)void postOvernightWatchList(readySymbols());
  if(status)status.textContent=(auto?"Auto re-check: ":"")+"Checked "+(symbols.length-skipped.length)+" symbol(s) at "+readyAz(new Date().toISOString())+": "+ready+" READY. No order was sent."+(scan.stale?" ⚠ The imported scan is from "+scan.date+", not today: these checks are logged as stale-source and are not counted in Stage 0.":"")+(skipped.length?" Skipped while you type: "+skipped.join(", ")+" (save or click Check READY now).":"");
 }finally{readyState.running=false;if(button)button.disabled=false;}
}
$("overnightReadyEvaluate")?.addEventListener("click",()=>void runReadyCheck());
// 2026-11-17 (operator question): the automatic re-check is ON by default and the choice is remembered per browser.
// It runs only while a buy window is open and skips any card you are typing in.
const READY_AUTO_KEY="mcc.readyAutoRecheck.v1";
$("overnightReadyAuto")?.addEventListener("change",event=>{
 try{localStorage.setItem(READY_AUTO_KEY,String(event.target.checked));}catch{}
 if(readyState.autoTimer){clearInterval(readyState.autoTimer);readyState.autoTimer=null;}
 if(!event.target.checked)return;
 readyState.autoTimer=setInterval(async()=>{
  try{const r=await fetch("/api/market-session/clock",{cache:"no-store",headers:{Accept:"application/json"}});const clock=await r.json();if(clock&&(clock.overnightBuyWindowOpen===true||clock.overnightLateBuyWindowOpen===true))await runReadyCheck(true);}catch{}
 },120000);
});
{const box=$("overnightReadyAuto");if(box){let on=true;try{const v=localStorage.getItem(READY_AUTO_KEY);if(v!==null)on=v==="true";}catch{}box.checked=on;if(on)box.dispatchEvent(new Event("change"));}}
/// MODULE: READY shadow log
/// PURPOSE: Shows the shadow log table, and the automatic Day 2 outcome check on the section title so no click is needed.
/// The Auto columns show the Stage 0 Automated Overnight shadow plan and simulated exits (research only, no orders).
function readyAutoPct(x){return x==null?"—":(Number(x)>=0?"+":"")+Number(x).toFixed(2)+"%";}
function readyAutoPlan(a){
 if(!a)return "—";
 if(a.plan.status!=="PLANNED")return a.plan.status==="NO_SIGNAL"?"—":a.plan.status.replace(/_/g," ").toLowerCase();
 const base="LOC "+Number(a.plan.buyLimit).toFixed(2);
 if(a.status==="BUY_NOT_FILLED")return base+" · not filled (zero position)";
 const target=a.plan.targetReturnPct!=null?" (+"+Number(a.plan.targetReturnPct).toFixed(2)+"% median ON)":"";
 if(a.simulatedFill!=null&&a.sellLimit!=null)return base+" · fill "+Number(a.simulatedFill).toFixed(2)+" · sell "+Number(a.sellLimit).toFixed(2)+target;
 return base+" · "+a.status.toLowerCase();
}
function readyAutoSpy(a){
 if(!a||a.spyOvernightPct==null)return "—";
 const o=a.exitSellAtOpen&&a.exitSellAtOpen.returnPct!=null?a.exitSellAtOpen.returnPct:null;
 return "SPY "+readyAutoPct(a.spyOvernightPct)+(o==null?"":" · vs SPY "+readyAutoPct(Number(o)-Number(a.spyOvernightPct)));
}
function readyAutoControl(c){
 if(!c)return "—";
 if(c.plan.status!=="PLANNED")return c.plan.status.replace(/_/g," ").toLowerCase();
 if(c.status==="BUY_NOT_FILLED")return "not filled";
 return c.exitSellAtOpen?readyAutoExit(c.exitSellAtOpen):c.status.toLowerCase();
}
function readyAutoExit(e){
 if(!e)return "—";
 if(e.returnPct==null)return e.status;
 const how=e.status==="LIMIT_FILLED"?(e.exitReason==="TRADE_THROUGH_AT_OPEN"?" limit, filled at open":" limit"):(e.status==="SOLD_AT_OPEN"?" at open":" fallback");
 return readyAutoPct(e.returnPct)+how+(e.worstPricePct!=null?" (worst "+readyAutoPct(e.worstPricePct)+")":"");
}
async function loadReadyShadowLog(){
 const body=$("overnightReadyShadowBody");if(!body)return;
 body.textContent="Loading shadow log (may fetch Day 2 SIP history)…";
 try{
  const response=await fetch("/api/boring-overnight/ready/shadow-log",{cache:"no-store",headers:{Accept:"application/json"}});
  const data=await response.json();if(!response.ok)throw new Error(data.detail||data.title||("HTTP "+response.status));
  body.replaceChildren();
  body.append(readyEl("p",null,"Mode requested: "+data.requestedMode+" · logged sessions "+data.loggedSessions+"/"+data.minimumSessionsForLive+" · signalled "+data.signalledSessions+" · resolved "+data.resolvedSignals+" · limit touched on Day 2: "+data.touchedSignals+(data.resolvedSignals?" ("+Math.round(100*data.touchedSignals/data.resolvedSignals)+"%)":"")));
  const table=readyEl("table","ready-shadow-table");const headRow=readyEl("tr");
  if((data.poolGroups||[]).length){const label={TOP4:"Top 4",SHORTLIST:"wider shortlist (5th onward)",MANUAL:"typed, not in the shortlist",UNTAGGED:"before pools were tagged"};
   const parts=data.poolGroups.map(g=>{const s=g.summary,o=s.sellAtOpen;return (label[g.pool]||g.pool)+": "+g.rows+" symbol-night(s), planned "+s.planned+", resolved "+s.resolved+(o&&o.resolved?", sell at open mean "+readyAutoPct(o.meanReturnPct)+" (up "+o.wins+"/"+o.resolved+")":"");});
   body.append(readyEl("p",null,"By candidate pool (Top 4 stays measurable on its own): "+parts.join(" · ")));}
  if(data.staleSourceEntries)body.append(readyEl("p","muted small","Left out: "+data.staleSourceEntries+" check(s) whose symbols came from a scan of another day (stale-scan guard). They stay in the log file for audit and are not counted anywhere below."));
  const auto=data.automation;
  if(auto){const v=(x)=>x.resolved?"mean "+readyAutoPct(x.meanReturnPct)+", median "+readyAutoPct(x.medianReturnPct)+", up "+x.wins+"/"+x.resolved+", limit exits "+x.limitExits+", worst price "+readyAutoPct(x.worstPricePct):"none resolved";
   body.append(readyEl("p",null,"Automated Overnight Stage 0 (shadow only, no orders, "+auto.version+"): planned "+auto.planned+" of "+auto.signalled+" signalled · no order "+auto.noOrder+" · buy not filled "+auto.buyNotFilled+" · resolved "+auto.resolved+" · pending/incomplete "+auto.pendingOrIncomplete));
   body.append(readyEl("p",null,"Sell target = the symbol's 20-night median overnight return at the first READY. Exit at Day 2 open: "+v(auto.exitAtOpen)+" · Exit at Day 2 close: "+v(auto.exitAtClose)));
   if(auto.sellAtOpen)body.append(readyEl("p",null,"Benchmark, sell at the Day 2 open with no limit: "+v(auto.sellAtOpen)));}
  if((data.controlGroups||[]).length){const parts=data.controlGroups.map(g=>{const s=g.summary,o=s.sellAtOpen;return g.group+" "+g.sessions+" (planned "+s.planned+", resolved "+s.resolved+(o&&o.resolved?", sell at open mean "+readyAutoPct(o.meanReturnPct)+", up "+o.wins+"/"+o.resolved:"")+")";});
   body.append(readyEl("p",null,"Control group (the same fixed 15:30 ET rule on every symbol MCC evaluated, READY or not): "+parts.join(" · ")));}
  if(data.scorecard){const sc=data.scorecard;
   body.append(readyEl("p",null,"Stage 0 scorecard ("+(sc.status==="APPROVED"?"approved criteria":"PROPOSED criteria, NOT approved: no row is a verdict")+"): "+sc.buySessions+" buy sessions, "+sc.resolvedTrades+" resolved trades. "+sc.exitComparison));
   const st=readyEl("table"),sb=readyEl("tbody");
   sc.criteria.forEach(c=>{const tr=readyEl("tr");[c.number+". "+c.name,c.passMark,c.current,c.met===true?"met":c.met===false?"not met":"not measurable yet"].forEach(t=>tr.append(readyEl("td",null,t)));sb.append(tr);});
   st.append(sb);body.append(st);
   (sc.notes||[]).forEach(n=>body.append(readyEl("p",null,n)));}
  ["Buy day","Symbol","Checks","Signalled","Limit","Last status","Day 2 outcome","Day 2 high","Auto plan (LOC buy)","Auto exit at open","Auto exit at close","Sell at open (no limit)","SPY overnight / vs SPY","Control 15:30 ET (sell at open)"].forEach(h=>headRow.append(readyEl("th",null,h)));
  const thead=readyEl("thead");thead.append(headRow);table.append(thead);const tbody=readyEl("tbody");
  (data.rows||[]).forEach(r=>{const tr=readyEl("tr");[r.buySessionDate,r.symbol,r.evaluations,r.signalled?"READY "+readyAz(r.firstReadyAtUtc)+(r.windowAtFirstReady==="LATE"?" · LATE (observe only)":""):"no",r.limitAtFirstReady!=null?Number(r.limitAtFirstReady).toFixed(2):"—",r.lastStatus,r.outcome,r.day2High!=null?Number(r.day2High).toFixed(2):"—"].forEach(v=>tr.append(readyEl("td",null,v)));
   const a=r.automation;const planCell=readyEl("td",null,readyAutoPlan(a));if(a)planCell.title=a.detail+(a.plan&&a.plan.detail?" | "+a.plan.detail:"")+(a.plan&&a.plan.targetSource?" | median ON source: "+a.plan.targetSource:"");tr.append(planCell);
   [a&&a.exitAtOpen,a&&a.exitAtClose,a&&a.exitSellAtOpen].forEach(e=>{const td=readyEl("td",null,readyAutoExit(e));if(e)td.title=e.detail;tr.append(td);});
   tr.append(readyEl("td",null,readyAutoSpy(a)));
   const ctl=readyEl("td",null,readyAutoControl(r.control));if(r.control)ctl.title=r.control.detail+(r.control.plan&&r.control.plan.detail?" | "+r.control.plan.detail:"");tr.append(ctl);
   tbody.append(tr);});
  table.append(tbody);body.append(table);
  if((data.errors||[]).length)body.append(readyEl("p","notice","Errors: "+data.errors.join(" | ")));
  body.append(readyEl("p","muted small",data.note));
 }catch(error){body.textContent="Shadow log failed: "+error.message;}
}
$("overnightReadyShadowRefresh")?.addEventListener("click",()=>void loadReadyShadowLog());
$("overnightReadyShadow")?.addEventListener("toggle",event=>{if(event.target.open)void loadReadyShadowLog();});
let readyOutcomeCheckedAt=null;
async function loadReadyOutcomeCheck(){
 const title=$("overnightReadyShadowTitle");if(!title)return;
 try{
  const response=await fetch("/api/boring-overnight/ready/outcome-check",{cache:"no-store",headers:{Accept:"application/json"}});
  if(!response.ok)throw new Error("HTTP "+response.status);
  const data=await response.json();
  const counts=data.checkedAtUtc?" · "+data.loggedSessions+"/"+data.minimumSessions+" sessions · limit touched "+data.touched+" of "+data.resolved+" · "+data.pending+" pending · checked "+readyAz(data.checkedAtUtc):"";
  const note=data.status==="Checked automatically."?"":" · "+data.status;
  title.textContent="Shadow log and Day 2 outcomes"+counts+note;
  const changed=readyOutcomeCheckedAt!==null&&readyOutcomeCheckedAt!==data.checkedAtUtc;
  readyOutcomeCheckedAt=data.checkedAtUtc||"";
  if(changed&&$("overnightReadyShadow")?.open)void loadReadyShadowLog();
 }catch{title.textContent="Shadow log and Day 2 outcomes · automatic check status unavailable (restart MCC?)";}
}
void loadReadyOutcomeCheck();
setInterval(()=>{if(!document.hidden)void loadReadyOutcomeCheck();},60000);

/// MODULE: MCC automatic scan (2026-11-16, Intraday step 2.a)
/// PURPOSE: Shows the server-side automatic scan (operator TOS scans 1, 2A, 2B, Momentum Pivot, D on free Alpaca data),
/// optionally feeds the Red Zone, and records side-by-side comparisons with TOS watchlist imports. Discovery only.
const AUTO_SCAN_FEED_KEY="mcc.autoScanFeedsRedZone.v1";
let latestAutoScan=null;
/// 2026-11-30 (operator request): symbols added from a TOS scanner alert join today's automatic scan (server list).
let autoScanAdded=[];
/// <summary>Formats an instant as Arizona time. Called by the automatic-scan renderers.</summary>
function autoScanAz(value){const d=new Date(value);return Number.isNaN(d.getTime())?"time unknown":d.toLocaleTimeString("en-US",{timeZone:"America/Phoenix",hour:"numeric",minute:"2-digit",second:"2-digit"})+" AZ";}
/// <summary>True when the Red Zone is fed from the automatic scan (browser preference, default ON since 2026-12-22 operator request; only a saved "false", from the button or a TOS import, turns it off). Called on load and after each scan.</summary>
function autoScanFeedsRedZone(){try{return localStorage.getItem(AUTO_SCAN_FEED_KEY)!=="false";}catch{return true;}}
/// <summary>Converts flagged scan candidates into Red Zone rows (score = scans passed). Called after each scan when feeding is on.</summary>
function autoScanRows(run){
 const phaseLeaders=autoScanPhaseFeedLeaders(run);
 const rows=(run?.candidates||[]).filter(c=>c.flagged).map(c=>{
  const passed=(c.scanners||[]).filter(s=>s.result==="PASS").map(s=>s.code);
  const leader=phaseLeaders.get(String(c.universe.symbol).toUpperCase());
  return {symbol:c.universe.symbol,score:c.momentumPassCount+(passed.includes("MCC")?0.5:0),status:"MCC AUTO · "+(passed.join(" ")||"—")+(leader?" · LEADER BACK IN RANGE":""),
   extension:leader?Number(leader.extensionAtr).toFixed(2)+" ATR (1m)":"DATA?",freshness:"5m bar "+(c.latestBarAgeSeconds==null?"age unknown":Math.round(c.latestBarAgeSeconds)+"s after close"),
   reason:"MCC automatic scan passed: "+(passed.join(", ")||"none")+". Tags: "+(c.tags||[]).join(", ")+"."+(leader?" Morning leader back within the 2.00 ATR entry block (phase-aware feed).":"")+" Discovery only; not entry permission.",
   phasePriority:leader?1:0};
 });
 // Phase-aware feed: a BACK IN RANGE leader that no scan flags right now still gets a Red Zone place, so its 5M/1M assessment can decide.
 const listed=new Set(rows.map(r=>String(r.symbol).toUpperCase()));
 for(const [symbol,leader] of phaseLeaders){
  if(listed.has(symbol))continue;
  rows.push({symbol,score:0,status:"MCC AUTO · LEADER BACK IN RANGE",extension:Number(leader.extensionAtr).toFixed(2)+" ATR (1m)",
   freshness:"1m bar "+autoScanAzShort(leader.latestBarUtc)+" AZ",
   reason:"Morning leader (flagged in the opening drive), now above VWAP and "+Number(leader.extensionAtr).toFixed(2)+" ATR from it, under the 2.00 entry block. Not flagged by a scan right now. Phase-aware feed; discovery only, not entry permission.",phasePriority:1});
 }
 return rows;
}
const AUTO_SCAN_PHASE_FEED_KEY="mcc.autoScanPhaseFeed.v1";
/// <summary>True when the phase-aware Red Zone feed is on (browser preference, default ON since 2026-12-22 operator request; only a saved "false" turns it off). Called by autoScanPhaseFeedLeaders and the toggle.</summary>
function autoScanPhaseFeedOn(){try{return localStorage.getItem(AUTO_SCAN_PHASE_FEED_KEY)!=="false";}catch{return true;}}
/// One-time reset (2026-12-22, operator request: both buttons ON by default): a browser that saved OFF before this change would
/// otherwise keep it forever. The marker key makes this run once per browser; later choices are kept as usual.
try{
 if(localStorage.getItem("mcc.feedDefaultsOn.v1")!=="done"){
  localStorage.removeItem(AUTO_SCAN_FEED_KEY);localStorage.removeItem(AUTO_SCAN_PHASE_FEED_KEY);localStorage.setItem("mcc.feedDefaultsOn.v1","done");
 }
}catch{/* preference lasts until reload */}
/// <summary>
/// The BACK IN RANGE Morning leaders to put first in the Red Zone (symbol → leader), only when the phase-aware feed is on
/// and the latest scan is in the midday pullback or afternoon breakout. Empty otherwise. Called by autoScanRows.
/// </summary>
function autoScanPhaseFeedLeaders(run){
 const out=new Map();
 if(!autoScanPhaseFeedOn())return out;
 if(!["MIDDAY_PULLBACK","THIN_AFTERNOON"].includes(run?.phase?.code))return out;
 for(const l of (run?.morningLeaders||[]))if(l.status==="BACK IN RANGE"&&l.extensionAtr!=null)out.set(String(l.symbol).toUpperCase(),l);
 return out;
}
/// <summary>Updates the phase-aware button text. Called by applyAutoScanFeed and the toggle.</summary>
function syncPhaseFeedButton(){
 const button=$("autoScanPhaseFeed");if(!button)return;
 const on=autoScanPhaseFeedOn();
 button.textContent=on?"Phase-aware: ON":"Phase-aware: OFF";button.setAttribute("aria-pressed",String(on));
 button.title=on?"With Feed Red Zone ON, from 08:30 AZ (standard time) until 13:00 AZ Morning leaders that are BACK IN RANGE (above VWAP, under 2.00 ATR on 1m) take the first Red Zone places, even if no scan flags them now. Unproven: on 2026-12-01 they did about as well as EXTENDED leaders (Master-To-Do §2b).":"Off: the Red Zone keeps the plain 2.a order. Turn on to put BACK IN RANGE Morning leaders first from 08:30 AZ (needs Feed Red Zone ON). Unproven; display order only.";
}
/// <summary>Points the Red Zone at the automatic scan or back. Called by the Feed Red Zone button and after each scan.</summary>
function applyAutoScanFeed(){
 const button=$("autoScanFeedRedZone"),on=autoScanFeedsRedZone(),group=$("scannerGroup");
 scannerData.mccAuto=autoScanRows(latestAutoScan);
 if(group){
  let option=group.querySelector('option[value="mccAuto"]');
  if(!option){option=document.createElement("option");option.value="mccAuto";option.textContent="MCC automatic scan";group.append(option);}
  if(on&&group.value!=="mccAuto"){group.value="mccAuto";suppressNextRedZoneAlert=true;}
  if(group.value==="mccAuto"){renderScanner();renderMorningReport();}
 }
 syncAutoScanFeedButton();syncPhaseFeedButton();
}
/// <summary>Shows ON when the Red Zone currently reads the automatic scan. Called after any Red Zone source change, including a TOS import.</summary>
function syncAutoScanFeedButton(){
 const button=$("autoScanFeedRedZone"),active=$("scannerGroup")?.value==="mccAuto";
 if(button){button.textContent=active?"Feed Red Zone: ON":"Feed Red Zone: OFF";button.setAttribute("aria-pressed",String(active));button.title=active?"The Red Zone shows the top 4 flagged by the automatic scan (most scans passed first).":"The Red Zone uses your TOS import or another source.";}
}
/// <summary>Colour class for the automatic-scan status: ok (COMPLETED and under 5 minutes old in session), warn (source errors or stale), bad (failed / not configured / no universe). Called by renderAutoScan.</summary>
function autoScanStatusClass(status,ageMinutes,regularSession){
 if(status==="COMPLETED")return regularSession!==false&&ageMinutes>5?"warn":"ok";
 if(status==="COMPLETED_WITH_SOURCE_ERRORS")return "warn";
 return "bad";
}
/// <summary>Renders the scan status, the flagged table and the source list. Called after each load.</summary>
function renderAutoScan(run){
 const status=$("autoScanStatus"),table=$("autoScanTable"),sources=$("autoScanSourceList");
 if(!status||!table)return;
 renderAutoScanPhase(run);renderMorningLeaders(run);
 if(!run){status.textContent="Automatic scan: no run yet. It starts during the regular session (07:30–14:00 AZ, standard time), or click Scan now.";table.replaceChildren();return;}
 const errors=(run.sources||[]).filter(s=>!s.ok);
 // 2026-11-17: the status word is a colour chip (green COMPLETED, amber with source errors or stale, red failed).
 const scanAgeMin=run.completedAtUtc?(Date.now()-new Date(run.completedAtUtc).getTime())/60000:Infinity;
 const statusChip=document.createElement("span");statusChip.className="scan-status-chip "+autoScanStatusClass(run.status,scanAgeMin,run.regularSession);
 statusChip.textContent=run.status+(run.regularSession!==false&&scanAgeMin>5&&run.status==="COMPLETED"?" · STALE "+Math.round(scanAgeMin)+" min":"");
 status.replaceChildren("Last scan "+autoScanAz(run.completedAtUtc)+" ",statusChip,(run.statusDetail?" ("+run.statusDetail+")":"")+" · universe "+run.universeCount+" · bars evaluated "+run.evaluatedCount+" · flagged "+run.flaggedCount+" · prior close: "+run.priorCloseSource+(errors.length?" · "+errors.length+" source error(s): see Sources":""));
 const addedSet=new Set(autoScanAdded.map(s=>s.symbol));
 // Flagged rows first (up to 40), then your added symbols that are not flagged, so you can see why.
 const flagged=[...(run.candidates||[]).filter(c=>c.flagged).slice(0,40),...(run.candidates||[]).filter(c=>!c.flagged&&addedSet.has(c.universe?.symbol))];
 if(!flagged.length){table.replaceChildren(Object.assign(document.createElement("p"),{className:"muted small",textContent:"No symbol passes a scan right now (fresh bars, not excluded)."}));}
 else{
  const t=document.createElement("table");t.className="auto-scan-table";
  t.innerHTML="<thead><tr><th>#</th><th>Symbol</th><th title='Provisional Hot score 0–100 (RVOL, move from open, % change, day volume). Higher means bigger swings, up or down, not a likely rise. Shown only: the order does not use it. Hover a chip for its inputs.'>Hot</th><th>Last</th><th>% chg</th><th title='% move since today&#39;s regular-session open (today&#39;s momentum). Rows tagged CHASE rank after fresh candidates.'>From open</th><th>Day vol</th><th>1</th><th>2A</th><th>2B</th><th>PIV</th><th title='MCC Scan (replaced Scan D): $3 to $500, day volume 250,000+, up 5%+'>MCC</th><th>Tags</th></tr></thead>";
  const body=document.createElement("tbody");
  flagged.forEach((c,i)=>{
   const tr=document.createElement("tr"),u=c.universe;
   const cell=(text,cls)=>{const td=document.createElement("td");if(cls)td.className=cls;td.textContent=text;tr.append(td);return td;};
   const rankCell=cell(c.flagged?String(i+1):"—");const sym=cell(u.symbol);sym.style.fontWeight="800";
   if(!c.flagged){tr.classList.add("auto-scan-added-row");tr.title="Added by you · not flagged: "+autoScanNotFlaggedReason(c);rankCell.title=tr.title;}
   const hotCell=document.createElement("td");hotCell.append(hotScoreChip(c.hot,"No Hot score from this MCC version. Restart MCC."));tr.append(hotCell);
   cell(u.lastPrice==null?"DATA?":"$"+Number(u.lastPrice).toFixed(2),"num");
   cell(u.percentChange==null?"DATA?":(Number(u.percentChange)>=0?"+":"")+Number(u.percentChange).toFixed(2)+"%","num");
   cell(c.percentFromOpen==null?"DATA?":(Number(c.percentFromOpen)>=0?"+":"")+Number(c.percentFromOpen).toFixed(2)+"%","num");
   cell(u.consolidatedDayVolume==null?"DATA?":Number(u.consolidatedDayVolume).toLocaleString("en-US"),"num");
   for(const code of ["1","2A","2B","PIV","MCC"]){
    const s=(c.scanners||[]).find(x=>x.code===code),td=document.createElement("td"),chip=document.createElement("span");
    const r=s?.result||"UNKNOWN";chip.className="scan-chip "+r.toLowerCase();chip.textContent=r==="PASS"?"✓":r==="FAIL"?"·":"?";
    chip.title=(s?.name||code)+": "+r+"\n"+(s?.conditions||[]).map(x=>(x.passed===true?"✓ ":x.passed===false?"✗ ":"? ")+x.label+(x.usesIexVolume?" (IEX volume, approximate)":"")).join("\n");
    td.append(chip);tr.append(td);
   }
   const tags=document.createElement("td");
   for(const tag of (c.tags||[]).filter(x=>!["1","2A","2B","PIV","MCC"].includes(x))){const span=document.createElement("span");span.className="auto-scan-tag"+(/APPROX|GAPS/.test(tag)?" warn":"")+(/^(CHASE|GAP_FADING|OFF_HIGH)$/.test(tag)?" chase":"");span.textContent=tag;
    // 2026-11-18: explain the chase tags (the move is over or stretched; these rows rank after fresh candidates).
    const chaseHelp={CHASE:"Ranked after fresh candidates: the move looks over.",GAP_FADING:"Up 10%+ on the day but below today's open: the move happened before the open and is fading.",OFF_HIGH:"10%+ below today's high: the move has faded.",LEADER:"Morning leader: flagged in the opening drive; MCC keeps scanning it all day (see Morning leaders)."};
    if(chaseHelp[tag])span.title=chaseHelp[tag];tags.append(span);}
   if((c.chaseReasons||[]).length)tr.classList.add("auto-scan-chase-row");
   tr.append(tags);body.append(tr);
  });
  t.append(body);table.replaceChildren(t);
 }
 if(sources)sources.textContent=(run.sources||[]).map(s=>s.source+" ["+s.feed+"]: "+(s.ok?"OK, "+s.items+" items":"FAILED "+(s.httpStatus??"")+" "+(s.error||""))).join(" · ")+" — "+(run.notes||"");
 refreshRedZoneHotChips();
}
/// <summary>Formats an instant as a short Arizona clock time (no seconds). Called by the phase label and Morning leaders.</summary>
function autoScanAzShort(value){const d=new Date(value);return Number.isNaN(d.getTime())?"?":d.toLocaleTimeString("en-US",{timeZone:"America/Phoenix",hour:"numeric",minute:"2-digit"});}
/// <summary>
/// Shows the intraday phase of the latest scan (2026-12-01, docs/Engineering/Intraday-Phase-Plan-20261201.md): name,
/// today's window in AZ and what to look for. Hidden when the run has no phase (older MCC). Called by renderAutoScan.
/// </summary>
function renderAutoScanPhase(run){
 const node=$("autoScanPhase");if(!node)return;
 const p=run?.phase;
 if(!p){node.hidden=true;node.replaceChildren();return;}
 node.hidden=false;
 const chip=document.createElement("span");chip.className="phase-chip phase-"+String(p.code||"").toLowerCase().replace(/_/g,"-");chip.textContent=String(p.name||p.code).toUpperCase();
 const when=p.startUtc&&p.endUtc?" "+autoScanAzShort(p.startUtc)+"–"+autoScanAzShort(p.endUtc)+" AZ":"";
 chip.title="Phase breakpoints 10:30, 12:30 and 15:00 ET (08:30, 10:30 and 13:00 AZ in standard time) come from a 2026-12-01 analysis of volume, new flags and signals (moderate evidence; docs/Engineering/Intraday-Phase-Plan-20261201.md). Each scan-log line records the phase.";
 node.replaceChildren("Phase: ",chip,when+" · "+(p.focus||""));
}
/// <summary>
/// Renders the Morning leaders list: rank, symbol, peak % from open, first flag (AZ), 1m price, VWAP, signed distance in
/// ATR and the status chip (BACK IN RANGE / EXTENDED / BELOW VWAP / FORMING / NOT MEASURED / DATA?). Hidden when the run
/// has no leaders. Display only. Called by renderAutoScan.
/// </summary>
function renderMorningLeaders(run){
 const box=$("autoScanLeaders"),host=$("autoScanLeadersTable"),summary=$("autoScanLeadersSummary");if(!box||!host)return;
 const leaders=Array.isArray(run?.morningLeaders)?run.morningLeaders:[];
 if(!leaders.length){box.hidden=true;host.replaceChildren();return;}
 box.hidden=false;
 const back=leaders.filter(l=>l.status==="BACK IN RANGE").length;
 if(summary)summary.textContent="Morning leaders ("+leaders.length+")"+(back?" · "+back+" BACK IN RANGE":"");
 const t=document.createElement("table");t.className="auto-scan-table leaders-table";
 t.innerHTML="<thead><tr><th>#</th><th>Symbol</th><th title='Highest % move from today&#39;s open seen while 2.a flagged it in the opening drive'>Peak from open</th><th>First flagged</th><th>1m close</th><th>VWAP</th><th title='(1m close − session VWAP) ÷ SMA(true range, 14), IEX 1m bars. Same measure as the EXECUTION READY entry block (2.00). Negative = below VWAP.'>Distance (ATR)</th><th title='Same distance in Daily ATR (14 completed SIP sessions before today). It stays level through the day, while the 1m ATR shrinks at midday. Reference only: no threshold is decided and the 2.00 1m block is unchanged. Compared on 2026-12-01 (Master-To-Do §3); the edge was tiny.'>Distance (Daily ATR)</th><th>Status</th></tr></thead>";
 const body=document.createElement("tbody");
 const money=v=>v==null?"—":"$"+Number(v).toFixed(Number(v)<10?3:2);
 leaders.forEach((l,i)=>{
  const tr=document.createElement("tr");
  const cell=(text,cls)=>{const td=document.createElement("td");if(cls)td.className=cls;td.textContent=text;tr.append(td);return td;};
  cell(String(i+1));const sym=cell(l.symbol);sym.style.fontWeight="800";
  cell(l.peakFromOpen==null?"DATA?":(Number(l.peakFromOpen)>=0?"+":"")+Number(l.peakFromOpen).toFixed(2)+"%","num");
  cell(autoScanAzShort(l.firstFlaggedUtc)+" AZ");
  cell(money(l.price),"num");cell(money(l.vwap),"num");
  cell(l.extensionAtr==null?"—":(Number(l.extensionAtr)>=0?"+":"")+Number(l.extensionAtr).toFixed(2),"num");
  const dailyCell=cell(l.extensionDaily==null?"—":(Number(l.extensionDaily)>=0?"+":"")+Number(l.extensionDaily).toFixed(2),"num");
  dailyCell.title=l.extensionDaily==null?"Daily ATR DATA?: fewer than 15 completed SIP Daily sessions, delayed-SIP Daily not available, or not measured yet.":"Daily ATR14 "+money(l.atrDaily)+" (14 completed sessions before today, SIP, split-adjusted). Reference only.";
  const td=document.createElement("td"),chip=document.createElement("span");
  chip.className="leader-chip "+String(l.status||"").toLowerCase().replace(/[^a-z]+/g,"-");chip.textContent=l.status||"DATA?";
  chip.title=(l.detail||"")+(l.latestBarUtc?"\nLatest 1m bar "+autoScanAz(l.latestBarUtc)+" · "+l.oneMinuteBars+" IEX 1m bars today":"");
  td.append(chip);tr.append(td);
  if(l.status==="BACK IN RANGE")tr.classList.add("leader-back-row");
  body.append(tr);
 });
 t.append(body);host.replaceChildren(t);
}
/// <summary>
/// Builds the Hot score chip (HOT-0.1, operator decision 2026-11-30: show the score, do not reorder). The tooltip lists
/// each input with its value and points; unknown inputs show DATA? and are left out of the score. Called by the 2.a
/// table and the Red Zone cards.
/// </summary>
function hotScoreChip(hot,missingText){
 const chip=document.createElement("span");
 if(!hot){chip.className="hot-chip data";chip.textContent="Hot DATA?";chip.title=missingText||"No Hot score: this symbol is not in the latest 2.a automatic scan.";return chip;}
 const band=String(hot.band||"DATA?");
 chip.className="hot-chip "+(band==="HOT"?"hot":band==="WARM"?"warm":band==="COOL"?"cool":"data");
 chip.textContent=hot.score==null?"Hot DATA?":(band==="HOT"?"🔥 ":"")+"Hot "+hot.score;
 const fmt=c=>c.value==null?"DATA?":c.key==="rvol"?Number(c.value).toFixed(2)+"x":c.key==="dayVolume"?Number(c.value).toLocaleString("en-US"):(Number(c.value)>=0?"+":"")+Number(c.value).toFixed(2)+"%";
 chip.title=(hot.version||"HOT")+" · "+(hot.score==null?"fewer than 2 known inputs":band+" "+hot.score+"/100 from "+hot.inputsUsed+" of 4 inputs")+"\n"+
  (hot.components||[]).map(c=>c.label+": "+fmt(c)+(c.value==null?" (left out)":" → "+Number(c.points).toFixed(1)+"/"+Number(c.maxPoints))).join("\n")+
  "\nHigher means bigger swings, up or down. It did not predict direction (study 2026-12-14).\nProvisional and uncalibrated: shown only. It does not change the 2.a order, the Red Zone 4 or any state. HOT ≥ 70 · WARM 40–69 · COOL < 40.";
 return chip;
}
/// <summary>
/// The latest 2.a candidate for a symbol, or null. The Red Zone first renders while app.js is still loading, before
/// latestAutoScan is declared (temporal dead zone), so that case returns null instead of stopping the script.
/// Called by the Red Zone cards and refreshRedZoneHotChips.
/// </summary>
function autoScanCandidateFor(symbol){
 const ticker=String(symbol||"").toUpperCase();
 let run=null;try{run=latestAutoScan;}catch{return null;}
 return (run?.candidates||[]).find(c=>String(c.universe?.symbol||"").toUpperCase()===ticker)||null;
}
/// <summary>Replaces each Red Zone card's Hot chip with the latest 2.a score. Called after every 2.a scan render.</summary>
function refreshRedZoneHotChips(){
 document.querySelectorAll(".redzone-card .hot-chip[data-symbol]").forEach(old=>{
  const hot=autoScanCandidateFor(old.dataset.symbol)?.hot,chip=hotScoreChip(hot);chip.dataset.symbol=old.dataset.symbol;old.replaceWith(chip);
  observeRedZoneHot(old.dataset.symbol,hot);
 });
}
/// <summary>
/// Plain reason an added symbol is not flagged: on the Exclusions list; no IEX price in the $3–$501 scan range (no 5m
/// bars requested); no fresh completed 5m bar from today; or no scan passes. Called by renderAutoScan and the add control.
/// </summary>
function autoScanNotFlaggedReason(c){
 if(!c)return "not in the last scan yet";
 if(c.excluded)return "on your Exclusions list (hard block)";
 const price=c.universe?.lastPrice;
 if((c.tags||[]).includes("STALE_BARS"))return price==null?"no IEX price, so no 5m bars were requested":(Number(price)<3||Number(price)>501)?"price $"+Number(price).toFixed(2)+" is outside the $3–$501 scan range":"no fresh completed 5m bar from today (outside the session, or IEX had no trade)";
 return "no scan passes on the latest completed 5m bar";
}
/// <summary>Shows today's added symbols as removable chips. Called after loading, adding or removing.</summary>
function renderAutoScanAdded(){
 const host=$("autoScanAddedList");if(!host)return;
 host.replaceChildren(...autoScanAdded.map(s=>{
  const b=document.createElement("button");b.type="button";b.className="auto-scan-added-chip"+(s.source==="TOS_EMAIL"?" from-email":"");b.textContent=(s.source==="TOS_EMAIL"?"✉ ":"")+s.symbol+" ×";
  b.title=(s.source==="TOS_EMAIL"?"Added from a TOS alert email ":"Added by you ")+autoScanAz(s.addedAtUtc)+". Click to remove it from today's scan.";
  b.addEventListener("click",()=>void removeAutoScanSymbol(s.symbol));
  return b;
 }));
}
/// <summary>Loads today's added symbols. Called on load.</summary>
async function loadAutoScanAdded(){
 try{const r=await fetch("/api/scanner/auto-momentum/added",{cache:"no-store",headers:{Accept:"application/json"}});if(!r.ok)return;const body=await r.json();autoScanAdded=Array.isArray(body.symbols)?body.symbols:[];renderAutoScanAdded();if(latestAutoScan)renderAutoScan(latestAutoScan);}catch{/* MCC not reachable: keep the list */}
}
/// <summary>
/// Describes what MCC did with one TOS alert email: tickers added (and the email tickers they replaced), how many
/// MCC already scans, how many were already listed or could not get a place, or NO SYMBOL FOUND with the subject.
/// Called by loadTosEmailStatus for the latest alert.
/// </summary>
function tosEmailOutcomeText(e){
 if(e.outcome==="NO_SYMBOL_FOUND")return "NO SYMBOL FOUND in \""+e.subject+"\" (send this subject to Claude)";
 const parts=[];
 if(e.added?.length)parts.push("added "+e.added.join(", ")+(e.replaced?.length?" (replaced "+e.replaced.join(", ")+")":""));
 if(e.alreadyScanned)parts.push(e.alreadyScanned+" already scanned by MCC");
 if(e.alreadyListed)parts.push(e.alreadyListed+" already listed");
 if(e.waiting)parts.push(e.waiting+" not added: all 25 places hold tickers MCC has not scanned yet, or typed ones");
 return parts.length?parts.join(" · "):String(e.outcome||"").replace(/_/g," ").toLowerCase();
}
/// <summary>
/// Shows the TOS alert email bridge state in 2.a: OFF (not set up), ON with the last check and the latest TOS alert
/// (see tosEmailOutcomeText), or the mailbox error. Also refreshes the added chips so symbols added by email appear.
/// Called on load, every 60 s and after Check email now.
/// </summary>
async function loadTosEmailStatus(){
 const node=$("tosEmailBridgeStatus"),button=$("tosEmailCheckNow");if(!node)return;
 try{
  const r=await fetch("/api/scanner/tos-alert-email/status",{cache:"no-store",headers:{Accept:"application/json"}});
  if(r.status===404){node.textContent="TOS alert email: this MCC version has no email bridge. Restart MCC.";return;}
  if(!r.ok)return;
  const s=await r.json();
  if(button)button.hidden=!s.configured;
  if(!s.configured){node.textContent="TOS alert email: OFF · not set up (MCC-Operator-Guide → TOS alert email bridge). Until then, add alert symbols with the box above.";node.className="muted";return;}
  // The latest TOS alert (an email with tickers or a subject starting "Alert:"); other mail in the box (for example
  // Google account notices) is skipped here so it never hides the last real alert.
  const latest=(s.recent||[]).find(e=>(e.found||[]).length||/^alert:/i.test(e.subject||""));
  const latestText=latest?" · last alert "+autoScanAz(latest.receivedUtc)+": "+tosEmailOutcomeText(latest):" · no TOS alert emails yet";
  node.textContent="TOS alert email: "+(s.lastError?"ERROR · "+s.lastError:"ON · checked "+(s.lastCheckUtc?autoScanAz(s.lastCheckUtc):"not yet")+" (every "+s.pollSeconds+" s)")+latestText;
  node.className=s.lastError?"tos-email-error":latest?.outcome==="NO_SYMBOL_FOUND"?"tos-email-warn":"tos-email-ok";
 }catch{/* MCC not reachable: keep the last text */}
 await loadAutoScanAdded();
}
$("tosEmailCheckNow")?.addEventListener("click",async()=>{
 const node=$("tosEmailBridgeStatus"),button=$("tosEmailCheckNow");
 if(button)button.disabled=true;if(node)node.textContent="TOS alert email: checking the mailbox…";
 try{const r=await fetch("/api/scanner/tos-alert-email/check-now",{method:"POST",headers:{Accept:"application/json"}});const body=await r.json().catch(()=>({}));if(!r.ok)throw new Error(body.error||("HTTP "+r.status));if(body.added?.length)void loadAutoScan(false);}
 catch(error){if(node)node.textContent="TOS alert email: check failed · "+error.message;}
 finally{if(button)button.disabled=false;await loadTosEmailStatus();}
});
/// <summary>Removes one added symbol. Called by its chip.</summary>
async function removeAutoScanSymbol(symbol){
 const status=$("autoScanAddStatus");
 try{
  const r=await fetch("/api/scanner/auto-momentum/added/"+encodeURIComponent(symbol),{method:"DELETE",headers:{Accept:"application/json"}});
  const body=await r.json().catch(()=>({}));if(!r.ok)throw new Error(body.error||body.detail||("HTTP "+r.status));
  autoScanAdded=Array.isArray(body.symbols)?body.symbols:[];renderAutoScanAdded();if(latestAutoScan)renderAutoScan(latestAutoScan);
  if(status)status.textContent=symbol+" removed from today's scan.";
 }catch(error){if(status)status.textContent="Could not remove "+symbol+": "+error.message;}
}
$("autoScanAddForm")?.addEventListener("submit",async event=>{
 event.preventDefault();
 const input=$("autoScanAddSymbol"),button=$("autoScanAddButton"),status=$("autoScanAddStatus");
 const symbol=String(input?.value||"").trim().toUpperCase();
 if(!/^[A-Z0-9.\-]{1,10}$/.test(symbol)){if(status)status.textContent="Type one ticker, for example ABCD.";return;}
 if(button)button.disabled=true;
 if(status)status.textContent="Adding "+symbol+" and scanning… (10–30 seconds)";
 try{
  const r=await fetch("/api/scanner/auto-momentum/added",{method:"POST",headers:{"Content-Type":"application/json",Accept:"application/json"},body:JSON.stringify({symbol})});
  const body=await r.json().catch(()=>({}));
  if(r.status===404||r.status===405)throw new Error("this MCC version has no add-to-scan yet. Restart MCC (MCC.ps1 stop, Get-Latest-And-Test.ps1, MCC.ps1 start), then Ctrl+F5");
  if(!r.ok)throw new Error(body.error||body.detail||("HTTP "+r.status));
  autoScanAdded=Array.isArray(body.added?.symbols)?body.added.symbols:autoScanAdded;renderAutoScanAdded();
  if(body.run){latestAutoScan=body.run;renderAutoScan(body.run);applyAutoScanFeed();}
  const c=(body.run?.candidates||[]).find(x=>x.universe?.symbol===symbol);
  const passed=(c?.scanners||[]).filter(s=>s.result==="PASS").map(s=>s.code);
  if(status)status.textContent=c?.flagged?symbol+" added · FLAGGED by MCC (passed "+passed.join(", ")+"). Discovery only; check the Red Zone and TOS.":symbol+" added · not flagged yet: "+autoScanNotFlaggedReason(c)+". MCC rescans it every 2 minutes during the session.";
  if(input)input.value="";
 }catch(error){if(status)status.textContent="Could not add "+symbol+": "+error.message;}
 finally{if(button)button.disabled=false;}
});
/// <summary>Loads the latest automatic scan (refresh=true asks the server to run one if the last is over 60 s old). Called on load, by Scan now and every 60 s.</summary>
async function loadAutoScan(refresh=false){
 if($("mode")?.value==="overnight")return;
 const status=$("autoScanStatus");
 if(refresh&&status)status.textContent="Scanning… (screeners, IEX prices and 5m bars; this can take 10–30 seconds)";
 try{
  const response=await fetch("/api/scanner/auto-momentum"+(refresh?"?refresh=true":""),{cache:"no-store",headers:{Accept:"application/json"}});
  const body=await response.json().catch(()=>({}));
  if(!response.ok)throw new Error(body.detail||body.error||("HTTP "+response.status));
  latestAutoScan=body;renderAutoScan(body);applyAutoScanFeed();
 }catch(error){if(status)status.replaceChildren(Object.assign(document.createElement("span"),{className:"scan-status-chip bad",textContent:"UNAVAILABLE"})," "+error.message+". Is MCC running (MCC.ps1 status)?"+(latestAutoScan?.completedAtUtc?" The table below is from the last good scan at "+autoScanAz(latestAutoScan.completedAtUtc)+".":""));}
}
/// <summary>Shows the latest side-by-side result per session. Called on load and after a comparison is recorded.</summary>
async function loadAutoScanComparison(){
 const node=$("autoScanComparison");if(!node)return;
 try{
  const response=await fetch("/api/scanner/auto-momentum/tos-comparison",{cache:"no-store"});if(!response.ok)return;
  const body=await response.json(),sessions=body.sessions||[];
  if(!sessions.length)return;
  const c=sessions[0];
  node.textContent="Side-by-side with TOS (optional): "+sessions.length+"/"+(body.targetSessions||5)+" sessions recorded. Latest ("+c.sessionDate+", "+autoScanAz(c.recordedAtUtc)+"): your TOS list "+c.tosSymbols.length+" · MCC also flagged "+c.flaggedByMcc.length+(c.flaggedByMcc.length?" ("+c.flaggedByMcc.join(", ")+")":"")+" · MCC saw but did not flag "+c.seenButNotFlagged.length+(c.seenButNotFlagged.length?" ("+c.seenButNotFlagged.join(", ")+")":"")+" · not in MCC's free universe "+c.notInMccUniverse.length+(c.notInMccUniverse.length?" ("+c.notInMccUniverse.join(", ")+")":"")+" · flagged only by MCC "+c.flaggedOnlyByMcc.length+". Based on "+c.scanRunsThatSession+" scan runs that session.";
 }catch{/* report unavailable: leave the instruction text */}
}
/// <summary>Records a TOS-vs-MCC comparison for an Intraday TOS import. Called by the CSV import handler.</summary>
async function recordAutoScanComparison(symbols,fileName){
 try{
  const response=await fetch("/api/scanner/auto-momentum/tos-comparison",{method:"POST",headers:{"Content-Type":"application/json"},body:JSON.stringify({symbols,fileName})});
  if(response.ok)await loadAutoScanComparison();
 }catch{/* comparison is optional; the import itself already succeeded */}
}
$("autoScanRefresh")?.addEventListener("click",()=>void loadAutoScan(true));
$("autoScanFeedRedZone")?.addEventListener("click",()=>{
 const next=$("scannerGroup")?.value!=="mccAuto";
 try{localStorage.setItem(AUTO_SCAN_FEED_KEY,String(next));}catch{/* preference lasts until reload */}
 if(!next&&$("scannerGroup")?.value==="mccAuto"){const group=$("scannerGroup");group.value=scannerData.imported?.length?"imported":"momentum";renderScanner();renderMorningReport();}
 applyAutoScanFeed();
});
$("autoScanPhaseFeed")?.addEventListener("click",()=>{
 try{localStorage.setItem(AUTO_SCAN_PHASE_FEED_KEY,String(!autoScanPhaseFeedOn()));}catch{/* preference lasts until reload */}
 applyAutoScanFeed();
});
$("scannerGroup")?.addEventListener("change",()=>applyAutoScanFeed());
void loadAutoScanAdded();void loadAutoScan(false);void loadAutoScanComparison();void loadTosEmailStatus();
window.setInterval(()=>{if(document.visibilityState==="visible"&&$("mode")?.value!=="overnight")void loadTosEmailStatus();},60000);
window.setInterval(()=>{if(document.visibilityState==="visible")void loadAutoScan(false);},60000);

/// MODULE: Daily overnight-history export button (2026-11-16)
/// PURPOSE: One click runs the research export (same output as scripts/Export-OvernightHistory.ps1) for the symbols of the
/// current TOS scanner import. The header button is amber until an export (button or script) exists for today's Eastern
/// date, then green with the time; blue while running; red on failure. Research only; nothing is traded.
const historyState={running:false,status:null,error:null,needsImport:false,staleArmed:false,staleTimer:null};
/// <summary>Arizona calendar date (YYYY-MM-DD) of an instant. Called by scanFreshness.</summary>
function azDateKey(value){try{return new Date(value).toLocaleDateString("en-CA",{timeZone:"America/Phoenix"});}catch{return null;}}
/// <summary>
/// Whether the imported TOS scan is from today (Arizona date). The scan date is the leading YYYY-MM-DD of the Thinkorswim
/// export name, else the file's last-modified time, else the import time. Returns {date, source, stale, message}.
/// Called at import, on restore after a reload, and by the history button (2026-11-29: 6 of 10 exports re-used old scans).
/// </summary>
function scanFreshness(meta){
 const name=String(meta?.filename||""),m=/^(\d{4}-\d{2}-\d{2})/.exec(name);
 let date=null,source="UNKNOWN";
 if(m){date=m[1];source="file name";}
 else if(meta?.fileModifiedUtc){date=azDateKey(meta.fileModifiedUtc);source="file time";}
 else if(meta?.importedAtUtc){date=azDateKey(meta.importedAtUtc);source="import time";}
 const today=azDateKey(Date.now());
 const stale=!!(date&&today&&date!==today);
 return {date,source,today,stale,message:stale?"This scan is from "+date+" ("+source+"), not today ("+today+"). Run the Overnight scan in Thinkorswim, export a new CSV, and import it before READY and History export.":""};
}
/// <summary>
/// Warning text when Thinkorswim exported before its custom columns finished calculating (cells read "loading").
/// Such a row fails the shortlist rules as missing data. Called at import and after a reload.
/// </summary>
function loadingColumnsNote(rows){
 const count=(rows||[]).filter(r=>Object.values(r?.overnightMetrics||{}).some(v=>/^loading/i.test(String(v)))).length;
 return count?" ⚠ "+count+" of "+rows.length+" rows were exported while Thinkorswim columns still read loading, so they cannot pass the shortlist rules. Wait until no column reads loading, export again, and re-import.":"";
}
/// <summary>Formats an instant as Arizona time. Called by the history button.</summary>
function historyAz(iso){try{return new Date(iso).toLocaleTimeString("en-US",{timeZone:"America/Phoenix",hour:"numeric",minute:"2-digit"})+" AZ";}catch{return "";}}
/// <summary>Sets the history button's colour, text and tooltip from the current state. Called after every status change.</summary>
function renderHistoryButton(){
 const b=$("historyExportButton");if(!b)return;
 b.classList.remove("history-done","history-pending","history-running","history-error");
 const rows=Array.isArray(scannerData.imported)?scannerData.imported.length:0;
 if(historyState.running){b.classList.add("history-running");b.textContent="History export · running…";b.title="Fetching 2 years of daily history for "+rows+" symbols (about a minute).";return;}
 if(historyState.needsImport){b.classList.add("history-pending");b.textContent="History export · import a scan first";b.title="Import a TOS scanner CSV first (Import TOS CSV bar), then click again.";return;}
 if(historyState.error){b.classList.add("history-error");b.textContent="History export · failed";b.title=historyState.error;return;}
 const s=historyState.status,latest=s?.latest;
 const scan=rows?scanFreshness(scannerData.importedMeta):{stale:false};
 if(historyState.staleArmed){b.classList.add("history-pending");b.textContent="Click again to export the "+scan.date+" scan";b.title="The export will be recorded as an old scan (scannerStale) and the out-of-sample test counts each scan once. Better: import today's scan first.";return;}
 if(s?.ranToday&&latest&&(latest.scannerStale||latest.repeatOfRunId)){
  b.classList.add("history-pending");b.textContent="History ✓ old scan · "+historyAz(latest.createdAtUtc);
  b.title="Today's export used "+(latest.scannerStale?"a scan dated "+latest.scannerFileDate:"the same scanner rows as run "+latest.repeatOfRunId)+", so it adds no new candidate snapshot. Run the Overnight scan in Thinkorswim, export it, and import it (BORING OVERNIGHT, step 1); then click again.";
  return;
 }
 if(!(s?.ranToday&&latest)&&scan.stale){b.classList.add("history-pending");b.textContent="History export · scan is from "+scan.date;b.title=scan.message;return;}
 if(s?.ranToday&&latest){
  b.classList.add("history-done");b.textContent="History ✓ "+historyAz(latest.createdAtUtc);
  const all=(latest.pooled||[]).find(p=>p.buyWeekday==="All");
  b.title="Today's export is done ("+latest.source+"): "+latest.symbolsSucceeded+"/"+latest.symbolsRequested+" symbols, "+latest.pairRows+" overnight pairs"+(all?", all-nights win "+all.winRatePct+"%":"")+". Saved in "+latest.folder+". Click to run again.";
 }else{
  b.classList.add("history-pending");b.textContent="History export · not run today";
  b.title="Not run today yet. Best after 14:16 AZ (standard time) so today's session is included. Uses the imported TOS scanner CSV ("+rows+" symbols)."+(latest?" Last run: "+new Date(latest.createdAtUtc).toLocaleString("en-US",{timeZone:"America/Phoenix"})+" AZ.":"");
 }
}
/// <summary>Reads whether today's export has run. Called on load and every 60 seconds.</summary>
async function loadHistoryStatus(){
 try{
  const r=await fetch("/api/research/overnight-history/export-status",{cache:"no-store",headers:{Accept:"application/json"}});
  if(r.status===404){historyState.error="This MCC version has no history export. Stop MCC, run Get-Latest-And-Test.ps1, start MCC.";}
  else if(r.ok){historyState.status=await r.json();historyState.error=null;historyState.running=historyState.running||historyState.status.running===true;}
 }catch{/* MCC not reachable: keep the last state */}
 renderHistoryButton();
}
$("historyExportButton")?.addEventListener("click",async()=>{
 if(historyState.running)return;
 const imported=Array.isArray(scannerData.imported)?scannerData.imported:[];
 if(!imported.length){historyState.needsImport=true;renderHistoryButton();return;}
 historyState.needsImport=false;
 // 2026-11-29: an old scan needs a second click within 10 seconds, so it is never exported by habit.
 if(scanFreshness(scannerData.importedMeta).stale&&!historyState.staleArmed){
  historyState.staleArmed=true;window.clearTimeout(historyState.staleTimer);
  historyState.staleTimer=window.setTimeout(()=>{historyState.staleArmed=false;renderHistoryButton();},10000);
  renderHistoryButton();return;
 }
 historyState.staleArmed=false;window.clearTimeout(historyState.staleTimer);
 const fileName=scannerData.importedMeta?.filename||null,fileModifiedUtc=scannerData.importedMeta?.fileModifiedUtc||null;
 const rows=imported.map(row=>{const m=row.overnightMetrics||{};return {symbol:row.symbol,score:row.score==null?null:String(row.score),status:row.status??null,onWin:m.onWin??null,avgOn:m.avgOn??null,medianOn:m.medianOn??null,fiveDayOn:m.fiveDayOn??null,onMomentum:m.onMomentum??null,currentOn:m.currentOn??null,above20Sma:m.above20Sma??null,v3Edge:m.v3Edge??null,v3Boringness:m.v3Boringness??null,v3Status:m.v3Status??null};});
 historyState.running=true;historyState.error=null;renderHistoryButton();
 try{
  const r=await fetch("/api/research/overnight-history/export",{method:"POST",headers:{"Content-Type":"application/json",Accept:"application/json"},body:JSON.stringify({symbols:imported.map(x=>x.symbol),scannerFileName:fileName,scannerRows:rows,days:730,scannerFileModifiedUtc:fileModifiedUtc})});
  const body=await r.json().catch(()=>({}));
  if(!r.ok)throw new Error(body.error||body.detail||("HTTP "+r.status));
  historyState.running=false;await loadHistoryStatus();
 }catch(error){historyState.running=false;historyState.error="Export failed: "+error.message;renderHistoryButton();}
});
void loadHistoryStatus();
window.setInterval(()=>{if(!historyState.running)void loadHistoryStatus();},60000);

/// MODULE: Header market chip (2026-11-16, MCC-REGIME-0.1)
/// PURPOSE: One glanceable colour for the market's mood (SPY and QQQ: 5m close vs VWAP and EMA9 vs EMA20) plus a badge for a
/// scheduled high-impact event today or before the next session (official FOMC/BLS dates). Awareness only: no MCC gate
/// reads it, and it is never a trade signal.
/// <summary>Formats a UTC instant as Arizona time. Called by the market chip.</summary>
function regimeAz(iso){try{return new Date(iso).toLocaleTimeString("en-US",{timeZone:"America/Phoenix",hour:"numeric",minute:"2-digit"})+" AZ";}catch{return "";}}
/// <summary>Short text for one event (label, day, Arizona time when the source gives one). Called by the market chip.</summary>
function regimeEventText(e,when){return e.label+(e.tentative?" (tentative)":"")+(when?" "+when:"")+(e.atUtc?" "+regimeAz(e.atUtc):"");}
/// <summary>Short badge text: kind (CPI / FOMC / Jobs report), day and Arizona time. Called by the market chip.</summary>
function regimeEventShort(e,when){return ({CPI:"CPI",FOMC:"FOMC",JOBS:"Jobs report"})[e.kind]||e.label;}
/// <summary>Loads /api/market/regime and paints the chip and the event badge. Called on load and every 60 seconds.</summary>
async function loadMarketRegime(){
 const chip=$("marketRegimeChip"),badge=$("marketEventBadge");if(!chip)return;
 const yn=v=>v===true?"yes":v===false?"no":"?";
 try{
  const r=await fetch("/api/market/regime",{cache:"no-store",headers:{Accept:"application/json"}});
  if(r.status===404){chip.textContent="Market · update MCC";chip.className="regime-chip regime-data";chip.title="This MCC version has no market chip. Stop MCC, run Get-Latest-And-Test.ps1, start MCC.";if(badge)badge.hidden=true;return;}
  if(!r.ok)throw new Error("HTTP "+r.status);
  const d=await r.json();
  const map={RISK_ON:["Market ▲ RISK-ON","regime-on"],MIXED:["Market ◆ MIXED","regime-mixed"],RISK_OFF:["Market ▼ RISK-OFF","regime-off"],CLOSED:["Market · closed","regime-data"],"DATA?":["Market · DATA?","regime-data"]};
  const [text,cls]=map[d.status]||["Market · "+d.status,"regime-data"];
  chip.textContent=text;chip.className="regime-chip "+cls;
  chip.title=(d.symbols||[]).map(s=>s.symbol+": "+s.state+" · above VWAP "+yn(s.closeAboveVwap)+" · EMA9>EMA20 "+yn(s.ema9AboveEma20)+(s.lastClose!=null?" · last "+Number(s.lastClose).toFixed(2):"")).join("\n")+
   "\nBoth bullish = RISK-ON, both bearish = RISK-OFF, otherwise MIXED ("+(d.rulesVersion||"rules")+"). Checked "+regimeAz(d.evaluatedAtUtc)+". Awareness only; not a trade signal."+
   ((d.upcomingEvents||[]).length?"\nNext 14 days: "+d.upcomingEvents.map(e=>regimeEventText(e,e.date)).join(" · "):"");
  if(badge){
   const flagged=d.eventsFlagged||[];
   if(d.eventRisk==="NONE"||!flagged.length){badge.hidden=true;}
   else{
    const when=d.eventRisk==="TODAY"?"today":"next session";
    badge.hidden=false;
    badge.textContent="⚑ "+regimeEventShort(flagged[0])+" "+when+(flagged[0].atUtc?" "+regimeAz(flagged[0].atUtc):"")+(flagged.length>1?" +"+(flagged.length-1):"");
    badge.className="event-badge "+(d.eventRisk==="TODAY"?"event-today":"event-next");
    badge.title=flagged.map(e=>regimeEventText(e,e.date)).join("\n")+(d.eventRisk==="NEXT_SESSION"?"\nAn overnight hold is exposed to this release.":"")+"\nSource: official FOMC/BLS schedules (App_Data/macro-events.json).";
   }
  }
 }catch(error){chip.textContent="Market · DATA?";chip.className="regime-chip regime-data";chip.title="Market chip unavailable: "+error.message;}
}
void loadMarketRegime();
window.setInterval(()=>{if(document.visibilityState==="visible")void loadMarketRegime();},60000);

/// MODULE: Qualification drop-downs (2026-11-16)
/// PURPOSE: The info and My Top 4 picker drop-downs in the compact qualification heading close on an outside click or Escape.
/// <summary>Closes every open .qual-pop drop-down except the one passed. Called on document clicks and Escape.</summary>
function closeQualificationPopovers(except){document.querySelectorAll("details.qual-pop[open]").forEach(d=>{if(d!==except)d.open=false;});}
document.addEventListener("click",event=>closeQualificationPopovers(event.target instanceof Element?event.target.closest("details.qual-pop"):null));
document.addEventListener("keydown",event=>{if(event.key==="Escape")closeQualificationPopovers(null);});

/// MODULE: Pending binary catalysts (2026-11-17, operator request after the SLS Phase 3 spike)
/// PURPOSE: Left-dock button + modal for the operator-maintained list of pending binary catalysts, and a ⚑ flag on any
/// Red Zone card whose symbol is listed. READY blocking happens server-side (gate PENDING_BINARY_CATALYST).
let pendingCatalysts=new Map();
const catalystsDialog=$("catalystsDialog");
/// <summary>Adds, updates, or removes the ⚑ line under the symbol on every Red Zone card. Called after each load and whenever the grid re-renders.</summary>
function applyPendingCatalystFlags(){
 document.querySelectorAll("#redZoneGrid .redzone-card").forEach(card=>{
  const heading=card.querySelector("h3");if(!heading)return;
  const entry=pendingCatalysts.get(heading.textContent.trim().toUpperCase());
  let flag=card.querySelector(".catalyst-flag");
  if(!entry){flag?.remove();return;}
  if(!flag){flag=document.createElement("div");flag.className="catalyst-flag";heading.after(flag);}
  const text="⚑ Binary catalyst pending: "+entry.event+" · expected "+entry.expectedWindow;
  if(flag.textContent!==text)flag.textContent=text;
  flag.title=(entry.notes?entry.notes+"\n":"")+(entry.sourceUrl?"Source: "+entry.sourceUrl+"\n":"")+"Boring Overnight READY is blocked for this symbol. Intraday: awareness only.";
 });
}
/// <summary>Loads the list, repaints the modal rows, the dock badge, and the card flags. Called on load, every 60 s, on open, and after edits.</summary>
async function refreshPendingCatalysts(){
 const status=$("catalystStatus"),list=$("catalystRows"),badge=$("catalystCountBadge");
 try{
  const response=await fetch("/api/watchlists/pending-catalysts",{cache:"no-store",headers:{Accept:"application/json"}});
  if(!response.ok)throw new Error("HTTP "+response.status);
  const data=await response.json(),entries=data.catalysts||[];
  pendingCatalysts=new Map(entries.map(e=>[String(e.symbol).toUpperCase(),e]));
  if(badge){badge.textContent=String(entries.length);badge.classList.toggle("has-items",entries.length>0);}
  if(list)list.replaceChildren(...entries.map(entry=>{
   const li=document.createElement("li"),detail=document.createElement("span");
   const strong=document.createElement("strong");strong.textContent=entry.symbol;
   detail.append(strong," — "+entry.event+" · expected "+entry.expectedWindow+(entry.notes?" · "+entry.notes:"")+" ");
   if(entry.sourceUrl&&/^https?:\/\//i.test(entry.sourceUrl)){const a=document.createElement("a");a.href=entry.sourceUrl;a.target="_blank";a.rel="noopener noreferrer";a.textContent="source";detail.append(a);}
   const remove=document.createElement("button");remove.type="button";remove.className="quiet-button";remove.textContent="Remove (readout public)";
   remove.addEventListener("click",async()=>{
    remove.disabled=true;
    try{const res=await fetch("/api/watchlists/pending-catalysts/"+encodeURIComponent(entry.symbol),{method:"DELETE"});if(!res.ok)throw new Error("HTTP "+res.status);await refreshPendingCatalysts();}
    catch(e){if(status)status.textContent="Could not remove "+entry.symbol+": "+e.message;remove.disabled=false;}
   });
   li.append(detail,remove);return li;
  }));
  if(status)status.textContent=entries.length+" pending catalyst(s) · API-backed MCC list";
 }catch(error){
  if(badge)badge.textContent="?";
  if(status)status.textContent="Pending-catalyst API unavailable: "+error.message+(error.message.includes("404")?". Restart MCC on the latest version.":".");
 }
 applyPendingCatalystFlags();
}
$("openCatalysts")?.addEventListener("click",()=>{if(!catalystsDialog||catalystsDialog.open)return;catalystsDialog.showModal();void refreshPendingCatalysts();$("catalystSymbol")?.focus();});
$("closeCatalysts")?.addEventListener("click",()=>catalystsDialog?.close());
$("refreshCatalysts")?.addEventListener("click",()=>void refreshPendingCatalysts());
$("catalystForm")?.addEventListener("submit",async event=>{
 event.preventDefault();
 const status=$("catalystStatus"),body={symbol:$("catalystSymbol").value.trim().toUpperCase(),event:$("catalystEvent").value.trim(),expectedWindow:$("catalystWindow").value.trim(),sourceUrl:$("catalystSource").value.trim()||null,notes:$("catalystNotes").value.trim()||null};
 try{
  const res=await fetch("/api/watchlists/pending-catalysts",{method:"POST",headers:{"Content-Type":"application/json",Accept:"application/json"},body:JSON.stringify(body)});
  const data=await res.json().catch(()=>({}));
  if(!res.ok)throw new Error(data.error||("HTTP "+res.status));
  $("catalystForm").reset();await refreshPendingCatalysts();
  if(status)status.textContent="Added "+data.added+". "+status.textContent;
 }catch(e){if(status)status.textContent="Could not add: "+e.message;}
});
{const grid=$("redZoneGrid");if(grid)new MutationObserver(()=>applyPendingCatalystFlags()).observe(grid,{childList:true,subtree:true});}
void refreshPendingCatalysts();
window.setInterval(()=>{if(document.visibilityState==="visible")void refreshPendingCatalysts();},60000);

/// MODULE: Opt-in Overnight panels (2026-11-17, operator request: streamlined flow, information on demand)
/// PURPOSE: Remembers which optional panels (all imported rows, 2.4, 2.5, 2.6) the operator opened, and keeps the
/// row count in the "All imported rows" summary current. Panels are closed by default; contents still update while closed.
(()=>{
 const key="mcc.optinPanels.v1";let saved={};try{saved=JSON.parse(localStorage.getItem(key)||"{}")||{};}catch{}
 document.querySelectorAll("details.optin-details[id]").forEach(d=>{
  if(saved[d.id]===true)d.open=true;
  d.addEventListener("toggle",()=>{saved[d.id]=d.open;try{localStorage.setItem(key,JSON.stringify(saved));}catch{}});
 });
 const body=$("overnightQualificationRows"),label=$("optinQualTableLabel");
 if(body&&label){const paint=()=>{const n=[...body.rows].filter(r=>!r.querySelector("td[colspan]")).length;label.textContent=n?"All imported rows ("+n+")":"All imported rows";};new MutationObserver(paint).observe(body,{childList:true});paint();}
})();

/// MODULE: Earnings calendar (2026-11-17, operator request)
/// PURPOSE: Left-dock Earnings button + week modal (Mon–Fri, today highlighted) from GET /api/market/earnings/week.
/// Shows companies of $40B+ plus "your symbols" (imported scan, READY Symbols box, Red Zone cards); the dock badge counts
/// your symbols reporting this week. READY blocking happens server-side (gate EARNINGS).
const earningsDialog=$("earningsDialog");
let earningsWeekOffset=0;
/// <summary>Symbols the operator is watching right now. Called when painting the week and the badge.</summary>
function earningsWatchedSymbols(){
 const set=new Set();
 (Array.isArray(scannerData?.imported)?scannerData.imported:[]).forEach(x=>{const s=String(x.symbol||"").trim().toUpperCase();if(s)set.add(s);});
 String($("overnightReadySymbols")?.value||"").split(/[\s,;]+/).map(x=>x.trim().toUpperCase()).filter(Boolean).forEach(s=>set.add(s));
 document.querySelectorAll("#redZoneGrid .redzone-card h3").forEach(h=>{const s=h.textContent.trim().toUpperCase();if(s)set.add(s);});
 return set;
}
/// <summary>A date (YYYY-MM-DD, Eastern) in the week at the given offset from today. Called by refreshEarnings.</summary>
function earningsAnchorDate(offset){
 const today=new Intl.DateTimeFormat("en-CA",{timeZone:"America/New_York",year:"numeric",month:"2-digit",day:"2-digit"}).format(new Date());
 const d=new Date(today+"T12:00:00Z");d.setUTCDate(d.getUTCDate()+offset*7);return d.toISOString().slice(0,10);
}
/// <summary>Loads the week and repaints the modal and badge. Called on load, every 30 min, on open, and on week changes.</summary>
async function refreshEarnings(){
 const status=$("earningsStatus"),host=$("earningsWeek"),badge=$("earningsCountBadge");
 try{
  const res=await fetch("/api/market/earnings/week?date="+earningsAnchorDate(earningsWeekOffset),{cache:"no-store",headers:{Accept:"application/json"}});
  if(!res.ok)throw new Error("HTTP "+res.status);
  const data=await res.json(),watched=earningsWatchedSymbols(),showAll=!!$("earningsShowAll")?.checked;
  const timing={BEFORE_OPEN:["before open","pre"],AFTER_CLOSE:["after close","post"],NOT_SUPPLIED:["time n/a","na"]};
  let watchedCount=0;const cols=[];
  (data.days||[]).forEach(day=>{
   const date=String(day.date),isToday=date===String(data.todayEastern);
   const col=document.createElement("div");col.className="earnings-day"+(isToday?" today":"");
   const weekday=new Date(date+"T12:00:00Z").toLocaleDateString("en-US",{weekday:"short",timeZone:"UTC"});
   col.append(readyEl("p","earnings-day-head",weekday+" "+date.slice(5)+(isToday?" · today":"")));
   const rows=(day.rows||[]).slice().sort((a,b)=>(b.marketCap||0)-(a.marketCap||0));
   const mine=rows.filter(r=>watched.has(String(r.symbol).toUpperCase()));watchedCount+=mine.length;
   const shown=showAll?rows:rows.filter(r=>(r.marketCap||0)>=4e10||watched.has(String(r.symbol).toUpperCase()));
   shown.forEach(r=>{
    const line=document.createElement("div");line.className="earnings-row";
    const sym=readyEl("b",null,r.symbol);sym.title=r.name+(r.epsForecast?" · EPS est "+r.epsForecast:"")+(r.marketCap?" · cap $"+Math.round(r.marketCap/1e9)+"B":"");
    const [label,cls]=timing[r.timing]||timing.NOT_SUPPLIED;
    line.append(sym,readyEl("span","earnings-tag "+cls,label));
    if(watched.has(String(r.symbol).toUpperCase()))line.append(readyEl("span","earnings-tag mine","yours"));
    col.append(line);
   });
   if(!shown.length)col.append(readyEl("p","muted small",day.error?"Calendar unavailable":"None shown"));
   col.append(readyEl("p","muted small",day.error?"Error: "+day.error:rows.length+" reports total"));
   cols.push(col);
  });
  if(host)host.replaceChildren(...cols);
  if(badge&&earningsWeekOffset===0){badge.textContent=String(watchedCount);badge.classList.toggle("has-items",watchedCount>0);}
  const title=$("earningsDialogTitle");if(title)title.textContent=earningsWeekOffset===0?"Earnings this week":"Earnings, week of "+String(data.weekOf);
  if(status)status.textContent=(watchedCount?watchedCount+" of your symbols report this week. ":"None of your symbols report this week. ")+"Source: "+data.source+".";
 }catch(error){
  if(badge&&earningsWeekOffset===0)badge.textContent="?";
  if(status)status.textContent="Earnings calendar unavailable: "+error.message+(error.message.includes("404")?". Restart MCC on the latest version.":".");
 }
}
$("openEarnings")?.addEventListener("click",()=>{if(!earningsDialog||earningsDialog.open)return;earningsWeekOffset=0;earningsDialog.showModal();void refreshEarnings();});
$("closeEarnings")?.addEventListener("click",()=>earningsDialog?.close());
$("earningsPrev")?.addEventListener("click",()=>{earningsWeekOffset--;void refreshEarnings();});
$("earningsNext")?.addEventListener("click",()=>{earningsWeekOffset++;void refreshEarnings();});
$("earningsThisWeek")?.addEventListener("click",()=>{earningsWeekOffset=0;void refreshEarnings();});
$("earningsShowAll")?.addEventListener("change",()=>void refreshEarnings());
void refreshEarnings();
window.setInterval(()=>{if(document.visibilityState==="visible"&&!earningsDialog?.open){earningsWeekOffset=0;void refreshEarnings();}},1800000);

/// MODULE: Position watch (2026-11-18, operator request: held stocks get extra attention)
/// PURPOSE: A gold strip at the top of Main Chart (INTRADAY MOMENTUM only) with one tile per stock marked HOLDING:
/// state (including the 5M-only held view when IEX 1M is quiet), last 1M close, data age, Focus and Clear buttons.
/// Refreshes every 20 s while visible. Held symbols are browser-only; MCC has no broker position data.
let positionWatchRunning=false;
/// <summary>Paints the strip from the live assessment of each held symbol. Called on load, every 20 s, and when HOLDING changes.</summary>
async function renderPositionWatch(){
 const host=$("positionWatch");if(!host||positionWatchRunning)return;
 const held=[...readHeldSymbols()].sort();
 if(!held.length||$("mode")?.value==="overnight"){host.hidden=true;host.replaceChildren();return;}
 positionWatchRunning=true;
 try{
  const tiles=await Promise.all(held.map(async symbol=>{
   const tile=document.createElement("div");tile.className="position-tile";tile.dataset.symbol=symbol;
   const head=document.createElement("div");head.className="position-tile-head";
   head.append(readyEl("strong",null,symbol),readyEl("span","position-tag","HOLDING"));
   tile.append(head);
   try{
    const data=await fetchLiveAssessment(symbol),view=liveStateView(symbol,data),one=data.oneMinute||{},five=data.fiveMinute||{};
    tile.classList.add("tone-"+view.tone);
    tile.append(readyEl("p","position-state state-tone-"+view.tone,view.label.replace(/^HOLDING · /,"")));
    const age=Number(one.ageSeconds),ageText=Number.isFinite(age)?(age<=120?"1M fresh":"1M quiet "+Math.floor(age/60)+"m "+String(Math.round(age%60)).padStart(2,"0")+"s"):"1M age ?";
    tile.append(readyEl("p","position-meta",(one.close!=null?"$"+Number(one.close).toFixed(2):"price DATA?")+" · "+ageText+" · 5M "+(five.freshness||"?").toLowerCase()));
    tile.title=view.hint||"";
   }catch(error){tile.classList.add("tone-data");tile.append(readyEl("p","position-state","DATA UNAVAILABLE"),readyEl("p","position-meta",error.message));}
   const actions=document.createElement("div");actions.className="position-actions";
   const focus=readyEl("button","quiet-button","Focus");focus.type="button";
   focus.addEventListener("click",()=>{const selector=$("symbol");if(!selector)return;if(selector.tagName==="SELECT"&&![...selector.options].some(o=>o.value===symbol)){const o=document.createElement("option");o.value=symbol;o.textContent=symbol;selector.append(o);}selector.value=symbol;render();void refreshFocusedPriceChart();});
   const clear=readyEl("button","quiet-button","Clear");clear.type="button";clear.title="I no longer hold "+symbol;
   clear.addEventListener("click",()=>{setHeldSymbol(symbol,false);writeRedZoneState(readRedZoneState());});
   actions.append(focus,clear);tile.append(actions);
   return tile;
  }));
  host.replaceChildren(readyEl("span","position-watch-title","POSITION WATCH"),...tiles);host.hidden=false;
 }finally{positionWatchRunning=false;}
}
$("mode")?.addEventListener("change",()=>void renderPositionWatch());
void renderPositionWatch();
window.setInterval(()=>{if(document.visibilityState==="visible")void renderPositionWatch();},20000);

/// MODULE: Signal log (2026-11-18, operator request)
/// PURPOSE: Left-dock button + modal over GET /api/market-data/signal-log: every live intraday state change MCC showed,
/// newest first, filterable by Eastern date and symbol. The badge counts today's EXECUTION READY lines. Refreshes every
/// 30 s while open.
const signalLogDialog=$("signalLogDialog");
let signalLogTimer=null;
/// <summary>Today's Eastern date as YYYY-MM-DD. Called when the modal opens.</summary>
function signalLogToday(){return new Intl.DateTimeFormat("en-CA",{timeZone:"America/New_York",year:"numeric",month:"2-digit",day:"2-digit"}).format(new Date());}
/// <summary>Colour class for a state label (ready green, prepare/waning amber, sell red). Called per cell.</summary>
function signalLogTone(label){const s=String(label||"");return /EXECUTION READY|RUNNER$/.test(s)?"ready":/SELL|GET OUT/.test(s)?"sell":/PREPARE|WANING/.test(s)?"prepare":"";}
/// <summary>Loads and paints the log; also updates the badge for today. Called on open, Refresh, filter changes and the 30 s timer.</summary>
async function refreshSignalLog(badgeOnly=false){
 const status=$("signalLogStatus"),body=$("signalLogRows"),badge=$("signalLogCountBadge");
 const date=badgeOnly?signalLogToday():($("signalLogDate")?.value||signalLogToday());
 const symbol=badgeOnly?"":String($("signalLogSymbol")?.value||"").trim().toUpperCase();
 try{
  const params=new URLSearchParams({date});if(symbol)params.set("symbol",symbol);
  const res=await fetch("/api/market-data/signal-log?"+params.toString(),{cache:"no-store",headers:{Accept:"application/json"}});
  if(!res.ok)throw new Error("HTTP "+res.status);
  const data=await res.json(),entries=data.entries||[];
  if(date===signalLogToday()&&!symbol&&badge){const ready=entries.filter(e=>e.observation?.state==="EXECUTION READY").length;badge.textContent=String(ready);badge.classList.toggle("has-items",ready>0);badge.title=ready+" EXECUTION READY line(s) today";}
  if(badgeOnly||!body)return;
  const signalsOnly=!!$("signalLogSignalsOnly")?.checked;
  const shown=entries.slice().reverse().filter(e=>!signalsOnly||(e.observation?.state&&e.observation.state!=="WAIT")||/SELL|GET OUT|RUNNER|PREPARE/.test(e.observation?.heldState||""));
  body.replaceChildren(...shown.map(e=>{
   const o=e.observation||{},tr=document.createElement("tr");
   const cell=(text,cls)=>{const td=document.createElement("td");td.textContent=text;if(cls)td.className=cls;tr.append(td);return td;};
   cell(new Date(o.evaluatedAtUtc).toLocaleTimeString("en-US",{timeZone:"America/Phoenix",hour:"2-digit",minute:"2-digit",second:"2-digit"}));
   const sym=cell(o.symbol);sym.style.fontWeight="800";
   cell(o.state||"—","sl-"+signalLogTone(o.state));
   const q=opportunityQualityTag(o.quality,null);cell(q?q.text.replace("QUALITY ",""):"—",q?"sl-q-"+q.kind:"");
   cell(o.heldState||"—","sl-"+signalLogTone(o.heldState));
   cell(o.lastClose==null?"DATA?":"$"+Number(o.lastClose).toFixed(2),"num");
   const cov=o.oneMinuteBarsPossible?o.oneMinuteBarsPresent+"/"+o.oneMinuteBarsPossible:"—";
   cell(cov,o.oneMinuteBarsPossible&&o.oneMinuteBarsPresent*100<o.oneMinuteBarsPossible*80?"sl-prepare":"");
   cell(o.fiveMinutePermission===true?"YES":o.fiveMinutePermission===false?"NO":"—");
   cell((e.change==="FIRST_SEEN"?"FIRST_SEEN · ":"")+String(o.evaluationStatus||"").replaceAll("_"," "));
   tr.title=(o.reason||"")+(o.oneMinuteBarUtc?"\n1M bar "+new Date(o.oneMinuteBarUtc).toLocaleTimeString("en-US",{timeZone:"America/Phoenix",hour:"2-digit",minute:"2-digit"})+" AZ":"")+(o.feed?" · feed "+o.feed:"");
   return tr;
  }));
  if(!shown.length){const tr=document.createElement("tr"),td=document.createElement("td");td.colSpan=9;td.textContent=entries.length?"No signal changes with the current filter.":"Nothing logged for this date"+(symbol?" and symbol":"")+".";tr.append(td);body.append(tr);}
  if(status)status.textContent=shown.length+" of "+entries.length+" line(s) · "+date+(symbol?" · "+symbol:"")+" · file: "+data.file;
 }catch(error){
  if(badge&&badgeOnly)badge.textContent="?";
  if(status&&!badgeOnly)status.textContent="Signal log unavailable: "+error.message+(error.message.includes("404")?". Restart MCC on the latest version.":".");
 }
}
$("openSignalLog")?.addEventListener("click",()=>{
 if(!signalLogDialog||signalLogDialog.open)return;
 const d=$("signalLogDate");if(d&&!d.value)d.value=signalLogToday();
 signalLogDialog.showModal();void refreshSignalLog();
 signalLogTimer=window.setInterval(()=>void refreshSignalLog(),30000);
});
signalLogDialog?.addEventListener("close",()=>{if(signalLogTimer){window.clearInterval(signalLogTimer);signalLogTimer=null;}});
$("closeSignalLog")?.addEventListener("click",()=>signalLogDialog?.close());
$("refreshSignalLog")?.addEventListener("click",()=>void refreshSignalLog());
$("signalLogDate")?.addEventListener("change",()=>void refreshSignalLog());
$("signalLogSymbol")?.addEventListener("input",()=>void refreshSignalLog());
$("signalLogSignalsOnly")?.addEventListener("change",()=>void refreshSignalLog());
void refreshSignalLog(true);
window.setInterval(()=>{if(document.visibilityState==="visible"&&!signalLogDialog?.open)void refreshSignalLog(true);},60000);

/// MODULE: DAY % CHANGE tile (2026-11-19, operator request; replaces the unassigned ADDITIONAL METRIC tile)
/// PURPOSE: (latest 1M close − prior session close) / prior session close, for the focused symbol in either workspace.
/// The prior close is the latest completed Daily session dated before the 1M bar's Eastern date, from
/// /api/market-data/daily?adjustment=split (delayed SIP when configured; an IEX fallback is labelled). Cached per symbol
/// and Eastern date. Nothing is estimated: a missing bar or session shows DATA?.
const dayChangeCache=new Map();
let dayChangeSequence=0;
/// <summary>Eastern YYYY-MM-DD and minute-of-day for a timestamp. Called by refreshDayChange.</summary>
function dayChangeEastern(ts){const z=Object.fromEntries(new Intl.DateTimeFormat("en-US",{timeZone:"America/New_York",year:"numeric",month:"2-digit",day:"2-digit",hour:"2-digit",minute:"2-digit",hourCycle:"h23"}).formatToParts(new Date(ts)).map(x=>[x.type,x.value]));return{date:z.year+"-"+z.month+"-"+z.day,minute:Number(z.hour)*60+Number(z.minute)};}
/// <summary>Fills the DAY % CHANGE tile. Called after the 1M close is painted (intraday assessment and Overnight price summary).</summary>
async function refreshDayChange(symbol,lastClose,lastBarUtc){
 const node=$("dayChange"),detail=$("dayChangeDetail"),card=$("mcc-metric-day-change");if(!node)return;
 const seq=++dayChangeSequence,sym=String(symbol||"").trim().toUpperCase(),close=Number(lastClose),barTime=new Date(lastBarUtc||NaN);
 const paint=(text,tone,info)=>{if(seq!==dayChangeSequence)return;node.textContent=text;card?.classList.remove("day-up","day-down");if(tone)card?.classList.add(tone);if(detail)detail.textContent=info;};
 if(!sym||lastClose==null||!Number.isFinite(close)||!Number.isFinite(barTime.getTime())){paint("DATA?","","Data not found in sources: no latest 1M close.");return;}
 const bar=dayChangeEastern(barTime),key=sym+"|"+bar.date;
 try{
  let daily=dayChangeCache.get(key);
  if(!daily){
   const res=await fetch("/api/market-data/daily?"+new URLSearchParams({symbol:sym,adjustment:"split"}),{cache:"no-store",headers:{Accept:"application/json"}});
   const body=await res.json().catch(()=>({}));
   if(!res.ok)throw new Error(body.detail||body.title||body.error||("HTTP "+res.status));
   daily=body;dayChangeCache.set(key,daily);
  }
  const prior=(Array.isArray(daily.sessions)?daily.sessions:[]).filter(s=>String(s.sessionDate)<bar.date&&Number.isFinite(Number(s.close))).sort((a,b)=>String(a.sessionDate).localeCompare(String(b.sessionDate))).at(-1);
  if(!prior){paint("DATA?","","Data not found in sources: no completed Daily session before "+bar.date+".");return;}
  const prev=Number(prior.close),pct=(close-prev)/prev*100;
  const extended=bar.minute<570||bar.minute>=960?" (extended hours)":"";
  const feed=String(daily.feed||"?").toUpperCase()+(daily.sipRequestStatus&&!/OK/.test(daily.sipRequestStatus)?" fallback":"");
  const at=barTime.toLocaleTimeString("en-US",{timeZone:"America/Phoenix",hour:"numeric",minute:"2-digit"});
  paint((pct>=0?"+":"")+pct.toFixed(2)+"%",pct>0?"day-up":pct<0?"day-down":"","$"+close.toFixed(2)+" · 1M bar "+at+" AZ"+extended+" vs $"+prev.toFixed(2)+" close "+prior.sessionDate+" · Daily "+feed);
 }catch(error){paint("DATA?","","Daily prior close unavailable: "+error.message);}
}

/// <summary>
/// Pre-market gap watch (operator "Yes" 2026-12-02): lists symbols 20% or more from the prior close with the newest
/// headline (GET /api/market-data/premarket-gaps). Detection only: not a signal, not READY, not a trade instruction. Called
/// by the Check gaps now button and by a 2-minute refresh while the page is open before the regular open.
/// </summary>
async function loadPremarketGaps(auto=false){
 const status=$("premarketGapStatus"),body=$("premarketGapBody"),button=$("premarketGapCheck");if(!status||!body)return;
 if(button)button.disabled=true;if(!auto)status.textContent="Checking gaps (screeners, IEX trades, prior closes, headlines)…";
 try{
  const extra=(Array.isArray(scannerData.imported)?scannerData.imported:[]).map(x=>String(x.symbol||"").trim().toUpperCase()).filter(x=>/^[A-Z0-9.-]{1,8}$/.test(x)).slice(0,150);
  const response=await fetch("/api/market-data/premarket-gaps?thresholdPct=20"+(extra.length?"&symbols="+encodeURIComponent(extra.join(",")):""),{cache:"no-store",headers:{Accept:"application/json"}});
  const data=await response.json();if(!response.ok)throw new Error(data.error||data.detail||data.title||("HTTP "+response.status));
  renderPremarketGaps(data,"");
 }catch(error){status.textContent="Gap watch unavailable: "+error.message;}
 finally{if(button)button.disabled=false;}
}
/// <summary>
/// Draws a gap result (live check or the server worker's latest) into the Pre-market gap watch box. prefix is shown before
/// the status line. Called by loadPremarketGaps and loadPremarketGapLatest.
/// </summary>
function renderPremarketGaps(data,prefix){
 const status=$("premarketGapStatus"),body=$("premarketGapBody");if(!status||!body)return;
 {
  const failed=(data.sources||[]).filter(x=>!x.ok).map(x=>x.source+" "+(x.httpStatus||"")).join("; ");
  status.textContent=prefix+data.rows.length+" symbol(s) at least "+data.thresholdPct+"% from the prior close · session "+data.session+" · "+data.symbolsChecked+" checked · "+new Date(data.asOfUtc).toLocaleTimeString("en-US",{timeZone:"America/Phoenix",hour:"numeric",minute:"2-digit"})+" AZ"+(failed?" · source problem: "+failed:"")+". "+(data.notes||[]).join(" ");
  body.replaceChildren();
  if(!data.rows.length){body.append(readyEl("p","muted small","None found. IEX shows few pre-market trades, so a quiet list does not mean nothing is gapping."));return;}
  const table=document.createElement("table");table.className="premarket-gap-table";
  const head=document.createElement("thead");const hr=document.createElement("tr");["Symbol","Gap","Last (IEX)","Prior close","Last trade (AZ)","Newest headline"].forEach(t=>hr.append(readyEl("th",null,t)));head.append(hr);table.append(head);
  const price=v=>Number(v).toFixed(Number(v)<1?4:2);
  const tbody=document.createElement("tbody");
  data.rows.forEach(row=>{
   const tr=document.createElement("tr");
   const gap=(row.gapPct>=0?"+":"")+Number(row.gapPct).toFixed(2)+"%";
   const headline=document.createElement("td");
   if(row.headline){const a=document.createElement("a");a.textContent=row.headline;a.target="_blank";a.rel="noopener noreferrer";if(row.headlineUrl)a.href=row.headlineUrl;headline.append(a,readyEl("div","muted small",(row.headlineUtc?new Date(row.headlineUtc).toLocaleString("en-US",{timeZone:"America/Phoenix",month:"short",day:"numeric",hour:"numeric",minute:"2-digit"})+" AZ · ":"")+row.newsNote));}
   else headline.append(readyEl("span","muted small",row.newsNote));
   tr.append(readyEl("td",null,row.symbol),readyEl("td",row.gapPct>=0?"gap-up":"gap-down",gap),readyEl("td",null,price(row.lastPrice)),readyEl("td",null,price(row.priorClose)+" ("+row.priorCloseSource+")"),readyEl("td",null,new Date(row.lastTradeUtc).toLocaleTimeString("en-US",{timeZone:"America/Phoenix",hour:"numeric",minute:"2-digit"})),headline);
   tbody.append(tr);
  });
  table.append(tbody);body.append(table);
 }
}
/// <summary>
/// Shows what the server's automatic gap worker found (GET /api/market-data/premarket-gaps/latest; no Alpaca call from the
/// browser): the worker state, the latest list, and today's first sightings with their times. Detection only. Called at page
/// load and every 60 seconds. When symbols were logged today the box title says how many.
/// </summary>
async function loadPremarketGapLatest(){
 const status=$("premarketGapStatus"),summary=document.querySelector("#premarketGaps > summary");if(!status)return;
 try{
  const response=await fetch("/api/market-data/premarket-gaps/latest",{cache:"no-store",headers:{Accept:"application/json"}});
  if(!response.ok)return;
  const data=await response.json();
  const seen=data.todayFirstSightings||[];
  if(summary)summary.textContent="Pre-market gap watch (automatic, detection only)"+(seen.length?" · "+seen.length+" logged today":"");
  const sighted=seen.length?" Logged today (first seen, AZ): "+seen.map(s=>s.symbol+" "+(s.gapPct>=0?"+":"")+Number(s.gapPct).toFixed(1)+"% at "+new Date(s.firstSeenUtc).toLocaleTimeString("en-US",{timeZone:"America/Phoenix",hour:"numeric",minute:"2-digit"})).join("; ")+".":"";
  if(data.result)renderPremarketGaps(data.result,"Automatic check: ");
  else status.textContent="Automatic check: no result yet. "+(data.workerStatus||"");
  status.textContent+=" Worker: "+(data.workerStatus||(data.workerEnabled?"starting":"disabled"))+sighted+" Log file: "+data.logPath;
 }catch(error){/* the manual button still works */}
}
$("premarketGapCheck")?.addEventListener("click",()=>void loadPremarketGaps(false));
void loadPremarketGapLatest();
setInterval(()=>{if(!document.hidden)void loadPremarketGapLatest();},60000);
// A watcher alert stays highlighted for about as long as a READY lasts (two 1m bars). Alerts from one watcher pass are
// seconds apart, so those within READY_WATCH_GROUP_MS of the newest are named together.
const READY_WATCH_FRESH_MS=120000,READY_WATCH_GROUP_MS=45000;
/// <summary>
/// The line above the Red Zone cards (2026-12-04, operator request): the newest server watcher alert, so a spoken
/// "Execution ready" can be matched to its ticker without opening 2.a. Bold green for 2 minutes, then grey. It states
/// when the alert fired, never that the stock is still READY. Called by loadReadyWatch.
/// </summary>
function renderReadyWatchLine(alerts,problem){
 const line=$("readyWatchLine");if(!line)return;
 const show=(text,fresh)=>{line.textContent=text;line.classList.toggle("is-fresh",fresh);};
 if(problem){show("READY watcher: "+problem,false);return;}
 if(!alerts.length){show("READY watcher: no alert today.",false);return;}
 const times=alerts.map(a=>Date.parse(a.alertedAtUtc)),newest=Math.max(...times),age=Date.now()-newest;
 const symbols=[...new Set(alerts.filter((a,i)=>newest-times[i]<=READY_WATCH_GROUP_MS).map(a=>a.symbol))].join(", ");
 const at=new Date(newest).toLocaleTimeString("en-US",{timeZone:"America/Phoenix",hour:"numeric",minute:"2-digit"});
 const ago=age<60000?"under 1 min ago":Math.floor(age/60000)+" min ago";
 if(age<=READY_WATCH_FRESH_MS)show("READY WATCHER: "+symbols+" · EXECUTION READY alert at "+at+" AZ · "+ago+" · Check Thinkorswim; it may already be over.",true);
 else show("Last READY watcher alert: "+symbols+" · "+at+" AZ · "+ago+" · No new alert since.",false);
}
/// <summary>
/// The amber line above the READY watcher line (2026-12-07, operator request): the newest HOT · EXTENDED alert, a stock
/// where every READY condition passed except the extension block and the Hot score is high. It is NOT an EXECUTION READY
/// and the decision is the operator's. Bold amber for 2 minutes, then grey; hidden when there is none today.
/// Called by loadReadyWatch.
/// </summary>
function renderHotExtendedLine(alerts){
 const line=$("hotExtendedLine");if(!line)return;
 if(!alerts.length){line.hidden=true;line.textContent="";line.classList.remove("is-fresh");return;}
 const times=alerts.map(a=>Date.parse(a.alertedAtUtc)),newest=Math.max(...times),age=Date.now()-newest;
 const recent=alerts.filter((a,i)=>newest-times[i]<=READY_WATCH_GROUP_MS);
 const names=[...new Map(recent.map(a=>[a.symbol,a])).values()].map(a=>a.symbol+" (Hot "+a.hotScore+", "+Number(a.extensionAtr).toFixed(1)+" ATR above VWAP)").join(", ");
 const at=new Date(newest).toLocaleTimeString("en-US",{timeZone:"America/Phoenix",hour:"numeric",minute:"2-digit"});
 const ago=age<60000?"under 1 min ago":Math.floor(age/60000)+" min ago";
 const fresh=age<=READY_WATCH_FRESH_MS;
 line.hidden=false;line.classList.toggle("is-fresh",fresh);
 line.textContent=fresh?"HOT · EXTENDED (not READY): "+names+" · alert at "+at+" AZ · "+ago+" · Your call; check Thinkorswim."
  :"Last HOT · EXTENDED alert (not READY): "+names+" · "+at+" AZ · "+ago+".";
}
/// <summary>
/// Shows the server-side READY watcher (GET /api/market-data/ready-watch): its status and today's EXECUTION READY alerts
/// with AZ times, plus the line above the Red Zone cards. The sound comes from MCC on this computer, not from this page.
/// Called at load, every 10 seconds, and when the page becomes visible again.
/// </summary>
/// Shows the server's READY voice state on the Red Zone button (ON, MUTED, or off in configuration). The voice is spoken by MCC
/// on this computer, so only the server can change it. Called by loadReadyWatch and after the button is clicked.
function syncReadyVoiceButton(data){
 const button=$("toggleReadyVoice");if(!button||!data)return;
 const configOff=data.soundEnabled===false,muted=data.soundMuted===true;
 button.textContent=configOff?"READY voice: off in config":muted?"READY voice: MUTED":"READY voice: ON";
 button.setAttribute("aria-pressed",String(!muted&&!configOff));button.disabled=configOff;
}
async function loadReadyWatch(){
 const status=$("readyWatchStatus"),body=$("readyWatchBody");if(!status||!body)return;
 try{
  const response=await fetch("/api/market-data/ready-watch",{cache:"no-store",headers:{Accept:"application/json"}});
  if(!response.ok){status.textContent="This MCC version has no READY watcher. Restart MCC.";renderReadyWatchLine([],"not in this MCC version. Restart MCC.");renderHotExtendedLine([]);return;}
  const data=await response.json();
  renderReadyWatchLine(data.todayAlerts||[],data.enabled===false?"off in configuration.":null);
  renderHotExtendedLine(data.todayHotExtended||[]);
  const hotBody=$("hotExtendedBody");
  if(hotBody){
   hotBody.replaceChildren();
   const hot=(data.todayHotExtended||[]).slice().reverse(),azTime=v=>new Date(v).toLocaleTimeString("en-US",{timeZone:"America/Phoenix",hour:"numeric",minute:"2-digit"});
   if(!hot.length)hotBody.append(readyEl("p","muted small",data.hotExtendedMinHot?"No HOT · EXTENDED alert today (Hot "+data.hotExtendedMinHot+"+).":"HOT · EXTENDED alerts are off in configuration."));
   else{
    const t=document.createElement("table");t.className="premarket-gap-table";
    const h=document.createElement("thead"),r=document.createElement("tr");["Time (AZ)","Symbol","1m close","Hot score","ATR above VWAP"].forEach(x=>r.append(readyEl("th",null,x)));h.append(r);t.append(h);
    const tb=document.createElement("tbody");
    hot.forEach(a=>{const tr=document.createElement("tr");tr.append(readyEl("td",null,azTime(a.alertedAtUtc)),readyEl("td","winner-symbol",a.symbol),readyEl("td",null,typeof a.lastClose==="number"?a.lastClose.toFixed(2):"Data not found in sources"),readyEl("td",null,String(a.hotScore)),readyEl("td",null,Number(a.extensionAtr).toFixed(1)));tb.append(tr);});
    t.append(tb);hotBody.append(t);
   }
  }
  syncReadyVoiceButton(data);
  const az=v=>new Date(v).toLocaleTimeString("en-US",{timeZone:"America/Phoenix",hour:"numeric",minute:"2-digit"});
  status.textContent=data.status+(data.lastCycleUtc?" Last check "+az(data.lastCycleUtc)+" AZ.":"")+(data.soundEnabled?(data.soundMuted?" Voice is muted from the Dashboard.":""):" Sound is off in configuration.")+(data.soundStatus&&data.soundStatus!=="played"?" "+data.soundStatus:"")+(data.watched&&data.watched.length?" Watching: "+data.watched.join(", ")+".":"");
  body.replaceChildren();
  const alerts=(data.todayAlerts||[]).slice().reverse();
  if(!alerts.length){body.append(readyEl("p","muted small","No EXECUTION READY from the watcher today."));return;}
  const table=document.createElement("table");table.className="premarket-gap-table";
  const head=document.createElement("thead"),hr=document.createElement("tr");["Time (AZ)","Symbol","1m close","Quality","Chase tags"].forEach(t=>hr.append(readyEl("th",null,t)));head.append(hr);table.append(head);
  const tbody=document.createElement("tbody");
  alerts.forEach(a=>{const tr=document.createElement("tr");tr.append(readyEl("td",null,az(a.alertedAtUtc)),readyEl("td",null,a.symbol),readyEl("td",null,typeof a.lastClose==="number"?a.lastClose.toFixed(2):"Data not found in sources"),readyEl("td",null,a.quality||""),readyEl("td",null,(a.chaseReasons||[]).join(", ")));tbody.append(tr);});
  table.append(tbody);body.append(table);
 }catch(error){status.textContent="READY watcher unavailable: "+error.message;renderReadyWatchLine([],"unavailable. Is MCC running?");renderHotExtendedLine([]);}
}
/// <summary>
/// Fills the 2.a After-alert prices section (GET /api/market-data/ready-watch/outcomes): a per-horizon summary and one
/// row per alert. A missing value shows its reason, never a number. Called when the section opens and by its button.
/// </summary>
async function loadReadyOutcomes(){
 const status=$("readyOutcomesStatus"),body=$("readyOutcomesBody"),button=$("readyOutcomesRefresh");if(!status||!body)return;
 status.textContent="Measuring finished sessions…";if(button)button.disabled=true;
 try{
  const response=await fetch("/api/market-data/ready-watch/outcomes",{cache:"no-store",headers:{Accept:"application/json"}});
  if(!response.ok){status.textContent="This MCC version has no after-alert report. Restart MCC.";return;}
  const data=await response.json();
  const pct=v=>typeof v==="number"?(v>0?"+":"")+v.toFixed(2)+"%":"";
  const tone=v=>typeof v!=="number"||v===0?null:v>0?"gap-up":"gap-down";
  const table=(titles,rows)=>{
   const node=document.createElement("table");node.className="premarket-gap-table";
   const head=document.createElement("thead"),hr=document.createElement("tr");titles.forEach(t=>hr.append(readyEl("th",null,t)));head.append(hr);
   const tbody=document.createElement("tbody");
   rows.forEach(cells=>{const tr=document.createElement("tr");cells.forEach(([text,cls])=>tr.append(readyEl("td",cls||null,text)));tbody.append(tr);});
   node.append(head,tbody);return node;
  };
  const waiting=[...(data.pending||[]),...(data.errors||[])];
  status.textContent=(data.outcomes.length?data.summaryScope+": "+data.summaryAlerts+" alert(s).":"No measured alerts yet.")+(waiting.length?" "+waiting.join(" "):"");
  body.replaceChildren();
  if(!data.outcomes.length)return;
  const summaryRows=list=>list.map(s=>[[s.label],[String(s.count)],[s.count?pct(s.medianPct):"Data not found in sources",tone(s.medianPct)],[s.count?s.above+" of "+s.count:""]]);
  const summaryHead=["After","Alerts with a price","Median change","Above the alert price"];
  body.append(readyEl("p","muted small","EXECUTION READY alerts"),table(summaryHead,summaryRows(data.summary)));
  if(data.hotExtendedAlerts)body.append(readyEl("p","muted small","HOT · EXTENDED alerts ("+data.hotExtendedAlerts+", not READY)"),table(summaryHead,summaryRows(data.hotExtendedSummary||[])));
  if(data.extensionWithheldEvents)body.append(readyEl("p","muted small","Withheld by the 2.00 ATR extension block ("+data.extensionWithheldEvents+" moments, research only: silent, not READY, not an alert, no fills or costs)"),table(summaryHead,summaryRows(data.extensionWithheldSummary||[])));
  const when=v=>new Date(v).toLocaleString("en-US",{timeZone:"America/Phoenix",month:"2-digit",day:"2-digit",hour:"numeric",minute:"2-digit"});
  const labels=data.summary.map(s=>s.label);
  body.append(table(["Alert (AZ)","Type","Symbol","Alert price",...labels,"High, 60 min","Low, 60 min","Bars"],
   data.outcomes.map(o=>[[when(o.alertedAtUtc)],[o.kind==="HOT_EXTENDED"?"HOT · EXT":"READY",o.kind==="HOT_EXTENDED"?"winner-ext":"winner-ready"],[o.symbol],[typeof o.referenceClose==="number"?o.referenceClose.toFixed(2):"Data not found in sources"],
    ...labels.map(label=>{const h=o.horizons.find(x=>x.label===label);return h&&typeof h.changePct==="number"?[pct(h.changePct),tone(h.changePct)]:[h?.missing||"no value","muted"];}),
    [pct(o.highPct),tone(o.highPct)],[pct(o.lowPct),tone(o.lowPct)],[o.barsPresent+" of "+o.barsPossible]])));
 }catch(error){status.textContent="After-alert report unavailable: "+error.message;}
 finally{if(button)button.disabled=false;}
 await loadObserveScorecard();
 await loadIntradayPlan();
}
/// <summary>
/// Fills the intraday plan shadow under the observe-only scorecard (GET /api/market-data/ready-watch/intraday-plan):
/// the plan in words, the counts and means, and one row per proposed criterion. An unmeasured criterion says so, never
/// Pass or Fail. History only: no order, no sound. Called after the observe-only scorecard loads.
/// </summary>
async function loadIntradayPlan(){
 const status=$("intradayPlanStatus"),body=$("intradayPlanBody");if(!status||!body)return;
 status.textContent="Simulating the plan on first READY alerts…";
 try{
  const response=await fetch("/api/market-data/ready-watch/intraday-plan",{cache:"no-store",headers:{Accept:"application/json"}});
  if(!response.ok){status.textContent="This MCC version has no intraday plan shadow. Restart MCC.";body.replaceChildren();return;}
  const data=await response.json();
  const s=data.summary,num=v=>typeof v==="number"?(v>0?"+":"")+v.toFixed(2)+"%":"Data not found in sources.";
  const table=document.createElement("table");table.className="premarket-gap-table";
  const head=document.createElement("thead"),hr=document.createElement("tr");["#","Test","Pass mark","Now","Result"].forEach(t=>hr.append(readyEl("th",null,t)));head.append(hr);
  const tbody=document.createElement("tbody");
  data.criteria.forEach(c=>{const tr=document.createElement("tr");
   [[String(c.number)],[c.name],[c.passMark],[c.current],[c.met===true?"Pass":c.met===false?"Not met":"Not measured",c.met===true?"gap-up":c.met===false?"gap-down":"muted"]]
    .forEach(([text,cls])=>tr.append(readyEl("td",cls||null,text)));
   tbody.append(tr);});
  table.append(head,tbody);
  const waiting=[...(data.pending||[]),...(data.errors||[])];
  status.textContent=s.firstAlerts+" first alert(s): "+s.resolved+" simulated, "+s.noEntry+" with no entry bar, "+s.pathGap+" with a missing minute before an exit ("+s.sessions+" session(s)). Before cost "+num(s.grossMeanPct)+", after the assumed cost "+num(s.netMeanPct)+", after cost and SPY "+num(s.adjustedMeanPct)+". Exits: "+s.targets+" target, "+s.stops+" stop, "+s.timeExits+" time or close."+(waiting.length?" "+waiting.join(" "):"");
  body.replaceChildren(readyEl("p","muted small",data.plan),table,readyEl("p","muted small",(data.notes||[]).join(" ")));
 }catch(error){status.textContent="Intraday plan shadow unavailable: "+error.message;}
}
/// <summary>
/// Fills the observe-only scorecard under After-alert prices (GET /api/market-data/ready-watch/scorecard): one row per
/// approved criterion. An unmeasured criterion says so, never Pass or Fail. Called after the after-alert report loads.
/// </summary>
async function loadObserveScorecard(){
 const status=$("observeScoreStatus"),body=$("observeScoreBody");if(!status||!body)return;
 status.textContent="Scoring counted sessions…";
 try{
  const response=await fetch("/api/market-data/ready-watch/scorecard",{cache:"no-store",headers:{Accept:"application/json"}});
  if(!response.ok){status.textContent="This MCC version has no scorecard. Restart MCC.";body.replaceChildren();return;}
  const data=await response.json();
  const table=document.createElement("table");table.className="premarket-gap-table";
  const head=document.createElement("thead"),hr=document.createElement("tr");["#","Test","Pass mark","Now","Result"].forEach(t=>hr.append(readyEl("th",null,t)));head.append(hr);
  const tbody=document.createElement("tbody");
  data.criteria.forEach(c=>{const tr=document.createElement("tr");
   [[String(c.number)],[c.name],[c.passMark],[c.current],[c.met===true?"Pass":c.met===false?"Not met":"Not measured",c.met===true?"gap-up":c.met===false?"gap-down":"muted"]]
    .forEach(([text,cls])=>tr.append(readyEl("td",cls||null,text)));
   tbody.append(tr);});
  table.append(head,tbody);
  status.textContent=(data.allMet?"All six criteria pass. Ending observe-only is still your decision.":"Observe-only continues.")+" "+data.notes.join(" ");
  body.replaceChildren(table);
 }catch(error){status.textContent="Scorecard unavailable: "+error.message;}
}
/// <summary>
/// Fills the 2.a End of Day section (GET /api/market-data/day-winners): one row per winner with how far MCC got. The
/// verdict colour is display only. Called when the section opens, when the date or size changes, and by its button.
/// </summary>
async function loadDayWinners(){
 const status=$("dayWinnersStatus"),body=$("dayWinnersBody"),button=$("dayWinnersRefresh"),dateBox=$("dayWinnersDate");if(!status||!body||!dateBox)return;
 if(!dateBox.value)dateBox.value=new Date().toLocaleDateString("en-CA",{timeZone:"America/New_York"});
 status.textContent="Reading the logs…";if(button)button.disabled=true;
 try{
  const response=await fetch("/api/market-data/day-winners?date="+encodeURIComponent(dateBox.value)+"&top="+encodeURIComponent($("dayWinnersTop")?.value||"25"),{cache:"no-store",headers:{Accept:"application/json"}});
  if(!response.ok){status.textContent=response.status===404?"This MCC version has no Day's Winners report. Restart MCC.":"Report failed: HTTP "+response.status;return;}
  const data=await response.json();
  const at=v=>v?new Date(v).toLocaleTimeString("en-US",{timeZone:"America/Phoenix",hour:"numeric",minute:"2-digit"}):"";
  const pct=v=>typeof v==="number"?(v>0?"+":"")+v.toFixed(1)+"%":"";
  const verdictClass=v=>v==="READY alert"?"winner-ready":v==="Hot-extended alert"?"winner-hotext":v==="Extended, READY withheld"?"winner-ext":"winner-miss";
  body.replaceChildren();
  if(!data.snapshots){status.textContent=data.date+": no top-gainers snapshots saved for this date (Data not found in sources).";return;}
  const counts=data.verdictCounts.filter(c=>c.value>0).map(c=>c.value+" "+c.key.toLowerCase()).join(" · ");
  status.textContent=data.date+(data.provisional?" (provisional, the session is not over)":"")+": "+data.winners.length+" winners ranked from "+data.distinctListed+" listed ("+data.snapshots+" snapshots, "+at(data.firstSnapshotUtc)+" to "+at(data.lastSnapshotUtc)+" AZ). "+counts+".";
  const table=document.createElement("table");table.className="premarket-gap-table";
  const head=document.createElement("thead"),hr=document.createElement("tr");
  ["#","Symbol","Peak (AZ)","Last seen","MCC","Why skipped","First listed","Scanned","Flagged","Hot peak","READY","Extended, withheld","States seen"].forEach(t=>hr.append(readyEl("th",null,t)));head.append(hr);table.append(head);
  const tbody=document.createElement("tbody");
  data.winners.forEach((w,i)=>{
   const tr=document.createElement("tr");
   const ready=w.readyAtUtc?at(w.readyAtUtc)+" at "+(typeof w.readyPrice==="number"?w.readyPrice.toFixed(2):"?")+(typeof w.readyToPeakPct==="number"?" ("+pct(w.readyToPeakPct)+" to peak, approx.)":""):"";
   const ext=w.extendedAtUtc?at(w.extendedAtUtc)+(typeof w.extendedPeakAtr==="number"?" · up to "+w.extendedPeakAtr.toFixed(1)+" ATR":""):"";
   [[String(i+1)],[w.symbol,"winner-symbol"],[pct(w.peakPct)+" "+at(w.peakAtUtc),"gap-up"],[pct(w.lastSeenPct)+" "+at(w.lastSeenAtUtc)],[w.verdict,verdictClass(w.verdict)],[w.skipReason||""],
    [at(w.firstListedUtc)],[at(w.scannedAtUtc)],[w.flaggedAtUtc?at(w.flaggedAtUtc)+(w.flaggedTags?" "+w.flaggedTags:""):""],[w.hotPeak!=null?String(w.hotPeak):""],[ready],[ext],[(w.statesSeen||[]).join(", ")]]
    .forEach(([text,cls])=>tr.append(readyEl("td",cls||null,text)));
   tbody.append(tr);
  });
  table.append(tbody);body.append(table);
  if(data.notRanked.length)body.append(readyEl("p","muted small","Set aside as warrants, rights, or units by symbol pattern ("+data.notRanked.length+"): "+data.notRanked.join(", ")+"."));
 }catch(error){status.textContent="Day's Winners report unavailable: "+error.message;}
 finally{if(button)button.disabled=false;}
}
$("dayWinners")?.addEventListener("toggle",event=>{if(event.target.open)void loadDayWinners();});
$("dayWinnersRefresh")?.addEventListener("click",()=>void loadDayWinners());
$("dayWinnersDate")?.addEventListener("change",()=>void loadDayWinners());
$("dayWinnersTop")?.addEventListener("change",()=>void loadDayWinners());
$("readyOutcomes")?.addEventListener("toggle",event=>{if(event.target.open)void loadReadyOutcomes();});
$("readyOutcomesRefresh")?.addEventListener("click",()=>void loadReadyOutcomes());
$("toggleReadyVoice")?.addEventListener("click",async()=>{
 const button=$("toggleReadyVoice");if(!button)return;
 const wantMuted=button.getAttribute("aria-pressed")==="true";button.disabled=true;
 try{
  const response=await fetch("/api/market-data/ready-watch/sound",{method:"POST",headers:{"Content-Type":"application/json"},body:JSON.stringify({muted:wantMuted})});
  if(!response.ok)throw new Error(response.status===404?"This MCC version has no voice toggle. Restart MCC after 14:00 AZ.":"HTTP "+response.status);
  await loadReadyWatch();
 }catch(error){button.title="Voice toggle failed: "+error.message;}
 finally{button.disabled=button.textContent.includes("off in config");}
});
$("readyWatchTest")?.addEventListener("click",async()=>{
 const status=$("readyWatchStatus"),button=$("readyWatchTest");button.disabled=true;if(status)status.textContent="Playing the test alert…";
 try{const response=await fetch("/api/market-data/ready-watch/test",{method:"POST"});const data=await response.json();if(status)status.textContent=data.result==="played"?"Test alert played. If you heard nothing, check the Windows volume and output device.":data.result;}
 catch(error){if(status)status.textContent="Test failed: "+error.message;}
 finally{button.disabled=false;}
});
void loadReadyWatch();
setInterval(()=>{if(!document.hidden)void loadReadyWatch();},10000);
document.addEventListener("visibilitychange",()=>{if(!document.hidden)void loadReadyWatch();});
