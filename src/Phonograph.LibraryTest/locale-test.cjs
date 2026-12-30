// SPDX-License-Identifier: GPL-3.0-only
'use strict';

const test=require('node:test');
const assert=require('node:assert/strict');
const fs=require('node:fs');
const path=require('node:path');
const vm=require('node:vm');
const app=path.join(__dirname,'../Phonograph.App/wwwroot');
const parser=require(path.join(app,'request-parser.js'));
const {examples}=require(path.join(app,'request.js'));
const player=require('../Localization/player.json');
const source=require('../Localization/source.json');
const langs=['en','zh-TW','ja','ko'];

test('every locale provides all labels and preserves placeholders',()=>{
  const placeholders=s=>(s.match(/\{\d+\}/g)||[]).sort();
  for(const catalog of [player,source]){
    for(const [key,row] of Object.entries(catalog)){
      assert.equal(row.length,langs.length,key);
      for(const translation of row){
        assert.ok(translation.trim(),key);
        assert.deepEqual(placeholders(translation),placeholders(key),key+' → '+translation);
      }
    }
  }
});
test('literal UI translation keys have entries in the correct catalog',()=>{
  const scripts=fs.readdirSync(app).filter(f=>f.endsWith('.js')).map(f=>path.join(app,f));
  const analyzer=['Report.html','Alignment.js'].map(name=>path.join(__dirname,'../Phonograph.SourceCheck',name));
  for(const [files,labels] of [[scripts,player],[analyzer,source]]){
    const missing=new Set();
    for(const file of files){
      for(const [, ,key] of fs.readFileSync(file,'utf8').matchAll(/\btr\((['"])([^'"\r\n]*?)\1/g)){
        if(/\p{Script=Han}/u.test(key) && !Object.hasOwn(labels,key))missing.add(key);
      }
    }
    assert.deepEqual([...missing],[]);
  }
});
test('all translated example prompts produce the same local filters',()=>{
  for(const original of examples){
    const expected=parser.parse(original,['摇滚','J-Pop']).fields;
    for(const [i,example] of player[original].entries()){
      const fields=parser.parse(example,[player['摇滚'][i],'J-Pop']).fields;
      if(fields.genres)fields.genres=fields.genres.map(x=>x===player['摇滚'][i]?'摇滚':x);
      assert.deepEqual(fields,expected,example);
    }
  }
});
test('excluded genres and artists are never turned into required filters',()=>{
  for(const query of ['no rock','skip rock','without rock','不要搖滾']){
    const result=parser.parse(query,['Rock']);
    assert.equal(result.fields.genres,undefined,query);
    assert.ok(result.notes.length);
  }
  assert.equal(parser.parse('no songs by Happy Blue',[],['Happy Blue']).fields.artists,undefined);
  assert.deepEqual(parser.parse('10 songs by Happy Blue',[],['Happy Blue']).fields,{artists:['Happy Blue'],limit:10});
  assert.deepEqual(parser.parse('10 pop songs, 4 stars or higher',['Pop']).fields,{genres:['Pop'],limit:10,rating:4});
});
test('audio status translates each segment and leaves foreign driver text intact',()=>{
  const labels=Object.fromEntries(Object.entries(player).map(([k,v])=>[k,v[0]]));
  const context={phonographLocale:{code:'en',labels}};
  vm.runInNewContext(fs.readFileSync(path.join(app,'locale.js'),'utf8'),context);
  assert.equal(context.audioDescription('WASAPI 独占 · 24 位 PCM（32 位容器） · 2 声道 · 软件音量 25% · Driver X'),
    'WASAPI Exclusive · 24-bit PCM (32-bit container) · 2 channels · Software volume 25% · Driver X');
  assert.equal(context.tr('not in catalog'),'not in catalog');
  assert.equal(context.tr('{0} 首',1),'1 song');
  assert.equal(context.tr('{0} 首',2),'2 songs');
});
