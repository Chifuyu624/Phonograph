// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
'use strict';
function createListeningAnalysis({state,cmd,byPath,toast,changed}) {
  const $=id=>document.getElementById(id);
  const run=$('analysisRun'),auto=$('analysisAuto'),status=$('analysisStatus');
  const progress=$('analysisProgress'),detail=$('analysisDetail'),failures=$('analysisFailures');
  const retry=$('analysisRetry'),list=failures.querySelector('ul'),errors=new Map();
  const runtime=$('analysisRuntime');
  runtime.onclick=()=>{if(!runtime.hidden)cmd('getAnalysisRuntime');};
  const autoKey='phonograph.analysis.auto';
  let id=0,phase='checking',done=0,total=0,silent=true;
  try {auto.checked=localStorage.getItem(autoKey)==='on';} catch {}
  function remember(){
    try {localStorage.setItem(autoKey,auto.checked?'on':'off');}
    catch {toast(tr("未能保存自动分析选项"),'bad');}
  }
  auto.onchange=()=>{
    remember();
    if(auto.checked && phase!=='running')request('sync');
  };
  function request(action,path){
    silent=action==='sync';
    run.disabled=retry.disabled=true;
    cmd('analysis',{action,path,auto:auto.checked});
  }
  run.onclick=()=>request(phase==='running'?'pause':'start');
  retry.onclick=()=>request('retry');
  list.onclick=e=>{
    const button=e.target.closest('button');
    if(button && !retry.disabled)request('retry',button.dataset.path);
  };
  function failure(path,reason){
    const previous=errors.get(path);
    if(!reason){previous?.remove();errors.delete(path);return;}
    const item=previous || document.createElement('li');
    const label=document.createElement('span'),button=document.createElement('button');
    label.textContent=format(path)+' · '+tr(reason);
    label.title=path;
    button.className='text';
    button.textContent=tr("重试");
    button.setAttribute('aria-label',(tr("重试")+" ")+format(path));
    button.dataset.path=path;
    item.replaceChildren(label,button);
    if(!previous)list.append(item);
    errors.set(path,item);
  }
  const format=path=>byPath.get(path)?.title || path?.split(/[\\/]/).pop() || '';
  function receive(d){
    if(d.id<id)return;
    id=d.id;
    const prev=phase;
    phase=d.phase;
    total=d.total ?? total;
    done=d.done ?? done;
    if(d.items){
      state.moods=d.items;
      errors.clear();
      list.replaceChildren();
      for(const [path,reason] of Object.entries(d.failures || {}))failure(path,reason);
    }
    if(d.path && (d.scores || d.reason))failure(d.path,d.reason);
    if(d.scores)state.moods[d.path]=d.scores;
    if(d.items || d.scores)changed();
    failures.hidden=!errors.size;
    failures.querySelector('summary').textContent=errors.size+(" "+tr("首未完成 · 查看原因"));
    Object.assign(status.dataset,{phase,done,total});
    const checking=phase==='checking',running=phase==='running',complete=phase==='done' && done===total;
    const count=done+' / '+tr("{0} 首",total);
    const pending=total-done-errors.size;
    status.textContent=checking?tr("检查曲库中…"):!total?tr("还没有歌曲"):
      phase==='error'?(tr("分析中断 ·")+" ")+count:running?(tr("分析中 ·")+" ")+count:
      phase==='paused'?(tr("已暂停 ·")+" ")+count:phase==='done'?(tr("已分析")+" ")+count:(tr("待分析")+" ")+tr("{0} 首",total);
    detail.textContent=running?(format(d.path) || tr("正在加载本地模型…")):
      complete?tr("可在智能选歌中按听感筛选"):errors.size?(pending>0?pending+(" "+tr("首待分析 ·")+" "):'')+tr("失败项仅手动重试"):
      phase==='paused'?tr("进度已保存，继续时只分析缺少的歌曲"):tr("仅在本机运行，不改写音乐文件");
    detail.title=detail.textContent;
    run.disabled=checking || !total || d.available===false;
    run.hidden=!running && !checking && errors.size>0 && !pending;
    retry.hidden=!errors.size || running || checking;
    retry.disabled=retry.hidden || d.available===false;
    failures.classList.toggle('busy',retry.disabled);
    run.textContent=running?tr("暂停"):complete?tr("检查更新"):phase==='error'?tr("重试"):
      phase==='paused'?tr("继续分析"):tr("开始分析");
    run.classList.toggle('primary',!running && !complete);
    progress.hidden=!running && !done && !d.failed;
    progress.max=Math.max(1,total);
    progress.value=done;
    const message=$('analysisMessage');
    runtime.hidden=phase!=='error'||d.dependency!=='vc-x64';
    if(!runtime.hidden)runtime.textContent=tr("从微软下载 Visual C++ x64");
    message.textContent=d.message || (d.available===false?tr("未找到 64 位分析组件，仍可手动标记听感。"):'');
    message.hidden=!message.textContent;
    auto.disabled=d.available===false;
    if(!silent && (state.view!=='settings' || state.key!=='prefListening') && prev==='running' && (phase==='done' || phase==='error')){
      toast(phase==='error'?tr("分析中断，请在设置中查看"):d.failed?tr("听感分析结束，")+d.failed+(" "+tr("首未完成")):(tr("听感分析完成 ·")+" ")+tr("{0} 首",done),phase==='error'?'bad':'');
    }
  }
  return {receive,sync:()=>request('sync')};
}
