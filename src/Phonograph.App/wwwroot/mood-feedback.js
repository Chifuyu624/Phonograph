// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
'use strict';

// The only source of preference data is moodOverrides. Prompt bookkeeping is
// optional and local, including across a restart in the middle of a question.
function createMoodFeedback({state,save,selection,now=Date.now,clock=()=>performance.now()}) {
  const day=86400000;
  const intervals={every:1,often:3,occasional:10};
  let current=null,card=null;
  const settings=()=>state.collection.moodPrompts;
  const enabled=()=>settings()?.enabled===true;
  const frequency=()=>Object.hasOwn(intervals,settings()?.frequency)?settings().frequency:'occasional';
  function setFrequency(value){
    if(!Object.hasOwn(intervals,value) || value===frequency())return;
    const p=state.collection.moodPrompts ||= {};
    p.frequency=value;
    // A user explicitly changing the cadence ends the previous snooze.
    p.ignored=p.snoozeUntil=0;
    card=null;
    save();
  }
  function setEnabled(on){
    if(current)loaded(current);
    card=null;
    const p=state.collection.moodPrompts ||= {};
    p.enabled=!!on;
    if(!on){delete p.heard;delete p.count;}
    save();
  }
  function loaded({path,duration,moods}){
    card=null;
    const keys=Array.isArray(moods)?[...new Set(moods.filter(k=>Object.hasOwn(selection.moodNames,k)))].slice(0,2):[];
    current=path && keys.length?{path,moods:keys,duration,seconds:0,last:null,heard:false}:null;
  }
  function tick(data){
    const t=current;
    if(!t || !enabled() || t.heard)return;
    if(t.path!==data.path || data.state!=='Playing' || data.seeking || !Number.isFinite(data.position)){
      t.last=null;
      return;
    }
    const prev=t.last;
    t.last={time:clock(),pos:data.position};
    if(!prev)return;
    const elapsed=(t.last.time-prev.time)/1000,delta=data.position-prev.pos;
    if(elapsed<0 || elapsed>3 || delta<0 || delta>elapsed+.4)return;
    // Device positions and UI ticks arrive at different cadences. Carry only
    // a small timing remainder between samples, never across a pause or seek.
    const wall=elapsed+(prev.wall || 0),audio=delta+(prev.audio || 0);
    const credit=Math.min(wall,audio);
    t.last.wall=Math.min(.4,wall-credit);
    t.last.audio=Math.min(.4,audio-credit);
    t.seconds+=credit;
    const length=t.duration || data.duration;
    if(t.seconds+.001<(length>0?Math.min(45,length/2):45))return;
    t.heard=true;
    if(frequency()==='every')return;
    const p=settings(),heard=p.heard ||= [];
    if(!heard.includes(t.path)){
      if(heard.length>=10)heard.shift();
      heard.push(t.path);
      p.count=(p.count || 0)+1;
      save();
    }
  }
  function offer(){
    const t=current,p=settings();
    if(!enabled() || !t?.heard || t.asked || card || t.path!==state.currentPath || state.resumable ||
      state.playerState==='Stopped')return null;
    const time=now(),path=t.path,mode=frequency();
    if(mode!=='every'){
      if(p.heard?.length<intervals[mode] || !p.heard?.includes(t.path))return null;
      const week=(p.shown || []).filter(at=>time-at<7*day);
      const today=week.filter(at=>time-at<day).length;
      const since=time-p.cooldown?.[path];
      if(mode==='often' ? today>=3 || since<7*day :
        week.length>=2 || today || time<p.snoozeUntil || since<30*day)return null;
    }
    const scores=state.moods?.[path];
    let best=0,pick=null;
    for(const key of t.moods){
      if(typeof state.collection.moodOverrides?.[path]?.[key]==='boolean')continue;
      const level=selection.support(key,scores?.[key]);
      if(!level)continue;
      const [low,high]=selection.bands[key];
      const near=Math.abs(scores[key]-high)/(high-low);
      const bias=selection.preference(state.tracks,state.moods,state.collection,key)?.(scores) || 0;
      const conflict=level===2?bias<-.15:bias>.15;
      const priority=conflict?4:near<=.5?3-near:level===1?2:mode!=='occasional' || p.count%5===2?1:0;
      if(priority>best){best=priority;pick={path,key};}
    }
    return pick;
  }
  // Reserve the cooldown only when the row actually fits in a visible queue.
  // A dismissal, switching tracks or closing the app never implies a vote.
  function shown(question){
    const p=settings(),time=now();
    if(!question || card || !enabled() || question.path!==current?.path)return;
    current.asked=true;
    card={...question,previousIgnored:p.ignored || 0,at:time,mode:frequency()};
    if(card.mode==='every')return;
    p.heard=[];
    p.count=0;
    p.shown=[...(p.shown || []).filter(at=>time-at<7*day),time].slice(-3);
    p.cooldown=Object.fromEntries(Object.entries(p.cooldown || {}).filter(([,at])=>time-at<30*day));
    unanswered();
    save();
  }
  function unanswered(){
    if(card.mode==='every')return;
    const p=settings();
    p.cooldown[card.path]=card.at;
    if(card.mode==='often')return;
    const misses=card.previousIgnored+1;
    p.ignored=misses>=2?0:misses;
    p.snoozeUntil=misses>=2?card.at+30*day:0;
  }
  function answered(){
    const p=settings();
    if(p.cooldown)delete p.cooldown[card.path];
    p.ignored=p.snoozeUntil=0;
  }
  function answer(action){
    if(!card || !enabled() || card.path!==state.currentPath)return;
    const {path,key}=card;
    const votes=state.collection.moodOverrides ||= {};
    if(votes[path]?.[key]!==card.vote){card=null;return;}
    if(action==='undo' && typeof card.vote==='boolean'){
      delete votes[path][key];
      if(!Object.keys(votes[path]).length)delete votes[path];
      delete card.vote;
      unanswered();
    }else if(action==='yes' || action==='no'){
      card.vote=action==='yes';
      (votes[path] ||= {})[key]=card.vote;
      answered();
    }else return;
    save();
  }
  function edited(path){
    if(card?.path!==path)return;
    if(typeof state.collection.moodOverrides?.[path]?.[card.key]==='boolean')answered();
    card=null;
  }
  return {enabled,setEnabled,frequency,setFrequency,loaded,tick,offer,shown,answer,edited,dismiss:()=>{card=null;},get card(){return card;}};
}
if(typeof module!=='undefined' && module.exports)module.exports=createMoodFeedback;
