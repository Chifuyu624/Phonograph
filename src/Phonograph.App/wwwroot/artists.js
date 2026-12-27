// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
'use strict';

const UNKNOWN_ARTIST='未知艺术家';

function albumArtists(items){
  // Keep album-artist tags for compilations. An explicit credit takes priority
  // over stale metadata, and a guest on one song needn't change the byline.
  if(!items.some(t=>t.artistCredits)){
    const by=new Set(items.map(t=>t.albumArtist || t.artist));
    return by.size===1?[...by]:[];
  }
  return items[0].artists.filter(name=>items.every(t=>t.artists.includes(name)));
}

function createArtistEditor({state,artists,tags,art,esc,collator,cmd,loadLibrary,navigate,endSelection,toast,onRename}){
  const $=id=>document.getElementById(id);
  const dialog=$('artistEditor'),search=$('artistSearch'),choices=$('artistChoices'),picks=$('artistPicks');
  const save=$('artistSave'),reset=$('artistReset'),status=$('artistStatus'),modes=$('artistModes');
  const key=name=>name.trim().normalize('NFKC').toLowerCase();
  let tracks,scope,rows,aliases,initial,selected,mode,suggestion,resetCount,unknownCount;
  let restoring=false,pending=false,completed=null;

  function open(items,options={}){
    if(!items.length || pending || dialog.open)return;
    tracks=items;
    scope=options;
    resetCount=tracks.filter(t=>t.artistCredits).length;
    unknownCount=tracks.filter(t=>t.artist===UNKNOWN_ARTIST).length;
    const first=tracks[0],rename=scope.rename;
    const mixed=tracks.some(t=>t.artists.length!==first.artists.length || t.artists.some((a,i)=>a!==first.artists[i]));
    initial=rename || mixed?[]:first.artists.filter(name=>name!==UNKNOWN_ARTIST);
    selected=new Set(initial);
    restoring=false;
    mode=rename?'rename':mixed?'append':'replace';

    aliases=new Map();
    rows=[...artists.values()].filter(g=>g.key!==UNKNOWN_ARTIST)
      .sort((a,b)=>collator.compare(a.title,b.title))
      .map(g=>({name:g.title,group:g,find:key(g.title)}));
    const byName=new Map(rows.map(r=>[r.name,r]));
    for(const rule of tags.active('artist')){
      for(const source of rule.sources){
        if(source===UNKNOWN_ARTIST)continue;
        aliases.set(key(source),rule.name);
        const row=byName.get(rule.name);
        if(row)row.find+='\n'+key(source);
      }
    }
    for(const {name} of rows)aliases.set(key(name),name);
    // Offer a hint only for a clearly separated prefix. Never assign it silently.
    suggestion=!rename && unknownCount && tracks.every(t=>t.albumKey===first.albumKey)
      ?first.album.match(/^(.{1,64}?)(?:\s*—{2,}\s*|\s+[-–—]\s+)\S/)?.[1].trim():'';
    if(suggestion===UNKNOWN_ARTIST)suggestion='';

    dialog.classList.toggle('renaming',!!rename);
    $('artistHeading').textContent=rename?tr("重命名艺术家"):tr("编辑艺术家");
    $('artistScope').textContent=$('artistScope').title=rename || scope.album || (tracks.length===1?first.title:tr("已选歌曲"));
    $('artistCount').textContent=tr("{0} 首",tracks.length);
    modes.hidden=!!rename || !mixed;
    $('artistMissing').hidden=!unknownCount;
    reset.hidden=!!rename || !resetCount;
    choices.hidden=!!rename;
    search.placeholder=rename?tr("新的艺术家名称"):tr("搜索或创建艺术家");
    search.setAttribute('aria-label',search.placeholder);
    search.value=rename || '';
    render();
    dialog.showModal();
    search.focus();
    if(rename)search.select();
  }
  const invalid=name=>!name || name===UNKNOWN_ARTIST || /[\x00-\x1f\x7f]/.test(name);
  function update(){
    $('artistAppend').setAttribute('aria-pressed',mode==='append');
    $('artistMissing').setAttribute('aria-pressed',mode==='missing');
    $('artistReplace').setAttribute('aria-pressed',mode==='replace');
    reset.textContent=restoring?tr("取消恢复"):tr("恢复原标签");
    let ready=selected.size>0;
    let message='';
    if(restoring){
      message=(tr("将清除这")+" ")+resetCount+(" "+tr("首歌的手动署名，恢复原标签。"));
      ready=true;
    }else if(scope.rename){
      const name=search.value.trim(),match=aliases.get(key(name));
      const conflict=match && (match!==scope.rename || key(name)!==key(scope.rename));
      ready=!invalid(name) && name!==scope.rename && !conflict;
      if(conflict)message=tr("已有这位艺术家，请在艺术家页使用「合并艺术家」。");
      else if(name && invalid(name))message=tr("请换个名字。");
    }else if(!modes.hidden){
      message=mode==='append'?tr("保留每首歌原有的艺术家。"):mode==='missing'?
        (tr("仅补全")+" ")+unknownCount+(" "+tr("首未知艺术家的歌曲。")):(tr("将替换这")+" ")+tracks.length+(" "+tr("首歌的全部艺术家。"));
    }else if(initial.length===selected.size && [...selected].every((n,i)=>n===initial[i])){
      ready=false;
    }
    save.textContent=restoring?tr("确认恢复"):tr("保存");
    save.disabled=pending || !ready;
    status.textContent=message;
  }
  function option(name,label=''){
    return '<button class="tag-option artist-new" data-name="'+esc(name)+'" title="'+esc(name)+'"><i>'+icon('plus')+
      '</i><strong>'+esc(label?label+'「'+name+'」':name)+'</strong>'+
      (label?'':("<span class=\"tag-size\">"+tr("来自专辑名")+"</span>"))+'</button>';
  }
  function renderChoices(){
    if(scope.rename)return;
    const text=search.value.trim(),term=key(text);
    let html='';
    const exact=aliases.get(term) || [...selected].find(n=>key(n)===term);
    if(text && !invalid(text) && !exact)html=option(text,tr("创建"));
    else if(exact && !artists.has(exact) && !selected.has(exact))html=option(exact,tr("添加"));
    else if(!text && suggestion && !selected.size)html=option(aliases.get(key(suggestion)) || suggestion);
    for(const {name,group,find} of rows){
      if(term && !find.includes(term))continue;
      html+='<label class="tag-option" title="'+esc(name)+'">'+art(group,'round')+
        '<strong class="flex">'+esc(name)+'</strong><span class="tag-size">'+group.items.length+(" "+tr("首")+"</span>")+
        '<input type="checkbox" value="'+esc(name)+'" aria-label="'+esc(name)+'"'+(selected.has(name)?' checked':'')+'></label>';
    }
    choices.innerHTML=html || '<p>'+(text?tr("没有其他匹配的艺术家"):tr("输入名字，创建第一位艺术家"))+'</p>';
    choices.scrollTop=0;
  }
  function render(){
    picks.innerHTML=[...selected].map(name=>'<button data-name="'+esc(name)+("\" title=\""+tr("移除")+" ")+esc(name)+'"><span>'+
      esc(name)+'</span>'+icon('close')+'</button>').join('');
    renderChoices();
    update();
  }
  function choose(name,on){
    if(pending || invalid(name))return;
    const top=search.value?0:choices.scrollTop;
    restoring=false;
    if(on)selected.add(name);
    else selected.delete(name);
    search.value='';
    render();
    choices.scrollTop=top;
    if(on)picks.scrollTop=picks.scrollHeight;
    search.focus({preventScroll:true});
  }
  choices.onchange=e=>choose(e.target.value,e.target.checked);
  choices.onclick=e=>{
    const row=e.target.closest('button[data-name]');
    if(row)choose(row.dataset.name,true);
  };
  picks.onclick=e=>{
    const chip=e.target.closest('button');
    if(chip)choose(chip.dataset.name,false);
  };
  $('artistAppend').onclick=()=>{restoring=false;mode='append';update();};
  $('artistMissing').onclick=()=>{restoring=false;mode='missing';update();};
  $('artistReplace').onclick=()=>{restoring=false;mode='replace';update();};
  reset.onclick=()=>{restoring=!restoring;update();};
  search.oninput=()=>{restoring=false;renderChoices();update();};
  search.onkeydown=e=>{
    if(e.key!=='Enter' || e.isComposing || e.keyCode===229)return;
    e.preventDefault();
    const name=search.value.trim();
    if(scope.rename || !name){save.click();return;}
    choose(aliases.get(key(name)) || [...selected].find(n=>key(n)===key(name)) || name,true);
  };
  dialog.oncancel=e=>{if(pending)e.preventDefault();};
  dialog.onclose=()=>{
    if(dialog.open)return;
    tracks=rows=aliases=null;
    choices.replaceChildren();
  };
  save.onclick=()=>{
    if(pending || save.disabled)return;
    pending=true;
    dialog.inert=true;
    const names=scope.rename?[search.value.trim()]:[...selected];
    cmd('saveTrackArtists',{mode:restoring?'reset':mode,names:restoring?[]:names,
      from:scope.rename,paths:tracks.map(t=>t.path)});
  };
  function saved(data){
    if(!pending)return;
    if(data.error){
      dialog.inert=pending=false;
      status.textContent=(tr("保存失败 ·")+" ")+data.error;
      return;
    }
    completed={name:scope.rename?search.value.trim():[...selected][0],changed:data.changed};
    if(scope.rename && data.changed)onRename(scope.rename,completed.name);
    loadLibrary(0,true);
  }
  function afterIndex(){
    if(!completed)return false;
    const {name,changed}=completed;
    completed=null;
    dialog.inert=pending=false;
    dialog.close();
    if(scope.selection)endSelection();
    const go=state.view==='artist' && !artists.has(state.key);
    if(go){
      if(!restoring && artists.has(name))navigate('artist',name,true);
      else navigate('artists','',true);
    }
    toast(changed?(restoring?(tr("已恢复")+" "):(tr("已更新")+" "))+changed+(" "+tr("首歌的艺术家")):tr("艺术家未变更"));
    return go;
  }
  return {open,saved,afterIndex};
}
