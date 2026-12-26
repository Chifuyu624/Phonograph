// SPDX-License-Identifier: GPL-3.0-only
'use strict';
const assert=require('node:assert/strict');
const test=require('node:test');
const {select,defaults,period,record}=require('../Phonograph.App/wwwroot/smart-selection.js');
const now=new Date(2026,11,19,20).getTime(),day=86400000;
const song=(path,artist=path,genres=['none'])=>({path,artist,genres});
const library=Array.from({length:70},(_,i)=>song('song'+i,'artist'+(i%15)));
const choose=(tracks=library,collection={},rule={},time=now)=>
  select({tracks,collection,genreKeys:t=>t.genres},rule,time);
const names=batch=>batch.items.map(t=>t.path);
test('individual credits match a guest, never split punctuation or duplicate a duet',()=>{
  const band='25時、ナイトコードで。';
  const duet={...song('duet','新人、'+band),artists:['新人',band]};
  const tracks=[duet,song('solo',band),song('third','AC/DC')];
  const filter=artists=>names(choose(tracks,{},{artists,perArtist:0})).sort();
  assert.deepEqual(filter([band]),['duet','solo']);
  assert.deepEqual(filter([band,'新人']),['duet','solo']);
  assert.deepEqual(filter(['25時','AC']),[]);
  assert.deepEqual(filter(['ac/dc']),['third']);
});
test('a duet consumes both artist quotas, including when relaxing a filter',()=>{
  const duet={...song('duet','Alice、Bob'),artists:['Alice','Bob']};
  const tracks=[duet,song('solo-A','Alice'),song('solo-B','Bob'),song('solo-C','Claire')];
  const collection={lastPlayed:{'solo-A':now,'solo-B':now,'solo-C':now},favorites:['duet']};
  const rule={order:'oldest',perArtist:1,limit:10};
  assert.deepEqual(names(choose(tracks,collection,rule)).sort(),['duet','solo-C']);
  const result=select({tracks,collection,explain:true},{...rule,liked:true},now);
  assert.equal(result.suggestion,'取消「仅收藏」可选 2 首');
  assert.equal(choose(tracks,collection,{...rule,perArtist:0}).items.length,4);
});
test('stable visit, change of period, seed and date',()=>{
  const a=names(choose());
  assert.equal(a.length,defaults.limit);
  assert.equal(new Set(a).size,a.length);
  assert.deepEqual(names(choose(undefined,{},defaults,now+5000)),a);
  assert.notDeepEqual(names(choose(undefined,{}, {seed:1})),a);
  assert.notDeepEqual(names(choose(undefined,{}, {},now+day)),a);
  assert.notDeepEqual(names(choose(undefined,{}, {},now-5*3600000)),a);
  assert.deepEqual([0,6,11,14,18,22].map(h=>period(new Date(2026,0,1,h))),
    ['深夜','早间','午间','午后','晚间','深夜']);
});
test('genre union, rating, liked and recency intersect without duplicates or fallback',()=>{
  const a=song('a','A',['g:rock','g:pop']),b=song('b','B',['g:pop']);
  const tracks=[a,b,a,song('c'),song('d','D',['g:rock']),song('e','E',['g:rock']),song('f','F',['g:rock'])];
  const c={favorites:['a','b','c','d','e'],ratings:{a:5,b:4,c:5,d:3,e:5,f:5},playLog:[
    {path:'e',at:now-day*7},{path:'b',at:now-day*8},{path:'e',at:now-day*8}]};
  const rule={liked:true,rating:4,days:7,genres:['g:rock','g:pop']};
  assert.deepEqual(names(choose(tracks,c,rule)).sort(),['a','b']);
  assert.deepEqual(names(choose(tracks,c,{...rule,genres:['none']})),['c']);
  assert.deepEqual(names(choose(tracks,c,{...rule,genres:['g:removed']})),[]);
  assert.deepEqual(names(choose([],c)),[]);
});
test('case and width normalized for artist caps, unknown artists counted separately',()=>{
  const tracks=[song('a','Ab'),song('b',' ＡＢ'),song('c','ab'),song('d','未知艺术家'),song('e','')];
  const result=choose(tracks,{}, {perArtist:1});
  assert.deepEqual([result.eligible,result.available,result.items.length],[5,3,3]);
  assert.equal(choose(tracks,{}, {perArtist:0}).items.length,5);
});
test('artist spacing when feasible, including a majority artist',()=>{
  const tracks=[...Array.from({length:5},(_,i)=>song('p'+i,'A')),song('b'),song('c'),song('d'),song('e')];
  for(let seed=0;seed<40;seed++){
    const a=choose(tracks,{}, {order:'random',perArtist:0,seed}).items;
    assert.equal(a.length,tracks.length);
    assert.ok(a.every((t,i)=>t.artist!==a[i-1]?.artist));
  }
});
test('oldest membership stays strict even with a repeated artist',()=>{
  const tracks=[song('a','A'),song('b','A'),song('c'),song('d')];
  const c={lastPlayed:{b:now-50*day,c:now-10*day,d:now-1}};
  assert.deepEqual(names(choose(tracks,c,{order:'oldest',limit:2})),['a','b']);
  assert.deepEqual(names(choose(tracks,c,{order:'oldest',perArtist:1})),['a','c','d']);
});
test('timestamp migration survives the 300 entry window',()=>{
  const c={playLog:[{path:'a',at:now-2*day},{path:'a',at:now-8*day},{path:'b'}]};
  record(c,'c',now-day);
  c.playLog=Array.from({length:300},(_,i)=>({path:'x'+i,at:now-i}));
  record(c,'d',now);
  assert.equal(c.lastPlayed.a,now-2*day);
  assert.equal(c.lastPlayed.d,now);
  assert.deepEqual(names(choose(['a','b','c','d'].map(p=>song(p)),c,{days:7})),['b']);
});
test('taste favors familiar time, likes and high rating, soft-penalizes recent plays',()=>{
  const tracks=[song('a','A'),song('b','B')];
  const wins=(collection,order='taste')=>{
    let n=0;
    for(let seed=0;seed<500;seed++)
      if(choose(tracks,collection,{limit:1,order,seed}).items[0].path==='a')n++;
    return n;
  };
  const base=wins({});
  assert.ok(base>190 && base<310);
  assert.ok(wins({favorites:['a']})>base+60);
  assert.ok(wins({ratings:{a:5}})>base+40);
  assert.ok(wins({lastPlayed:{a:now-1000}})<base-60);
  assert.ok(wins({playLog:[{path:'a',at:now-10*day}]})>base+30);
  assert.equal(wins({playLog:[{path:'a',at:now-10*day-3600000*6}]}),base);
  assert.equal(wins({favorites:['a'],ratings:{a:5}},'random'),base);
});
