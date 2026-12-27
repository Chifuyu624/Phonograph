// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
'use strict';

function createSongDetails({state,byPath,cmd,art,esc,genres,smart,covers,online,artistEditor}) {
  const $=id=>document.getElementById(id);
  const detail=$('songDetails'),chart=$('listeningChart'),songs=document.querySelector('#nav [data-view="tracks"]');
  let current=null,refreshed=0,clicks=0,lastClick=0;

  function duration(seconds) {
    const total=Math.floor(seconds),hours=Math.floor(total/3600),minutes=Math.floor(total/60)%60;
    if(hours)return hours.toLocaleString(document.documentElement.lang)+(" "+tr("小时"))+(minutes?' '+minutes+(" "+tr("分")):'');
    if(minutes)return minutes+(" "+tr("分"))+(total%60?' '+total%60+(" "+tr("秒")):'');
    return seconds>0 && !total?tr("不到 1 秒"):total+(" "+tr("秒"));
  }
  function lastTime(at) {
    const d=new Date(at),now=new Date();
    if(!at || !Number.isFinite(d.getTime()))return '—';
    const hm=d.toLocaleTimeString(document.documentElement.lang,{hour:'2-digit',minute:'2-digit',hourCycle:'h23'});
    if(d.toDateString()===now.toDateString())return (tr("今天")+" ")+hm;
    now.setDate(now.getDate()-1);
    if(d.toDateString()===now.toDateString())return (tr("昨天")+" ")+hm;
    return d.toLocaleDateString(document.documentElement.lang);
  }
  function moodSummary() {
    const manual=state.collection.moodOverrides?.[current.path],scores=state.moods?.[current.path];
    const labels=Object.entries(smartSelection.moodNames).filter(([key])=>
      manual?.[key] ?? (smartSelection.support(key,scores?.[key])===2)).map(([,label])=>label);
    return labels.join('、') || (manual?tr("已标记"):scores?tr("自动"):tr("未分析"));
  }
  function hint(id,text) {
    const span=$(id).querySelector('span');
    span.textContent=span.title=text;
  }
  function refresh() {
    const song=current=byPath.get(current.path) || current;
    const {title,artist,album,year,path,spec,fileSize}=song;
    const ext=path.match(/\.([a-z0-9]{1,9})$/i)?.[1].toUpperCase();
    const format=[ext,spec?.describe?.replaceAll('/',' · '),fileSize>0?(fileSize/1048576).toFixed(1)+' MB':''].filter(Boolean).join(' · ');
    const line=(tag,text)=>'<'+tag+' title="'+esc(text)+'">'+esc(text)+'</'+tag+'>';
    $('songIdentity').innerHTML=art(song)+'<div class="flex">'+line('b',title)+
      ("<button class=\"link\" id=\"songArtist\" title=\""+tr("编辑艺术家")+"\">")+line('strong',credit(artist))+icon('pencil')+'</button>'+
      line('span',[credit(album),year || ''].filter(Boolean).join(' · '))+line('small',format)+'</div>';
    $('songArtist').onclick=()=>artistEditor.open([current]);
    hint('songMood',moodSummary());
    hint('songGenre',genres.labels(song).map(genres.display).join(' · ') || tr("未分类"));
    hint('songCover',online.hasCover(path)?tr("在线匹配"):state.collection.trackArtwork?.[path]?tr("自定义"):song.cover?tr("自动"):tr("暂无封面"));
    $('songFile').querySelector('div').textContent=path;
  }
  function querySong() {
    refreshed=performance.now();
    cmd('listeningStats',{path:current.path});
  }
  function open(song) {
    if(!song?.path || detail.open)return;
    current=song;
    $('songSourceError').hidden=true;
    $('songFile').open=false;
    for(const id of ['songTime','songLast','songPlays']){
      $(id).textContent='—';
      $(id).title='';
    }
    refresh();
    detail.showModal();
    detail.scrollTop=0;
    querySong();
  }
  $('songMood').onclick=()=>smart.editMood(current);
  $('songGenre').onclick=()=>genres.edit([current]);
  $('songCover').onclick=()=>covers.openTracks([current]);
  $('songOnline').onclick=()=>online.open(current);
  $('songSourceCheck').onclick=()=>{
    $('songSourceError').hidden=true;
    cmd('sourceCheck',{scope:'tracks',paths:[current.path]});
  };
  for(const id of ['moodEditor','genreEditor','coverEditor','onlineMatch','artistEditor'])$(id).addEventListener('close',()=>{
    if(detail.open)refresh();
  });
  function tick(data) {
    if(!detail.open || current.path!==data.path)return;
    if(data.state!=='Playing' || performance.now()-refreshed>=1000)querySong();
  }
  function analysisChanged(data) {
    if(detail.open && (data.items || data.path===current.path))hint('songMood',moodSummary());
  }

  // Only the actual sidebar button participates. A different click starts over.
  function navClick(target) {
    if(!songs.contains(target)){clicks=0;return false;}
    const now=performance.now();
    clicks=now-lastClick<800?clicks+1:1;
    lastClick=now;
    if(clicks===5){
      clicks=0;
      $('chartTime').textContent='—';
      $('chartList').replaceChildren();
      $('chartEmpty').hidden=true;
      chart.showModal();
      chart.scrollTop=0;
      cmd('listeningStats');
      return true;
    }
    return clicks>1 && state.view==='tracks';
  }
  function receive(data) {
    if(data.path!=null){
      if(!detail.open || current.path!==data.path)return;
      const c=state.collection;
      const last=Math.max(data.last || 0,c.lastPlayed?.[current.path] ||
        c.playLog?.find(entry=>entry.path===current.path)?.at || 0);
      $('songLast').textContent=lastTime(last);
      $('songLast').title=last?new Date(last).toLocaleString(document.documentElement.lang):'';
      $('songPlays').textContent=data.error?'—':tr("{0} 次",data.plays.toLocaleString(document.documentElement.lang));
      $('songTime').textContent=data.error?tr("读取失败"):duration(data.seconds);
      return;
    }
    if(!chart.open)return;
    $('chartTime').textContent=data.error?'—':duration(data.seconds);
    const rows=(data.top || []).filter(item=>byPath.has(item.path));
    $('chartEmpty').hidden=!!rows.length;
    $('chartEmpty').textContent=data.error?tr("暂时无法读取听歌记录。"):
      data.seconds?tr("当前曲库还没有上榜的歌。"):tr("听完第一段旋律，这里就会留下记录。");
    $('chartList').innerHTML=rows.map(({path,seconds},index)=>{
      const song=byPath.get(path);
      return '<li><button title="'+esc(song.title+' · '+song.artist)+'"><span class="place">'+(index+1)+'</span>'+
        art(song)+'<span class="flex"><strong>'+esc(song.title)+'</strong><span class="muted">'+esc(credit(song.artist))+
        '</span></span><span class="chart-duration">'+duration(seconds)+'<i style="--share:'+
        (100*seconds/rows[0].seconds)+'%"></i></span></button></li>';
    }).join('');
    for(const [index,li] of [...$('chartList').children].entries()){
      li.firstElementChild.onclick=()=>open(byPath.get(rows[index].path));
    }
  }
  return {navClick,open,receive,tick,analysisChanged};
}
