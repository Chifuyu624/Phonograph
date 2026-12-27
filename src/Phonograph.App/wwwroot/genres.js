// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
'use strict';

function createGenres({state,save,toast,render,esc,collator,header,button,grid,controls,empty,rows,selectionBar,endSelection,art,openAnalysis}) {
  const $=id=>document.getElementById(id);
  const dlg=$('genreEditor'),form=$('genreForm'),input=$('genreInput'),hint=$('genreHint');
  // Each open list keeps its own chips. A genre filter never narrows the Songs view.
  const selections=new Map();
  const scope=()=>state.view==='tracks'?'tracks':state.view==='genre'?state.key:null;
  const uses=value=>selections.get(scope())?.has(value) || false;
  // Keep the original persisted keys even if a user also has a literal 搖滾 or 록 tag.
  const aliases=new Map([['rock','摇滚'],['ロック','摇滚'],['jpop','J-Pop'],['j-pop','J-Pop']]);
  const display=name=>name==='摇滚'?tr("摇滚"):name;
  const editable=name=>name==='摇滚' && !['摇滚','ロック'].includes(display(name))?'Rock':display(name);
  const collection=()=>state.collection;
  const normalize=s=>s.normalize('NFKC').trim().toLowerCase();
  const key=s=>'g:'+normalize(s);
  function unique(labels){
    const result=new Map();
    for(const raw of labels){
      const label=raw.trim();
      if(!label)continue;
      const value=aliases.get(normalize(label)) || label;
      if(!result.has(key(value)))result.set(key(value),value);
    }
    return [...result.values()];
  }
  const split=value=>unique(value.split(/[,，;；、\n]+/));
  function labels(t){
    const saved=collection().genreEdits?.[t.path];
    return Array.isArray(saved)?unique(saved):split(t.genre || '');
  }
  function groups(){
    const result=new Map();
    for(const t of state.tracks){
      const names=labels(t);
      if(!names.length)names.push('');
      for(const name of names){
        const id=name?key(name):'none';
        if(!result.has(id))result.set(id,{key:id,title:display(name) || tr("未分类"),raw:name,items:[],paths:[]});
        const group=result.get(id);
        group.items.push(t);group.paths.push(t.path);
      }
    }
    const rock=result.get('g:摇滚');
    if(rock && rock.title!==rock.raw && result.has(key(rock.title)))rock.title='Rock';
    return result;
  }
  const ordering=(a,b)=>a.key==='none'?1:b.key==='none'?-1:b.items.length-a.items.length || collator.compare(a.title,b.title);
  const init=()=>{
    $('enableGenres').checked=!!collection().showGenres;
    $('genreNav').hidden=!collection().showGenres;
  };
  $('enableGenres').onchange=()=>{
    collection().showGenres=$('enableGenres').checked;
    init();save();render();
  };
  const rules=[['liked',tr("仅收藏")],['rated',tr("四星及以上")]];
  function page(view,id) {
    if(view==='tracks')return songs(tr("歌曲"),state.tracks);
    const all=groups();
    if(view==='genres'){
      const undo=collection().genreUndo?.length?button('genreUndo',tr("撤销上次编辑"),'','text'):'';
      const review=all.has('none')?button('reviewGenres',tr("补全风格"),'spark','btn smart-launch'):'';
      const head=header(tr("风格"),undo+review);
      const list=[...all.values()].sort(ordering);
      return {context:{},html:head+(list.length?grid(list,'genre'):empty(tr("资料库为空")))};
    }
    const group=all.get(id);
    return group?songs(group.title,group.items):null;
  }
  function songs(name,tracks) {
    if(!tracks.length)return {context:{name,items:[]},html:header(name)+empty(tr("资料库为空"))};
    const liked=uses('liked')?new Set(collection().favorites):null;
    const rated=uses('rated');
    const items=liked||rated?tracks.filter(t=>
      (!liked || liked.has(t.path)) && (!rated || collection().ratings[t.path]>=4)):tracks;
    const chips=rules.map(([value,text])=>'<button data-action="songFilter" data-filter="'+value+
      '" aria-pressed="'+uses(value)+'">'+text+'</button>').join('')+
      (state.view==='genre' && state.key==='none'?
        button('reviewGenres',tr("补全风格"),'spark','text')+(collection().genreUndo?.length?button('genreUndo',tr("撤销上次编辑"),'','text'):''):'');
    return {context:{name,items},html:
      header(name,items.length?controls()+button('select',tr("多选"),'check'):'')+
      ("<div class=\"genre-filters\" role=\"group\" aria-label=\""+tr("筛选歌曲")+"\">")+chips+
      '<span aria-live="polite">'+items.length+(" "+tr("首")+"</span></div>")+
      (items.length?selectionBar()+rows(items):empty(tr("没有符合这些条件的歌曲"),button('songFilter',tr("清除条件"))))};
  }
  function filter(value){
    const id=scope();
    if(!id)return;
    const filters=selections.get(id)||new Set();
    if(!value)filters.clear();
    else if(!filters.delete(value))filters.add(value);
    if(filters.size)selections.set(id,filters);
    else selections.delete(id);
    render();
    $('content').scrollTop=0;
    if(value)document.querySelector('.genre-filters [data-filter="'+value+'"]')?.focus({preventScroll:true});
  }

  let targets=[],confirm=false;
  const suggestions=$('genreSuggestions');
  function edit(items){
    if(!items.length || dlg.open)return;
    targets=items;
    const single=items.length===1;
    $('genreTitle').textContent=single?tr("编辑风格"):(tr("编辑风格 ·")+" ")+tr("{0} 首",items.length);
    $('genreModes').hidden=single;
    form.elements.genreMode.value=single?'set':'add';
    input.value=single?labels(items[0]).map(editable).join('，'):'';
    $('genreOriginal').hidden=!items.some(t=>Object.hasOwn(collection().genreEdits || {},t.path));
    $('genreChoices').innerHTML=[...groups().values()].filter(g=>g.key!=='none').sort(ordering)
      .map(g=>'<button type="button" data-name="'+esc(g.raw)+'">'+esc(g.title)+'</button>').join('');
    const styles=single?unique(state.moods?.[items[0].path]?.styles || []):[];
    suggestions.hidden=!styles.length;
    suggestions.querySelector('div').innerHTML=styles.map(s=>'<button type="button" data-name="'+esc(s)+'">'+esc(display(s))+'</button>').join('');
    update();dlg.showModal();input.focus();
  }
  function update(){
    confirm=false;
    $('genreOriginal').textContent=tr("恢复原标签");
    const chosen=new Set(split(input.value).map(key));
    for(const b of dlg.querySelectorAll('#genreChoices button,#genreSuggestions button'))
      b.setAttribute('aria-pressed',String(chosen.has(key(b.dataset.name))));
    hint.textContent=targets.length===1?(tr("文件中的风格 ·")+" ")+(targets[0].genre || tr("未分类")):
      form.elements.genreMode.value==='add'?tr("保留原有风格，为所选歌曲添加新风格。"):tr("所选歌曲将只保留以上风格，音频文件保持不变。");
  }
  input.oninput=update;form.onchange=update;
  suggestions.onclick=$('genreChoices').onclick=e=>{
    const b=e.target.closest('button');
    if(!b)return;
    const value=b.dataset.name;
    const picks=split(input.value);
    input.value=(b.getAttribute('aria-pressed')==='true'?picks.filter(s=>key(s)!==key(value)):[...picks,value]).map(editable).join('，');
    update();
  };
  function commit(values){
    const data=collection();
    const map=data.genreEdits ||= {};
    const add=form.elements.genreMode.value==='add';
    const before=[];
    for(const t of targets){
      const next=values?(add?unique([...labels(t),...values]):values):null;
      const prev=map[t.path] ?? null;
      if(JSON.stringify(prev)===JSON.stringify(next))continue;
      before.push([t.path,prev]);
      if(next)map[t.path]=next;
      else delete map[t.path];
    }
    if(!before.length){dlg.close();return;}
    data.genreUndo=before;
    dlg.close();endSelection();save();render();
    toast((values?(tr("已更新")+" "):(tr("已恢复")+" "))+before.length+(" "+tr("首歌曲的风格")));
  }
  form.onsubmit=e=>{
    e.preventDefault();
    const values=split(input.value);
    if(!values.length && form.elements.genreMode.value==='add'){hint.textContent=tr("请先选择或输入风格。");return;}
    if(values.length>12 || values.some(v=>v.length>48 || (v==='未分类'||v===tr("未分类")))){
      hint.textContent=tr("最多输入 12 个风格，每个不超过 48 字。留空可设为未分类。");return;
    }
    if(!values.length && confirm!=='clear'){update();confirm='clear';hint.textContent=tr("再次点保存，将所选歌曲设为未分类。");return;}
    commit(values);
  };
  $('genreOriginal').onclick=()=>{
    if(confirm==='restore')return commit(null);
    update();confirm='restore';$('genreOriginal').textContent=tr("确认恢复");
    hint.textContent=tr("移除所选歌曲的自定义风格，重新使用文件中的标签。");
  };
  function undo(){
    const data=collection();
    if(!data.genreUndo?.length)return;
    const map=data.genreEdits ||= {};
    for(const [path,old] of data.genreUndo){
      if(old===null)delete map[path];
      else map[path]=old;
    }
    delete data.genreUndo;
    save();render();toast(tr("已撤销上次风格编辑"));
  }
  function genreKeys(t){
    const values=labels(t);
    return values.length?values.map(key):['none'];
  }
  const review=createGenreReview({state,groups,labels,unique,display,esc,art,collator,openAnalysis,toast,save,render});
  return {init,page,groups,genreKeys,labels,display,filter,edit,undo,uses,review:review.open,analysisChanged:review.changed,
    get enabled(){return !!collection().showGenres;}};
}
