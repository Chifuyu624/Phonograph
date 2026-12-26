// SPDX-License-Identifier: GPL-3.0-only
'use strict';
const test=require('node:test');
const assert=require('node:assert/strict');
const selection=require('../Phonograph.App/wwwroot/smart-selection.js');
const create=require('../Phonograph.App/wwwroot/mood-feedback.js');
const day=86400000;
function fixture(collection={},enabled=true){
  const state={collection,tracks:[],moods:{},playerState:'Playing'};
  let time=day*20000,elapsed=0,position=0,writes=0;
  const build=()=>create({state,selection,save:()=>writes++,now:()=>time,clock:()=>elapsed});
  let f=build();
  if(enabled && !f.enabled())f.setEnabled(true);
  function tick(seconds=1,extra={}){
    elapsed+=seconds*1000;
    position+=seconds;
    f.tick({path:state.currentPath,state:'Playing',position,...extra});
  }
  function play(path,duration=90,moods=['relaxed'],relaxed=.56){
    state.currentPath=path;
    state.moods[path]={relaxed,happy:.68};
    f.loaded({path,duration,moods});
    position=0;
    tick(0);
  }
  function listen(n){for(let i=0;i<n;i++)tick();}
  function ten(prefix='t'){
    for(let i=0;i<10;i++){play(prefix+i,10);listen(5);}
  }
  function open(){
    const q=f.offer();
    if(q)f.shown(q);
    return q;
  }
  return {state,play,listen,tick,ten,open,get f(){return f;},get writes(){return writes;},
    get p(){return state.collection.moodPrompts;},advance:days=>time+=days*day,
    restart(){state.collection=structuredClone(state.collection);f=build();}};
}
test('default off, ordinary tracks and manual queue entries incur no data writes',()=>{
  const a=fixture({},false);
  a.ten();assert.equal(a.open(),null);assert.equal(a.writes,0);
  a.f.setEnabled(true);
  for(const moods of [null,[],['invalid'],['__proto__']]){
    a.play('x',3,moods);a.listen(5);
  }
  assert.equal(a.writes,1);
  assert.equal(a.p.heard,undefined);
});
test('effective playback excludes paused, seeking, discontinuities, stalls, and loop duplicates',()=>{
  const a=fixture();
  a.play('song',240);a.listen(39);
  a.tick(1,{state:'Paused'});a.tick();a.tick(1,{seeking:true});a.tick();
  a.tick(1,{position:160});a.tick();a.tick(8);a.listen(5);
  assert.equal(a.p.heard,undefined);
  a.tick();assert.deepEqual(a.p.heard,['song']);
  a.play('song',20);a.listen(60);
  assert.deepEqual(a.p.heard,['song']);
  a.play('short',30);a.listen(14);assert.equal(a.p.heard.length,1);
  a.listen(1);assert.equal(a.p.heard.length,2);
  a.play('unknown',0);a.listen(44);assert.equal(a.p.heard.length,2);
  a.tick();assert.equal(a.p.heard.length,3);
  a.play('one',100);a.listen(30);a.play('two',100);a.listen(30);
  assert.equal(a.p.heard.length,3);
});
test('ten distinct songs, actual presentation only, no prompt on a bookmark or an unanalysed track',()=>{
  const a=fixture();
  for(let i=0;i<9;i++){a.play('t'+i,2);a.tick();assert.equal(a.open(),null);}
  a.restart();
  a.play('final',10,['happy','relaxed']);
  a.listen(4);assert.equal(a.open(),null);
  a.tick();a.state.resumable=true;assert.equal(a.open(),null);
  a.state.resumable=false;
  const score=a.state.moods.final;
  delete a.state.moods.final;assert.equal(a.open(),null);
  a.state.moods.final=score;
  assert.deepEqual(a.f.offer(),{path:'final',key:'relaxed'});
  assert.equal(a.p.shown,undefined);
  a.state.collection.moodOverrides={final:{relaxed:false}};
  assert.equal(a.open().key,'happy');
  assert.equal(a.p.shown.length,1);
  a.f.answer('yes');assert.deepEqual(a.state.collection.moodOverrides.final,{relaxed:false,happy:true});
  a.f.answer('undo');assert.deepEqual(a.state.collection.moodOverrides.final,{relaxed:false});
  a.f.answer('no');assert.deepEqual(a.state.collection.moodOverrides.final,{relaxed:false,happy:false});
  a.f.dismiss();assert.equal(a.open(),null);
  a.f.setEnabled(false);a.restart();assert.equal(a.f.enabled(),false);
  assert.equal(a.state.collection.moodOverrides.final.relaxed,false);
});
test('a device reporting position in chunks can still reach the real time threshold',()=>{
  const a=fixture();
  a.play('chunked',240);
  for(let i=1;i<=179;i++)a.tick(.25,{position:Math.floor(i/2)/2});
  assert.equal(a.p.heard,undefined);
  a.tick(.25,{position:45});
  assert.deepEqual(a.p.heard,['chunked']);
});
test('one in 24 hours, two in rolling seven days, optional answers persist',()=>{
  const a=fixture();
  a.ten('a');a.open();a.f.answer('yes');a.restart();
  a.ten('b');a.advance(.9);assert.equal(a.open(),null);
  a.advance(.1);assert.ok(a.open());a.f.answer('no');
  a.ten('c');a.advance(5.99);assert.equal(a.open(),null);
  a.advance(.01);assert.ok(a.open());
  a.f.answer('no');a.f.answer('undo');
  assert.equal(a.p.ignored,1);assert.equal(a.state.collection.moodOverrides.c9,undefined);
  assert.equal(a.p.shown.length,2);
});
test('skip and unanswered track change impose cooldown and snooze, undo does not reset them',()=>{
  const a=fixture();
  a.ten('a');a.open();a.f.dismiss();a.advance(2);a.ten('a');
  assert.equal(a.open(),null);
  a.play('b',4);a.listen(2);assert.ok(a.open());
  a.f.answer('yes');a.f.answer('undo');
  a.restart();a.advance(29);a.ten('c');assert.equal(a.open(),null);
  a.advance(1);assert.ok(a.open());
  a.ten('d');a.advance(8);a.restart();
  assert.equal(a.p.ignored,1);
  assert.deepEqual(a.state.collection.moodOverrides,{});
});
test('explicit revisions supersede the card, ordinary candidates are sampled only occasionally',()=>{
  const a=fixture();
  a.ten();a.play('ordinary1',12,['relaxed'],.95);a.listen(6);assert.equal(a.open(),null);
  a.play('ordinary2',12,['relaxed'],.95);a.listen(6);assert.ok(a.open());
  a.f.answer('no');
  a.state.collection.moodOverrides.ordinary2.relaxed=true;
  a.f.edited('ordinary2');a.f.answer('undo');
  assert.equal(a.state.collection.moodOverrides.ordinary2.relaxed,true);
  assert.equal(a.f.card,null);
  a.advance(2);a.ten();a.play('ordinary2',4);a.listen(2);
  assert.equal(a.open(),null);
});
test('local reordering requires varied, predictive, explicit examples and is reversible',()=>{
  const tracks=Array.from({length:8},(_,i)=>({path:'p'+i,artist:'a'+Math.floor(i/2)}));
  const scores=i=>({relaxed:.7,happy:i%2?.8:.15,positive:i%2?.1:.02,sad:.3,aggressive:.55});
  const moods=Object.fromEntries(tracks.map((t,i)=>[t.path,scores(i)]));
  const c={moodOverrides:{},favorites:['p0','p1'],ratings:{p1:5},playLog:[{path:'p1',at:Date.now()}]};
  const preference=(ts=tracks)=>selection.preference(ts,moods,c,'relaxed');
  for(let i=0;i<6;i++){
    assert.equal(preference(),null);
    c.moodOverrides['p'+i]={relaxed:!!(i%2)};
  }
  assert.equal(preference(tracks.map((t,i)=>({...t,artist:'a'+i%2}))),null);
  assert.equal(selection.preference(tracks,moods,c,'happy'),null);
  const fn=preference();
  assert.ok(fn(moods.p7)>.5 && fn(moods.p6)<-.5);
  const pick=()=>selection.select({tracks,moods,collection:c},{mood:'relaxed',perArtist:0}).items.map(t=>t.path).sort();
  assert.deepEqual(pick(),['p1','p3','p5','p6','p7']);
  c.moodOverrides.p3.relaxed=false;c.moodOverrides.p5.relaxed=false;
  assert.equal(preference(),null);
  delete c.moodOverrides.p5;assert.equal(preference(),null);
});
test('existing profiles keep the occasional policy and changing cadence keeps explicit votes',()=>{
  const a=fixture({moodPrompts:{enabled:true},moodOverrides:{tagged:{relaxed:true}}});
  assert.equal(a.f.frequency(),'occasional');
  a.f.setFrequency('every');
  a.f.setEnabled(false);a.restart();
  assert.equal(a.f.frequency(),'every');
  assert.equal(a.f.enabled(),false);
  a.f.setEnabled(true);
  a.play('tagged',10);a.listen(5);assert.equal(a.open(),null);
  a.f.setFrequency('invalid');assert.equal(a.f.frequency(),'every');
  assert.equal(a.state.collection.moodOverrides.tagged.relaxed,true);
});
test('every asks only once per eligible play even for clear matches, with reversible votes',()=>{
  const a=fixture();
  a.f.setFrequency('every');
  a.play('manual',5,null);a.listen(8);assert.equal(a.open(),null);
  for(let i=0;i<5;i++){
    a.play('t'+i,120,['relaxed'],.94);a.listen(44);
    assert.equal(a.open(),null);
    a.tick();
    assert.equal(a.open()?.path,'t'+i);
    a.f.answer('no');a.f.answer('undo');a.f.dismiss();
    assert.equal(a.open(),null);
  }
  assert.deepEqual(a.state.collection.moodOverrides,{});
  assert.equal(a.p.shown,undefined);
  a.play('t4',16);a.listen(8);assert.ok(a.open());
  a.f.answer('yes');a.play('t4',16);a.listen(8);assert.equal(a.open(),null);
});
test('often waits for three distinct plays, respects a rolling day and skips dismissed songs for a week',()=>{
  const a=fixture();
  a.f.setFrequency('often');
  const play=name=>{a.play(name,10,['relaxed'],.9);a.listen(5);};
  for(let n=0;n<3;n++){
    play('a');play('b');play('a');assert.equal(a.open(),null);
    play('t'+n);assert.ok(a.open());a.f.dismiss();a.restart();
  }
  play('a');play('b');play('t3');assert.equal(a.open(),null);
  a.advance(.99);assert.equal(a.open(),null);
  a.advance(.01);assert.ok(a.open());a.f.answer('yes');
  play('a');play('b');play('t0');assert.equal(a.open(),null);
  a.advance(6);assert.ok(a.open());
  assert.equal(a.p.shown.length,2);
});
