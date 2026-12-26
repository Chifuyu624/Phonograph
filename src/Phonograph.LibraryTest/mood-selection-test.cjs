// SPDX-License-Identifier: GPL-3.0-only
'use strict';
const assert=require('node:assert/strict');
const test=require('node:test');
const {select,moodNames,moodRanking}=require('../Phonograph.App/wwwroot/smart-selection.js');
const now=new Date(2026,11,19,20).getTime();
const tracks=Array.from({length:31},(_,i)=>({path:'s'+i,artist:'Band '+(i%4),genre:i%2?'rock':'pop'}));
const moods=Object.fromEntries(tracks.slice(0,30).map(({path},i)=>[path,{
  relaxed:i<10?1-i*.048:.54-(i-10)*.025,aggressive:i*.031,happy:.94-i*.03,positive:.0595-i/1000,sad:i*.018
}]));
const choose=(rule={},collection={},source=moods,library=tracks)=>
  select({tracks:library,collection,moods:source,genreKeys:t=>[t.genre]},
    {mood:'relaxed',perArtist:0,...rule},now).items.map(t=>t.path);
const paths=(start,n)=>tracks.slice(start,start+n).map(t=>t.path);
test('each classifier has an independent scale and shrinking the library does not fill a quota',()=>{
  for(const mood in moodNames){
    const result=choose({mood});
    assert.deepEqual(result.sort(),paths(['aggressive','sad'].includes(mood)?20:0,10).sort());
  }
  const subset=tracks.slice(8,21);
  const scores=moodRanking([...subset,...subset],moods,'relaxed');
  assert.equal(scores.ranks.size,13);
  assert.equal(scores.ranks.get('s8'),1);
  assert.deepEqual(choose({}, {},moods,subset).sort(),paths(8,2).sort());
});
test('ranking preserves ties and one valid result is enough to make a recommendation',()=>{
  const source={...moods,s10:moods.s9,s11:moods.s9};
  const rank=moodRanking(tracks,source,'relaxed');
  assert.equal(rank.ranks.get('s11'),10);
  assert.equal(rank.ranks.get('s12'),13);
  assert.deepEqual(choose({}, {},source).sort(),paths(0,12).sort());
  const invalid={s0:{relaxed:.6},s1:{relaxed:null},s2:{relaxed:NaN},s3:{relaxed:-1},s4:{relaxed:1.1}};
  assert.deepEqual(choose({}, {},invalid),['s0']);
  assert.deepEqual(choose({}, {},{...invalid,s5:{relaxed:.6}}).sort(),['s0','s5']);
  assert.deepEqual(choose({}, {},{}),[]);
});
test('homogeneous catalogs of every size can yield all or no matches',()=>{
  for(const n of [1,5,50,100,565]){
    const songs=Array.from({length:n},(_,i)=>({path:String(i)}));
    const all=relaxed=>Object.fromEntries(songs.map(t=>[t.path,{relaxed}]));
    assert.equal(choose({limit:n},{},all(.55),songs).length,n);
    assert.equal(choose({limit:n},{},all(.54),songs).length,0);
  }
});
test('explicit votes can include unanalyzed or low ranking tracks and always exclude rejected tracks',()=>{
  const c={moodOverrides:{s0:{relaxed:false},s29:{relaxed:true},s30:{relaxed:true,aggressive:false}}};
  assert.deepEqual(choose({},c).sort(),[...paths(1,9),'s29','s30'].sort());
  assert.deepEqual(choose({},c,{}).sort(),['s29','s30']);
  assert.deepEqual(choose({mood:'aggressive'},c).sort(),paths(20,10).sort());
  for(let seed=0;seed<50;seed++)assert.deepEqual(choose({limit:2,seed},c).sort(),['s29','s30']);
  delete c.moodOverrides.s30;
  assert.deepEqual(choose({limit:1},c),['s29']);
});
test('no re-ranking inside genre, favorites, rating, play history or artist filters',()=>{
  const c={favorites:['s0','s1','s2','s3','s7','s13','s30'],lastPlayed:{s7:now},
    ratings:{s0:5,s1:4,s2:5,s3:2,s7:5,s13:5,s30:4},moodOverrides:{s30:{relaxed:true}}};
  const r={liked:true,rating:4,days:7};
  assert.deepEqual(choose(r,c).sort(),['s0','s1','s2','s30']);
  assert.deepEqual(choose({...r,genres:['rock']},c),['s1']);
  assert.deepEqual(choose({...r,perArtist:1},c).sort(),['s0','s1','s30']);
  assert.deepEqual(choose({...r,genres:['no-such-genre']},c),[]);
});
test('random exploration and oldest-first ordering are retained within eligible candidates',()=>{
  const c={lastPlayed:{s0:now,s1:now-7*86400000,s30:now-3000},
    moodOverrides:{s30:{relaxed:true}},favorites:['s0','s1','s30']};
  assert.deepEqual(choose({liked:true,order:'oldest',limit:1},c),['s1']);
  assert.notDeepEqual(choose({order:'random',seed:2},c),choose({order:'random',seed:3},c));
  const wins=(order,path)=>{
    let n=0;
    for(let seed=0;seed<500;seed++)if(choose({order,limit:1,seed})[0]===path)n++;
    return n;
  };
  assert.ok(wins('taste','s0')>wins('taste','s9')+25);
  assert.ok(Math.abs(wins('random','s0')-wins('random','s9'))<25);
});
test('saved mood rules reevaluate without mutating existing lists or changing unfiltered selection',()=>{
  const c={moodOverrides:{s0:{relaxed:false}}};
  const before=choose({},c),source={...moods,s30:{relaxed:1}};
  assert.ok(choose({},c,source).includes('s30'));
  assert.ok(!before.includes('s30'));
  const oldRule={order:'taste',limit:7,perArtist:2,genres:[]};
  const old=select({tracks,collection:c,moods},oldRule,now);
  const plain=select({tracks,collection:{}},{...oldRule,mood:''},now);
  assert.deepEqual(old,plain);
});
