// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
'use strict';

function createStage({state,byPath,cmd,art,navigate,visitArtist,queuePanel,trackMenu,toggleFavorite,hideMenu,toast}) {
  const $=id=>document.getElementById(id);
  const root=$('stage'), cover=$('stageArt'), lyrics=$('lyricView'), scroll=$('lyricScroll');
  const transport=document.querySelector('.transport'), volume=document.querySelector('.volume');
  const player=document.querySelector('.player'), right=volume.parentElement;
  const current=()=>byPath.get(state.currentPath);
  const queue=$('queue');
  let track, lines=[], active=-1, manual=false;
  const lyricEditor=createLyricEditor({cmd,toast,render:renderLyrics,retime:()=>{
    resetScroll();syncLyrics();centerLine(false);
  }});
  function setVisible(on) {
    hideMenu();
    queuePanel.close();
    for(const el of [player,$('content'),document.querySelector('.sidebar')]) el.inert=on;
    root.hidden=!on;
    document.body.classList.toggle('immersive',on);
    // Move the live controls. All native event handlers and slider state stay intact.
    if(on) {
      $('stageTransport').append(transport);
      $('stageVolume').append(volume);
      $('stageSignal').prepend($('btnOutput'));
      $('stageTools').append($('btnQueue'));
      root.querySelector('.stage-body').append(queue);
    } else {
      $('app').append(queue);
      player.insertBefore(transport,right);
      right.append($('btnOutput'),volume,$('btnQueue'));
    }
  }
  function open() {
    if(!root.hidden || !current()) return;
    setVisible(true);
    root.classList.add('with-side');
    lyrics.hidden=false;
    $('showLyrics').setAttribute('aria-pressed','true');
    updateTrack();
    tick();
    $('collapseStage').focus({preventScroll:true});
    motion.enter(root,{opacity:0,transform:'translateY(3%)'},260);
    motion.enter(cover,{transform:'translateY(24px) scale(.91)'},360);
    motion.enter($('stageDeck'),{opacity:0,transform:'translateY(18px)'},315);
    motion.enter(lyrics,{opacity:0,transform:'translateY(12px)'},290);
  }
  function close() {
    if(root.hidden) return;
    setVisible(false);
    lyricEditor.close();
    track=null;
    lines=[];
    scroll.replaceChildren();
    cover.replaceChildren();
    $('ambience').replaceChildren();
    root.classList.remove('with-side');
    lyrics.hidden=true;
    $('showLyrics').setAttribute('aria-pressed','false');
    $('nowArt').focus({preventScroll:true});
    motion.enter($('app'),{opacity:.45,transform:'scale(.99)'},180);
  }
  function updateFavorite() {
    if(!track) return;
    const on=state.collection.favorites.includes(track.path);
    $('stageLike').setAttribute('aria-pressed',String(on));
    $('stageLike').title=on?tr("取消收藏"):tr("收藏");
  }
  function updateTrack() {
    if(root.hidden) return;
    const t=current();
    if(!t) return close();
    if(track===t) return;
    const changed=!!track;
    const sameSong=track?.path===t.path;
    track=t;
    const spec=t.spec;
    const codec=t.path.split('.').pop().toUpperCase();
    $('stageFormat').textContent=!spec?codec:codec==='MP3'?codec+' · '+spec.describe:
      spec.kind==='Dsd'?'DSD'+spec.dsdMultiplier+' · '+codec:
      codec+' · '+(spec.kind==='Lossless'?spec.bitDepth+' bit · ':'')+spec.sampleRate/1000+' kHz';
    for(const [id,text] of [['stageTitle',t.title],['stageArtist',credit(t.artist)],['stageAlbum',credit(t.album)]]) {
      $(id).title=$(id).textContent=text;
    }
    updateFavorite();
    refreshArt();
    if(sameSong)return; // A metadata refresh must not discard a lyric edit.
    if(changed) {
      motion.enter(cover.firstChild,{opacity:.12,transform:'scale(.965)'},275);
      motion.enter($('stageInfo'),{opacity:.15,transform:'translateY(7px)'});
    }
    lines=[];
    active=-1;
    resetScroll();
    scroll.textContent=tr("正在查找本地歌词…");
    lyricEditor.load(t.path);
  }
  function refreshArt(){
    if(!track || root.hidden)return;
    const t=track;
    cover.innerHTML=art(t);
    const image=cover.querySelector('img');
    root.style.setProperty('--tone',cover.firstChild.style.getPropertyValue('--h'));
    const bg=$('ambience');
    if(image) {
      image.loading='eager';
      const glow=image.cloneNode();
      glow.onload=()=>{
        if(track!==t || !cover.contains(image)) return;
        const previous=bg.lastElementChild;
        if(previous?.src===glow.src) return;
        bg.replaceChildren(...(previous && motion.enabled?[previous,glow]:[glow]));
        if(previous && motion.enabled) {
          motion.enter(glow,{opacity:0},450);
          setTimeout(()=>previous.remove(),470);
        }
      };
      glow.loading='eager';
      glow.onerror=()=>{ if(track===t && cover.contains(image)) bg.replaceChildren(); };
    } else bg.replaceChildren();
  }
  function tick() {
    if(root.hidden) return;
    const playing=state.playerState==='Playing';
    root.classList.toggle('playing',playing);
    const label=playing?tr("正在播放"):state.resumable?tr("上次播放"):state.playerState==='Paused'?tr("已暂停"):tr("播放结束");
    const source=label+(state.queueName?' · '+state.queueName:'');
    if($('stageSource').textContent!==source) $('stageSource').textContent=source;
    syncLyrics();
  }
  $('collapseStage').onclick=close;
  $('stageSettings').onclick=()=>$('settings').click();
  $('stageMore').onclick=()=>trackMenu($('stageMore'),track);
  $('stageLike').onclick=()=>toggleFavorite(track,$('stageLike'));
  $('stageArtist').onclick=()=>visitArtist($('stageArtist'),track.artists);
  cover.onclick=$('stageAlbum').onclick=()=>navigate('album',track.albumKey);

  function resetScroll(){
    manual=false;
    $('followLyric').hidden=true;
    scroll.scrollTop=0;
  }
  function centerLine(smooth) {
    const line=scroll.children[active];
    if(!line || manual || lyrics.hidden) return;
    scroll.scrollTo({top:line.offsetTop+(line.offsetHeight-scroll.clientHeight)/2,
      behavior:smooth && motion.enabled && !motion.gentle?'smooth':'instant'});
  }
  function syncLyrics() {
    if(!lines.length || lyrics.hidden) return;
    let lo=0, hi=lines.length;
    while(lo<hi) {
      const mid=(lo+hi)>>1;
      if(lines[mid].time+lyricEditor.delay<=state.position) lo=mid+1; else hi=mid;
    }
    const next=lo-1;
    if(next===active) return;
    scroll.children[active]?.removeAttribute('aria-current');
    active=next;
    if(active<0) { if(!manual) scroll.scrollTop=0; return; }
    scroll.children[active].setAttribute('aria-current','true');
    centerLine(true);
  }
  function browse(){
    if(!lines.length || lyrics.hidden) return;
    manual=true;
    $('followLyric').hidden=false;
  }
  scroll.addEventListener('wheel',browse,{passive:true});
  scroll.addEventListener('touchmove',browse,{passive:true});
  scroll.addEventListener('keydown',e=>{
    if(['ArrowUp','ArrowDown','PageUp','PageDown','Home','End'].includes(e.key)) browse();
  });
  $('followLyric').onclick=()=>{
    manual=false;
    $('followLyric').hidden=true;
    if(active<0) scroll.scrollTop=0;
    else centerLine(true);
  };
  new ResizeObserver(()=>centerLine(false)).observe(scroll);

  function renderLyrics(parsed,instrumental) {
    active=-1;
    resetScroll();
    lines=parsed.timed;
    scroll.replaceChildren();
    scroll.classList.toggle('timed',!!lines.length);
    if(!lines.length) {
      const message=document.createElement('div');
      message.className=parsed.plain?'plain':'no-lyrics';
      message.textContent=parsed.plain || (instrumental?tr("纯音乐"):tr("暂无歌词"));
      if(!parsed.plain && !instrumental) {
        const hint=document.createElement('small');
        hint.textContent=tr("也可以直接拖入 LRC 或 TXT 文件");
        message.append(hint);
        const choose=document.createElement('button');
        choose.textContent=tr("选择歌词");
        choose.onclick=lyricEditor.pick;
        const actions=document.createElement('div'),online=document.createElement('button');
        online.textContent=tr("在线查找");
        online.onclick=()=>$('lyricOnline').click();
        actions.append(online,choose);
        message.append(actions);
      }
      scroll.append(message);
      return;
    }
    const fragment=document.createDocumentFragment();
    for(const line of lines) {
      const b=document.createElement('button');
      b.textContent=line.words[0];
      if(line.words.length>1) {
        const translation=document.createElement('small');
        translation.textContent=line.words.slice(1).join('\n');
        b.append(translation);
      }
      b.onclick=()=>{
        if(state.playerState==='Stopped') return;
        manual=false;
        $('followLyric').hidden=true;
        const seconds=Math.min(state.duration || Infinity,Math.max(0,line.time+lyricEditor.delay));
        cmd('seek',{seconds});
        state.position=seconds;
        syncLyrics();
        centerLine(true);
      };
      fragment.append(b);
    }
    scroll.append(fragment);
    syncLyrics();
  }
  function showSide(showLyrics) {
    if(!showLyrics)lyricEditor.dismiss();
    const before=cover.getBoundingClientRect();
    lyrics.hidden=!showLyrics;
    $('showLyrics').setAttribute('aria-pressed',String(showLyrics));
    const expanded=showLyrics || !queue.hidden;
    if(expanded!==root.classList.contains('with-side')) {
      root.classList.toggle('with-side',expanded);
      const after=cover.getBoundingClientRect();
      if(before.width && after.width) {
        const x=before.left-after.left+(before.width-after.width)/2;
        const y=before.top-after.top+(before.height-after.height)/2;
        motion.enter(cover,{transform:'translate('+x+'px,'+y+'px) scale('+before.width/after.width+')'},310);
      }
      motion.enter($('stageDeck'),{opacity:0,transform:'translateY(12px)'},260);
    }
    if(showLyrics) {
      motion.enter(lyrics,{opacity:0,transform:'translateY(10px)'},240);
      syncLyrics();
      centerLine(false);
    }
  }
  let returnToLyrics=false;
  queue.addEventListener('queuechange',()=>{
    if(root.hidden)return;
    if(!queue.hidden){
      returnToLyrics=!lyrics.hidden;
      showSide(false);
    } else if(lyrics.hidden)showSide(returnToLyrics);
  });
  $('showLyrics').onclick=()=>{
    showSide(lyrics.hidden);
    queuePanel.close();
  };
  return {open,close,updateTrack,refreshArt,updateFavorite,tick,lyricEditor,get visible(){return !root.hidden;}};
}

function parseLyrics(raw) {
  const groups=new Map(), plain=[];
  const offset=Number(raw.match(/\[offset:([+-]?\d+)\]/i)?.[1] || 0);
  const stamp=/\[(\d{1,3}):([0-5]\d)(?:[.:](\d{1,3}))?\]/g;
  for(const line of raw.split(/\r\n?|\n/)) {
    const text=line.replace(stamp,'').replace(/<\d+:\d{2}(?:\.\d+)?>/g,'').trim();
    if(!text || /^\[[a-z]+:.*\]$/i.test(text)) continue;
    plain.push(text);
    for(const [,m,s,ms] of line.matchAll(stamp)) {
      const time=Math.max(0,Number(m)*60000+Number(s)*1000+Number((ms||'').padEnd(3,'0'))-offset)/1000;
      if(!groups.has(time)) groups.set(time,new Set());
      groups.get(time).add(text);
      if(groups.size>=3000) break;
    }
    if(groups.size>=3000) break;
  }
  return {plain:plain.join('\n'),timed:[...groups].sort(([a],[b])=>a-b).map(([time,words])=>({time,words:[...words]}))};
}
