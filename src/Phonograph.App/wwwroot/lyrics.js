// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
'use strict';

// The lyric view owns the preview. Only an explicit save updates the per-track file.
function createLyricEditor({cmd,toast,render,retime}) {
  const $=id=>document.getElementById(id);
  const view=$('lyricView'),panel=$('lyricPanel'),options=$('lyricOptions'),file=$('lyricFile');
  let path=null,request=0,chosenAt,base=null,draft=null,parsed=null,saving=false,confirm=false;
  let online;
  const exportButton=$('exportLyric'),exportRow=$('lyricExportRow');
  let exporting=false;
  function refreshExport(){
    exportRow.hidden=!$('lyricExport').checked || !draft?.onlineId || !!draft.exported ||
      !parsed?.plain || draft.instrumental || !!dirty();
    if(exportRow.hidden)return;
    exportButton.textContent=exporting?tr("正在导出…"):parsed.timed.length?tr("导出 LRC…"):tr("导出 TXT…");
    exportButton.disabled=exporting || saving;
  }
  exportButton.onclick=()=>{
    if(!path || panel.hidden || exportRow.hidden || saving || exporting || !draft?.onlineId || dirty())return;
    exporting=true;
    refreshExport();
    cmd('exportLyric',{path,id:draft.onlineId});
  };
  function exported(data){
    exporting=false;
    refreshExport();
    if(data.error)return toast(data.error,'bad');
    if(!data.name)return;
    if(data.path===path && data.id===draft?.onlineId)dismiss();
    toast((tr("已导出")+" ")+data.name+(data.linked?'':(" "+tr("· 未能关联本地文件"))));
  }
  const dirty=()=>draft && (draft.text!==base.text || draft.offset!==base.offset || draft.custom!==base.custom || draft.instrumental!==base.instrumental);
  function refresh(){
    const changed=dirty();
    options.classList.toggle('pending',!!changed);
    $('lyricSource').textContent=saving?tr("正在保存…"):changed?tr("临时预览 · 未保存"):draft.source;
    $('lyricTiming').hidden=!parsed.timed.length;
    const n=draft.offset;
    $('lyricZero').textContent=n?(n<0?(tr("提前")+" "):(tr("延后")+" "))+(Math.abs(n)/1000).toFixed(1)+(" "+tr("秒")):tr("同步");
    $('lyricEarly').disabled=saving || n<=-30000;
    $('lyricLate').disabled=saving || n>=30000;
    $('lyricPick').textContent=draft.text?tr("更换歌词"):tr("载入歌词");
    $('lyricInstrumental').hidden=!!draft.text || draft.instrumental || !!changed;
    $('lyricReset').hidden=!changed && !base.offset && !base.custom && !base.instrumental && !base.onlineId && !base.error;
    $('lyricReset').textContent=changed?tr("放弃修改"):confirm?tr("确认恢复"):base.onlineId?tr("恢复本地"):tr("恢复自动匹配");
    $('lyricSave').hidden=!changed;
    $('lyricSave').textContent=draft.onlineId?tr("保存校时"):tr("保存到本机");
    refreshExport();
    for(const key of ['lyricZero','lyricPick','lyricInstrumental','lyricReset','lyricSave'])$(key).disabled=saving;
  }
  function show(){
    if(!draft)return;
    panel.hidden=false;
    options.setAttribute('aria-expanded','true');
    refresh();
    motion.enter(panel,{opacity:0,transform:'translateY(6px) scale(.98)'},145);
  }
  function dismiss(){
    if(panel.hidden)return false;
    if(panel.contains(document.activeElement))options.focus({preventScroll:true});
    panel.hidden=true;
    confirm=false;
    options.setAttribute('aria-expanded','false');
    return true;
  }
  function close(){
    online?.leave();
    dismiss();path=base=draft=parsed=null;
    exportRow.hidden=true;
    saving=false;request++;
    view.classList.remove('dropping');
    options.classList.remove('pending');
    options.disabled=true;
  }
  function load(song){
    close();path=song;
    cmd('lyrics',{path,request});
  }
  function preview(data,content=parseLyrics(data.text || '')){
    draft={...data};
    parsed=content;
    confirm=false;
    render(parsed,draft.instrumental);
    refresh();
  }
  function receive(data){
    if(!path || data.path!==path || data.request!==request)return;
    saving=false;
    if(data.error && data.saved){
      refresh();toast(data.error,'bad');return;
    }
    base={...data,text:data.text || '',custom:!!data.custom,instrumental:!!data.instrumental,
      offset:data.offset || 0,source:data.error?tr("读取失败"):data.source};
    options.disabled=false;
    preview(base);
    if(data.error)toast(data.error,'bad');
    if(data.saved){
      dismiss();
      toast(base.instrumental?tr("已标为纯音乐"):base.custom || base.offset?tr("已保存到本机"):tr("已恢复自动匹配"));
    }
    online?.local(base);
  }
  function offer(target,item,offset=0){
    if(!path || path!==target || !draft || saving || dirty())return false;
    const content=parseLyrics(item.text);
    if(!content.plain)return false;
    base={path,onlineId:item.id,offset,text:item.text,custom:false,instrumental:false,
      source:'LRCLIB · '+(content.timed.length?tr("同步歌词"):tr("纯文本"))};
    preview(base,content);
    return true;
  }
  function save(choice){
    if(!path || saving)return;
    if(choice.onlineId){
      online.pin(path,choice.onlineId,choice.offset);
      base={...choice};refresh();dismiss();toast(tr("已保存歌词时间偏移"));return;
    }
    saving=true;
    refresh();
    cmd('saveLyrics',{path,request:++request,text:choice.custom?choice.text:null,
      offset:choice.offset || 0,instrumental:!!choice.instrumental});
  }
  function pick(){
    if(!draft || saving)return;
    chosenAt=request;
    file.value='';
    file.click();
  }
  async function read(item,token){
    if(!item || saving || token!==request || !path)return;
    if(!draft)return toast(tr("正在读取本地歌词，请稍后重试"));
    if(!/\.(lrc|txt)$/i.test(item.name) || item.size>524288)
      return toast(tr("请选择 512 KB 以内的 LRC 或 TXT 文件"),'bad');
    const current=++request;
    try{
      const bytes=new Uint8Array(await item.arrayBuffer());
      if(current!==request)return;
      const encoding=bytes[0]===255 && bytes[1]===254?'utf-16le':bytes[0]===254 && bytes[1]===255?'utf-16be':'utf-8';
      const text=new TextDecoder(encoding,{fatal:true}).decode(bytes);
      if(text.includes('\0') || new TextEncoder().encode(text).length>524288)
        return toast(tr("文件内容无效或转成 UTF-8 后超过 512 KB"),'bad');
      const content=parseLyrics(text);
      if(!content.plain)return toast(tr("没有找到可显示的歌词"),'bad');
      preview({text,custom:true,instrumental:false,offset:0,source:base.source},content);
      show();
    }catch{
      if(current===request)toast(tr("无法读取歌词，请用 UTF-8 或带 BOM 的 UTF-16 保存"),'bad');
    }
  }
  file.onchange=()=>read(file.files[0],chosenAt);
  view.ondragover=e=>{
    e.preventDefault();
    e.dataTransfer.dropEffect='copy';
    view.classList.add('dropping');
  };
  view.ondragleave=e=>{if(!view.contains(e.relatedTarget))view.classList.remove('dropping');};
  view.ondrop=e=>{
    e.preventDefault();
    view.classList.remove('dropping');
    if(e.dataTransfer.files.length!==1)return toast(tr("一次拖入一份歌词即可"));
    read(e.dataTransfer.files[0],request);
  };
  options.onclick=()=>panel.hidden?show():dismiss();
  $('lyricDone').onclick=dismiss;
  document.addEventListener('pointerdown',e=>{
    if(!panel.hidden && !panel.contains(e.target) && !options.contains(e.target))dismiss();
  });
  $('lyricPick').onclick=pick;
  $('lyricInstrumental').onclick=()=>save({instrumental:true});
  $('lyricSave').onclick=()=>save(draft);
  $('lyricReset').onclick=()=>{
    if(dirty())preview(base);
    else if(confirm && base.onlineId)online.reset(path,'lyrics');
    else if(confirm)save({});
    else {confirm=true;refresh();}
  };
  function adjust(n){
    if(!draft || saving || !parsed.timed.length)return;
    draft.offset=Math.max(-30000,Math.min(30000,n));
    confirm=false;
    refresh();retime();
  }
  $('lyricEarly').onclick=()=>adjust(draft.offset-200);
  $('lyricLate').onclick=()=>adjust(draft.offset+200);
  $('lyricZero').onclick=()=>adjust(0);
  $('chooseLyricFolder').onclick=()=>cmd('lyricsFolder');
  $('clearLyricFolder').onclick=()=>cmd('lyricsFolder',{clear:true});
  function folder(value,reload=false){
    $('lyricFolderPath').textContent=value || '';
    $('lyricFolderPath').hidden=$('clearLyricFolder').hidden=!value;
    $('chooseLyricFolder').textContent=value?tr("更换文件夹"):tr("选择文件夹");
    if(reload && path && !dirty() && !saving)load(path);
  }
  return {load,close,receive,dismiss,pick,folder,offer,exported,refreshExport,connect(adapter){online=adapter;},
    canChange(target){return path!==target || (!saving && !dirty());},
    reload(target){if(path && path===target && !saving && !dirty())load(path);},
    get delay(){return (draft?.offset || 0)/1000;}};
}
