// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
'use strict';

// Translate the original UI once, before any library, playlist or lyric data is rendered.
// Dynamic UI labels call tr() explicitly. Do not translate arbitrary DOM mutations.
function tr(key,...args){
  if(typeof key!=='string')return key;
  if(globalThis.phonographLocale?.code==='en' && (args[0]===1 || args[0]==='1')){
    if(key==='{0} 首'||key==='{0} 首歌曲')return '1 song';
    if(key==='{0} 次')return '1 play';
  }
  const labels=globalThis.phonographLocale?.labels;
  const text=labels && Object.hasOwn(labels,key)?labels[key]:key;
  return args.length?text.replace(/\{(\d+)\}/g,(_,i)=>args[i]):text;
}
function credit(value){
  return value==='未知艺术家'||value==='未知专辑'?tr(value):value;
}
// The audio engine returns a list of format and diagnostic segments. Only
// localize recognized segments, leaving driver-provided text intact.
function audioDescription(value){
  if(!value || !globalThis.phonographLocale?.labels)return value;
  return value.split(' · ').map(part=>{
    const pcm=part.match(/^(\d+) 位 PCM（(\d+) 位容器）$/);
    if(pcm)return tr('{0} 位 PCM（{1} 位容器）',pcm[1],pcm[2]);
    const format=part.match(/^(\d+) (位 PCM|位浮点|位载波|声道)$/);
    if(format)return format[1]+' '+tr(format[2]);
    if(part.startsWith('软件音量 '))return tr('软件音量')+' '+part.slice(5);
    return tr(part);
  }).join(' · ');
}
function languagePicker(id){
  const languages={'zh-CN':'简体中文',en:'English','zh-TW':'繁體中文',ja:'日本語',ko:'한국어'};
  const options=Object.entries(languages).map(([code,name])=>
    '<option lang="'+code+'" value="'+code+'"'+(document.documentElement.lang===code?' selected':'')+'>'+name+'</option>').join('');
  return '<select id="'+id+'" class="language-picker" aria-label="'+tr('界面语言')+'">'+options+'</select>';
}
if(typeof document!=='undefined' && document.createTreeWalker){
  const lang=globalThis.phonographLocale?.code || 'zh-CN';
  document.documentElement.lang=lang;
  if(lang!=='zh-CN'){
    const walk=document.createTreeWalker(document.documentElement,NodeFilter.SHOW_TEXT);
    for(let n=walk.nextNode();n;n=walk.nextNode()){
      if(/^(STYLE|SCRIPT|NOSCRIPT)$/.test(n.parentNode.tagName))continue;
      const key=n.data.trim(),value=tr(key);
      if(key!==value)n.data=n.data.replace(key,()=>value);
    }
    for(const attr of ['title','placeholder','aria-label','data-tip','data-help']){
      for(const el of document.querySelectorAll('['+attr+']'))el.setAttribute(attr,tr(el.getAttribute(attr)));
    }
    const playback=document.getElementById('tabPlayback');
    if(playback)playback.textContent=tr('播放设置');
  }
  const picker=document.getElementById('languagePicker');
  if(picker){
    picker.innerHTML=languagePicker('language');
    try{
      window.returnToLanguage=sessionStorage.getItem('phonograph.language.return')==='settings';
      sessionStorage.removeItem('phonograph.language.return');
    }catch{}
    document.addEventListener('change',e=>{
      const el=e.target;
      if(!el.matches('.language-picker') || el.value===lang)return;
      if(!window.chrome?.webview){el.value=lang;return;}
      try{sessionStorage.setItem('phonograph.language.return',el.id==='language'?'settings':'home');}catch{}
      el.disabled=true;
      window.phonograph.send({cmd:'language',code:el.value});
    });
  }
}
if(typeof module!=='undefined' && module.exports)module.exports=tr;
