// SPDX-License-Identifier: GPL-3.0-only
'use strict';
const test=require('node:test');
const assert=require('node:assert/strict');
const vm=require('node:vm');
const path=require('node:path');
const fs=require('node:fs');

test('VC download is offered only after a specific x64 worker failure',()=>{
  const elements=new Map(),commands=[];
  const get=id=>{
    if(!elements.has(id))elements.set(id,{hidden:true,dataset:{},querySelector:get,
      classList:{toggle(){}},replaceChildren(){}});
    return elements.get(id);
  };
  const env={document:{getElementById:get},tr:key=>key};
  vm.runInNewContext(fs.readFileSync(path.join(__dirname,'../Phonograph.App/wwwroot/analysis.js'),'utf8'),env);
  const analysis=env.createListeningAnalysis({state:{},byPath:new Map(),toast(){},changed(){},
    cmd:cmd=>commands.push(cmd)});
  const link=get('analysisRuntime');
  analysis.receive({phase:'running',total:3,id:1});
  analysis.receive({phase:'error',dependency:'vc-x64',message:'VC',id:1});
  assert.equal(link.hidden,false);
  assert.equal(commands.length,0);
  link.onclick();
  assert.deepEqual(commands,['getAnalysisRuntime']);
  analysis.receive({phase:'checking',total:3,id:2});
  analysis.receive({phase:'error',dependency:'vc-x64',id:1});
  assert.equal(link.hidden,true);
  analysis.receive({phase:'error',message:'unrelated error',id:2});
  link.onclick();
  assert.equal(commands.length,1);
  analysis.receive({phase:'idle',available:false,id:3});
  assert.equal(get('analysisRun').disabled,true);
  assert.equal(link.hidden,true);
});
