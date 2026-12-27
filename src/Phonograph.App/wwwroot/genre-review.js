// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
'use strict';
var tr=globalThis.tr || require('./locale.js');

// Read only local style suggestions. Tracks whose labels were deliberately
// cleared are also user edits and must not be offered again here.
function genreCandidates(tracks,moods,edits,labels,unique){
  const entries=new Map(),counts=new Map();
  let pending=0,manual=0;
  for(const t of tracks){
    if(labels(t).length)continue;
    if(Object.hasOwn(edits || {},t.path)){manual++;continue;}
    const raw=moods?.[t.path]?.styles;
    const choices=Array.isArray(raw)?unique(raw.filter(v=>typeof v==='string' && v.trim().length<=48 &&
      v.trim()!=='未分类' && !/[,，;；、\r\n]/.test(v))).slice(0,3):[];
    if(!choices.length){pending++;continue;}
    entries.set(t.path,{t,choices});
    counts.set(choices[0],(counts.get(choices[0]) || 0)+1);
  }
  return {entries,counts,pending,manual};
}

function applyGenres(collection,entries,picks){
  const before=[];
  for(const [path,style] of picks){
    const entry=entries.get(path);
    if(!entry?.choices.includes(style) || Object.hasOwn(collection.genreEdits || {},path))continue;
    before.push([path,null]);
    (collection.genreEdits ||= {})[path]=[style];
  }
  if(before.length)collection.genreUndo=before;
  return before.length;
}

function createGenreReview({state,groups,labels,unique,display,esc,art,collator,openAnalysis,toast,save,render}){
  const $=id=>document.getElementById(id);
  const dialog=$('genreReview'),rows=$('reviewRows'),group=$('reviewGroup'),apply=$('reviewApply');
  const select=$('reviewSelect'),clear=$('reviewClear'),update=$('reviewRefresh');
  let visible=[],picks=new Map(),snapshot;
  const read=()=>genreCandidates(groups().get('none')?.items || [],state.moods,state.collection.genreEdits,labels,unique);
  function changed(){
    // Analysis may still be running. Keep the visible rows stable until an explicit refresh.
    if(dialog.open)update.hidden=false;
  }
  function fill(){
    const current=group.value;
    snapshot=read();
    const {entries,counts,pending,manual}=snapshot;
    for(const [path,label] of picks)if(!entries.get(path)?.choices.includes(label))picks.delete(path);
    const groupsBySize=[...counts].sort(([a,x],[b,y])=>y-x || collator.compare(a,b));
    group.replaceChildren(new Option((tr("全部建议 ·")+" ")+tr("{0} 首",entries.size),''),
      ...groupsBySize.map(([name,n])=>new Option(display(name)+' · '+tr("{0} 首",n),name)));
    if(counts.has(current))group.value=current;
    $('reviewProgress').textContent=[entries.size+(" "+tr("首有本地建议")),pending && pending+(" "+tr("首暂无建议")),
      manual && manual+(" "+tr("首已手动清空"))].filter(Boolean).join(' · ');
    $('reviewAnalyze').hidden=!pending;
    $('reviewTools').hidden=!entries.size;
    update.hidden=true;
    draw();
  }
  function open(){
    picks.clear();
    group.value='';
    fill();
    dialog.showModal();
    rows.scrollTop=0;
  }
  function draw(){
    visible=[...snapshot.entries.values()].filter(x=>!group.value || x.choices[0]===group.value);
    rows.innerHTML=visible.length?visible.map(({t,choices},i)=>
      '<div class="review-row" data-index="'+i+("\"><label><input type=\"checkbox\" aria-label=\""+tr("选择")+" ")+esc(t.title)+'">'+
      art(t)+'<span class="flex"><strong title="'+esc(t.title)+'">'+esc(t.title)+'</strong><span class="muted">'+esc(credit(t.artist))+
      ("</span></span></label><div role=\"group\" aria-label=\""+tr("风格建议")+"\">")+choices.map((v,j)=>
        '<button data-choice="'+j+'" title="'+esc(display(v))+'">'+esc(display(v))+'</button>').join('')+'</div></div>'
    ).join(''):'<p>'+(snapshot.pending?tr("先做本地听感分析，再回来更新建议。"):tr("暂无可补全的歌曲，已手动清空的风格会保留。"))+'</p>';
    rows.scrollTop=0;
    sync();
  }
  function syncRow(row){
    const entry=visible[row.dataset.index],value=picks.get(entry.t.path);
    row.querySelector('input').checked=!!value;
    for(const b of row.querySelectorAll('button'))b.setAttribute('aria-pressed',String(value===entry.choices[b.dataset.choice]));
  }
  function sync(row){
    if(row)syncRow(row);
    else if(visible.length)for(const item of rows.children)syncRow(item);
    const count=visible.filter(({t})=>picks.has(t.path)).length;
    select.disabled=count===visible.length;
    clear.disabled=!count;
    apply.disabled=!picks.size;
    apply.textContent=picks.size?(tr("应用")+" ")+tr("{0} 首",picks.size):tr("应用所选");
    $('reviewHint').textContent=picks.size>count?
      (tr("含其他组已选的")+" ")+(picks.size-count)+(" "+tr("首，可撤销上次编辑。")):tr("只更新播放器内的风格，可撤销上次编辑。");
  }
  rows.onchange=e=>{
    if(!e.target.matches('input'))return;
    const row=e.target.closest('.review-row'),{t,choices}=visible[row.dataset.index];
    if(e.target.checked)picks.set(t.path,choices[0]);else picks.delete(t.path);
    sync(row);
  };
  rows.onclick=e=>{
    const b=e.target.closest('[data-choice]');
    if(!b)return;
    const row=b.closest('.review-row'),{t,choices}=visible[row.dataset.index];
    const value=choices[b.dataset.choice];
    if(picks.get(t.path)===value)picks.delete(t.path);else picks.set(t.path,value);
    sync(row);
  };
  group.onchange=draw;
  select.onclick=()=>{
    for(const {t,choices} of visible)if(!picks.has(t.path))picks.set(t.path,choices[0]);
    sync();
  };
  clear.onclick=()=>{
    for(const {t} of visible)picks.delete(t.path);
    sync();
  };
  apply.onclick=()=>{
    const count=applyGenres(state.collection,read().entries,picks);
    if(!count){fill();toast(tr("建议已更新，请重新选择"));return;}
    const skipped=picks.size-count;
    dialog.close();
    save();
    render();
    toast((tr("已补全")+" ")+count+(" "+tr("首歌曲的风格"))+(skipped?(tr("，跳过已变化的")+" ")+tr("{0} 首",skipped):''));
  };
  $('reviewAnalyze').onclick=openAnalysis;
  update.onclick=fill;
  dialog.addEventListener('close',()=>{
    if(dialog.returnValue==='settings'){dialog.returnValue='';return;}
    snapshot=null;visible=[];picks.clear();rows.replaceChildren();
  });
  return {open,changed};
}
if(typeof module!=='undefined' && module.exports)module.exports={genreCandidates,applyGenres};
