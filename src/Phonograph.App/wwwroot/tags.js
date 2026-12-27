// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
'use strict';
function createTagEditor({state,artists,albums,cmd,toast,art,esc,collator,navigate,loadLibrary}) {
  const $=id=>document.getElementById(id);
  const dlg=$('tagEditor'),choices=$('tagChoices'),selected=$('tagSelection'),name=$('tagName');
  const search=$('tagSearch'),hint=$('tagHint'),apply=$('tagApply');
  let kind,records,rows=[],picked=new Set(),customName=false,pending=null,target=null;
  const label=()=>kind==='artist'?tr("艺术家"):tr("专辑");
  const groups=()=>kind==='artist'?artists:albums;
  // Unknown is a placeholder, never an alias for all untagged tracks.
  const canMerge=(type,key)=>type==='album'?albums.size>1:
    key!==UNKNOWN_ARTIST && artists.size-Number(artists.has(UNKNOWN_ARTIST))>1;
  const normalize=s=>(s || '').normalize('NFKC').toLowerCase().trim();

  function active(type){
    const rules=state.tagMerges.filter(r=>r.type===type);
    const replaced=new Set(rules.flatMap(r=>r.parents));
    return rules.filter(r=>!replaced.has(r.id));
  }
  function current(type,key){
    return active(type).find(r=>(type==='artist'?r.name:r.id)===key);
  }
  function describe(g) {
    const t=g.items[0];
    const folders=kind==='album'?[...new Set(g.items.map(t=>t.albumSource.slice(0,t.albumSource.indexOf('|'))))]:[];
    const location=folders.map(folder=>folder.split(/[\\/]/).slice(-2).join(' / ')).join('、');
    const from=kind==='artist'?t.album:[g.sub,location].filter(Boolean).join(' · ');
    return {title:g.title,cover:g.cover,detail:from,tooltip:folders.join('\n') || from,
      label:location?g.title+'（'+location+'）':g.title,
      find:normalize([g.title,from,...folders,...g.items.flatMap(t=>[t.title,t.originalArtist,t.originalAlbum])].join('\n')),
      group:g};
  }
  function start(type,history,key) {
    if(pending || dlg.open)return;
    kind=type;records=history;
    picked=new Set();customName=false;name.value='';search.value='';
    const existing=active(kind);
    if(records){
      rows=existing.reverse().map(rule=>{
        const group=groups().get(kind==='artist'?rule.name:rule.id);
        return {title:rule.name,detail:rule.labels.join(' + '),tooltip:rule.labels.join(' + '),
          find:normalize([rule.name,...rule.labels].join('\n')),cover:group?.cover,rule,group};
      });
    }else{
      rows=[...groups().values()].filter(g=>kind!=='artist' || g.key!==UNKNOWN_ARTIST)
        .sort((a,b)=>collator.compare(a.title,b.title)).map(describe);
    }
    const first=rows.findIndex(r=>r.group?.key===key && key!==undefined);
    if(first>=0){rows.unshift(...rows.splice(first,1));picked.add(0);}
    $('tagTitle').textContent=records?(kind==='artist'?tr("艺术家合并记录"):tr("专辑合并记录")):
      (kind==='artist'?tr("合并艺术家"):tr("合并专辑"));
    search.placeholder=records?tr("搜索名称或原标签"):kind==='artist'?tr("搜索艺术家、别名或歌曲"):tr("搜索专辑、艺术家、歌曲或文件夹");
    $('tagNameField').hidden=records;
    apply.textContent=records?tr("撤销合并"):tr("合并");
    dlg.classList.toggle('undo-merge',history);
    renderRows();update();
    dlg.showModal();
    search.focus();
  }
  function renderRows(){
    const term=normalize(search.value);
    choices.innerHTML=rows.map((r,i)=>{
      if(term && !r.find.includes(term))return '';
      const count=r.group?.items.length || 0;
      return '<label class="tag-option" title="'+esc(r.tooltip)+'">'+art(r,kind==='artist'?'round':'')+
        '<span class="flex"><strong>'+esc(r.title)+'</strong><span class="muted">'+esc(r.detail)+'</span></span>'+
        '<span class="tag-size">'+count+(" "+tr("首")+"</span><input name=\"mergeRow\" type=\"")+(records?'radio':'checkbox')+
        '" value="'+i+'" '+(picked.has(i)?'checked':'')+' aria-label="'+esc(r.title)+'"></label>';
    }).join('') || ("<p>"+tr("没有匹配的条目")+"</p>");
    choices.scrollTop=0;
  }
  function check(){
    const value=name.value.trim();
    const ready=records?picked.size===1:picked.size>=2 && !!value;
    const conflict=!records && kind==='artist' && rows.some((r,i)=>!picked.has(i) && r.title===value);
    const reserved=!records && kind==='artist' && value===UNKNOWN_ARTIST;
    apply.disabled=!!pending || !ready || conflict || reserved;
    hint.textContent=reserved?tr("请换个名字。"):conflict?tr("已有同名艺术家，请一并选中或换个名字。"):
      records?(picked.size?tr("只撤销这次合并，保留之前的分组。"):tr("选择要撤销的合并记录。")):
      picked.size<2?tr("至少选两项，只更改资料库显示。"):
      (tr("已选")+" ")+picked.size+(" "+tr("项 · 共")+" ")+tr("{0} 首",new Set([...picked].flatMap(i=>rows[i].group.items)).size);
  }
  function update(){
    if(!records && !customName)name.value=rows[picked.values().next().value]?.title || '';
    selected.hidden=!picked.size;
    if(records){
      selected.textContent=picked.size?rows[picked.values().next().value].detail:'';
    }else{
      selected.innerHTML=[...picked].map(i=>'<button type="button" data-index="'+i+("\" title=\""+tr("取消选择")+" ")+esc(rows[i].label)+'"><span>'+
        esc(rows[i].title)+'</span>'+icon('close')+'</button>').join('');
    }
    check();
  }
  search.oninput=renderRows;
  name.oninput=()=>{customName=true;check();};
  choices.onchange=e=>{
    const i=Number(e.target.value);
    if(records)picked.clear();
    if(e.target.checked)picked.add(i);else picked.delete(i);
    update();
  };
  selected.onclick=e=>{
    const b=e.target.closest('button');
    if(!b)return;
    const i=Number(b.dataset.index);
    picked.delete(i);
    const input=choices.querySelector('input[value="'+i+'"]');
    if(input)input.checked=false;
    update();
  };
  apply.onclick=()=>{
    if(apply.disabled || pending)return;
    const items=[...picked].map(i=>rows[i]);
    const rules=state.tagMerges;
    let next;
    if(records){
      next=rules.filter(r=>r.id!==items[0].rule.id);
      pending={view:kind+'s',key:'',message:tr("已撤销“")+items[0].title+tr("”的合并")};
    }else{
      const parents=[],sources=new Set();
      for(const {group} of items){
        const previous=current(kind,group.key);
        if(previous){
          parents.push(previous.id);
          for(const key of previous.sources)sources.add(key);
        }
        for(const t of group.items){
          if(kind==='album')sources.add(t.albumSource);
          else if(!t.artistCredits)sources.add(t.originalArtist);
          else for(const credit of t.artistCredits){
            if(credit.name===group.key)sources.add(credit.source);
          }
        }
      }
      const rule={type:kind,id:crypto.randomUUID(),name:name.value.trim(),sources:[...sources],parents,
        labels:items.map(r=>r.label)};
      next=[...rules,rule];
      pending={view:kind,key:kind==='artist'?rule.name:rule.id,message:tr("已合并为“")+rule.name+'”'};
    }
    apply.disabled=true;
    cmd('saveTagMerges',{rules:next});
  };
  function saved(data){
    if(!pending)return;
    const result=pending;pending=null;
    if(data.error){check();hint.textContent=(tr("保存失败 ·")+" ")+data.error;return;}
    state.tagMerges=data.rules;
    dlg.close();
    target=result;
    loadLibrary();
  }
  function afterIndex(){
    if(!target)return false;
    const {view,key,message}=target;
    target=null;
    const replace=state.view==='artist'||state.view==='album'||state.view===view;
    navigate(view,key,replace);
    toast(message);
    return true;
  }
  return {active,current,canMerge,open:(type,key)=>start(type,false,key),history:(type,key)=>start(type,true,key),saved,afterIndex};
}
