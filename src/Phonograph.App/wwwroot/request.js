// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
'use strict';
var tr=globalThis.tr || require('./locale.js');

// Only copy supported values into a new rule. Custom genre names are resolved
// against local labels here, so no list of genres has to leave the machine.
function makeRequestPlan(fields, groups, parser, selection){
  // A free-form request must not inherit the recommendation shelf's artist cap.
  const rule={...selection.defaults,genres:[],perArtist:0},tags=[],notes=[];
  const orders={taste:tr("为你推荐"),oldest:tr("久未播放"),random:tr("随机探索")};
  if(Object.hasOwn(orders,fields.order)){
    rule.order=fields.order;
    tags.push(orders[rule.order]);
  }
  const moods=[...new Set((fields.moods || []).filter(k=>Object.hasOwn(selection.moodNames,k)))].slice(0,2);
  [rule.mood='',rule.mood2='']=moods;
  if(moods.length)tags.push(moods.map(k=>selection.moodNames[k]).join(' + '));
  if(fields.artists?.length){
    rule.artists=fields.artists;
    tags.push((tr("艺术家 ·")+" ")+rule.artists.join(' / '));
  }
  const byName=new Map([...groups.values()].map(g=>[g.title,g.key]));
  const names=[...byName.keys()];
  for(const name of fields.genres || []){
    if(typeof name!=='string')continue;
    let label=name;
    if(!byName.has(label)){
      const lookup=parser.genreLabel(name,names);
      if(lookup.label){
        label=lookup.label;
        notes.push(...lookup.notes);
      }
    }
    if(!byName.has(label)){
      notes.push(tr("曲库里没有「")+name+tr("」标签，未加入筛选。"));
      continue;
    }
    if(!rule.genres.includes(byName.get(label)))rule.genres.push(byName.get(label));
  }
  if(rule.genres.length)tags.push(rule.genres.map(id=>groups.get(id).title).join(' / '));
  for(const [key,max,describe] of [
    ['limit',100,n=>tr("{0} 首",n)],['perArtist',100,n=>n?(tr("每位最多")+" ")+tr("{0} 首",n):tr("歌手不限")],
    ['rating',5,n=>n===5?tr("仅五星"):n?n+(" "+tr("星及以上")):tr("评分不限")],
    ['days',365,n=>n?(tr("排除近")+" ")+n+(" "+tr("天播放")):tr("不排除近期播放")]
  ]){
    const value=fields[key];
    if(!Number.isInteger(value) || value<(key==='limit'?1:0) || value>max)continue;
    rule[key]=value;
    tags.push(describe(value));
  }
  for(const [key,yes,no] of [['liked',tr("仅收藏"),tr("不限收藏")],['excludeLive',tr("跳过现场版"),tr("包括现场版")]]){
    if(typeof fields[key]!=='boolean')continue;
    rule[key]=fields[key];
    tags.push(fields[key]?yes:no);
  }
  return {rule,tags,notes};
}

const requestExamples=[
  tr("来十首适合深夜放松的歌"),tr("有点伤感，又能让人振作"),tr("随机选十五首摇滚，近七天听过的不要，跳过现场版"),
  tr("从收藏里随机挑十首"),tr("想听二十首很久没听的歌，每位歌手最多两首"),tr("来几首欢快又轻松的歌"),
  tr("选十二首适合健身的歌，跳过现场版"),tr("最近三天听过的不要，来十首轻快的"),tr("来点四星以上的收藏"),
  tr("随便挑十首，歌手别重复"),tr("来五首安静的歌，适合看书"),tr("想听积极又欢快的歌，跳过现场版")
];

function createRequests({state,cmd,genres,artists,smart,openAnalysis}){
  const $=id=>document.getElementById(id);
  const dialog=$('mixRequest'),input=$('askText'),model=$('askModel'),review=$('askReview');
  const local=$('askLocal'),config=$('modelEdit'),send=$('askSend'),stop=$('askCancel'),notice=$('modelNotice');
  const generate=$('askGenerate'),blend=$('askBlend'),analysis=$('askAnalysis');
  const examples=$('askExamples'),progress=$('askProgress'),body=$('askBody');
  const make=(name,content)=>{const el=document.createElement(name);el.textContent=content;return el;};
  let relaxed=false,composing=false;
  function showExamples(lines){
    examples.replaceChildren(...lines.map(line=>make('button',line)));
  }
  showExamples(requestExamples.slice(0,3));
  $('askShuffle').onclick=()=>{
    const previous=new Set([...examples.children].map(b=>b.textContent));
    const pool=requestExamples.filter(line=>!previous.has(line));
    showExamples(Array.from({length:3},()=>pool.splice(Math.floor(Math.random()*pool.length),1)[0]));
  };
  const submit=window.submitSongRequest;
  delete window.submitSongRequest;
  const modeKey='phonograph.request.mode';
  let service={},serial=0,pending=0,remote=null,proposal=null,timer,useModel=false;
  try {useModel=localStorage.getItem(modeKey)==='model';}catch{}
  // Only the parser choice persists. Text, results and the API key are never
  // put in localStorage or collection.json.
  function feedback(text=''){
    const el=$('askFeedback');
    el.textContent=text;
    el.hidden=!text;
  }
  function buttons(){
    const ready=useModel && service.enabled && !!service.revision;
    model.setAttribute('aria-pressed',String(useModel));
    local.setAttribute('aria-pressed',String(!useModel));
    config.disabled=!!pending;
    review.hidden=useModel && !proposal;
    review.disabled=!!pending || !proposal;
    review.classList.toggle('primary',generate.hidden && !!proposal && blend.hidden);
    send.hidden=!ready || !!pending || !!proposal;
    send.textContent=remote?tr("重新解析"):tr("发送解析");
    send.disabled=!input.value.trim();
    stop.hidden=!pending;
    notice.hidden=!useModel || !!proposal;
    notice.replaceChildren();
    if(ready && !notice.hidden){
      const dest=document.createElement('strong');
      dest.textContent=service.model+' · '+service.host;
      dest.title=dest.textContent;
      notice.append(dest,tr("只发送输入文字和选歌规则，服务商可能收费。"));
    }else if(useModel)notice.textContent=tr("在「模型管理」中配置并启用服务即可使用。");
    dialog.setAttribute('aria-busy',String(!!pending));
  }
  function status(data){
    if(data.revision!==service.revision){
      cancel();
      remote=null;
    }
    service=data;
    if(data.message && dialog.open)feedback(data.message);
    refresh();
  }
  function refresh(){
    if(!dialog.open || composing)return;
    clearTimeout(timer);
    const text=input.value.trim(),answer=useModel && remote;
    proposal=null;
    generate.hidden=blend.hidden=progress.hidden=true;
    generate.disabled=blend.disabled=analysis.disabled=false;
    $('askStarter').hidden=!!text;
    $('askResult').hidden=!text || (useModel && !answer);
    $('askLength').textContent=input.value.length+' / 400';
    const source=$('askSource');
    source.textContent=pending?tr("正在解析…"):answer?tr("模型结果"):useModel?tr("尚未发送"):tr("本机实时解析");
    if($('askResult').hidden){buttons();return;}
    const groups=genres.groups();
    let parsed;
    if(answer){
      const match=requestParser.matchArtists(text,artists.keys());
      parsed={fields:{...answer.fields,artists:match.artists},notes:[...answer.notes,...match.notes]};
    }else parsed=requestParser.parse(text,[...groups.values()].map(g=>g.title),artists.keys());

    const {rule,tags,notes}=makeRequestPlan(parsed.fields,groups,requestParser,smartSelection);
    notes.push(...parsed.notes);
    let count='';
    if(tags.length){
      source.textContent=(tr("已识别")+" ")+tags.length+(" "+tr("项"));
      if(relaxed && rule.mood2){
        rule.blend=true;
        tags.push(tr("已放宽听感"));
      }
      proposal=rule;
      const result=smart.countChoices(rule,blend),n=result.items.length;
      generate.hidden=!n;
      const analyzed=rule.mood?state.tracks.reduce((sum,t)=>sum+Number(!!state.moods[t.path]),0):0;
      progress.hidden=!rule.mood || analyzed===state.tracks.length;
      if(!progress.hidden)$('askAnalyzed').textContent=(tr("听感已分析")+" ")+analyzed+' / '+tr("{0} 首",state.tracks.length);
      const needsAnalysis=!progress.hidden && !analyzed && !n;
      count=needsAnalysis?tr("先分析歌曲，或在歌曲详情里标记听感"):
        result.canRelax?(n?(tr("同时符合两种听感的有")+" ")+tr("{0} 首",n):tr("还没有同时符合两种听感的歌")):!n?tr("没有符合全部条件的歌"):
        n===rule.limit?(tr("预计选出")+" ")+tr("{0} 首",n):(tr("预计选出")+" ")+n+' / '+tr("{0} 首",rule.limit);
      if(result.suggestion && !needsAnalysis && !result.canRelax)notes.push(result.suggestion+(['en','ko'].includes(document.documentElement.lang)?'.':'。'));
    }else if(!notes.length)notes.push(tr("没识别出可以使用的条件，试试指定听感或风格。"));
    $('askTags').replaceChildren(...tags.map(t=>make('span',t)));
    $('askNotes').replaceChildren(...[...new Set(notes)].map(t=>make('div',t)));
    $('askCount').textContent=count;
    buttons();
  }
  function cancel(){
    if(!pending)return;
    cmd('modelCancel',{id:pending});
    pending=0;
  }
  function switchMode(value){
    if(useModel===value)return;
    cancel();
    useModel=value;
    relaxed=false;
    body.scrollTop=0;
    try {localStorage.setItem(modeKey,useModel?'model':'local');}catch{}
    feedback();
    refresh();
  }
  function open(){
    relaxed=false;
    remote=null;
    dialog.returnValue='';
    dialog.showModal();
    body.scrollTop=0;
    cmd('modelStatus');
    refresh();
    input.focus();
  }
  dialog.addEventListener('close',()=>{
    clearTimeout(timer);
    composing=false;
    cancel();
    // Settings can temporarily suspend this dialog. Resuming must not send
    // another paid request, or discard the user's explicit relaxation choice.
    if(dialog.returnValue==='settings'){dialog.returnValue='';return;}
    remote=null;
    proposal=null;
    feedback();
  });
  input.addEventListener('compositionstart',()=>{composing=true;clearTimeout(timer);});
  input.addEventListener('compositionend',()=>{composing=false;refresh();});
  input.oninput=()=>{
    clearTimeout(timer);
    cancel();
    remote=null;proposal=null;relaxed=false;
    body.scrollTop=0;
    feedback();
    if(composing){
      generate.disabled=blend.disabled=review.disabled=analysis.disabled=send.disabled=true;
      return;
    }
    if(useModel || !input.value.trim()){refresh();return;}
    $('askLength').textContent=input.value.length+' / 400';
    // Retain the previous layout until the new preview is ready. Never let a
    // click generate a list from the stale rule during the debounce.
    generate.disabled=blend.disabled=review.disabled=analysis.disabled=true;
    timer=setTimeout(refresh,110);
  };
  input.onkeydown=e=>{
    if(e.key==='Enter' && !e.shiftKey && !composing && !e.isComposing && !pending && (!useModel || remote)){
      e.preventDefault();refresh();if(proposal)(generate.hidden?review:generate).click();
    }
  };
  examples.onclick=e=>{
    const b=e.target.closest('button');
    if(!b)return;
    input.value=b.textContent;
    input.oninput();
    refresh();
    input.focus();
  };
  analysis.onclick=()=>{if(proposal?.mood && !progress.hidden)openAnalysis();};
  blend.onclick=()=>{
    if(!proposal?.mood2 || blend.hidden)return;
    relaxed=!relaxed;
    refresh();
  };
  config.onclick=()=>cmd('modelSettings');
  local.onclick=()=>switchMode(false);
  model.onclick=()=>switchMode(true);
  stop.onclick=()=>{cancel();refresh();feedback(tr("已取消请求。"));};
  send.onclick=e=>{
    const text=input.value.trim();
    if(!useModel || !dialog.open || !service.enabled || !text || pending || proposal)return;
    feedback();
    remote=null;
    const id=++serial;
    if(!submit?.(e,id,text,service.revision)){
      feedback(tr("未发送，请重新打开播放器后再试。"));
      return;
    }
    pending=id;
    refresh();
  };

  function reply(data){
    if(!dialog.open || !pending || data.id!==pending)return;
    pending=0;
    if(data.cancelled)feedback(tr("已取消发送。"));
    else if(data.error)feedback(data.error);
    else if(data.fields && useModel){
      remote={fields:data.fields,notes:(data.fields.notes || []).map(n=>(tr("模型提示 ·")+" ")+n)};
      feedback();
    }
    refresh();
  }
  review.onclick=()=>{
    if(!proposal || pending)return;
    const rule=proposal;
    dialog.close();
    smart.review(rule);
  };
  generate.onclick=()=>{
    if(!proposal || pending || generate.hidden)return;
    const rule=proposal;
    dialog.close();
    smart.fromRequest(rule);
  };
  return {open,refresh,status,reply};
}
if(typeof module!=='undefined' && module.exports){
  module.exports=makeRequestPlan;
  module.exports.examples=requestExamples;
}
