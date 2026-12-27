// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
'use strict';

// The native host owns HTTP. Only explicit choices go in collection.json.
// Automatic matches are bounded to this session and never replace local artwork or lyric files.
function createOnlineMatches({state,byPath,cmd,save,stage,toast,refreshArt}) {
  const $=id=>document.getElementById(id), editor=stage.lyricEditor;
  const dialog=$('onlineMatch'),list=$('matchList'),preview=$('matchPreview'),apply=$('matchApply');
  const pending=new Map(),pictures=new Map(),verses=new Map(),misses=new Map();
  const options=()=>state.collection.online;
  const pinFor=path=>options()?.pins?.[path];
  const coverFor=path=>options()?.covers?.[path];
  const hasCover=path=>pictures.has(path) || (!!coverFor(path) && coverFor(path).key===state.collection.trackArtwork?.[path]);
  let serial=0,song=null,kind,byAlbum,fromStage,selected,bitmap,painting=0,saving=null;
  let current=null,coverTimer,lyricTimer,localLyrics,checkedArt=false,checkedLyrics=false;
  const time=s=>Math.floor(s/60)+':'+String(Math.floor(s%60)).padStart(2,'0');
  function cancel(slot){
    if(pending.delete(slot))cmd('online',{slot,job:'cancel'});
  }
  function request(slot,job,path,fields,done){
    cancel(slot);
    const request=++serial;
    pending.set(slot,{path,request,done});
    cmd('online',{slot,job,path,request,...fields});
  }
  function receive(data){
    const item=pending.get(data.slot);
    if(!item || item.request!==data.request || item.path!==data.path)return;
    pending.delete(data.slot);
    item.done(data);
  }
  function remember(map,key,value,limit){
    map.delete(key);
    map.set(key,value);
    if(map.size>limit)map.delete(map.keys().next().value);
  }
  function pin(path,id,offset){
    const o=options();
    if(verses.get(path)?.id===id)remember(verses,'id:'+id,verses.get(path),32);
    (o.pins??={})[path]={id,offset};
    if(o.skipLyrics)delete o.skipLyrics[path];
    save();
  }
  function leave(){
    clearTimeout(lyricTimer);
    cancel('lyrics');
    localLyrics=null;
    checkedLyrics=false;
  }
  function local(data){
    leave();
    const path=data.path,o=options();
    if(!o || data.exported)return;
    if(data.saved && (pinFor(path) || o.skipLyrics?.[path])){
      delete o.pins?.[path];
      delete o.skipLyrics?.[path];
      save();
    }
    const pin=pinFor(path);
    if(pin && !data.saved){
      const cached=verses.get('id:'+pin.id);
      if(cached)editor.offer(path,cached,pin.offset);
      else request('lyrics','pin',path,{},data=>{
        const item=data.items?.[0];
        if(pinFor(path)?.id!==pin.id)return;
        if(item?.id===pin.id){
          remember(verses,'id:'+item.id,item,32);
          editor.offer(path,item,pin.offset);
        }else toast(data.error || tr("已选歌词暂时不可用，可重新匹配"));
      });
      return;
    }
    if(data.error || data.instrumental || data.text?.trim())return;
    localLyrics=path;
    tick();
  }
  function reset(path,what){
    const o=options();
    if(what==='lyrics'){
      if(!editor.canChange(path))return toast(tr("请先保存或放弃歌词修改"));
      delete o.pins?.[path];
      (o.skipLyrics??={})[path]=true;
      verses.delete(path);
      save();
      editor.reload(path);
    }else{
      const prior=coverFor(path),map=state.collection.trackArtwork;
      if(prior && prior.key===map?.[path]){
        if(prior.previous)map[path]=prior.previous;
        else delete map[path];
      }
      delete o.covers?.[path];
      (o.skipCover??={})[path]=true;
      if(path===current)stopArtwork();
      dropPicture(path);
      save();
      refreshArt(path,true);
    }
    if(dialog.open)dialog.close();
    toast(tr("已恢复本地")+(what==='lyrics'?tr("歌词"):tr("封面")));
  }
  function dropPicture(path){
    const url=pictures.get(path)?.url;
    if(url)URL.revokeObjectURL(url);
    pictures.delete(path);
  }
  function stopArtwork(){
    clearTimeout(coverTimer);
    cancel('cover');
    checkedArt=false;
  }
  function init(){
    const o=state.collection.online??={};
    const allow=$('lyricExport');
    allow.checked=o.lyricExport===true;
    allow.onchange=()=>{
      o.lyricExport=allow.checked;
      save();
      editor.refreshExport();
    };
    for(const key of ['autoLyrics','autoCover']){
      const control=$(key);
      control.checked=o[key]===true;
      control.onchange=()=>{
        o[key]=control.checked;
        save();
        if(key==='autoLyrics'){
          if(!pinFor(state.currentPath))editor.reload(state.currentPath);
        }else{
          stopArtwork();
          if(!o.autoCover && pictures.size){
            for(const path of pictures.keys())dropPicture(path);
            refreshArt(null,true);
          }
        }
        tick();
      };
    }
  }
  function playable(path){
    return path===state.currentPath && state.playerState==='Playing' && byPath.has(path);
  }
  const recentlyMissed=key=>(misses.get(key) || 0)>Date.now();
  const miss=key=>remember(misses,key,Date.now()+180000,80);
  function needsOnlineArt(path) {
    const t=byPath.get(path);
    // Local metadata upgrades are scheduled only for a configured library.
    return !!t && !t.cover && !(t.metadataPending && state.roots?.length);
  }
  function tick(){
    const path=state.currentPath,o=options();
    if(path!==current){
      current=path;
      stopArtwork();
      if(localLyrics && localLyrics!==path)leave();
      if(dialog.open && fromStage && path!==song?.path)dialog.close();
    }
    if(!o || !playable(path))return;
    if(!checkedLyrics && localLyrics===path && !$('lyricView').hidden && state.duration>0 && o.autoLyrics && !o.skipLyrics?.[path]){
      checkedLyrics=true;
      if(verses.has(path))editor.offer(path,verses.get(path));
      else if(!recentlyMissed('l:'+path))lyricTimer=setTimeout(()=>{
        if(!playable(path) || $('lyricView').hidden){checkedLyrics=false;return;}
        if(!o.autoLyrics || localLyrics!==path || pinFor(path) || !editor.canChange(path))return;
        request('lyrics','lyrics',path,{},data=>{
          if(path!==state.currentPath || !o.autoLyrics || path!==localLyrics || pinFor(path))return;
          const item=data.items?.[0];
          if(!item?.exact)return miss('l:'+path);
          remember(verses,path,item,32);
          editor.offer(path,item);
        });
      },850);
    }
    if(!checkedArt && o.autoCover && !o.skipCover?.[path] && needsOnlineArt(path)){
      checkedArt=true;
      if(recentlyMissed('c:'+path))return;
      coverTimer=setTimeout(()=>{
        if(!playable(path)){checkedArt=false;return;}
        if(!o.autoCover || !needsOnlineArt(path)){checkedArt=false;return;}
        request('cover','cover',path,{},async data=>{
          if(!data.items?.[0]?.exact || !data.picture)return miss('c:'+path);
          try{
            const img=await picture(data.picture);
            const blob=await new Promise(resolve=>canvas(img).toBlob(resolve,'image/jpeg',.92));
            if(!blob || !o.autoCover || path!==state.currentPath || o.skipCover?.[path] || !needsOnlineArt(path))return;
            if(pictures.size>=32)dropPicture(pictures.keys().next().value);
            pictures.set(path,{url:URL.createObjectURL(blob),item:data.items[0]});
            refreshArt(path,false);
          }catch{miss('c:'+path);}
        });
      },3000);
    }
  }
  editor.connect({local,leave,pin,reset});

  async function picture(src){
    if(!/^data:image\/(?:jpeg|png);base64,/.test(src))throw Error();
    const img=new Image();
    img.alt=tr("封面预览");
    img.src=src;
    await img.decode();
    if(!img.naturalWidth || !img.naturalHeight || Math.max(img.naturalWidth,img.naturalHeight)>2400)throw Error();
    return img;
  }
  function canvas(img){
    const c=document.createElement('canvas'),scale=Math.min(1,640/Math.max(img.naturalWidth,img.naturalHeight));
    c.width=Math.max(1,Math.round(img.naturalWidth*scale));
    c.height=Math.max(1,Math.round(img.naturalHeight*scale));
    const ctx=c.getContext('2d',{alpha:false});
    ctx.drawImage(img,0,0,c.width,c.height);
    return c;
  }
  function node(tag,text){
    const el=document.createElement(tag);
    el.textContent=text;
    return el;
  }
  function status(text){$('matchStatus').textContent=text;}
  function message(title,detail=''){
    const m=$('matchMessage');
    m.innerHTML=icon(kind==='lyrics'?'lyrics':'photo');
    m.append(node('b',title));
    if(detail)m.append(node('span',detail));
    m.hidden=false;$('matchResults').hidden=true;
  }
  function clear(){
    cancel('lookup');
    painting++;
    list.replaceChildren();preview.replaceChildren();
    selected=bitmap=null;
    $('matchFind').disabled=false;
    apply.disabled=true;
  }
  function initial(reuse=false){
    clear();
    const words=kind==='lyrics', path=song.path;
    const chosen=words?pinFor(path):coverFor(path),automatic=words?options().autoLyrics && verses.has(path):pictures.has(path);
    const skipped=words?options().skipLyrics?.[path]:options().skipCover?.[path];
    const reset=$('matchReset');
    reset.hidden=!chosen && !automatic && !skipped;
    reset.textContent=skipped?tr("允许自动匹配"):tr("恢复本地");
    status(chosen?(words?tr("已选用 LRCLIB 歌词"):tr("已保存在线封面")):automatic?tr("已自动匹配，本次运行有效"):skipped?tr("这首歌已停用自动匹配"):'');
    message(words?tr("查找歌词"):byAlbum?tr("查找专辑封面"):tr("从歌曲查找封面"),
      words?tr("核对上方信息后查找，可预览不同版本"):tr("选中一个版本，预览后再保存"));
    if(reuse===true && !skipped){
      const cached=words?verses.get(chosen?'id:'+chosen.id:path):pictures.get(path)?.item;
      if(cached && (chosen || automatic))results([cached]);
    }
  }
  function tab(value,reuse=true){
    kind=value;
    const words=value==='lyrics';
    $('matchLyrics').setAttribute('aria-pressed',String(words));
    $('matchCover').setAttribute('aria-pressed',String(!words));
    $('matchField').textContent=words || !byAlbum?tr("歌名"):tr("专辑名");
    $('matchAlbumField').hidden=!words;
    $('matchName').value=words || !byAlbum?song.title:albumOf(song);
    const artist=song.artistCredits?song.artist:
      (!words && byAlbum && (song.originalAlbumArtist || song.albumArtist)) || song.originalArtist || song.artist;
    $('matchArtist').value=artist==='未知艺术家'?'':artist || '';
    $('matchAlbum').value=albumOf(song);
    $('matchSource').textContent=words?tr("查找时将以上信息发送给 LRCLIB"):tr("由 MusicBrainz 查询以上信息，封面来自 Cover Art Archive");
    $('matchMethod').hidden=words;
    $('matchMethod').textContent=byAlbum?tr("改用歌名查找"):tr("改用专辑查找");
    apply.textContent=words?tr("使用歌词"):tr("保存封面");
    initial(reuse);
  }
  const albumOf=t=>(t.originalAlbum || t.album)==='未知专辑'?'':t.originalAlbum || t.album || '';
  function open(t,immersive=false){
    if(!t || dialog.open || saving)return;
    song=t;fromStage=immersive;
    byAlbum=!!albumOf(song);
    $('matchSong').textContent=$('matchSong').title=song.title+' · '+song.artist;
    tab('lyrics');
    dialog.showModal();
    $('matchFind').focus({preventScroll:true});
  }
  function search(e){
    e.preventDefault();
    if(!song || saving || $('matchFind').disabled)return;
    const name=$('matchName').value.trim(), artist=$('matchArtist').value.trim();
    const album=kind==='lyrics'?$('matchAlbum').value.trim():byAlbum?name:'';
    if(!name)return $('matchName').focus();
    clear();status('');
    $('matchFind').disabled=true;
    message(tr("正在查找…"));
    request('lookup',kind,song.path,{title:kind==='cover' && byAlbum?'':name,artist,album},data=>{
      if(!dialog.open)return;
      $('matchFind').disabled=false;
      if(data.error)return message(data.error,tr("可以修改条件或稍后再试"));
      if(!data.items?.length)return message(tr("没有找到匹配的版本"),kind==='lyrics' && album?tr("清空专辑名再试试"):kind==='cover' && byAlbum?tr("可以改用歌名查找"):tr("试试简化歌名或艺术家"));
      results(data.items);
    });
  }
  function results(items){
    $('matchMessage').hidden=true;$('matchResults').hidden=false;
    for(const item of items){
      const b=document.createElement('button'), words=kind==='lyrics';
      const name=words?item.title:item.album;
      const sub=[item.artist,words?item.album:item.title].filter(Boolean).join(' · ');
      const info=[words?(item.timed?'':tr("纯文本")):item.year,item.seconds?time(item.seconds):'',
        item.exact?(words?tr("版本吻合"):tr("专辑吻合")):''];
      const detail=node('small',info.filter(Boolean).join(' · '));
      if(words && item.timed){
        const sync=node('em',tr("同步"));
        sync.className='sync-tag';
        detail.prepend(sync);
      }
      b.append(node('b',name),node('span',sub),detail);
      b.title=[name,sub].join('\n');
      b.onclick=()=>select(item,b);
      list.append(b);
    }
    list.scrollTop=0;
    list.firstChild.click();
  }
  function select(item,b){
    if(saving)return;
    cancel('lookup');
    const token=++painting;
    selected=item;bitmap=null;apply.disabled=true;
    for(const el of list.children)el.setAttribute('aria-pressed',String(el===b));
    preview.replaceChildren();preview.scrollTop=0;
    preview.classList.toggle('centered',kind==='cover');
    if(kind==='lyrics'){
      const parsed=parseLyrics(item.text);
      if(!parsed.plain){status(tr("这份歌词没有可显示的内容"));return;}
      if(parsed.timed.length){
        const lines=document.createDocumentFragment();
        for(const line of parsed.timed){
          const el=document.createElement('div');
          el.className='line';el.append(node('time',time(line.time)),node('span',line.words.join('\n')));
          lines.append(el);
        }
        preview.append(lines);
      }else preview.textContent=parsed.plain;
      const diff=state.currentPath===song.path && state.duration && item.seconds?Math.abs(state.duration-item.seconds):0;
      status(diff>2?(tr("与本地时长相差")+" ")+Math.ceil(diff)+(" "+tr("秒，请核对版本")):
        options().lyricExport && state.currentPath===song.path?tr("选用后可在沉浸播放的歌词设置中导出"):tr("记住所选版本，默认联网读取"));
      apply.disabled=false;
      return;
    }
    status(tr("保存到本机，仅用于这首歌"));
    preview.textContent=tr("正在读取封面…");
    const cached=pictures.get(song.path);
    if(cached?.item.id===item.id){
      const img=new Image();
      img.alt=tr("已自动匹配的封面");
      img.onload=()=>{
        if(token!==painting || !dialog.open)return;
        bitmap=img;preview.replaceChildren(img);apply.disabled=false;
      };
      img.onerror=()=>{if(token===painting)preview.textContent=tr("封面已失效，请重新查找");};
      img.src=cached.url;
      return;
    }
    request('lookup','image',song.path,{id:item.id},async data=>{
      if(data.error){preview.textContent=data.error;return;}
      try{
        const img=await picture(data.picture);
        if(token!==painting || !dialog.open)return;
        bitmap=img;preview.replaceChildren(img);
        apply.disabled=false;
      }catch{if(token===painting)preview.textContent=tr("封面无法显示，请选择其他版本");}
    });
  }
  function saved(data){
    if(!saving || data.id!==saving.id)return false;
    const record=saving;
    saving=null;
    if(!dialog.open || song?.path!==record.path)return true;
    dialog.inert=false;
    if(data.error || !data.key){status(tr("封面保存失败，请重试"));apply.disabled=false;return true;}
    const path=song.path, map=state.collection.trackArtwork??={}, old=coverFor(path);
    const previous=old && old.key===map[path]?old.previous:map[path];
    (options().covers??={})[path]={key:data.key,group:record.group,previous};
    delete options().skipCover?.[path];
    dropPicture(path);
    map[path]=data.key;
    save();refreshArt(path,true);
    dialog.close();toast(tr("已保存歌曲封面"));
    return true;
  }
  apply.onclick=()=>{
    if(!song || !selected || saving)return;
    const path=song.path;
    if(kind==='lyrics'){
      if(!editor.canChange(path))return status(tr("请先保存或放弃当前的歌词修改"));
      remember(verses,'id:'+selected.id,selected,32);
      const previous=pinFor(path);
      pin(path,selected.id,previous?.id===selected.id?previous.offset:0);
      editor.reload(path);
      dialog.close();
      toast(tr("已选用这版歌词"));
    }else if(bitmap){
      const jpeg=canvas(bitmap).toDataURL('image/jpeg',.92).split(',')[1];
      saving={id:crypto.randomUUID(),path,group:selected.id};
      apply.disabled=true;dialog.inert=true;
      cmd('saveCover',{id:saving.id,jpeg});
    }
  };
  $('matchReset').onclick=()=>{
    const path=song.path,skip=kind==='lyrics'?options().skipLyrics:options().skipCover;
    if(skip?.[path]){
      delete skip[path];save();
      if(kind==='lyrics')editor.reload(path);
      else {stopArtwork();tick();}
      dialog.close();
      return;
    }
    if(kind==='lyrics' && !editor.canChange(path))return status(tr("请先保存或放弃当前的歌词修改"));
    reset(path,kind);
  };
  $('matchLyrics').onclick=()=>{if(kind!=='lyrics')tab('lyrics');};
  $('matchCover').onclick=()=>{if(kind!=='cover')tab('cover');};
  $('matchMethod').onclick=()=>{byAlbum=!byAlbum;tab('cover',false);};
  $('matchForm').onsubmit=search;
  $('matchForm').oninput=initial;
  dialog.oncancel=e=>{if(saving)e.preventDefault();};
  dialog.onclose=()=>{if(!dialog.open){dialog.inert=false;clear();song=null;}};
  $('lyricOnline').onclick=()=>{editor.dismiss();open(byPath.get(state.currentPath),true);};
  return {init,tick,open,receive,saved,hasCover,artwork:path=>pictures.get(path)?.url};
}
