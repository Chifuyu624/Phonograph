// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
'use strict';
function createCoverEditor({art,cmd,playlist,refreshLists,toast,state,onTracksChanged}) {
  const $=id=>document.getElementById(id);
  const dlg=$('coverEditor'), canvas=$('crop'), ctx=canvas.getContext('2d',{alpha:false});
  const save=$('applyCover'), scale=$('cropScale'), hint=$('cropHint');
  let target, bitmap, x, y, drag, generation=0, busy=false, tracks=null, missing=null;
  const scope=$('missingScope'), onlyMissing=$('onlyMissing');
  function selected(){return !scope.hidden && onlyMissing.checked?missing:tracks;}
  function setCount(){
    const n=selected()?.length;
    save.textContent=n>1?(tr("保存到")+" ")+tr("{0} 首",n):tr("保存");
  }
  onlyMissing.onchange=setCount;
  const size=canvas.width;
  function clear() {
    generation++;
    bitmap?.close();
    bitmap=drag=null;
    canvas.hidden=scale.parentElement.hidden=true;
    $('autoArt').hidden=false;
    scale.value=100;
  }
  function show(p) {
    clear();
    scope.hidden=!tracks || !missing.length || missing.length===tracks.length;
    onlyMissing.checked=true;
    $('coverHeading').textContent=!tracks?tr("歌单封面"):tracks.length===1?tr("歌曲封面"):(tr("歌曲封面 · 已选")+" ")+tr("{0} 首",tracks.length);
    $('resetCover').textContent=tracks?tr("恢复原封面"):tr("恢复自动封面");
    setCount();
    $('autoArt').innerHTML=art(p);
    save.disabled=true;
    $('resetCover').hidden=tracks?!tracks.some(t=>state.collection.trackArtwork?.[t.path]):!p.artwork;
    hint.textContent=tracks?.length>1?tr("选择或拖入一张图片，统一设置封面"):tr("可将 JPG、PNG 或 WebP 图片拖到这里");
  }
  function draw(){
    if(!bitmap)return;
    const k=size/Math.min(bitmap.width,bitmap.height)*scale.valueAsNumber/100;
    const w=bitmap.width*k,h=bitmap.height*k;
    x=Math.min(0,Math.max(size-w,x));
    y=Math.min(0,Math.max(size-h,y));
    ctx.fillStyle='#202024';
    ctx.fillRect(0,0,size,size);
    ctx.imageSmoothingQuality='high';
    ctx.drawImage(bitmap,x,y,w,h);
    $('cropValue').value=scale.value+'%';
  }
  async function load(file){
    if(!file || busy)return;
    if(!/^image\/(jpeg|png|webp|bmp)$/.test(file.type) || file.size>24*1024*1024){
      hint.textContent=tr("请选择不超过 24 MB 的 JPG、PNG、WebP 或 BMP 图片");return;
    }
    const version=++generation;
    try {
      const img=await createImageBitmap(file);
      if(version!==generation) {img.close();return;}
      clear();
      bitmap=img;
      if(tracks && missing.length && missing.length<tracks.length)scope.hidden=false;
      setCount();
      const k=size/Math.min(img.width,img.height);
      x=(size-img.width*k)/2;y=(size-img.height*k)/2;
      canvas.hidden=scale.parentElement.hidden=save.disabled=false;
      $('autoArt').hidden=true;
      hint.textContent=tr("拖动调整位置，滚轮或滑块缩放");
      draw();canvas.focus({preventScroll:true});
    } catch {if(version===generation)hint.textContent=tr("图片无法打开，请换一张试试");}
  }
  scale.oninput=()=>{
    const ratio=scale.valueAsNumber/Number.parseInt($('cropValue').value);
    x=size/2+(x-size/2)*ratio;y=size/2+(y-size/2)*ratio;
    draw();
  };
  canvas.onwheel=e=>{
    e.preventDefault();
    scale.value=scale.valueAsNumber-Math.sign(e.deltaY)*5;
    scale.oninput();
  };
  canvas.onpointerdown=e=>{
    if(e.button!==0)return;
    canvas.setPointerCapture(e.pointerId);
    drag={x:e.clientX,y:e.clientY};
  };
  canvas.onpointermove=e=>{
    if(!drag)return;
    const k=size/canvas.clientWidth;
    x+=(e.clientX-drag.x)*k;y+=(e.clientY-drag.y)*k;
    drag={x:e.clientX,y:e.clientY};draw();
  };
  canvas.onlostpointercapture=()=>drag=null;
  canvas.onkeydown=e=>{
    const d={ArrowUp:[0,-1],ArrowLeft:[-1,0],ArrowRight:[1,0],ArrowDown:[0,1]}[e.key];
    if(!d)return;
    e.preventDefault();e.stopPropagation();
    x+=d[0]*8;y+=d[1]*8;draw();
  };
  dlg.ondragover=e=>{e.preventDefault();e.dataTransfer.dropEffect='copy';};
  dlg.ondrop=e=>{e.preventDefault();load(e.dataTransfer.files[0]);};
  $('chooseCover').onclick=()=>$('coverFile').click();
  $('coverFile').onchange=e=>{load(e.target.files[0]);e.target.value='';};
  $('resetCover').onclick=()=>{
    if(tracks){
      clear();
      const changed=tracks.filter(t=>state.collection.trackArtwork?.[t.path]);
      const first=changed[0];
      $('autoArt').innerHTML=art({...first,cover:first.originalCover});
      hint.textContent=(tr("将移除")+" ")+changed.length+(" "+tr("首歌曲的自定义封面"));
      scope.hidden=$('resetCover').hidden=true;
      save.disabled=false;
      save.textContent=tr("确认恢复");
      return;
    }
    show({...target,artwork:null});
    save.disabled=false;hint.textContent=tr("保存后将跟随歌单曲目自动生成封面");
  };
  function commit(key) {
    if(tracks){
      const map=state.collection.trackArtwork ??= {};
      for(const t of selected()){
        const online=state.collection.online;
        if(online?.covers?.[t.path]){
          delete online.covers[t.path];
          if(!key)(online.skipCover??={})[t.path]=true;
        }
        if(key)map[t.path]=key;
        else delete map[t.path];
      }
      onTracksChanged();
      dlg.close();
      return;
    }
    const p=playlist(target.id);
    if(p) {
      if(key)p.artwork=key;else delete p.artwork;
      refreshLists();
    }
    dlg.close();
  }
  save.onclick=()=>{
    if(!bitmap)return commit(null);
    busy=true;
    onlyMissing.disabled=true;
    for(const b of dlg.querySelectorAll('button'))b.disabled=true;
    cmd('saveCover',{id:target.id,jpeg:canvas.toDataURL('image/jpeg',.9).split(',')[1]});
  };
  dlg.oncancel=e=>{if(busy)e.preventDefault();};
  dlg.onclose=()=>{clear();tracks=missing=null;};
  return {
    open(p){if(!p||busy)return;tracks=missing=null;target=p;show(p);dlg.showModal();},
    openTracks(items){
      if(!items?.length || busy)return;
      tracks=[...items];
      missing=tracks.filter(t=>!t.cover);
      scope.querySelector('span').textContent=(tr("仅设置没有封面的")+" ")+tr("{0} 首",missing.length);
      target={id:crypto.randomUUID()};
      show(missing[0] || tracks[0]);
      dlg.showModal();
    },
    saved({id,key,error}) {
      if(!busy || target.id!==id)return;
      busy=false;
      onlyMissing.disabled=false;
      for(const b of dlg.querySelectorAll('button'))b.disabled=false;
      if(error){toast(tr("封面保存失败"),'bad');hint.textContent=error;return;}
      commit(key);
    }
  };
}

function createMini({state,byPath,cmd,stage,queuePanel,hideMenu,toggleFavorite}){
  const $=id=>document.getElementById(id), player=document.querySelector('.player');
  const pin=$('miniPin'),like=$('miniLike'),art=$('nowArt');
  let visible=false,fromStage=false,scroll=0,navScroll=0;
  const title=art.title, label=art.getAttribute('aria-label');
  const current=()=>byPath.get(state.currentPath);
  const request=action=>cmd('mini',{action,pinned:pin.getAttribute('aria-pressed')==='true'});
  function update(){
    if(!visible)return;
    const t=current(),fav=t && state.collection.favorites.includes(t.path);
    like.disabled=!t;
    like.setAttribute('aria-pressed',String(!!fav));
    like.title=fav?tr("取消收藏"):tr("收藏");
    const img=art.querySelector('img');
    if(img) {
      const shade=img.cloneNode();shade.loading='eager';shade.onerror=()=>shade.remove();
      $('miniShade').replaceChildren(shade);
    } else $('miniShade').replaceChildren();
  }
  function open(){
    if(visible)return;
    hideMenu();
    queuePanel.close();
    fromStage=stage.visible;
    if(fromStage)stage.close();
    scroll=$('content').scrollTop;
    navScroll=$('nav').scrollTop;
    visible=true;
    document.body.classList.add('mini');
    art.title=tr("返回完整窗口");
    art.setAttribute('aria-label',art.title);
    update();
    request('open');
    $('miniRestore').focus({preventScroll:true});
    motion.enter(player,{opacity:.35,transform:'translateY(5px)'});
  }
  function close(){
    if(!visible)return;
    visible=false;
    request('restore');
    document.body.classList.remove('mini');
    $('miniShade').replaceChildren();
    art.title=title;art.setAttribute('aria-label',label);
    if(fromStage)stage.open();
    else $('miniOpen').focus({preventScroll:true});
    requestAnimationFrame(()=>{
      $('content').scrollTop=scroll;
      $('nav').scrollTop=navScroll;
    });
  }
  try {pin.setAttribute('aria-pressed',String(localStorage.getItem('phonograph.miniPin')==='true'));}catch{}
  pin.title=pin.getAttribute('aria-pressed')==='true'?tr("取消置顶"):tr("置顶");
  pin.onclick=()=>{
    const on=pin.getAttribute('aria-pressed')!=='true';
    pin.setAttribute('aria-pressed',String(on));
    pin.title=on?tr("取消置顶"):tr("置顶");
    try {localStorage.setItem('phonograph.miniPin',String(on));}catch{}
    request('pin');
  };
  like.onclick=()=>{if(current())toggleFavorite(current(),like);};
  $('miniMin').onclick=()=>request('minimize');
  $('miniRestore').onclick=close;
  $('stageMini').onclick=$('miniOpen').onclick=open;
  player.addEventListener('mousedown',e=>{
    if(visible && e.button===0 && !e.target.closest('button,input')) {
      e.preventDefault();request('drag');
    }
  });
  return {update,open,close,get visible(){return visible;}};
}

function setupOutputHelp(dialog) {
  const tip=dialog.querySelector('#outputTip');
  let active;
  function hide(){
    active?.classList.remove('showing');
    active=null;
    tip.hidden=true;
  }
  function show(button) {
    hide();
    active=button;
    button.classList.add('showing');
    tip.textContent=document.getElementById(button.getAttribute('aria-describedby')).textContent;
    tip.hidden=false;
    const bounds=dialog.getBoundingClientRect(), r=button.getBoundingClientRect();
    const x=r.left-bounds.left+r.width/2-tip.offsetWidth/2;
    const y=r.top-bounds.top-tip.offsetHeight-8;
    tip.style.left=Math.max(9,Math.min(x,dialog.clientWidth-tip.offsetWidth-9))+'px';
    tip.style.top=dialog.scrollTop+(y>=6?y:r.bottom-bounds.top+8)+'px';
    motion.enter(tip,{opacity:0,transform:'translateY(3px)'},125);
  }
  dialog.querySelectorAll('.help-dot').forEach(button=>{
    button.onpointerenter=e=>{if(e.pointerType!=='touch')show(button);};
    button.onpointerleave=e=>{if(e.pointerType!=='touch' && active===button)hide();};
    button.onfocus=()=>{if(button.matches(':focus-visible'))show(button);};
    button.onblur=hide;
    button.onclick=()=>show(button);
  });
  dialog.addEventListener('pointerdown',e=>{if(!e.target.closest('.help-dot'))hide();});
  dialog.addEventListener('keydown',e=>{
    if(e.key==='Escape' && active){e.preventDefault();hide();}
  });
  dialog.addEventListener('close',hide);
  dialog.addEventListener('scroll',hide);
  window.addEventListener('resize',hide);
}
