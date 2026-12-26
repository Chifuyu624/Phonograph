// SPDX-License-Identifier: GPL-3.0-only
'use strict';
const test=require('node:test');
const assert=require('node:assert/strict');
const {genreCandidates,applyGenres}=require('../Phonograph.App/wwwroot/genre-review.js');
const tracks=['a','b','c','d','e','f','g'].map(path=>({path}));
const moods={
  a:{styles:['House','Ballad','Rock']},b:{styles:['House','House','Jazz']},
  c:{styles:['Rock']},d:{styles:['House']},e:{styles:['Rock']},
  f:{styles:['未分类',null,'','   ','ab;c','x'.repeat(49)]}
};
const collection=()=>({genreEdits:{d:[],e:['R&B']},genreUndo:[['old',null]]});
const read=c=>genreCandidates(tracks,moods,c.genreEdits,t=>c.genreEdits[t.path] ||
  (t.path==='c'?['Old']:[]),values=>[...new Set(values.map(v=>v.trim()).filter(Boolean))]);
test('only missing labels without an explicit edit can be proposed',()=>{
  const c=collection(),before=JSON.stringify(c);
  const {entries,counts,pending,manual}=read(c);
  assert.deepEqual([...entries.keys()],['a','b']);
  assert.deepEqual(entries.get('b').choices,['House','Jazz']);
  assert.equal(counts.get('House'),2);
  assert.equal(manual,1);
  assert.equal(pending,2);
  assert.equal(JSON.stringify(c),before);
});
test('apply respects choices, ignores unknown titles and changes, and records a single undo',()=>{
  const c=collection(),{entries}=read(c);
  const chosen=new Map([['a','Ballad'],['b','House'],['c','Rock'],['d','Rock'],['z','House']]);
  c.genreEdits.b=['manual'];
  assert.equal(applyGenres(c,entries,chosen),1);
  assert.deepEqual(c.genreEdits,{a:['Ballad'],b:['manual'],d:[],e:['R&B']});
  assert.deepEqual(c.genreUndo,[['a',null]]);
  assert.equal(applyGenres(c,entries,chosen),0);
  assert.deepEqual(c.genreUndo,[['a',null]]);
});
test('rejected or absent choices never replace the undo history',()=>{
  const c=collection();
  assert.equal(applyGenres(c,read(c).entries,new Map([['a','missing'],['b',''] ])),0);
  assert.deepEqual(c,collection());
});
