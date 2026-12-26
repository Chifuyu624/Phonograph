// SPDX-License-Identifier: GPL-3.0-only
'use strict';
const assert=require('node:assert/strict');
const test=require('node:test');
const parser=require('../Phonograph.App/wwwroot/request-parser.js');
const selection=require('../Phonograph.App/wwwroot/smart-selection.js');
const make=require('../Phonograph.App/wwwroot/request.js');
const genres=['摇滚','J-Pop','流行','Jazz','古典','Anime','[EDM]','未分类'];
const groups=new Map(genres.map((title,i)=>['g'+i,{title,key:'g'+i}]));
const artists=['秋河','云舟','Eagles','Alice','Alice Cooper','夜归乐队','A','未知艺术家'];
const read=t=>parser.parse(t,genres,artists);
const fields=t=>read(t).fields;
const plan=f=>make(f,groups,parser,selection);

test('all visible examples translate to the advertised conditions',()=>{
  assert.equal(new Set(make.examples).size,make.examples.length);
  for(const text of make.examples){
    const parsed=read(text);
    assert.ok(plan(parsed.fields).tags.length,text);
    assert.ok(parsed.notes.every(note=>note.includes('推测')),text);
  }
  assert.deepEqual(fields('来十首适合深夜放松的歌'),{limit:10,moods:['relaxed']});
  assert.deepEqual(fields('有点伤感，又能让人振作'),{moods:['sad','positive']});
  assert.deepEqual(fields('随机选十五首摇滚，近七天听过的不要，跳过现场版'),
    {order:'random',limit:15,genres:['摇滚'],days:7,excludeLive:true});
});
test('Chinese numbers, full width input, artist caps and ratings stay independent',()=>{
  assert.deepEqual(fields('２３首歌，每位最多四首，四颗星以上，只要收藏'),{limit:23,perArtist:4,rating:4,liked:true});
  assert.deepEqual(fields('百首，歌手别重复，评分高于三分'),{limit:100,perArtist:1,rating:4});
  assert.deepEqual(fields('每个人最多两首，只要五星'),{rating:5,perArtist:2});
  assert.deepEqual(fields('近一星期没听过的，来十首'),{days:7,limit:10});
  assert.deepEqual(fields('别太吵，最近半个月没听过，歌手不要重复'),{moods:['relaxed'],days:15,perArtist:1});
  assert.deepEqual(fields('最近两周别放，四星以上的收藏'),{days:14,rating:4,liked:true});
});
test('scene inference is visible and never overrides explicit mood',()=>{
  assert.match(read('一个人夜归，想被安慰').notes[0],/推测/);
  assert.deepEqual(fields('健身听的歌'),{moods:['aggressive']});
  assert.deepEqual(fields('早起想听点轻松的'),{moods:['relaxed']});
  assert.deepEqual(fields('我很难过想听点欢快的歌'),{moods:['happy']});
  assert.deepEqual(fields('不要悲伤，想听点轻松欢快的'),{moods:['relaxed','happy']});
  assert.deepEqual(fields('不要摇滚，只要流行'),{genres:['流行']});
  for(const t of ['不要伤感','欢快或安静','开心又放松又积极','四星以下','别来收藏','近一个月听过的歌']){
    assert.deepEqual(fields(t),{},t);
    assert.ok(read(t).notes.length,t);
  }
});
test('unsupported or ambiguous quantities do not become unrelated filters',()=>{
  for(const t of ['选十到二十首','101首','挑两三首','先要20首，来30首','最近七天别重复，近三天没听的','听半小时']){
    assert.deepEqual(fields(t),{},t);
    assert.ok(read(t).notes.length,t);
  }
  assert.match(read('想听最近7天没听过的日本歌').notes[0],/语言/);
  const sample=read('晚上想听 40 分钟日摇，四星以上，最近七天先别重复，同一个歌手最多两首，跳过现场版。');
  assert.deepEqual(sample.fields,{rating:4,days:7,perArtist:2,excludeLive:true,genres:['摇滚']});
  assert.match(sample.notes.join(' '),/日摇/);
});
test('genre resolution is literal and handles aliases and missing labels explicitly',()=>{
  assert.deepEqual(fields('听J-Pop和摇滚，再来点爵士'),{genres:['J-Pop','摇滚','Jazz']});
  assert.deepEqual(fields('来点[EDM]'),{genres:['[EDM]']});
  assert.equal(plan({genres:['post rock']}).rule.genres.length,0);
  const res=plan({genres:['Rock','日摇','JPOP','missing']});
  assert.deepEqual(res.rule.genres,['g0','g1']);
  assert.match(res.notes.join(' '),/日摇/);
  assert.match(res.notes.join(' '),/missing/);
  assert.deepEqual(parser.parse('听日摇',['J-Rock','摇滚']).fields.genres,['J-Rock']);
});
test('requests use no hidden artist limit and preserve explicit filters',()=>{
  const tracks=Array.from({length:20},(_,i)=>({path:'p'+i,artist:'a'+(i%3),title:i===19?'song (Live)':'song'}));
  const data={tracks,collection:{lastPlayed:{p17:Date.now()}},genreKeys:t=>[t.path==='p18'?'g1':'g0'],explain:true};
  const input='随机选十五首摇滚，近七天听过的不要，跳过现场版';
  const parsed=plan(fields(input));
  const result=selection.select(data,parsed.rule);
  assert.equal(parsed.rule.perArtist,0);
  assert.equal(result.items.length,15);
  assert.equal(result.available,17);
  assert.equal(result.suggestion,undefined);
  assert.ok(!parsed.tags.some(t=>t.includes('每位')));
  assert.equal(selection.select(data,plan(fields(input+'，每位歌手最多两首')).rule).items.length,6);
  assert.equal(selection.select(data,plan(fields(input+'，歌手别重复')).rule).items.length,3);
  assert.equal(selection.defaults.perArtist,2);
});
test('explicit local artists use the exact library identity',()=>{
  assert.deepEqual(fields('听秋河和云舟的歌，来12首'),{artists:['秋河','云舟'],limit:12});
  assert.deepEqual(fields('听 Alice Cooper 的歌'),{artists:['Alice Cooper']});
  assert.deepEqual(fields('听夜归乐队的歌'),{artists:['夜归乐队']});
  assert.equal(fields('不要秋河的歌').artists,undefined);
  assert.equal(fields('来点AliceX的歌').artists,undefined);
  const tracks=Array.from({length:20},(_,i)=>({artist:i<12?'秋河':'云舟',path:'t'+i}));
  const pick=t=>selection.select({tracks,collection:{}},plan(fields(t)).rule).items;
  const list=pick('来十首秋河的歌');
  assert.equal(list.length,10);
  assert.ok(list.every(t=>t.artist==='秋河'));
  assert.equal(pick('听秋河和云舟的歌，每位最多三首').length,6);
  const both=plan(fields('来五首秋河的歌，每人最多两首')).rule;
  const withOthers=tracks.concat(Array.from({length:30},(_,i)=>({artist:'artist'+i,path:'b'+i})));
  assert.equal(selection.select({tracks:withOthers,collection:{},explain:true},both).suggestion,'取消「每位首数上限」可选 5 首');
  assert.equal(selection.defaults.perArtist,2);
});
test('a proposed rule cannot carry playback, titles or paths into the library',()=>{
  const p=plan({limit:15,rating:12,order:'constructor',liked:'yes',excludeLive:true,moods:['sad','constructor','positive'],
    cmd:'play',paths:['abc'],name:'test',seed:55,notes:['<b>']});
  assert.deepEqual(p.rule,{...selection.defaults,perArtist:0,limit:15,mood:'sad',mood2:'positive',excludeLive:true});
  assert.deepEqual(plan({}).tags,[]);
});

test('shortage advice matches real counts and does not change ranking or include double misses',()=>{
  const tracks=Array.from({length:17},(_,i)=>({path:'p'+i,artist:'a'+(i%4),genre:i%3?'jazz':'rock',title:i%7?'song':'song (Live)'}));
  const collection={favorites:tracks.slice(3,15).map(t=>t.path),ratings:{},lastPlayed:{},moodOverrides:{}};
  tracks.forEach(({path},i)=>{
    collection.ratings[path]=i%5+1;
    if(i%4===1)collection.lastPlayed[path]=Date.now();
    collection.moodOverrides[path]={happy:i%3!==0,positive:i%2===0};
  });
  const data={tracks,collection,genreKeys:t=>[t.genre]};
  const relax=[
    ['每位首数上限','perArtist',2,0],['指定艺术家','artists',['a0','a2','a1'],[]],
    ['仅收藏','liked',true,false],['星级限制','rating',3,0],['排除近期播放','days',7,0],
    ['风格限制','genres',['jazz'],[]],['跳过现场版','excludeLive',true,false],
    ['欢快','mood','happy',''],['积极','mood2','positive','']
  ];
  const now=Date.now();
  for(let mask=0;mask<(1<<relax.length);mask++){
    const rule={perArtist:0,limit:15};
    relax.forEach(([,k,v],i)=>{if(mask&(1<<i))rule[k]=v;});
    const original=selection.select(data,rule,now);
    const result=selection.select({...data,explain:true},rule,now);
    assert.deepEqual(result.items,original.items);
    const sizes=relax.map(([label,k,,off])=>[label,selection.select(data,{...rule,[k]:off},now).items.length]);
    const best=Math.max(...sizes.map(([,n])=>n));
    if(best===result.items.length)assert.equal(result.suggestion,undefined);
    else assert.ok(sizes.some(([label,n])=>n===best && result.suggestion==='取消「'+label+'」可选 '+n+' 首'),mask+' '+result.suggestion);
  }
});
