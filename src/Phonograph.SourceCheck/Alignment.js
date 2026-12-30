// SPDX-License-Identifier: GPL-3.0-only
// A is the current track. B(t + offset) is compared with A(t).
const alignment=(()=>{
  const modal=$('offsetInfo'), value=$('offsetValue'), canvas=$('intro');
  const archived=report.alignment;
  let last=archived, current=null, request=0, applying=false, peaks=null, gesture=null;

  function mate(index){
    return archived?.a===index?archived.b:archived?.b===index?archived.a:null;
  }
  function sync(){
    const a=selected?.i,b=alternate?.i;
    current=null;
    if(last && last.a===a && last.b===b)current=last;
    if(last && last.a===b && last.b===a)
      current={...last,first:last.second,second:last.first,offsetMs:-last.offsetMs};
    $('manual').hidden=!alternate || (!host && (current || mate(a)!==b));
    $('manual').textContent=!host?tr("查看对齐频谱"):current?tr("调整偏移"):tr("手动对齐");
    $('alignmentStatus').hidden=$('laneA').hidden=$('laneB').hidden=$('pairedHeat').hidden=!current;
    if(current){
      const signed=(current.offsetMs>0?'+':'')+current.offsetMs;
      $('coverage').textContent=tr("已对齐 · B {0} ms · 重叠 {1} 秒",signed,current.overlapSeconds);
      one('#laneA span').textContent=fileName(selected.t);
      one('#laneB span').textContent=fileName(alternate.t);
      $('sampling').textContent=tr("两版在重叠时间内取样 {0} 段，同一列对应同一段音乐。",current.first.windows.length);
    }else{
      const count=selected.t.windows?.length||0;
      $('sampling').textContent=count?(tr("仅显示当前曲目的")+" ")+count+(" "+tr("个取样片段，按时间顺序等宽排列。列间未连续检测。")):tr("没有分段频谱数据");
    }
    pointer=drag=null;
    draw();
  }
  control('revert',()=>{last=null;sync()});
  control('manual',()=>{
    if(host)open(current?.offsetMs??0);
    else{last=archived;sync()}
  });

  function offset(){
    const text=value.value.trim().replace('−','-').replace(',','.');
    return /^[+-]?(?:\d+(?:\.\d{0,3})?|\.\d{1,3})$/.test(text)?Number(text):NaN;
  }
  function read(){
    const ms=offset(), delay=ms/1000;
    const seconds=Math.min(selected.t.duration+Math.min(0,delay),alternate.t.duration-Math.max(0,delay));
    const valid=Number.isFinite(ms)&&seconds>=.5;
    value.setAttribute('aria-invalid',!valid);
    $('applyOffset').disabled=!valid || applying;
    $('overlap').classList.toggle('invalid',!valid);
    $('overlap').textContent=applying?tr("正在重算频谱…"):!Number.isFinite(ms)?tr("请输入毫秒数"):
      !valid?tr("重叠时间至少需要 0.5 秒"):tr("重叠 {0} 秒",+seconds.toFixed(3));
    paintIntro();
    return valid;
  }
  function set(ms){
    value.value=String(Math.round(ms*1000)/1000);
    read();
  }
  function nudge(amount){
    set((offset() || 0)+amount);
  }
  value.oninput=read;
  value.onkeydown=e=>{
    if(e.key==='Enter'){$('applyOffset').click();return}
    if(e.key!=='ArrowUp'&&e.key!=='ArrowDown')return;
    e.preventDefault();
    nudge((e.key==='ArrowUp'?1:-1)*(e.shiftKey?100:1));
  };
  control('minusMs',()=>nudge(-10));
  control('plusMs',()=>nudge(10));
  control('zeroMs',()=>set(0));
  function lock(active){
    applying=active;
    for(const el of modal.querySelectorAll('.fine input,.fine button'))el.disabled=active;
    read();
  }
  function send(action){
    host.postMessage({action,id:++request,a:selected.i,b:alternate.i,ms:offset()});
  }
  function open(ms,apply=false){
    peaks=gesture=null;
    $('introA').textContent=fileName(selected.t);
    $('introB').textContent=fileName(alternate.t);
    $('introHint').textContent=tr("正在读取开头波形…");
    canvas.hidden=false;
    modal.showModal();
    value.value=String(ms);
    lock(false);
    if(apply&&!$('applyOffset').disabled){
      canvas.hidden=true;
      $('introHint').textContent='';
      $('applyOffset').click();
    }else{
      send('intro');
      value.select();
    }
  }
  control('offsetClose',()=>modal.close());
  modal.onclose=()=>{
    request++;
    gesture=peaks=null;
    host.postMessage({action:'cancelOffset'});
  };
  control('applyOffset',()=>{
    if(applying||!read())return;
    lock(true);
    send('offset');
  });
  function receive(data){
    if(!modal.open||data.id!==request)return;
    if(data.result && data.result.a===selected.i && data.result.b===alternate.i){
      last=data.result;
      modal.close();
      sync();
    }else if(applying){
      lock(false);
      $('overlap').classList.add('invalid');
      $('overlap').textContent=data.overlap?tr("重叠时间至少需要 0.5 秒"):tr("无法完成对齐，请确认两个文件都可正常读取。");
      if(!peaks){canvas.hidden=false;send('intro')}
    }else{
      peaks=data.intro;
      $('introHint').textContent=peaks?tr("拖动 B 对齐开头。输入框内按 ↑ ↓ 微调 1 ms。"):tr("无法预览波形，仍可输入偏移。");
      paintIntro();
    }
  }
  function match(info){
    $('autoApply').hidden=!host || !info.可应用 || !Number.isFinite(info.偏移中位数毫秒);
    $('autoApply').onclick=()=>{
      $('matchInfo').close();
      open(info.偏移中位数毫秒,true);
    };
  }

  // Keep the time axis anchored to A throughout a drag. The preview is a
  // peak envelope at 5 ms per point. Measurements use the entered offset.
  const pad=34;
  function span(){return Math.max(...peaks.map(p=>p.length))*5}
  function paintIntro(){
    if(!modal.open || !canvas.clientWidth)return;
    const w=canvas.clientWidth,h=canvas.clientHeight,dpr=Math.min(3,devicePixelRatio||1);
    canvas.width=Math.round(w*dpr);canvas.height=Math.round(h*dpr);
    const ctx=canvas.getContext('2d');
    ctx.scale(dpr,dpr);
    if(!peaks)return;
    const style=getComputedStyle(document.documentElement);
    const css=name=>style.getPropertyValue('--'+name).trim();
    const width=w-pad-12,ms=span(),scale=width/ms;
    ctx.font='11px "Segoe UI",sans-serif';
    ctx.textBaseline='middle';
    ctx.textAlign='center';
    const interval=[100,200,500,1000,2000,3000,5000].find(v=>v*scale>=44)||5000;
    for(let t=0;t<ms-10;t+=interval){
      const x=pad+t*scale;
      ctx.fillStyle=css('dim');ctx.fillText(t/1000+'s',x,13);
      ctx.fillStyle=css('line');ctx.fillRect(x,24,1,h-31);
    }
    for(let i=0;i<2;i++){
      const lane=peaks[i], y=i?114:53;
      ctx.fillStyle=css(i?'second':'curve');
      ctx.fillText(i?'B':'A',16,y);
      ctx.save();
      ctx.beginPath();ctx.rect(pad,24,width,h-24);ctx.clip();
      const shift=i?(offset()||0):0;
      ctx.globalAlpha=.09;ctx.fillRect(pad-shift*scale,y-26,lane.length*5*scale,52);
      ctx.globalAlpha=.85;
      for(let x=0;x<width;x++){
        const start=Math.floor((x/scale+shift)/5);
        const stop=Math.ceil(((x+1)/scale+shift)/5);
        if(start>=lane.length||stop<=0)continue;
        let amp=0;
        for(let j=Math.max(0,start);j<Math.min(lane.length,stop);j++)amp=Math.max(amp,lane[j]);
        const height=Math.max(1,amp/255*50);
        ctx.fillRect(pad+x,y-height/2,1,height);
      }
      ctx.restore();
    }
  }
  new ResizeObserver(paintIntro).observe(canvas);
  canvas.onpointerdown=e=>{
    if(!peaks||applying||!e.isPrimary||e.button!==0)return;
    canvas.setPointerCapture(e.pointerId);
    gesture={id:e.pointerId,x:e.clientX,ms:offset()||0,step:span()/(canvas.clientWidth-pad-12)};
  };
  canvas.onpointermove=e=>{
    if(gesture?.id===e.pointerId&&!applying)
      set(gesture.ms+Math.round((gesture.x-e.clientX)*gesture.step));
  };
  canvas.onlostpointercapture=()=>{gesture=null};
  return {mate,sync,match,receive,paintIntro,
    get active(){return !!current},
    get exportPair(){
      return current && selected && valid(selected.t) && alternate ?
        {a:selected.i,b:alternate.i,offsetMs:current.offsetMs}:null;
    },
    get first(){return current?{...selected.t,...current.first,cutoff:0}:selected.t},
    get second(){return current?{...alternate.t,...current.second,cutoff:0}:alternate?.t}
  };
})();
