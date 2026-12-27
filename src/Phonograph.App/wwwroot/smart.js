// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
'use strict';

function createSmartLists({state,genres,save,render,navigate,playlist,toast,esc,art,button,small,selectionBar,rows,empty,endSelection,openAnalysis,onMoodEdit}) {
  const $=id=>document.getElementById(id);
  const editor=$('mixEditor'),form=$('mixForm'),saveForm=$('mixSaveForm');
  const titles={taste:tr("为你推荐"),oldest:tr("久未播放"),random:tr("随机探索")};
  const reasons={
    taste:tr("按时段、收藏和评分推荐，减少近期重复。"),
    oldest:tr("先选没播过的歌，再选最久没听的。"),
    random:tr("随机挑选，尽量错开同一位艺术家。")
  };
  const {moodNames,moodRanking,requestedMoods}=smartSelection;
  const moodLabel=rule=>requestedMoods(rule).map(key=>moodNames[key]).join(' + ');
  const make=(rule,explain=false)=>smartSelection.select({tracks:state.tracks,collection:state.collection,moods:state.moods,genreKeys:genres.genreKeys,explain},rule);
  function title(batch){
    const mood=moodLabel(batch.rule);
    if(batch.rule.order==='taste')return tr("{0}精选",mood || batch.slot);
    return (mood?mood+' · ':'')+titles[batch.rule.order];
  }
  const generate=rule=>({rule,...make(rule)});
  let preview=null,active=null,editing=null,working=null,draftName='';
  function start(name=''){
    draftName=name;
    preview=generate({...smartSelection.defaults});
    navigate('smart');
  }
  function fromRequest(rule){
    endSelection();
    preview=generate(rule);
    if(state.view!=='smart')navigate('smart');
    else {
      render();
      $('content').scrollTop=0;
      motion.enter(document.querySelector('#list .rows'),{opacity:.35,transform:'translateY(6px)'});
    }
  }
  $('newSmart').onclick=()=>{$('edit').close();start($('name').value.trim());};
  function invalidate(){
    active=null;
    if(preview)preview=generate(preview.rule);
  }
  // Only an explicit whole-artist rename moves a saved filter. Reassigning
  // individual songs or an album must leave the user's filter alone.
  function renameArtist(from,to){
    const update=rule=>{
      if(!rule?.artists?.includes(from))return false;
      rule.artists=[...new Set(rule.artists.map(a=>a===from?to:a))];
      return true;
    };
    let changed=false;
    for(const p of state.collection.playlists)if(update(p.smart))changed=true;
    update(preview?.rule);
    if(changed)save();
  }
  // Retain the visible batch for this visit. Recalculate on opening a saved list,
  // never as a side effect of a playback tick, a rating change or a re-render.
  function open(p){
    active=p?.smart?{id:p.id,...generate(p.smart)}:null;
  }
  function current(p){
    if(!p)return preview ||= generate({...smartSelection.defaults});
    if(active?.id!==p.id)open(p);
    return active;
  }
  function compactSummary(batch){
    const r=batch.rule,parts=[titles[r.order]];
    if(r.mood)parts.push(moodLabel(r));
    if(r.confirmedOnly)parts.push(tr("仅手动确认"));
    else if(r.blend)parts.push(tr("放宽听感"));
    if(r.artists?.length)parts.push(r.artists.join(' / '));
    if(r.genres.length){
      const names=genres.groups();
      parts.push(r.genres.map(id=>names.get(id)?.title || (id==='none'?tr("未分类"):id.slice(2))).join(' / '));
    }
    if(r.liked)parts.push(tr("仅收藏"));
    if(r.excludeLive)parts.push(tr("跳过现场版"));
    if(r.rating)parts.push(r.rating===5?tr("仅五星"):r.rating+(" "+tr("星及以上")));
    if(r.days)parts.push((tr("排除近")+" ")+r.days+(" "+tr("天播放")));
    if(r.perArtist)parts.push((tr("每位艺术家最多")+" ")+tr("{0} 首",r.perArtist));
    return parts.join(' · ');
  }
  function page(p){
    const batch=current(p),items=batch.items;
    const name=p?p.name:draftName || title(batch);
    const image=art({name,smart:true,paths:items.map(t=>t.path),artwork:p?.artwork},'mix-cover');
    const amount=batch.original || items.length===batch.rule.limit?tr("{0} 首",items.length):(tr("选出")+" ")+items.length+' / '+tr("{0} 首",batch.rule.limit);
    const status=batch.original?button('restoreMix',(tr("恢复已移除的")+" ")+(batch.original.length-items.length)+(" "+tr("首")),'','text'):
      '<span>'+(p?tr("重新打开时更新"):tr("临时歌单"))+'</span>';
    const desc=compactSummary(batch);
    const html='<header class="mix-header">'+small('back',tr("返回"),'back')+
      '<span class="flex">'+icon('spark')+(p?tr("智能歌单"):tr("智能选歌"))+'</span>'+
      (!p?button('askMix',tr("一句话选歌"),'spark','btn smart-launch'):'')+
      (items.length?button('select',tr("多选"),'check'):'')+
      (!p && items.length?button('saveMix',tr("保存为歌单"),'plus','btn primary'):'')+'</header>'+
      '<div class="hero mix-hero">'+(p?("<button class=\"edit-cover\" data-action=\"cover\" title=\""+tr("编辑歌单封面")+"\">")+
        image+'<span>'+icon('photo')+(tr("更换封面")+"</span></button>"):image)+
      '<div class="flex"><h1>'+esc(name)+'</h1><p title="'+esc(desc)+'">'+esc(desc)+'</p>'+
      '<div class="actions">'+(items.length?button('play',tr("播放"),'play','btn primary')+button('reroll',tr("换一批"),'refresh'):'')+
      button('editMix',p?tr("编辑规则"):tr("调整条件"),'adjust')+(p?small('groupMenu',tr("更多操作"),'more'):'')+'</div></div></div>'+
      (items.length?'<h2 class="mix-total">'+amount+status+'</h2>'+selectionBar()+rows(items):
        batch.original?empty(tr("已移除本批全部歌曲"),status):
        empty(tr("没有符合条件的歌曲"),button('editMix',tr("调整选歌条件"),'adjust','btn primary')));
    return {context:{name,items,playlistId:p?.id,moods:requestedMoods(batch.rule)},html};
  }
  function remove(t){
    if(!preview?.items.includes(t))return;
    preview.original ||= preview.items;
    preview.items=preview.items.filter(item=>item!==t);
    render();
  }
  function restore(){
    if(!preview?.original)return;
    preview.items=preview.original;
    delete preview.original;
    render();
  }
  function reroll(p){
    const prev=current(p);
    const rule={...prev.rule,seed:(prev.rule.seed || 0)+1};
    let next=generate(rule);
    // For a small pool, try to avoid handing back exactly the same order.
    for(let i=0;i<5 && next.items.length===prev.items.length &&
      next.items.every((t,j)=>prev.items[j]===t);i++){
      rule.seed++;next=generate(rule);
    }
    if(p){active={id:p.id,...next};p.smart=rule;save();}
    else preview=next;
    render();
    if(prev.items.length===next.items.length && next.items.every((t,j)=>prev.items[j]===t))
      toast(tr("当前条件下只有这一组结果"));
    else motion.enter(document.querySelector('#list .rows'),{opacity:.35,transform:'translateY(6px)'});
  }
  $('mixMoods').innerHTML=("<button type=\"button\" data-mood=\"\">"+tr("不限")+"</button>")+
    Object.entries(moodNames).map(([key,name])=>'<button type="button" data-mood="'+key+'">'+name+'</button>').join('');
  $('mixMoods').onclick=e=>{
    const b=e.target.closest('button');
    if(!b)return;
    const key=b.dataset.mood,picks=requestedMoods(working);
    if(!key)picks.length=0;
    else if(picks.includes(key))picks.splice(picks.indexOf(key),1);
    else if(picks.length<2)picks.push(key);
    [working.mood='',working.mood2='']=picks;
    working.blend=false;
    if(!picks.length)$('mixConfirmed').checked=false;
    recount();
  };
  $('mixBlend').onclick=()=>{working.blend=!working.blend;recount();};
  $('mixAnalysis').onclick=()=>openAnalysis();
  // A spoken request can supply values outside the quick presets. Keep the
  // exact value editable when reopening that rule, without changing other lists.
  const numericLabels={
    limit:n=>tr("{0} 首",n),perArtist:n=>(tr("最多")+" ")+tr("{0} 首",n),rating:n=>n+(" "+tr("星及以上")),days:n=>(tr("近")+" ")+n+(" "+tr("天"))
  };
  function fill(rule){
    working={...smartSelection.defaults,...rule,genres:[...(rule.genres || [])]};
    [working.mood='',working.mood2='']=requestedMoods(working);
    form.elements.order.value=working.order;
    for(const [key,label] of Object.entries(numericLabels)){
      const field=form.elements[key],value=working[key];
      field.querySelector('[data-custom]')?.remove();
      const choices=Array.from(field.options);
      if(!choices.some(o=>Number(o.value)===value)){
        const option=new Option(label(value),String(value));
        option.dataset.custom='';
        field.add(option,choices.find(o=>Number(o.value)>value) || null);
      }
      field.value=String(value);
    }
    $('mixLiked').checked=working.liked;
    $('mixConfirmed').checked=!!working.confirmedOnly;
    $('mixExcludeLive').checked=working.excludeLive;
    artistChips();
    const all=genres.groups();
    const choices=[...all.values()].sort((a,b)=>b.items.length-a.items.length);
    for(const id of working.genres)if(!all.has(id))choices.push({key:id,title:id==='none'?tr("未分类"):id.slice(2),items:[]});
    $('mixGenres').innerHTML=("<button type=\"button\" data-genre=\"\">"+tr("不限")+"</button>")+
      choices.map(g=>'<button type="button" data-genre="'+esc(g.key)+'" title="'+esc(g.title)+' · '+g.items.length+
        (" "+tr("首")+"\">")+esc(g.title)+(g.items.length?'':(" "+tr("· 暂无歌曲")))+'</button>').join('');
    recount();
  }
  function artistChips(){
    const list=$('mixArtists');
    list.hidden=!working.artists?.length;
    list.replaceChildren(tr("艺术家"));
    for(const artist of working.artists || []){
      const b=document.createElement('button');
      b.type='button';
      b.textContent=artist+' ×';
      b.title=(tr("移除")+" ")+artist;
      b.onclick=()=>{
        working.artists=working.artists.filter(a=>a!==artist);
        artistChips();
        recount();
      };
      list.append(b);
    }
  }
  // The request preview and the rule editor offer the same, reversible change.
  // Preview it against all other filters, including an explicit artist cap.
  function countChoices(rule,blend){
    const candidate=make(rule,true),n=candidate.items.length;
    const relaxed=!rule.confirmedOnly && !rule.blend && requestedMoods(rule).length===2 && n<rule.limit?
      make({...rule,blend:true}).items.length:0;
    blend.hidden=!rule.blend && relaxed<=n;
    blend.textContent=rule.blend?tr("恢复严格"):(tr("放宽听感，最多")+" ")+tr("{0} 首",relaxed);
    blend.title=rule.blend?tr("只保留同时符合两项的歌"):tr("再补充一项突出、另一项接近的歌，保留其他条件");
    return {...candidate,canRelax:relaxed>n};
  }
  function recount(){
    for(const k of Object.keys(numericLabels))working[k]=Number(form.elements[k].value);
    working.liked=$('mixLiked').checked;
    working.excludeLive=$('mixExcludeLive').checked;
    working.order=form.elements.order.value;
    $('mixWhy').textContent=reasons[working.order];
    const count=state.tracks.reduce((n,t)=>n+(state.moods?.[t.path]?1:0),0);
    $('mixAnalysis').textContent=count?(tr("已分析")+" ")+count+' / '+tr("{0} 首",state.tracks.length):tr("本地分析");
    const picks=requestedMoods(working);
    $('mixOptions').hidden=!picks.length;
    working.confirmedOnly=!!picks.length && $('mixConfirmed').checked;
    if(picks.length!==2 || working.confirmedOnly)working.blend=false;
    $('mixMoodHint').textContent=!picks.length?tr("最多两项"):working.confirmedOnly?(working.mood2?tr("同时符合两项"):''):
      working.blend?tr("优先同时符合，其次一项突出"):working.mood2?tr("同时符合两项"):tr("相对推荐");
    for(const b of $('mixMoods').children){
      const key=b.dataset.mood,selected=key?picks.includes(key):!picks.length;
      b.setAttribute('aria-pressed',String(selected));
      b.disabled=!!key && !selected && picks.length===2;
    }
    for(const b of $('mixGenres').children){
      b.setAttribute('aria-pressed',String(b.dataset.genre?working.genres.includes(b.dataset.genre):!working.genres.length));
    }
    const candidate=countChoices(working,$('mixBlend'));
    const n=candidate.items.length;
    $('mixCount').textContent=!n && working.mood && !count && !working.confirmedOnly?tr("先分析歌曲或标记听感"):
      !n && working.confirmedOnly && !candidate.suggestion?tr("没有符合条件的手动确认歌曲"):
      candidate.canRelax?(tr("同时符合")+" ")+tr("{0} 首",n):
      candidate.suggestion?n+(" "+tr("首 ·")+" ")+candidate.suggestion:!n?tr("没有匹配的歌曲"):n===working.limit?(tr("将选出")+" ")+tr("{0} 首",n):
      candidate.eligible>n?(tr("匹配")+" ")+candidate.eligible+(" "+tr("首，按艺术家上限可选")+" ")+tr("{0} 首",n):(tr("符合条件的只有")+" ")+tr("{0} 首",n);
    $('mixCount').title=candidate.eligible+(" "+tr("首匹配，按艺术家数量限制后可选")+" ")+tr("{0} 首",candidate.available);
    $('mixApply').disabled=!n;
  }
  $('mixGenres').onclick=e=>{
    const b=e.target.closest('button');
    if(!b)return;
    const id=b.dataset.genre;
    if(!id)working.genres=[];
    else if(working.genres.includes(id))working.genres=working.genres.filter(k=>k!==id);
    else working.genres.push(id);
    recount();
  };
  form.onchange=recount;
  $('mixReset').onclick=()=>fill(smartSelection.defaults);
  function edit(p,proposal){
    editing=p?.id || null;
    $('mixHeading').textContent=p?tr("编辑选歌规则"):proposal?tr("确认选歌条件"):tr("调整选歌条件");
    $('mixApply').textContent=p?tr("保存规则"):tr("生成歌单");
    fill(proposal || (p?p.smart:current().rule));
    editor.showModal();
  }
  form.onsubmit=e=>{
    e.preventDefault();
    if($('mixApply').disabled)return;
    const p=editing && playlist(editing);
    if(editing && !p?.smart){editor.close();return;}
    if(p){
      p.smart=working;save();
      if(state.view==='playlist' && state.key===p.id){endSelection();open(p);}
      toast(tr("已更新“")+p.name+tr("”的选歌规则"));
    }else {
      endSelection();
      preview=generate(working);
    }
    editor.close();
    if(!p && state.view!=='smart'){
      draftName='';
      navigate('smart');
      return;
    }
    render();
    if(!p || state.key===p.id)$('content').scrollTop=0;
  };
  function savePreview(){
    if(!preview?.items.length)return;
    $('mixName').value=draftName || (preview.rule.order==='taste' && !preview.rule.mood?tr("为你精选"):title(preview));
    saveForm.elements.kind.value=preview.original?'fixed':'dynamic';
    $('mixDynamicHint').textContent=preview.original?tr("只保存条件，已移除的歌曲可能再次入选。"):tr("保留选歌条件，每次打开时重新选歌。");
    $('mixSaveHint').textContent=tr("{0} 首歌曲",preview.items.length);
    $('mixSave').showModal();
    $('mixName').select();
  }
  saveForm.onsubmit=e=>{
    e.preventDefault();
    const name=$('mixName').value.trim(),lists=state.collection.playlists;
    if(!name || lists.some(p=>p.name.toLowerCase()===name.toLowerCase())){
      $('mixSaveHint').textContent=name?tr("这个名称已经存在"):tr("请输入歌单名称");
      $('mixName').focus();return;
    }
    const dynamic=saveForm.elements.kind.value==='dynamic';
    const p={name,id:crypto.randomUUID(),paths:dynamic?[]:preview.items.map(t=>t.path)};
    if(dynamic)p.smart=preview.rule;
    lists.unshift(p);
    save();$('mixSave').close();
    navigate('playlist',p.id);
    toast(dynamic?tr("已保存智能歌单"):tr("已保存普通歌单"));
  };
  const moodEditor=$('moodEditor'),moodForm=$('moodForm');
  let moodSong=null;
  const opinions={auto:tr("自动"),yes:tr("符合"),no:tr("不符合")};
  $('moodRows').innerHTML=Object.entries(moodNames).map(([key,name])=>
    '<div class="mood-row"><b>'+name+'</b><span id="rank-'+key+'"></span>'+
    '<div class="mix-modes" role="radiogroup" aria-label="'+name+'">'+
    Object.entries(opinions).map(([action,label])=>'<label><input type="radio" name="'+key+
      '" value="'+action+'"><span>'+label+'</span></label>').join('')+'</div></div>').join('');
  function updateRanks(){
    if($('moodHint').hidden)return;
    for(const key of Object.keys(moodNames)){
      const {ranks}=moodRanking(state.tracks,state.moods,key);
      const rank=ranks.get(moodSong.path),label=$('rank-'+key);
      label.textContent=rank?rank+' / '+ranks.size:tr("未分析");
      label.classList.toggle('suggested',smartSelection.support(key,state.moods?.[moodSong.path]?.[key])===2);
    }
    $('moodHint').textContent=state.moods?.[moodSong.path]?
      tr("数字是曲库内的排名，彩色表示本机分析推荐。手动标记优先，下次选歌时生效。"):tr("这首歌还没有分析结果，你可以先手动标记。");
  }
  function showRanks(open){
    $('moodHint').hidden=!open;
    $('moodInfo').setAttribute('aria-expanded',String(open));
    updateRanks();
  }
  $('moodInfo').onclick=()=>showRanks($('moodHint').hidden);
  function setOpinions(values){
    for(const key of Object.keys(moodNames)){
      const value=values?.[key];
      moodForm.elements[key].value=value===true?'yes':value===false?'no':'auto';
    }
  }
  function editMood(song){
    if(!song?.path)return;
    moodSong=song;
    $('moodSong').innerHTML=art(song)+'<div class="flex"><strong>'+esc(song.title)+'</strong><span class="muted">'+esc(credit(song.artist))+'</span></div>';
    setOpinions(state.collection.moodOverrides?.[song.path]);
    showRanks(false);
    moodEditor.showModal();
  }
  $('moodReset').onclick=()=>setOpinions();
  moodForm.onsubmit=e=>{
    e.preventDefault();
    const path=moodSong.path,values={};
    for(const key of Object.keys(moodNames)){
      const vote=moodForm.elements[key].value;
      if(vote!=='auto')values[key]=vote==='yes';
    }
    const overrides=state.collection.moodOverrides ||= {};
    if(Object.keys(values).length)overrides[path]=values;
    else delete overrides[path];
    onMoodEdit(path);
    moodEditor.close();
    save();
    toast(tr("已保存听感，下次选歌时生效"));
  };
  function analysisChanged(){
    // Only refresh counts and ranks. Keep the user's radio choices and visible playlists intact.
    if(editor.open)recount();
    if(moodEditor.open)updateRanks();
  }
  return {start,page,edit,reroll,remove,restore,savePreview,open,invalidate,renameArtist,analysisChanged,editMood,fromRequest,
    review:rule=>edit(null,rule),countChoices,
    quick:p=>make(p.smart).items,
    freeze:p=>(state.view==='playlist' && state.key===p.id?current(p):make(p.smart)).items};
}
