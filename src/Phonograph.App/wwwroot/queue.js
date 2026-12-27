// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
'use strict';
// The host owns playback order. A drag submits one move on release, without
// rebuilding the source playlist or making a second shuffle in the UI.
function createQueuePanel({state,byPath,cmd,art,esc,small,toast,feedback,canAsk}) {
  const $=id=>document.getElementById(id);
  const panel=$('queue'), body=$('queueBody'), toggle=$('btnQueue');
  const tabs=[$('upcomingTab'),$('historyTab')];
  let history=false, snapshot=null, drag=null, focusAfterMove=null;
  const scroll=[0,0];
  let pendingOffer=false;
  function dismissQuestion(){
    pendingOffer=false;
    feedback.dismiss();
    $('moodQuestion')?.remove();
  }
  function showQuestion(){
    const now=body.querySelector('.now');
    // A snapshot may arrive asynchronously. Only the first render on opening
    // may introduce a new prompt. Never insert one under a pointer mid-drag.
    const ask=pendingOffer;
    pendingOffer=false;
    if(!now || state.resumable)return;
    const q=feedback.card || (ask && canAsk() && !body.scrollTop && feedback.offer());
    if(!q || q.path!==state.currentPath)return;
    const row=document.createElement('div');
    row.id='moodQuestion';
    const name=smartSelection.moodNames[q.key];
    const voted=typeof q.vote==='boolean';
    row.innerHTML=(voted?
      '<span role="status">'+icon('check')+tr("已记为「{0}」",name+' · '+(q.vote?tr("符合"):tr("不符合")))+("</span><button class=\"text\" data-vote=\"undo\">"+tr("撤销")+"</button>"):
      "<span>"+tr("这首听起来{0}吗？",name)+("</span><button data-vote=\"yes\">"+tr("符合")+"</button><button data-vote=\"no\">"+tr("不太符合")+"</button>"))+
      '<button data-vote="skip" aria-label="'+(voted?tr("关闭"):tr("略过"))+'">'+icon('close')+'</button>';
    now.after(row);
    if(!feedback.card){
      const box=row.getBoundingClientRect(),clip=body.getBoundingClientRect();
      if(!box.height || box.top<clip.top || box.bottom>clip.bottom){row.remove();return;}
      feedback.shown(q);
    }
    row.onclick=e=>{
      const b=e.target.closest('[data-vote]');
      if(!b)return;
      const keyboard=e.detail===0;
      if(b.dataset.vote==='skip')dismissQuestion();
      else {
        feedback.answer(b.dataset.vote);
        row.remove();
        showQuestion();
      }
      if(keyboard)($('moodQuestion')?.querySelector('button') || tabs[0]).focus({preventScroll:true});
    };
  }
  const records=()=>state.collection.playLog ?? state.collection.history.map(path=>({path}));

  function record(path) {
    dismissQuestion();
    const at=Date.now();
    smartSelection.record(state.collection,path,at);
    state.collection.playLog=[{path,at},...records()].slice(0,300);
    snapshot=null;
    scroll.fill(0);
    if(history) render();
  }
  function item(t,index,stamp='') {
    const isHistory=index===null;
    const button=isHistory?'replay':'jump';
    return '<div class="row compact queue-row" data-id="'+t._index+'"'+
      (isHistory?'':' data-i="'+index+'"')+'>'+
      (isHistory?'':("<button class=\"grip\" title=\""+tr("拖动排序，也可用上下方向键")+"\" aria-label=\""+tr("调整")+" ")+esc(t.title)+(" "+tr("的播放顺序")+"\">")+icon('grip')+'</button>')+
      '<button class="song" data-action="'+button+("\" title=\""+tr("播放")+" ")+esc(t.title)+'">'+
      art(t)+'<span class="row-play">'+icon('play')+'</span><span class="flex"><strong>'+esc(t.title)+
      '</strong><span class="muted">'+esc(credit(t.artist))+'</span></span></button>'+
      (isHistory?'<time>'+stamp+'</time>'+small('more',tr("更多操作"),'more'):
        small('unqueue',tr("从队列移除"),'close'))+'</div>';
  }
  function historyMarkup() {
    const today=new Date(), yesterday=new Date();
    yesterday.setDate(today.getDate()-1);
    const time=new Intl.DateTimeFormat(document.documentElement.lang,{hour:'2-digit',minute:'2-digit',hourCycle:'h23'});
    let group='', html='';
    for(const entry of records()){
      const track=byPath.get(entry.path);
      if(!track) continue;
      const date=entry.at?new Date(entry.at):null;
      const label=!date?tr("更早"):date.toDateString()===today.toDateString()?tr("今天"):
        date.toDateString()===yesterday.toDateString()?tr("昨天"):date.toLocaleDateString(document.documentElement.lang);
      if(group!==label) {
        group=label;
        html+='<h3>'+label+'</h3>';
      }
      html+=item(track,null,date?time.format(date):'');
    }
    return html || '<div class="queue-empty">'+icon('clock')+(tr("还没有播放记录")+"</div>");
  }
  function upcomingMarkup() {
    const now=state.playerState!=='Stopped' && byPath.get(state.currentPath);
    const paths=[...snapshot.priority,...snapshot.rest];
    const current=now?'<h3>'+(state.resumable?tr("上次播放"):tr("正在播放"))+'</h3><div class="now">'+art(now)+'<div class="flex"><strong>'+
      esc(now.title)+'</strong><span class="muted">'+esc(credit(now.artist))+'</span></div>'+
      '<span class="now-symbol">'+icon(state.playerState==='Paused'?'pause':'wave')+'</span></div>':'';
    if(!paths.length) return current+'<div class="queue-empty">'+icon('list')+
      ("<strong>"+tr("没有待播歌曲")+"</strong><span>"+tr("右键歌曲，选择「加入播放列表」")+"</span></div>");
    const count=paths.length;
    const caption=snapshot.priority.length?(tr("优先播放")+" ")+tr("{0} 首",snapshot.priority.length):
      (state.shuffle?tr("随机播放"):state.repeat==='One'?tr("单曲循环"):tr("接下来播放"));
    const label='<div class="queue-summary"><div class="flex"><strong>'+esc(snapshot.name)+
      '</strong><span class="muted">'+caption+(" "+tr("· 共")+" ")+count+(" "+tr("首")+"</span></div>")+
      ("<button class=\"text\" id=\"clearQueue\" title=\""+tr("清空待播歌曲")+"\">")+icon('remove')+(tr("清空")+"</button></div>");
    return current+label+'<div id="upcoming">'+paths.map((p,i)=>{
      const t=byPath.get(p);
      return t?item(t,i):'';
    }).join('')+'</div>';
  }
  function render() {
    if(panel.hidden) return;
    cancelDrag();
    const pos=scroll[Number(history)];
    body.innerHTML=history?historyMarkup():snapshot?upcomingMarkup():'';
    body.scrollTop=pos;
    if(!history && snapshot)showQuestion();
    if($('clearQueue')) $('clearQueue').onclick=()=>$('clearQueueDialog').showModal();
    if(!history && focusAfterMove!==null) {
      const grip=body.querySelector('[data-i="'+focusAfterMove+'"] .grip');
      grip?.focus({preventScroll:true});
      grip?.scrollIntoView({block:'nearest'});
      focusAfterMove=null;
    }
  }
  function update(data) {
    snapshot=data;
    if(!history) render();
  }
  function switchTab(index) {
    const changed=history!==(index===1);
    history=index===1;
    if(history)dismissQuestion();
    tabs.forEach((tab,i)=>{
      tab.setAttribute('aria-selected',String(i===index));
      tab.tabIndex=i===index?0:-1;
    });
    body.setAttribute('aria-labelledby',tabs[index].id);
    render();
    if(changed) motion.enter(body,{opacity:.1,transform:'translateX('+(history?12:-12)+'px)'});
    if(!history) cmd('queue');
  }
  function close() {
    cancelDrag();
    dismissQuestion();
    if(panel.hidden) return;
    panel.hidden=true;
    toggle.setAttribute('aria-expanded','false');
    panel.dispatchEvent(new Event('queuechange'));
  }
  tabs.forEach((tab,i)=>{
    tab.onclick=()=>switchTab(i);
    tab.onkeydown=e=>{
      if(e.key!=='ArrowLeft' && e.key!=='ArrowRight') return;
      e.preventDefault();e.stopPropagation();
      tabs[1-i].focus();
      switchTab(1-i);
    };
  });
  body.onscroll=()=>{scroll[Number(history)]=body.scrollTop;};
  toggle.onclick=()=>{
    if(!panel.hidden) return close();
    panel.hidden=false;
    pendingOffer=!history;
    toggle.setAttribute('aria-expanded','true');
    switchTab(Number(history));
    panel.dispatchEvent(new Event('queuechange'));
  };
  $('closeQueue').onclick=close;
  $('confirmClear').onclick=()=>{
    $('clearQueueDialog').close();
    scroll[0]=0;
    cmd('clearQueue');
    toast(tr("已清空待播歌曲"),'queue');
  };

  function move(row,to) {
    const from=Number(row.dataset.i);
    if(to===from || to<0 || to>=snapshot.priority.length+snapshot.rest.length) return;
    cmd('moveQueue',{offset:from,to,path:state.tracks[row.dataset.id].path});
  }
  body.addEventListener('keydown',e=>{
    if(!e.target.closest('.grip') || !['ArrowUp','ArrowDown'].includes(e.key)) return;
    e.preventDefault();
    const row=e.target.closest('.queue-row');
    const dest=e.key==='ArrowUp'?row.previousElementSibling:row.nextElementSibling;
    if(!dest) return;
    focusAfterMove=Number(dest.dataset.i);
    move(row,focusAfterMove);
  });

  // Move the row under the pointer and translate only its displaced neighbours.
  // All rows in the upcoming list have the same height, including off-screen ones.
  function drawDrag() {
    const d=drag;
    if(!d || !d.active) return;
    const bounds=body.getBoundingClientRect();
    const speed=d.y<bounds.top+42?-Math.min(14,(bounds.top+42-d.y)/3):
      d.y>bounds.bottom-42?Math.min(14,(d.y-bounds.bottom+42)/3):0;
    if(speed) body.scrollTop+=speed;
    const delta=d.y-d.startY+body.scrollTop-d.startScroll;
    const y=Math.max(-d.from*d.height,Math.min((d.rows.length-d.from-1)*d.height,delta));
    const target=d.from+Math.round(y/d.height);
    if(target!==d.to) {
      for(let i=Math.min(d.to,target);i<=Math.max(d.to,target);i++){
        if(i===d.from)continue;
        const shift=i<d.from && i>=target?1:i>d.from && i<=target?-1:0;
        d.rows[i].style.transform=shift?'translateY('+shift*100+'%)':'';
      }
      d.to=target;
    }
    d.row.style.transform='translateY('+y+'px)';
    d.frame=requestAnimationFrame(drawDrag);
  }
  function cancelDrag() {
    if(!drag) return;
    const d=drag;
    drag=null;
    cancelAnimationFrame(d.frame);
    d.row.classList.remove('dragged');
    d.row.parentElement?.classList.remove('reordering');
    for(const el of d.rows) if(el.style.transform) el.style.transform='';
    if(d.handle.hasPointerCapture(d.id)) d.handle.releasePointerCapture(d.id);
  }
  body.addEventListener('pointerdown',e=>{
    const handle=e.target.closest('#upcoming .grip, #upcoming .song');
    if(!handle || drag || e.button!==0 || (e.pointerType==='touch' && !handle.matches('.grip'))) return;
    const row=handle.closest('.queue-row'), rows=Array.from(row.parentElement.children);
    const from=rows.indexOf(row);
    if(e.isTrusted) handle.setPointerCapture(e.pointerId);
    drag={id:e.pointerId,handle,row,rows,from,to:from,height:row.getBoundingClientRect().height,
      startY:e.clientY,startScroll:body.scrollTop};
  });
  body.addEventListener('pointermove',e=>{
    if(!drag || drag.id!==e.pointerId) return;
    drag.y=e.clientY;
    if(!drag.active && Math.abs(drag.y-drag.startY)>4){
      drag.active=true;
      drag.row.classList.add('dragged');
      drag.row.parentElement.classList.add('reordering');
      drawDrag();
    }
  });
  body.addEventListener('pointerup',e=>{
    if(!drag || drag.id!==e.pointerId) return;
    const d=drag;
    if(d.active){
      cancelAnimationFrame(d.frame);
      d.y=e.clientY;
      drawDrag();
      const suppress=event=>{event.preventDefault(); event.stopImmediatePropagation();};
      body.addEventListener('click',suppress,{capture:true,once:true});
      setTimeout(()=>body.removeEventListener('click',suppress,true),0);
    }
    cancelDrag();
    if(d.active) move(d.row,Number(d.rows[d.to].dataset.i));
  });
  for(const event of ['pointercancel','lostpointercapture']) body.addEventListener(event,cancelDrag);
  window.addEventListener('blur',cancelDrag);
  return {record,close,update,dismissQuestion,get hasUpcoming(){
    return !!snapshot && snapshot.priority.length+snapshot.rest.length>0;
  }};
}
