(() => {
const root = document.getElementById('bj-studio');
const base = [10,10,10,10,20,40,60,80,100,120];
const defaults = {bets:base.slice(),bank:15000,pace:100,theme:'auto',hours:100,compare:false};
let s={...defaults}, m, ref;
const designs=[...root.querySelectorAll('[data-variant]')];
const money=(v,d=2)=>(v<0?'−':'')+'$'+Math.abs(v).toLocaleString('en-US',{minimumFractionDigits:d,maximumFractionDigits:d});
const pct=(v,d=2)=>(v*100).toFixed(d)+'%';
const count=v=>Number.isFinite(v)?Math.round(v).toLocaleString('en-US'):'∞';
const tone=v=>v<0?'down':'up';
const paths={
  compare:'M4 3h6v18H4z M14 3h6v18h-6z',
  edit:'M3 6h6m5 0h7M3 17h12m5 0h1M9 3v6h5V3zM15 14v6h5v-6z',
  swap:'M3 7h17l-4-4M21 17H4l4 4',
  clock:'M12 7v5l3 2M21 12a9 9 0 1 1-18 0 9 9 0 1 1 18 0',
  theme:'M12 2v20M12 2a10 10 0 1 0 0 20 10 10 0 1 0 0-20M12 6a6 6 0 0 1 0 12',
  chart:'M3 3v18h18M6 15l5-6 4 3 6-8',
  stats:'M5 20v-7h3v7zM11 20V4h3v16zM17 20V9h3v11z',
  cards:'M4 5h11v16H4zM9 3l10-1 2 15-3 1'
};
const icon=k=>`<svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linejoin="round" stroke-linecap="round" aria-hidden="true"><path d="${paths[k]}"/></svg>`;
const logo=`<svg viewBox="0 0 32 34" width="29" height="31" aria-hidden="true"><path fill="currentColor" d="M16 0C13 7 1 11 1 20c0 8 9 11 14 4L11 34h10l-4-10c6 7 14 3 14-4C31 11 20 7 16 0Z"/><path d="m6 21 6-7 4 4 7-8" stroke="var(--paper)" stroke-width="2.2" fill="none"/></svg>`;
const pick=(key,value,items,label)=>`<select aria-label="${label}" data-${key}>${Object.entries(items).map(([k,v])=>`<option value="${k}" ${k==value?'selected':''}>${v}</option>`).join('')}</select>`;
const btn=(action,k,label,pressed=false)=>`<button data-act="${action}" aria-pressed="${pressed}">${icon(k)}${label}</button>`;
function header(){
 return `<header><div class="brand">${logo}Blackjack <span>Simulator</span></div><div class="menu">
  ${btn('compare','compare',s.compare?'Close comparison':'Compare',s.compare)}
  <label class="theme">${icon('theme')}${pick('theme',s.theme,{auto:'System',jade:'Jade',night:'Midnight',cobalt:'Cobalt',clay:'Sandstone'},'Color theme')}</label>
 </div></header>`;
}
const settings=()=>`<div class="controls"><label>Bankroll <span>$ <input data-bank type="number" min="1" max="9999999" value="${s.bank}" aria-label="Bankroll in dollars"></span></label><label>Rounds / h <span><input data-pace type="number" min="1" max="500" value="${s.pace}" aria-label="Rounds per hour"></span></label></div>`;
const title=()=>`<div class="scenario"><div><h2>Six-deck shoe <span> / </span> Hi-Lo</h2><small>S17 · DAS · Late surrender · No RSA · 3:2 · 75% penetration</small></div>${settings()}</div>`;
const numbers=x=>[money(x.win),money(x.sd),pct(x.risk),pct(x.edge),x.score.toFixed(2),money(x.avg),count(x.n0)];
const labels=['Win / hour','SD / hour','Risk of ruin','Player edge','SCORE','Average bet','N₀ rounds'];
function metrics(indices){
 return `<div class="metrics" aria-live="polite">${indices.map(i=>`<div><small>${labels[i]}</small><b ${i===0?'data-win class="'+tone(m.win)+'"':''}>${numbers(m)[i]}</b></div>`).join('')}</div>`;
}
function comparison(){
 return s.compare?`<div class="comparison"><h3>Original ramp</h3>${[0,1,2,4].map(i=>`<div>${labels[i]} <b>${numbers(ref)[i]}</b></div>`).join('')}<div>Δ win / h <b class="${tone(m.win-ref.win)}">${money(m.win-ref.win)}</b></div></div>`:'';
}
const input=(r,i)=>`<input type="number" aria-label="Bet at true count ${r.label}" data-bet="${i}" min="1" max="9999" value="${r.bet}">`;
const meter=(v,max)=>`<span class="meter"><i style="width:${Math.abs(v)/max*100}%"></i></span>`;
function table(full){
 const peak=Math.max(...m.rows.map(r=>Math.abs(r.win)));
 return `<div class="ramp"><div class="rowhead"><h3>Betting ramp</h3>${btn('restore','swap','Original bets')}</div>
 <div class="gridwrap"><table><thead><tr><th>TC</th><th>Frequency</th><th>Edge</th>${full?'<th>Original</th>':''}<th>Bet ($)</th>${full?'<th>Wager size</th>':''}<th>Win / h</th>${full?'<th>Contribution</th>':''}</tr></thead>
 <tbody>${m.rows.map((r,i)=>`<tr><th>${r.label}</th><td><div class="barcell">${meter(r.freq,.33)}${pct(r.freq,1)}</div></td><td class="${tone(r.edge)}">${pct(r.edge)}</td>${full?`<td>${money(base[i],0)}</td>`:''}<td>${input(r,i)}</td>${full?`<td>${meter(r.bet,Math.max(...s.bets))}</td>`:''}<td class="${tone(r.win)}">${money(r.win)}</td>${full?`<td><div class="split ${tone(r.win)}"><i style="width:${Math.abs(r.win)/peak*72}%"></i></div></td>`:''}</tr>`).join('')}</tbody></table></div></div>`;
}
const duration=()=>pick('hours',s.hours,{10:'10 hours',50:'50 hours',100:'100 hours',500:'500 hours'},'Projection horizon');
function plot(fan=false){
 const h=+s.hours, mid=m.win*h, sd=m.sd*Math.sqrt(h), spread=sd*1.645;
 const low=mid-spread, high=mid+spread;
 const width=fan?500:330;
 const seq=(n,f)=>Array.from({length:n+1},(_,i)=>f(i/n)).join(' ');
 const xy=(x,y)=>x.toFixed(2)+','+y.toFixed(2);
 const zero=fan?0:width/2;
 let svg='',axis='';
 if(fan){
  const min=Math.min(0,low,-spread*.55),max=Math.max(high,spread*.55);
  const y=v=>152-140*(v-min)/(max-min);
  const series=(n,back=false)=>seq(100,t=>{let u=back?1-t:t;return xy(u*width,y(mid*u+n*spread*Math.sqrt(u)))});
  svg=`<path fill="var(--tint)" d="M${series(1)} L${series(-1,true)}Z"/><path fill="var(--tone)" d="M${series(.41)} L${series(-.41,true)}Z"/>
  <path class="guide" d="M0 ${y(0)}H500"/><path class="stroke" d="M${series(0)}"/>
  <circle cx="497" cy="${y(mid)}" r="4" fill="var(--brand)"/>`;
  axis=`<span>0 h</span><span>${h/2} h</span><span>${h} h</span>`;
 } else {
  const x=z=>width*(z+3.2)/6.4, y=z=>149-132*Math.exp(-z*z/2);
  const curve=(lo,hi)=>seq(100,t=>{let z=lo+(hi-lo)*t;return xy(x(z),y(z))});
  const shade=(lo,hi,c)=>`<path fill="var(--${c})" d="M${x(lo)},149 L${curve(lo,hi)} L${x(hi)},149Z"/>`;
  const z=-mid/sd;
  svg=shade(-3.2,3.2,'soft')+shade(-1.645,1.645,'tint')+shade(-.675,.675,'tone')+
    `<path class="guide" d="M0 149H330 M165 17V149"/><path class="stroke" d="M${curve(-3.2,3.2)}"/>
    <circle cx="${zero}" cy="17" r="4" fill="var(--brand)"/>`+
    (Math.abs(z)<3?`<path d="M${x(z)} 18V149" stroke="var(--loss)" stroke-dasharray="3 3"/><text fill="var(--loss)" text-anchor="middle" x="${x(z)}" y="12">$0</text>`:'');
  axis=`<span>5th percentile</span><span>Expected</span><span>95th percentile</span>`;
 }
 return `<div class="plot"><div class="rowhead"><h3>${fan?'Profit over time':'Profit distribution'}</h3>${duration()}</div>
 <svg viewBox="0 0 ${width} 156" role="img" aria-label="Projected profit with central 90 percent range">${svg}</svg>
 <div class="key"><span>Median</span><span>Middle 50%</span><span>Middle 90%</span></div>
 <div class="axis">${axis}</div>
 <div class="bounds">${[low,mid,high].map((v,i)=>`<div>${fan?`<small>${['5th percentile','Expected','95th percentile'][i]}</small>`:''}<b>${money(v,0)}</b></div>`).join('')}</div></div>`;
}
function detail(indices){
 return `<dl>${indices.map(i=>`<div><dt>${labels[i]}</dt><dd>${numbers(m)[i]}</dd></div>`).join('')}</dl>`;
}
function ledger(){
 return title()+metrics([0,1,2,3,4])+comparison()+`<div class="two">${table(false)}<aside>${plot()}<div class="readout"><h3>Ramp statistics</h3>${detail([5,6])}<div class="spread">Bet range <b>${money(Math.min(...s.bets),0)} – ${money(Math.max(...s.bets),0)}</b></div></div></aside></div>`;
}
function bench(){
 return `<div class="work"><aside><h3>${icon('cards')} Game</h3>
 <dl>${[['Decks','6'],['Rules','S17 · DAS'],['Surrender','Late'],['RSA','Off'],['Payout','3:2'],['Cut off','78 cards'],['Count','Hi-Lo'],['Spots','1']].map(([k,v])=>`<div><dt>${k}</dt><dd>${v}</dd></div>`).join('')}</dl>
 <h3>${icon('edit')} Assumptions</h3>${settings()}<h3>${icon('stats')} Exposure</h3>${detail([5,6])}</aside>
 <div class="main"><h2>Six-deck shoe <span>/</span> Hi-Lo</h2>${metrics([0,1,2,3,4])}${comparison()}${table(true)}</div></div>`;
}
function horizon(){
 return title()+comparison()+`<div class="fore"><div class="hero"><small>Expected hourly win</small><strong data-win>${money(m.win)}</strong>${detail([1,2,3,4])}</div>${plot(true)}</div>
 <div class="horizontal"><div class="rowhead"><h3>Wager by true count</h3>${btn('restore','swap','Original bets')}</div>
 <div class="rungs">${m.rows.map((r,i)=>`<div><div class="tower"><i style="height:${r.bet/Math.max(...s.bets)*100}%"></i></div><b>${r.label}</b>${input(r,i)}<small class="${tone(r.win)}">${money(r.win)}</small></div>`).join('')}</div><small>Bet ($)  /  Hourly contribution shown below each wager</small></div>`;
}
// Preserve the active editor and neighboring click targets across recalculations.
function sync(current, fresh) {
 if(current.isEqualNode(fresh))return;
 if(current.nodeName!==fresh.nodeName){current.replaceWith(fresh);return}
 if(current.nodeType===3){current.nodeValue=fresh.nodeValue;return}
 if(current.matches('input')){
  if(current.valueAsNumber!==fresh.valueAsNumber) current.value=fresh.value;
  current.defaultValue=fresh.defaultValue;
  return;
 }
 if(current.matches('select')){current.value=fresh.value;return}
 if(current.matches('svg')||current.childNodes.length!==fresh.childNodes.length){
  current.replaceChildren(...fresh.childNodes);return;
 }
 for(const attr of fresh.attributes)current.setAttribute(attr.name,attr.value);
 [...fresh.childNodes].forEach((child,i)=>sync(current.childNodes[i],child));
}
function render(){
 root.dataset.palette=s.theme;
 m=window.scenario(s.bets,s.bank,s.pace);
 ref=window.scenario(base,s.bank,s.pace);
 designs.forEach((el,i)=>{
  const next=el.cloneNode(false);
  next.innerHTML=header()+[ledger,bench,horizon][i]()+`<footer><span>${icon('chart')} Illustrative model · Independent rounds</span><span>${s.pace} rounds/h · USD</span></footer>`;
  sync(el,next);
 });
}
function restore(saved){
 const v=saved?.privateContent;
 if(v?.bets?.length===10 && v.bets.every(n=>Number.isInteger(n)&&n>0&&n<10000)) s={...defaults,...v,bets:v.bets.slice()};
 render();
}
restore(window.openai?.widgetState);
window.addEventListener('openai:set_globals',e=>{if(e.detail?.globals?.widgetState)restore(e.detail.globals.widgetState)});
function save(){
 window.openai?.setWidgetState?.({modelContent:{theme:s.theme},privateContent:{...s,bets:s.bets.slice()}})?.catch(()=>{});
}
root.addEventListener('click',e=>{
 const b=e.target.closest('[data-act]');
 if(!b)return;
 if(b.dataset.act==='restore')s.bets=base.slice();
 if(b.dataset.act==='compare')s.compare=!s.compare;
 render();save();
});
root.addEventListener('change',e=>{
 const t=e.target;
 if(t.matches('select')){
  if(t.hasAttribute('data-theme'))s.theme=t.value;
  if(t.hasAttribute('data-hours'))s.hours=Number(t.value);
 }else if(t.matches('input')){
  const key=t.hasAttribute('data-bank')?'bank':'pace';
  const old=t.hasAttribute('data-bet')?s.bets[t.dataset.bet]:s[key];
  if(!t.value||!t.validity.valid){t.value=old;return}
  if(t.hasAttribute('data-bet'))s.bets[t.dataset.bet]=t.valueAsNumber;
  else s[key]=t.valueAsNumber;
 }else return;
 render();save();
});
root.addEventListener('keydown',e=>{
 const t=e.target;
 if(!t.matches('input'))return;
 if(e.key==='Escape'){t.value=t.defaultValue;t.blur()}
 if(e.key==='Enter'){
  e.preventDefault();
  const el=t.closest('section'),i=[...el.querySelectorAll('input')].indexOf(t);
  t.blur();
  const next=el.querySelectorAll('input')[i+(e.shiftKey?-1:1)];
  if(next){next.focus();next.select()}
 }
});
if(globalThis.Tweak){
 const design={spacing:1};
 const tweak=new Tweak({container:root,onChange:()=>root.style.setProperty('--density',design.spacing)});
 tweak.addSlider(design,'spacing',{label:'Row spacing',min:.8,max:1.4,step:.1});
}
})();
