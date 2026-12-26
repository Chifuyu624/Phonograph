// SPDX-License-Identifier: GPL-3.0-only
'use strict';
const assert=require('node:assert/strict');
const test=require('node:test');
const {select,defaults,requestedMoods}=require('../Phonograph.App/wwwroot/smart-selection.js');
const now=new Date(2026,11,20,7).getTime(),day=86400000;
const tracks=Array.from({length:10},(_,i)=>({path:'s'+i,artist:'a'+i,genre:i%2?'rock':'pop'}));
const moods=Object.fromEntries(tracks.slice(0,9).map(({path},i)=>[path,{
  positive:[.09,.08,.07,.046,.04,.03,.02,.01,0][i],sad:[.1,.95,.9,.8,.6,.5,.4,.3,.2][i]
}]));
const both={mood:'positive',mood2:'sad'};
const pick=(rule,collection={},songs=tracks)=>select(
  {tracks:songs,moods,collection,genreKeys:t=>[t.genre]},rule,now).items.map(t=>t.path);

test('strict rules intersect both moods, regardless of order',()=>{
  assert.equal(defaults.mood2,'');
  assert.equal(defaults.excludeLive,false);
  assert.deepEqual(requestedMoods({...both,mood:'sad'}),['sad']);
  assert.deepEqual(pick(both).sort(),['s1','s2']);
  assert.deepEqual(pick(both),pick({mood:'sad',mood2:'positive'}));
  assert.deepEqual(pick({mood:'sad'}),pick({mood:'sad',mood2:'sad'}));
  assert.deepEqual(pick({...both,genres:['rock']}),['s1']);
  assert.deepEqual(pick({...both,liked:true},{favorites:['s0','s3']}),[]);
});
test('flexible rules add only one borderline mood and never displace strict matches under a cap',()=>{
  const flexible={...both,blend:true};
  assert.deepEqual(pick(flexible).sort(),['s1','s2','s3','s4']);
  assert.deepEqual(pick({...flexible,limit:2,order:'random'}).sort(),['s1','s2']);
  assert.deepEqual(pick({...flexible,perArtist:2}, {},tracks.map(t=>({...t,artist:'same'}))).sort(),['s1','s2']);
  assert.deepEqual(pick({...flexible,liked:true,rating:4,days:7},{favorites:['s1','s2','s3','s4'],
    lastPlayed:{s2:now},ratings:{s1:3,s2:5,s3:4,s4:5},moodOverrides:{s3:{positive:false}}}),['s4']);
  assert.deepEqual(pick({...flexible,confirmedOnly:true},{moodOverrides:{s1:{positive:true},s9:{positive:true,sad:true}}}),['s9']);
  const rule={mood:'sad',mood2:'positive',blend:true};
  const sample=(moods,collection={})=>select({tracks:[tracks[0]],moods:{s0:moods},collection,explain:true},rule,now);
  assert.equal(sample({sad:.29,positive:.043}).available,0);
  assert.equal(sample({sad:.29,positive:.043}).suggestion,undefined);
  assert.equal(sample({sad:.29,positive:.039}).suggestion,undefined);
  assert.equal(sample({sad:.29,positive:.08}).available,1);
  assert.equal(sample({sad:.29},{moodOverrides:{s0:{positive:true}}}).available,1);
  assert.equal(sample({positive:.08}).available,0);
});

test('each vote affects only its own mood, an explicit no always wins',()=>{
  const c={moodOverrides:{
    s0:{sad:true},s1:{positive:false},s2:{sad:false,positive:true},
    s3:{positive:true},s8:{sad:true},s9:{sad:true,positive:true}
  }};
  assert.deepEqual(pick(both,c).sort(),['s0','s3','s9']);
  assert.deepEqual(pick({...both,limit:1},c),['s9']);
  assert.deepEqual(pick({...both,limit:1,order:'oldest'},{...c,lastPlayed:{s0:now-day,s3:now-10*day,s9:now}}),['s3']);
  assert.deepEqual(pick({...both,limit:1,liked:true},{...c,favorites:['s3']}),['s3']);
  assert.deepEqual(pick({...both,days:9},{...c,lastPlayed:{s0:now-8*day,s9:now-9*day,s3:now-10*day}}),['s3']);
});

test('skip explicit live markers in title or album without treating ordinary words as tags',()=>{
  const liveTitles=['Song (Live)','歌名（ＬＩＶＥ）','歌 - Live','Song [Live at Town Hall]',
    '歌名【現場】','歌 (现场版)','歌 现场演唱','歌 Live ver.','歌 (ライブ音源)','Song (Live in Osaka)',
    'Song: Live @ Venue','Song - Live Version','Song (Live 2021)'];
  const liveAlbums=['歌手演唱会','Live at Wembley','Live in Tokyo','夏 Live Tour','バンドLIVE-空- at Hall'];
  const ordinary=['Live Forever','I Live','Love Will Keep Us Alive','Live and Let Die','Live in the Moment',
    'Live-Action Hero','Long Live','ドライブ','Love Live!','Live Wire','Lively','街头现场报道'];
  const songs=[
    ...liveTitles.map(title=>({title})),
    ...liveAlbums.map(album=>({album})),
    ...ordinary.map(title=>({title,artist:'Live'}))
  ].map((t,i)=>({...t,path:String(i)}));
  const rule={limit:100,perArtist:0};
  assert.equal(pick(rule,{},songs).length,songs.length);
  const filtered=pick({...rule,excludeLive:true},{},songs);
  assert.deepEqual(filtered.map(i=>songs[i].title).sort(),ordinary.sort());
});

test('non-preset sizes, ratings and artist caps retain exact values',()=>{
  const songs=Array.from({length:120},(_,i)=>({path:'n'+i,artist:'a'+(i%5)}));
  const c={ratings:Object.fromEntries(songs.map((t,i)=>[t.path,i<10?1:2]))};
  const rule={limit:17,perArtist:4,rating:2,days:365};
  const paths=pick(rule,c,songs);
  assert.equal(paths.length,17);
  assert.ok(paths.every(p=>c.ratings[p]===2));
  for(let i=0;i<5;i++)assert.ok(paths.filter(p=>Number(p.slice(1))%5===i).length<=4);
  assert.equal(pick({...rule,limit:100,perArtist:100},c,songs).length,100);
});
