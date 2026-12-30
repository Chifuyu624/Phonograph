// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
(() => {
  'use strict';
  const listeners = Object.create(null);
  const state = {
    tracks: [], filtered: [], moods: {}, view: 'home', key: '', currentPath: null, playerState: 'Stopped',
    duration: 0, position: 0, shuffle: false, repeat: 'All', devices: [], roots: [],
    collection: { playlists: [], history: [], favorites: [], ratings: {} }
  };
  const labels = {home:tr("首页"),recent:tr("最近播放"),favorites:tr("我的收藏"),tracks:tr("歌曲"),albums:tr("专辑"),artists:tr("艺术家"),search:tr("搜索结果")};
  const repeats = { All:tr("列表循环"), One:tr("单曲循环"), None:tr("顺序播放") };
  const byPath = new Map(), albums = new Map(), artists = new Map(), stack = [];
  const query = sel => document.querySelector(sel);
  const all = sel => document.querySelectorAll(sel);
  const cmd = (cmd, args = {}) => send({cmd, ...args});
  const lists = () => state.collection.playlists;
  const playlist = id => lists().find(p => p.id === id);
  const resolve = paths => paths.map(path => byPath.get(path)).filter(Boolean);
  const recent = () => resolve(state.collection.history);
  const save = () => cmd('saveCollection',{collection:state.collection});
  const randomize = arr => {
    const copy = arr.slice();
    for (let i = copy.length - 1; i > 0; i--) {
      const j = Math.floor(Math.random() * (i + 1));
      [copy[i],copy[j]] = [copy[j],copy[i]];
    }
    return copy;
  };
  function emit(type, data) {
    const detail = { type, data };
    try {
      window.dispatchEvent(new CustomEvent('phonograph:message', { detail }));
      window.dispatchEvent(new CustomEvent('phonograph:' + type, { detail: data }));
    } catch (e) { /* 老引擎忽略 */ }
    const hs = listeners[type];
    if (hs) for (const h of hs) { try { h(data); } catch (e) { console.error(e); } }
    const all = listeners['*'];
    if (all) for (const h of all) { try { h(detail); } catch (e) { console.error(e); } }
  }

  function send(obj) {
    const json = JSON.stringify(obj);
    if (window.chrome && window.chrome.webview) {
      window.chrome.webview.postMessage(json);
    } else {
      // 用普通浏览器打开时（调试界面用），没有宿主，只记录命令
      console.log('[phonograph] (无宿主) 命令:', obj);
    }
  }

  window.phonograph = {
    send,
    on(type, handler) {
      (listeners[type] || (listeners[type] = [])).push(handler);
      return () => {
        const a = listeners[type];
        const i = a.indexOf(handler);
        if (i >= 0) a.splice(i, 1);
      };
    },
    state,
  };

  // ============================ 工具 ============================

  const $ = (id) => document.getElementById(id);

  function fmtTime(sec) {
    if (!isFinite(sec) || sec < 0) sec = 0;
    const m = Math.floor(sec / 60);
    const s = Math.floor(sec % 60);
    return m + ':' + String(s).padStart(2, '0');
  }

  function esc(s) {
    return String(s == null ? '' : s)
      .replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;');
  }

  function toast(text, kind) {
    const box = $('toasts');
    if (!box) return;
    if (kind==='queue') box.querySelector('.toast.queue')?.remove();
    if (box.lastElementChild?.textContent===text) return;
    const el = document.createElement('div');
    el.className = 'toast' + (kind ? ' ' + kind : '');
    el.textContent = text;
    box.appendChild(el);
    setTimeout(() => {
      el.style.transition = 'opacity .3s';
      el.style.opacity = '0';
      setTimeout(() => el.remove(), 320);
    }, kind === 'bad' ? 6500 : 2000);
  }

  // ============================ 曲库渲染 ============================

  const CSS_VAR_KEYS = [
    'bg', 'bg-elev', 'bg-elev-2', 'bg-hover', 'bg-active', 'border',
    'text', 'text-dim', 'text-faint', 'accent', 'accent-soft', 'accent-text',
    'good', 'warn', 'bad', 'radius', 'radius-sm', 'sidebar-w', 'player-h', 'font',
  ];

  /**
   * 应用主题。
   *
   * @param name      主题名（对应 theme/<name>.json）
   * @param announce  是否弹提示。启动时自动应用**不能**弹 ——
   *                  否则一开机就有两条「已切换主题」挡住列表（这个 bug 真实出现过，
   *                  是靠给界面截图才发现的）。
   */
  let themeRequest=0;
  async function applyTheme(name, announce) {
    if (!name) return;
    const request=++themeRequest;
    try {
      const res = await fetch('theme/' + name + '.json', { cache: 'no-store' });
      if (!res.ok) throw new Error('HTTP ' + res.status);
      const theme = await res.json();
      if (request!==themeRequest) return;
      state.theme = theme;
      const root = document.documentElement;
      for (const k of CSS_VAR_KEYS) {
        if (theme[k] != null) root.style.setProperty('--' + k, theme[k]);
      }
      // 支持自定义字体等整段 CSS
      let extra = document.getElementById('themeExtra');
      if (!extra) {
        extra = document.createElement('style');
        extra.id = 'themeExtra';
        document.head.appendChild(extra);
      }
      extra.textContent = theme.css || '';
      cmd('theme',{name});
      try { localStorage.setItem('phonograph.theme.v2', name); } catch (e) {}
      if (announce) toast(tr("已切换主题：") + ($('theme').selectedOptions[0]?.text || name));
    } catch (e) {
      toast(tr("切换主题失败：") + e.message, 'bad');
    }
  }

  function applyCustomCss(css) {
    let el = document.getElementById('customCssStyle');
    if (!el) {
      el = document.createElement('style');
      el.id = 'customCssStyle';
      document.head.appendChild(el);
    }
    el.textContent = css || '';
  }

  // ============================ 插件 ============================

  function loadPlugins(list) {
    const box = $('pluginList');
    if (box) box.innerHTML = '';
    if (!list || !list.length) {
      if (box) box.textContent = tr("暂无插件");
      return;
    }
    for (const p of list) {
      if ([...document.scripts].some(s => s.src === p.url)) continue;
      const s = document.createElement('script');
      s.src = p.url;
      s.onerror = () => toast(tr("插件加载失败：") + p.name, 'bad');
      document.body.appendChild(s);
      if (box) {
        const d = document.createElement('div');
        d.textContent = '✓ ' + p.name;
        box.appendChild(d);
      }
    }
  }

  function previewBackground(strength) {
    $('bgOpacity').value=Math.round(strength*100);
    $('bgValue').value=$('bgOpacity').value+'%';
    document.body.style.setProperty('--wall-strength',$('bgOpacity').value/100);
  }
  function setBackground(url, opacity) {
    const body=document.body;
    state.backgroundOpacity=opacity ?? .35;
    body.style.backgroundImage=url?'url("'+url+'")':'';
    body.classList.toggle('has-wallpaper',!!url);
    previewBackground(state.backgroundOpacity);
    return url || '';
  }


  let recommendations = [], picks = [], context = {}, pendingScan = false;
  const collator = new Intl.Collator(document.documentElement.lang,{numeric:true});
  const match = (t,q) => [t.title,t.artist,t.album,t.originalAlbum,
    ...(t.artistCredits?t.artistCredits.map(c=>c.source):[t.albumArtist,t.originalArtist,t.originalAlbumArtist])]
    .some(v=>v?.toLowerCase().includes(q));

  function indexTracks(keepShelf=false) {
    rangeStart=null;
    albums.clear(); artists.clear(); byPath.clear();
    for (const [i,t] of state.tracks.entries()) {
      if(!Object.hasOwn(t,'fileCover'))t.fileCover=t.cover;
      t.cover=t.fileCover;
      t._index = i;
      byPath.set(t.path,t);
      // The joined caption is display text. Artist names can contain punctuation.
      t.artists=t.artistCredits?[...new Set(t.artistCredits.map(c=>c.name))]:[t.artist];
      for (const [map,key,title] of [[albums,t.albumKey,t.album],...t.artists.map(a=>[artists,a,a])]) {
        if (!map.has(key)) map.set(key,{key,title,cover:t.cover,items:[]});
        const group = map.get(key);
        group.items.push(t);
        group.cover ||= t.cover;
      }
    }
    for (const album of albums.values()) {
      album.items.sort((a,b)=>a.disc-b.disc || a.track-b.track || collator.compare(a.path,b.path));
      album.by=albumArtists(album.items);
      album.sub=album.by.join('、') || tr("群星");
      if (album.cover) album.items.forEach(t=> t.cover ||= album.cover);
    }
    for(const t of state.tracks)t.originalCover=t.cover;
    applyArtwork();
    smart.invalidate();
    // Finishing a background refresh should not shuffle the shelf under the pointer.
    if(keepShelf && recommendations.length===albums.size && recommendations.every(a=>albums.has(a.key))
       && picks.every(t=>byPath.has(t.path))) {
      recommendations=recommendations.map(a=>albums.get(a.key));
      picks=picks.map(t=>byPath.get(t.path));
    } else recommend();
    $('trackCount').textContent = tr("{0} 首",state.tracks.length);
    $('prefCount').textContent=$('trackCount').textContent;
    if(!tags.afterIndex() && !artistEditor.afterIndex())render();
    updateNow();
    if(!$('queue').hidden)cmd('queue');
  }

  function recommend() {
    const pool = randomize([...albums.values()]);
    const covers = new Set(), seen = new Set(), liked = new Set(recent().slice(0,30).flatMap(t=>t.artists));
    const familiar=a=>a.by.some(name=>liked.has(name));
    pool.sort((a,b)=>Number(!!b.cover)-Number(!!a.cover) || Number(familiar(b))-Number(familiar(a)));
    recommendations = pool.filter(a=>{
      if (seen.has(a.sub) || (a.cover && covers.has(a.cover))) return false;
      seen.add(a.sub); covers.add(a.cover);
      return true;
    });
    const selected=new Set(recommendations);
    for(const a of pool)if(!selected.has(a))recommendations.push(a);
    picks = randomize(pool.map(a=>a.items[Math.floor(Math.random()*a.items.length)]));
    picks.sort((a,b)=>Number(!!b.cover)-Number(!!a.cover));
  }

  const customArt=key=>/^[a-f0-9]{32}$/.test(key)?'https://covers.phonograph.local/'+key+'.jpg':null;
  function applyArtwork(){
    const mapping=state.collection.trackArtwork || {};
    for(const t of state.tracks)t.cover=customArt(mapping[t.path]) || t.originalCover || online.artwork(t.path);
    for(const groups of [albums,artists]){
      for(const group of groups.values())group.cover=group.items.find(t=>t.cover)?.cover;
    }
  }
  function art(t, style='') {
    const title = t?.title || t?.name || '';
    const hue = [...title].reduce((n,c)=>(n*31+c.codePointAt(0))%360,190);
    const custom=t?.paths && customArt(t.artwork);
    const covers = custom ? [custom] :
      t?.paths ? [...new Set(resolve(t.paths).map(x=>x.cover).filter(Boolean))] : [t?.cover].filter(Boolean);
    const mosaic = covers.length >= 4;
    return '<span class="art '+style+(mosaic?' mosaic':'')+'" style="--h:'+hue+'">'+
      (covers.length ? covers.slice(0,mosaic?4:1).map(url=>'<img class="row-cover" loading="lazy" alt="" src="'+esc(url)+'">').join('')
        : icon(t?.smart?'spark':t?.paths?'list':'note'))+'</span>';
  }
  document.addEventListener('error', e=>{
    if (e.target.matches?.('.art img')) e.target.parentNode.innerHTML = icon('note');
  },true);

  const button = (action,label,symbol='',style='btn') => '<button class="'+style+'" data-action="'+action+'">'+
    (symbol?icon(symbol):'')+esc(label)+'</button>';
  const small = (action,title,symbol) => '<button class="small" data-action="'+action+'" title="'+esc(title)+'">'+icon(symbol)+'</button>';
  const empty = (label,body='') => '<div class="empty">'+icon('note')+'<h2>'+esc(label)+'</h2>'+body+'</div>';
  const header = (title,extra='')=>'<header>'+(stack.length?small('back',tr("返回"),'back'):'')+
    '<h1 id="crumb">'+esc(title)+'</h1>'+extra+'</header>';
  const controls = () => button('play',tr("播放"),'play','btn primary')+button('shuffle',tr("随机播放"),'shuffle');
  function card(g,type='album') {
    const display=type==='artist'||type==='album'?credit(g.title):g.title || g.name;
    const sub = g.smart?tr("智能歌单"):g.sub || (g.items?.length ?? resolve(g.paths).length)+(" "+tr("首"));
    return '<div class="card" data-type="'+type+'" data-key="'+esc(g.key || g.id)+'">'+
      '<button class="open" data-action="detail" title="'+esc(display)+'">'+art(g,type==='artist'?'round':'')+
      '<strong>'+esc(display)+'</strong><span class="muted">'+esc(credit(sub))+'</span></button>'+
      ("<button class=\"quick\" data-action=\"quick\" title=\""+tr("播放")+"\">")+icon('play')+'</button></div>';
  }
  const grid = (groups,type,style='')=>'<div class="grid '+style+'">'+groups.map(g=>card(g,type)).join('')+'</div>';
  const starIcon=icon('star'), heartIcon=icon('heart');
  function feedback(t) {
    const saved=state.collection.favorites.includes(t.path);
    const score=state.collection.ratings[t.path];
    const stars=[1,2,3,4,5].map(n=>
      '<button data-action="rate" data-stars="'+n+'" aria-pressed="'+(n===score)+
      '" aria-label="'+n+(" "+tr("星")+"\" title=\"")+n+(" "+tr("星 · 再点同一颗星清除评分")+"\">")+starIcon+'</button>').join('');
    return ("<div class=\"track-feedback\"><div class=\"stars\" role=\"group\" aria-label=\""+tr("歌曲评分")+"\">")+stars+
      ("</div><button data-action=\"favorite\" aria-label=\""+tr("收藏")+"\" aria-pressed=\"")+saved+
      '" title="'+(saved?tr("取消收藏"):tr("收藏"))+'">'+heartIcon+'</button></div>';
  }
  function rateTrack(t, button) {
    const ratings=state.collection.ratings;
    const score=Number(button.dataset.stars);
    if(ratings[t.path]===score) delete ratings[t.path];
    else ratings[t.path]=score;
    save();
    if(genres.uses('rated') && !selecting)render();
    for(const star of button.parentElement.children)
      star.setAttribute('aria-pressed',String(Number(star.dataset.stars)===ratings[t.path]));
  }
  function toggleFavorite(t, button) {
    const paths=state.collection.favorites;
    const index=paths.indexOf(t.path);
    if(index<0) paths.unshift(t.path);
    else paths.splice(index,1);
    save();
    if(state.view==='favorites' || (genres.uses('liked') && !selecting)) render();
    for(const target of all('#list [data-id="'+t._index+'"] [data-action=favorite]')) {
      target.setAttribute('aria-pressed',String(index<0));
      target.title=index<0?tr("取消收藏"):tr("收藏");
    }
    stage.updateFavorite();
    mini.update();
    if(index<0) motion.enter(button.querySelector('svg'),{transform:'scale(1.38)'},230);
  }
  function row(t,i,compact=false) {
    const current = t.path===state.currentPath;
    const spec = /\.mp3$/i.test(t.path) ? 'MP3'+(t.spec?.variableBitRate?' · VBR':
      t.spec?.bitRateKbps?' · '+t.spec.bitRateKbps+' kbps':''):
      t.spec?.kind==='Dsd'?'DSD'+t.spec.dsdMultiplier+(t.spec.dstCompressed?' · DST':''):
      t.spec?.kind==='Lossy'?t.spec.sampleRate/1000+' kHz':
      t.spec ? t.spec.bitDepth+' bit · '+(t.spec.sampleRate/1000)+' kHz':'';
    return '<div class="row'+(current?' playing':'')+(compact?' compact':'')+'" data-i="'+i+'" data-id="'+t._index+'">'+
      ("<button data-action=\"track\" class=\"song\" title=\""+tr("播放")+" ")+esc(t.title)+'">'+
      art(t)+'<span class="row-play">'+icon('play')+'</span><span class="flex"><strong class="row-title">'+esc(t.title)+
      '</strong><span class="muted">'+esc(credit(t.artist))+'</span></span></button>'+
      (compact?'':'<button class="row-album muted" data-action="album">'+esc(credit(t.album))+'</button><span class="spec">'+esc(spec)+'</span>'+feedback(t))+
      small('more',tr("更多操作"),'more')+'</div>';
  }
  const rows = items=>'<div class="rows">'+items.map((t,i)=>row(t,i)).join('')+'</div>';

  // A path remains stable when the search term changes or the library is rescanned.
  const selection = new Set();
  let selecting = false, rangeStart = null;
  const selectable = view => ['tracks','search','favorites','album','artist','playlist','genre','smart'].includes(view);
  function selectionBar() {
    return ("<div class=\"selection-bar\" role=\"group\" aria-label=\""+tr("批量管理歌曲")+"\">")+
      '<strong id="selectedCount" aria-live="polite"></strong>'+
      button('selectAll',state.view==='search'?tr("全选结果"):tr("全选"),'','text')+
      button('clearSelection',tr("清空"),'','text')+
      button('artistSelection',tr("艺术家"),'artist')+
      (genres.enabled?button('genreSelection',tr("风格"),'genre'):'')+
      button('coverSelection',tr("设置封面"),'photo')+
      button('addSelection',tr("添加到歌单"),'plus','btn primary')+
      button('endSelection',tr("取消"))+'</div>';
  }
  function syncSelection() {
    const list=$('list');
    list.classList.toggle('selecting',selecting);
    const bar=list.querySelector('.selection-bar');
    if(!bar) return;
    $('selectedCount').textContent=(tr("已选")+" ")+tr("{0} 首",selection.size);
    bar.querySelector('[data-action="selectAll"]').disabled=!context.items.length;
    bar.querySelector('[data-action="clearSelection"]').disabled=!selection.size;
    bar.querySelector('[data-action="artistSelection"]').disabled=!selection.size;
    bar.querySelector('[data-action="coverSelection"]').disabled=!selection.size;
    const genreButton=bar.querySelector('[data-action="genreSelection"]');
    if(genreButton)genreButton.disabled=!selection.size;
    bar.querySelector('[data-action="addSelection"]').disabled=!selection.size;
    list.querySelectorAll('.row[data-i]').forEach(r=>{
      const track=context.items[r.dataset.i];
      const checked=selection.has(track.path);
      r.classList.toggle('selected',checked);
      const song=r.querySelector('.song');
      if(song.getAttribute('aria-checked')===(selecting?String(checked):null)) return;
      if(selecting) {
        song.setAttribute('role','checkbox');
        song.setAttribute('aria-checked',String(checked));
      } else {
        song.removeAttribute('role');
        song.removeAttribute('aria-checked');
      }
      song.title=(selecting?(tr("选择")+" "):(tr("播放")+" "))+track.title;
      r.querySelector('.row-album').inert=selecting;
    });
  }
  function endSelection() {
    selecting=false;
    rangeStart=null;
    selection.clear();
    syncSelection();
  }
  function selectRow(index,range) {
    selecting=true;
    const items=context.items;
    if(range) {
      const from=rangeStart ?? 0;
      for(let i=Math.min(from,index);i<=Math.max(from,index);i++) selection.add(items[i].path);
    } else {
      const path=items[index].path;
      if(selection.has(path)) selection.delete(path);
      else selection.add(path);
      rangeStart=index;
    }
    syncSelection();
  }
  function selectAll() {
    selecting=true;
    for(const t of context.items) selection.add(t.path);
    syncSelection();
  }

  function sidebar() {
    $('playlists').innerHTML=lists().map(p=>'<button data-view="playlist" class="nav-item" data-key="'+esc(p.id)+
      '" title="'+(p.smart?(tr("智能歌单 ·")+" "):'')+esc(p.name)+'">'+art(p)+'<span>'+esc(p.name)+'</span></button>').join('') ||
      '<button class="nav-item create" data-action="create">'+icon('list')+(tr("新建歌单")+"</button>");
    const parent = { album:'albums', artist:'artists', genre:'genres' }[state.view] || state.view;
    $('settings').classList.toggle('active',state.view==='settings');
    all('.nav-item[data-view]').forEach(b=>b.classList.toggle('active',b.dataset.view===parent &&
      (parent!=='playlist'||b.dataset.key===state.key)));
  }

  function home() {
    if (!state.tracks.length) {
      const hasFolders=state.roots.length>0;
      const title=pendingScan?tr("正在整理资料库"):hasFolders?tr("没有找到可播放的歌曲"):tr("把你的音乐带进来");
      return '<section class="welcome"><div class="sleeve" aria-hidden="true"><span>'+icon('wave')+'</span></div>'+
        '<h1>'+title+'</h1><p id="welcomeDetail">'+(pendingScan?tr("正在读取歌曲信息…"):
          hasFolders?tr("检查音乐文件夹，或添加其他目录。"):tr("选择音乐文件夹，按专辑、艺术家和歌单浏览本地收藏。"))+'</p>'+
        (pendingScan?'':hasFolders?button('settings',tr("管理音乐文件夹"),'settings','btn primary'):
          button('firstFolder',tr("添加音乐文件夹"),'plus','btn primary'))+
        (!pendingScan && !hasFolders?languagePicker('welcomeLanguage'):'')+'</section>';
    }
    const history = recent();
    const played = (state.collection.listHistory || []).map(playlist).filter(Boolean).slice(0,3);
    // Recent playlists occupy cells in the same 12-slot shelf as songs.
    const items = history.length ? history.slice(0,12-played.length) : picks.slice(0,12);
    context = {name: history.length?tr("最近播放"):tr("今日选曲"),items};
    const shelf = history.length ? played : lists().slice(0,3);
    const shortcuts = shelf.map(p=>'<div class="row compact cardShortcut" data-type="playlist" data-key="'+esc(p.id)+'">'+
      '<button class="song" data-view="playlist" data-key="'+esc(p.id)+'">'+art(p)+
      '<span class="flex"><strong>'+esc(p.name)+'</strong><span class="muted">'+(p.smart?tr("智能歌单"):(tr("歌单 ·")+" ")+tr("{0} 首",resolve(p.paths).length))+'</span></span></button>'+
      small('quick',tr("播放歌单"),'play')+'</div>').join('');
    return header(tr("首页"),button('startMix',tr("智能选歌"),'spark','btn smart-launch'))+
      ("<h2>"+tr("为你推荐"))+button('refresh',tr("换一批"),'refresh','text')+'</h2>'+
      grid(recommendations.slice(0,6),'album','shelf')+
      (!history.length && shelf.length?("<h2>"+tr("我的歌单"))+small('create',tr("新建歌单"),'plus')+'</h2><div class="rows columns">'+shortcuts+'</div>':'')+
      '<h2>'+context.name+(history.length ? button('recent',tr("查看全部"),'forward','text') : button('mix',tr("随机播放"),'shuffle','text'))+'</h2>'+
      '<div class="rows columns">'+(history.length?shortcuts:'')+items.map((t,i)=>row(t,i,true)).join('')+'</div>';
  }

  function detail(g,type) {
    const list = type==='playlist';
    const items = list ? resolve(g.paths) : g.items;
    const name = type==='artist'||type==='album'?credit(g.title):g.title || g.name;
    context = {name,items,playlistId:list?g.id:undefined};
    const unavailable = list?g.paths.length-items.length:0;
    return '<header>'+small('back',tr("返回"),'back')+'<span class="muted flex">'+({playlist:tr("歌单"),album:tr("专辑"),artist:tr("艺术家")})[type]+'</span>'+
      (items.length?button('select',tr("多选"),'check'):'')+'</header>'+
      '<div class="hero">'+(list?("<button class=\"edit-cover\" data-action=\"cover\" title=\""+tr("编辑歌单封面")+"\">")+art(g)+
        '<span>'+icon('photo')+(tr("更换封面")+"</span></button>"):art(g,type==='artist'?'round':''))+'<div class="flex"><h1>'+esc(name)+'</h1>'+
      (type==='album' ? albumByline(g) : '')+
      '<p>'+(type==='album'&&items[0].year?items[0].year+(" "+tr("年 ·")+" "):'')+tr("{0} 首歌曲",items.length)+(unavailable?' · '+unavailable+(" "+tr("首不在曲库中")):'')+'</p>'+
      '<div class="actions">'+(items.length?controls():'')+
      (list?button('pick',tr("添加歌曲"),'plus'):'')+small('groupMenu',tr("更多操作"),'more')+'</div></div></div>'+
      (type==='artist'?("<h2>"+tr("专辑")+"</h2>")+grid([...new Set(items.map(t=>albums.get(t.albumKey)))],'album')+("<h2>"+tr("歌曲")+"</h2>"):'')+
      (items.length?selectionBar()+rows(items):empty(tr("歌单里还没有可播放的歌曲"),button('pick',tr("从资料库添加"),'plus','btn primary')));
  }

  function render() {
    sidebar();
    const v=state.view, k=state.key;
    $('list').hidden=v==='settings';
    if(v==='settings'){settingsPage.show();return;}
    let html;
    context = {};
    if(v==='home') html=home();
    else if(v==='smart' || (v==='playlist' && playlist(k)?.smart)) {
      const page=smart.page(v==='smart'?null:playlist(k));
      context=page.context;
      html=page.html;
    }
    else if(v==='tracks' || v==='genres' || v==='genre') {
      if(v!=='tracks' && !genres.enabled){navigate('tracks','',true);return;}
      const page=genres.page(v,k);
      if(!page){navigate('genres','',true);return;}
      context=page.context;
      html=page.html;
    }
    else if(['album','artist','playlist'].includes(v)) {
      const g=v==='album'?albums.get(k):v==='artist'?artists.get(k):playlist(k);
      if (!g) { navigate(v==='artist'?'artists':'home','',true); return; }
      html=detail(g,v);
    } else if(v==='albums'||v==='artists') {
      const arr=[...(v==='albums'?albums:artists).values()].sort((a,b)=>collator.compare(a.title,b.title));
      const type=v==='albums'?'album':'artist';
      const count=tags.active(type).length;
      const tools=(count?button('tagHistory',(tr("已合并 ·")+" ")+count,'','text'):'')+
        (tags.canMerge(type)?button('mergeTags',type==='artist'?tr("合并艺术家"):tr("合并专辑"),'merge'):'');
      html=header(labels[v],tools)+(arr.length?grid(arr,type):empty(tr("资料库为空"),button('settings',tr("管理音乐文件夹"))));
    } else {
      const q=k.toLowerCase();
      const items=v==='favorites'?resolve(state.collection.favorites):
        v==='recent'?recent():v==='search'?state.tracks.filter(t=>match(t,q)):state.tracks;
      context={name:labels[v],items};
      const multi=selectable(v) && (items.length || selecting);
      html=header(labels[v],items.length?controls()+(multi?button('select',tr("多选"),'check'):''):'');
      if(multi) html+=selectionBar();
      if(v==='search'){
        const found=lists().filter(p=>p.name.toLowerCase().includes(q));
        if(found.length) html+=("<h2>"+tr("歌单")+"</h2>")+grid(found,'playlist');
      }
      if(items.length) html+=rows(items);
      else if(v==='favorites') html+=empty(tr("点击歌曲旁的爱心即可收藏"),button('browseTracks',tr("浏览歌曲"),'note','btn primary'));
      else html+=empty(v==='recent'?tr("播放过的歌曲会出现在这里"):v==='search'?tr("没有匹配的歌曲"):tr("资料库为空"));
    }
    state.filtered=context.items || state.tracks;
    $('list').innerHTML=html;
    if(selecting) {
      for(const path of selection) if(!byPath.has(path)) selection.delete(path);
      syncSelection();
    }
  }
  function navigate(view,key='',replace=false,returning=false) {
    stage.close();
    const leaving=state.view==='settings' && view!=='settings';
    const restore=leaving?settingsPage.leave(returning):null;
    const animate=view!==state.view || (view!=='search' && key!==state.key);
    rangeStart=null;
    if(selecting && (!selectable(view) || ['playlist','album','artist','genre','smart'].some(v=>view===v || state.view===v))) endSelection();
    if (!replace && (view!==state.view || key!==state.key)) stack.push([state.view,state.key,$('content').scrollTop]);
    if (stack.length>50) stack.shift();
    if (view!=='search') $('search').value='';
    state.view=view; state.key=key;
    if(view==='playlist' && !(leaving && returning))smart.open(playlist(key));
    queuePanel.close();
    render(); $('content').scrollTop=0;
    // WebView2 can retain the modal's inert hit-test state on a reused animated
    // scroller. Only animate the new page blocks. Keep both scroll roots stable.
    if(animate && motion.enabled && view!=='settings') {
      const from={opacity:.25,transform:returning?'translateX(-14px)':'translateY(9px)'};
      for(const block of $('list').children)
        if(!block.classList.contains('selection-bar'))motion.enter(block,from);
    }
    restore?.();
  }
  function back() {
    const [view,key,top] = stack.pop() || ['home','',0];
    if(view==='search') $('search').value=key;
    navigate(view,key,true,true);
    $('content').scrollTop=top;
  }
  function play(group,track,random=false) {
    if (!group.items?.length) return toast(tr("没有可播放的歌曲"));
    const rule=group.playlistId && playlist(group.playlistId)?.smart;
    const moods=group.moods || (rule?smartSelection.requestedMoods(rule):[]);
    cmd('playSelection',{name:group.name, paths:group.items.map(t=>t.path), path:track?.path, playlistId:group.playlistId, moods, random});
  }

  function editList(p=null,items=[],remove=false,onAdded=null) {
    const input=$('name');
    $('newSmart').hidden=!!p || remove || !!items.length || !state.tracks.length;
    input.hidden=remove;
    input.value=p?.name || '';
    $('editTitle').textContent=remove?tr("删除“{0}”？",p.name):p?tr("重命名歌单"):tr("新建歌单");
    $('editHint').textContent=remove?tr("仅删除歌单，保留所有本地音乐文件。"):items.length?(tr("将添加")+" ")+tr("{0} 首歌曲",items.length):'';
    $('submit').textContent=remove?tr("删除"):p?tr("保存"):tr("创建");
    $('editForm').onsubmit=e=>{
      e.preventDefault();
      const name=input.value.trim();
      if(!remove && (!name || lists().some(x=>x!==p&&x.name.toLowerCase()===name.toLowerCase()))) {
        $('editHint').textContent=name?tr("这个名称已经存在"):tr("请输入名称"); input.focus(); return;
      }
      if(remove) {
        lists().splice(lists().indexOf(p),1);
        if (state.view==='playlist' && state.key===p.id) navigate('home','',true);
      } else if(p) p.name=name;
      else {
        p={name,id:crypto.randomUUID(),paths:[...new Set(items.map(t=>t.path))]};
        lists().unshift(p);
        if (!items.length) navigate('playlist',p.id);
        else toast(tr("已添加到“")+name+'”');
      }
      $('edit').close(); onAdded?.(); save(); render();
    };
    $('edit').showModal();
    if(!remove) input.select();
  }
  const refreshLists = ()=>{ save(); render(); };
  const covers=createCoverEditor({art,cmd,playlist,refreshLists,toast,state,onTracksChanged(){
    save();
    applyArtwork();
    if(selecting)endSelection();
    render();
    updateNow();
    stage.refreshArt();
    if(!$('queue').hidden)cmd('queue');
  }});
  const coverSelection=()=>covers.openTracks(resolve([...selection]));
  function addTo(p,items) {
    const count=p.paths.length;
    p.paths=[...new Set([...p.paths,...items.map(t=>t.path)])];
    const n=p.paths.length-count;
    toast(n?(tr("已添加")+" ")+n+(" "+tr("首到“"))+p.name+'”':tr("歌曲已在这个歌单中"));
    if(n) refreshLists();
  }
  function picker(p) {
    const selected=new Set(), existing=new Set(p.paths);
    const update=()=>{
      $('addChecked').disabled=!selected.size;
      $('addChecked').textContent=tr("添加")+(selected.size?' '+tr("{0} 首",selected.size):'');
    };
    const filter=()=>{
      const q=$('findTrack').value.trim().toLowerCase();
      $('choices').innerHTML=state.tracks.filter(t=>match(t,q)).map(t=>
        '<label><input type="checkbox" value="'+t._index+'" '+(existing.has(t.path)?'checked disabled':selected.has(t)?'checked':'')+'>'+
        art(t)+'<span class="flex"><strong>'+esc(t.title)+'</strong><span class="muted">'+esc(credit(t.artist))+'</span></span></label>').join('') ||
        ("<p>"+tr("没有匹配的歌曲")+"</p>");
    };
    $('findTrack').value='';
    $('findTrack').oninput=filter;
    $('choices').onchange=e=>{
      const t=state.tracks[Number(e.target.value)];
      if(e.target.checked) selected.add(t); else selected.delete(t);
      update();
    };
    $('addChecked').onclick=()=>{ $('picker').close(); addTo(p,[...selected]); };
    filter(); update(); $('picker').showModal(); $('findTrack').focus();
  }
  const hideMenu=()=> $('menu').hidden=true;
  function menu(anchor,actions) {
    const box=$('menu');
    const r=anchor.getBoundingClientRect?anchor.getBoundingClientRect():anchor;
    box.replaceChildren();
    for(const action of actions.filter(Boolean)) {
      const [title,symbol,fn]=action;
      const b=document.createElement('button');
      b.innerHTML=icon(symbol)+'<span>'+esc(title)+'</span>';
      if(symbol==='remove') b.classList.add('danger');
      b.onclick=e=>{ e.stopPropagation(); hideMenu(); fn(); };
      box.append(b);
    }
    box.hidden=false;
    box.style.left=Math.max(6,Math.min(innerWidth-box.offsetWidth-8,r.right-30))+'px';
    box.style.top=Math.max(6,Math.min(innerHeight-box.offsetHeight-8,r.bottom+3))+'px';
    box.scrollTop=0;
    box.style.transformOrigin='24px '+(r.bottom>box.offsetTop+box.offsetHeight/2?'bottom':'top');
    motion.enter(box,{opacity:0,transform:'scale(.95)'},145);
  }
  const toList=(anchor,items,onAdded=null)=>menu(anchor,[[tr("新建歌单"),'plus',()=>editList(null,items,false,onAdded)],
    ...lists().filter(p=>!p.smart).map(p=>[p.name,'list',()=>{ onAdded?.(); addTo(p,items); }])]);
  const addSelection=anchor=>toList(anchor,resolve([...selection]),endSelection);
  const listOptions=p=>[
    !p.smart && [tr("添加歌曲"),'plus',()=>picker(p)],
    p.smart && [tr("编辑选歌规则"),'adjust',()=>smart.edit(p)],
    p.smart && [tr("另存为普通歌单"),'list',()=>{
      const items=smart.freeze(p);
      if(items.length)editList(null,items);
      else toast(tr("这份歌单目前没有歌曲"));
    }],
    [tr("编辑歌单封面"),'photo',()=>covers.open(p)],
    [tr("重命名歌单"),'list',()=>editList(p)],
    [tr("删除歌单"),'remove',()=>editList(p,[],true)]
  ];
  function albumByline(g) {
    if(g.sub===UNKNOWN_ARTIST)return button('albumArtists',tr("添加艺术家"),'plus','link');
    return g.by.length && g.by.every(name=>artists.has(name))?
      '<button class="link album-by" data-action="artist" title="'+esc(g.sub)+'"><span>'+esc(g.sub)+'</span></button>':
      '<span class="muted">'+esc(g.sub)+'</span>';
  }
  function visitArtist(anchor,names) {
    if(names.length===1)return navigate('artist',names[0]);
    menu(anchor,names.map(name=>[name,'artist',()=>navigate('artist',name)]));
  }
  const editSelectedArtists=()=>artistEditor.open(resolve([...selection]),{selection:true});
  function trackMenu(anchor,t,fromList=false) {
    const source=fromList && playlist(context.playlistId);
    const p=source?.smart?null:source;
    const index=p?p.paths.indexOf(t.path):-1;
    const move=d=>{
      const visible=resolve(p.paths), dest=visible[visible.indexOf(t)+d];
      if (!dest) return;
      const j=p.paths.indexOf(dest.path);
      [p.paths[index],p.paths[j]]=[p.paths[j],p.paths[index]];
      refreshLists();
    };
    const album=albums.get(t.albumKey);
    menu(anchor,[
      [tr("下一首播放"),'next',()=>{cmd('playNext',{path:t.path}); toast((tr("下一首播放 ·")+" ")+t.title,'queue');}],
      [tr("加入播放列表"),'append',()=>{cmd('appendQueue',{path:t.path}); toast((tr("已加入队尾 ·")+" ")+t.title,'queue');}],
      [tr("添加到歌单"),'plus',()=>toList(anchor,[t])],
      [tr("歌曲详情"),'info',()=>songDetails.open(t)],
      state.sourceCheck && [tr("音源分析"),'wave',()=>cmd('sourceCheck',{scope:'tracks',paths:[t.path]})],
      [tr("查看专辑"),'album',()=>navigate('album',album.key)],
      [tr("查看艺术家"),'artist',()=>visitArtist(anchor,t.artists)],
      fromList && state.view==='smart' && [tr("从本批移除"),'remove',()=>smart.remove(t)],
      p&&t!==context.items[0]&&[tr("上移"),'up',()=>move(-1)],
      p&&t!==context.items.at(-1)&&[tr("下移"),'down',()=>move(1)],
      p&&index>=0&&[tr("从歌单移除"),'remove',()=>{p.paths.splice(index,1);refreshLists();}]
    ]);
  }

  document.addEventListener('pointerdown',e=>{ if(!e.target.closest('#menu')) hideMenu(); });
  document.addEventListener('scroll',e=>{if(e.target!==$('menu')) hideMenu();},true);
  document.addEventListener('contextmenu',e=>{
    const r=e.target.closest('.row'), b=e.target.closest('[data-view="playlist"]');
    const anchor={right:e.clientX,bottom:e.clientY};
    if(selecting && r?.closest('#list')) {
      e.preventDefault();
      if(!r.classList.contains('selected')) selectRow(Number(r.dataset.i),false);
      return menu(anchor,[[tr("添加到歌单"),'plus',()=>addSelection(anchor)],[tr("设置歌曲封面"),'photo',coverSelection],
        [tr("编辑艺术家"),'artist',editSelectedArtists],
        state.sourceCheck && [tr("音源分析"),'wave',()=>cmd('sourceCheck',{scope:'tracks',paths:[...selection]})],
        genres.enabled && [tr("编辑风格"),'genre',()=>genres.edit(resolve([...selection]))]]);
    }
    if(r?.dataset.id) trackMenu(anchor,state.tracks[r.dataset.id],!!r.closest('#list'));
    if(b) menu(anchor,listOptions(playlist(b.dataset.key)));
    e.preventDefault();
  });
  document.addEventListener('click',e=>{
    if(songDetails.navClick(e.target))return;
    if(selectable(state.view) && (selecting || e.ctrlKey || e.shiftKey)) {
      const target=e.target.closest('#list .row[data-i]');
      if(target) return selectRow(Number(target.dataset.i),e.shiftKey);
    }
    const b=e.target.closest('button');
    if (!b) return;
    if (b.hasAttribute('data-close')) return b.closest('dialog').close();
    if (b.dataset.view) {
      stack.length=0;
      return navigate(b.dataset.view,b.dataset.key || '',true);
    }
    const action=b.dataset.action;
    if(!action) return;
    const group=b.closest('[data-type]')?.dataset;
    const r=b.closest('.row');
    const t=r && state.tracks[r.dataset.id];
    const p=playlist(context.playlistId);
    switch(action) {
      case 'select': selecting=true; syncSelection(); break;
      case 'selectAll': selectAll(); break;
      case 'clearSelection': selection.clear(); rangeStart=null; syncSelection(); break;
      case 'addSelection': addSelection(b); break;
      case 'coverSelection': coverSelection(); break;
      case 'artistSelection': editSelectedArtists();break;
      case 'albumArtists': artistEditor.open(context.items,{album:context.name});break;
      case 'genreSelection': genres.edit(resolve([...selection]));break;
      case 'genreUndo': genres.undo();break;
      case 'reviewGenres': genres.review();break;
      case 'songFilter': genres.filter(b.dataset.filter);break;
      case 'endSelection': endSelection(); break;
      case 'back': back(); break;
      case 'create': editList(); break;
      case 'startMix': smart.start();break;
      case 'askMix': requests.open();break;
      case 'reroll': smart.reroll(p);break;
      case 'restoreMix': smart.restore();break;
      case 'editMix': smart.edit(p);break;
      case 'saveMix': smart.savePreview();break;
      case 'cover': covers.open(p); break;
      case 'mergeTags': tags.open(state.view==='albums'?'album':'artist');break;
      case 'tagHistory': tags.history(state.view==='albums'?'album':'artist');break;
      case 'recent': navigate('recent'); break;
      case 'refresh': recommend(); render(); motion.enter(query('.shelf'),{opacity:.1,transform:'translateY(6px)'}); break;
      case 'settings': settingsPage.open('prefLibrary'); break;
      case 'firstFolder': cmd('pickRoot'); break;
      case 'detail': navigate(group.type,group.key); break;
      case 'quick': {
        const g=group.type==='album'?albums.get(group.key):group.type==='artist'?artists.get(group.key):
          group.type==='genre'?genres.groups().get(group.key):playlist(group.key);
        play({name:g.title || g.name,items:g.smart?smart.quick(g):g.items || resolve(g.paths),playlistId:g.id});
        break;
      }
      case 'pick': picker(p); break;
      case 'rate': rateTrack(t,b); break;
      case 'favorite': toggleFavorite(t,b); break;
      case 'browseTracks': navigate('tracks'); break;
      case 'track': play(context,t,state.shuffle); break;
      case 'album': navigate('album',t.albumKey); break;
      case 'artist': visitArtist(b,albums.get(state.key).by);break;
      case 'jump': cmd('jumpQueue',{offset:Number(r.dataset.i),path:t.path}); break;
      case 'unqueue': cmd('removeQueue',{offset:Number(r.dataset.i),path:t.path}); break;
      case 'replay': cmd('replay',{path:t.path}); break;
      case 'play': play(context); break;
      case 'mix': case 'shuffle': play(context,null,true); break;
      case 'more': trackMenu(b,t,!!b.closest('#list')); break;
      case 'groupMenu': menu(b,[
        state.view==='album' && [tr("编辑整张专辑的艺术家"),'artist',()=>artistEditor.open(context.items,{album:context.name})],
        state.view==='artist' && state.key!==UNKNOWN_ARTIST &&
          [tr("重命名艺术家"),'pencil',()=>artistEditor.open(context.items,{rename:state.key})],
        !p && tags.canMerge(state.view,state.key) &&
          [state.view==='artist'?tr("合并艺术家"):tr("合并专辑"),'merge',()=>tags.open(state.view,state.key)],
        !p && tags.current(state.view,state.key) &&
          [tr("查看合并记录"),'list',()=>tags.history(state.view,state.key)],
        context.items.length && [tr("全部添加到歌单"),'list',()=>toList(b,context.items)],
        context.items.length && [tr("批量设置歌曲封面"),'photo',()=>covers.openTracks(context.items)],
        ...(p?listOptions(p):[])
      ]); break;
    }
  });
  const moodFeedback=createMoodFeedback({state,save,selection:smartSelection});
  const queuePanel=createQueuePanel({state,byPath,cmd,art,esc,small,toast,feedback:moodFeedback,
    canAsk:()=>!mini.visible && !stage.visible && document.visibilityState==='visible' &&
      document.hasFocus() && !document.querySelector('dialog[open]')});
  const stage=createStage({state,byPath,cmd,art,navigate,visitArtist,queuePanel,trackMenu,toggleFavorite,hideMenu,toast});
  const mini=createMini({state,byPath,cmd,stage,queuePanel,hideMenu,toggleFavorite});
  const settingsPage=createSettingsPage({state,stage,navigate,back,feedback:moodFeedback,queuePanel,previewBackground,applyTheme,
    onReturn:()=>{smart.analysisChanged();genres.analysisChanged();requests.refresh();}});
  const openAnalysis=()=>settingsPage.open('prefListening');
  const tags=createTagEditor({state,artists,albums,cmd,toast,art,esc,collator,navigate,loadLibrary});
  const artistEditor=createArtistEditor({state,artists,tags,art,esc,collator,cmd,loadLibrary,navigate,endSelection,toast,
    onRename:(from,to)=>smart.renameArtist(from,to)});
  const genres=createGenres({state,save,toast,render,esc,collator,header,button,grid,controls,empty,rows,selectionBar,endSelection,art,openAnalysis});
  const analysis=createListeningAnalysis({state,cmd,byPath,toast,changed:()=>{smart.analysisChanged();requests.refresh();genres.analysisChanged();}});
  const smart=createSmartLists({state,genres,save,render,navigate,playlist,toast,esc,art,button,small,selectionBar,rows,empty,endSelection,openAnalysis,
    onMoodEdit:path=>{moodFeedback.edited(path);if(!moodFeedback.card)queuePanel.dismissQuestion();}});
  const requests=createRequests({state,cmd,genres,artists,smart,openAnalysis});
  const online=createOnlineMatches({state,byPath,cmd,save,stage,toast,refreshArt(path,manual){
    applyArtwork();
    if(manual)render();
    else {
      const t=byPath.get(path);
      if(t)all('#list .row[data-id="'+t._index+'"] .song .art').forEach(el=>el.outerHTML=art(t));
    }
    updateNow();
    stage.refreshArt();
    if(!$('queue').hidden)cmd('queue');
  }});
  const songDetails=createSongDetails({state,byPath,cmd,art,esc,genres,smart,covers,online,artistEditor});
  $('btnCreate').onclick=()=>editList();
  $('search').oninput=()=>{
    const q=$('search').value.trim();
    if (q) navigate('search',q,state.view==='search');
    else if(selecting && state.view==='search' && stack.at(-1)?.[0]!=='tracks') navigate('tracks','',true);
    else if(state.view==='search') back();
  };
  $('nowMore').onclick=()=>trackMenu($('nowMore'),byPath.get(state.currentPath));
  $('nowArt').onclick=()=>mini.visible?mini.close():stage.open();

  function updateNow() {
    const t=byPath.get(state.currentPath);
    $('nowTitle').textContent=t?.title || state.currentPath?.split('\\').pop() || tr("未在播放");
    $('nowMeta').textContent=credit(t?.artist) || 'Phonograph';
    $('nowMeta').title=t?.spec?.describe || '';
    $('nowArt').innerHTML=t?art(t):icon('note');
    $('nowArt').disabled=!t;
    $('nowMore').hidden=!t;
    stage.updateTrack();
    mini.update();
    all('#list .row').forEach(el=>el.classList.toggle('playing',el.dataset.id===String(t?._index)));
  }
  function updateOutput(data) {
    const bp=data.bitPerfect;
    const active=bp && !data.resumable && data.state!=='Stopped';
    const asio=active?bp.backend==='Asio':state.asioInfo?.active;
    const mode=asio?'ASIO':(active?bp.exclusiveMode:state.exclusivePreferred)?tr("WASAPI 独占"):tr("WASAPI 共享");
    $('outText').textContent=active && bp.isNativeDsd?'ASIO · Native':active && bp.isDop?(asio?'ASIO · DoP':tr("独占 · DoP")):mode;
    $('btnOutput').title=active?audioDescription(bp.explain):tr("选择音频输出");
    $('outputMode').textContent=mode;
    $('prefMode').textContent=$('outText').textContent;
    $('prefDevice').textContent=active && bp.deviceName || (asio?state.asioInfo?.current:
      state.devices.find(d=>state.deviceId?d.id===state.deviceId:d.isDefault)?.name) || tr("系统默认设备");
    $('outDetail').hidden=!active;
    $('signalPath').hidden=!active;
    $('signalStatus').textContent=active?(bp.isNativeDsd?tr("Native DSD 直通"):bp.isDop?tr("DoP 直通"):bp.isBitPerfect?tr("软件路径位完美"):tr("PCM 输出")):'';
    $('signalStatus').classList.toggle('on',!!active && bp.isBitPerfect);
    const source=data.spec;
    $('sourceFormat').textContent=source?.kind==='Lossless'?
      (source.sampleRate/1000)+' kHz · '+source.bitDepth+(" "+tr("位 ·")+" ")+source.channels+(" "+tr("声道")):source?.describe || '';
    $('targetLabel').textContent=bp?.exclusiveMode?tr("驱动"):tr("混音");
    $('targetFormat').textContent=audioDescription(bp?.outputFormat) || '';
    const fallback=$('dopFallback');
    fallback.hidden=!(active && bp.sourceIsDsd && !bp.isNativeDsd && (bp.nativeReason || bp.dopReason));
    if(!fallback.hidden){
      const mult=source?.dsdMultiplier;
      const carrier=bp.dopReason && data.dopLimit && [64,128,256].includes(mult)?tr("DoP 需要 {0} kHz",mult*44100/16000):'';
      const cap=bp.dopReason==='超过所选 DoP 上限' && data.dopLimit?' DSD'+data.dopLimit:'';
      const nativeCap=bp.nativeReason==='超过所选 Native DSD 上限' && data.nativeLimit?' DSD'+data.nativeLimit:'';
      const parts=[bp.nativeReason && audioDescription(bp.nativeReason)+nativeCap,carrier,
        bp.dopReason && audioDescription(bp.dopReason)+cap];
      fallback.textContent=[...new Set(parts.filter(Boolean))].join(' · ');
    }
    $('outDiag').textContent=active?[bp.deviceName,(bp.isDop || bp.isNativeDsd)?tr("未验证 DAC 锁定"):audioDescription(bp.reason || bp.explain),
      data.asioRelayRate?(tr("缓冲")+" ")+data.asioBufferedMs+(" "+tr("ms · 欠载")+" ")+data.asioUnderrun+(document.documentElement.lang==="zh-CN"?" 次":""):''].filter(Boolean).join('\n'):'';
  }
  const seek=$('seek');
  let dragging=false;
  function timeline(seconds) {
    seconds=Math.max(0,Math.min(state.duration,seconds));
    const pct=state.duration?Math.min(1,Math.max(0,seconds/state.duration)):0;
    seek.disabled=!state.duration || state.playerState==='Stopped';
    seek.value=Math.round(pct*10000);
    seek.style.setProperty('--pos',pct*100+'%');
    $('timePos').textContent=fmtTime(seconds);
    $('timeDur').textContent=fmtTime(state.duration);
    seek.title=fmtTime(seconds)+' / '+fmtTime(state.duration);
    seek.setAttribute('aria-valuetext',seek.title);
  }
  function previewSeek(e) {
    const rect=seek.getBoundingClientRect();
    timeline((e.clientX-rect.left)/rect.width*state.duration);
    $('timePos').textContent=fmtTime(state.duration*seek.value/10000);
  }
  seek.onpointerdown=e=>{
    if(e.button!==0 || seek.disabled) return;
    e.preventDefault(); dragging=true;
    seek.setPointerCapture(e.pointerId);
    previewSeek(e);
  };
  seek.onpointermove=e=>{if(dragging)previewSeek(e);};
  seek.onpointerup=e=>{
    if(!dragging) return;
    previewSeek(e); dragging=false;
    cmd('seek',{fraction:seek.value/10000});
  };
  seek.onlostpointercapture=()=>{if(dragging){dragging=false;timeline(state.position);}};
  seek.onchange=()=>{if(!dragging)cmd('seek',{fraction:seek.value/10000});};
  const volume=$('volume'), mute=$('mute');
  let volumeTimer, lastAudible=Number(localStorage.getItem('phonograph.lastVolume')) || 20;
  function showVolume(percent) {
    const level=percent+'%';
    const glyph=percent===0?'muted':percent<50?'quiet':'volume';
    volume.value=percent;
    volume.style.setProperty('--level',level);
    volume.setAttribute('aria-valuetext',level);
    $('volumeValue').value=level;
    if(mute.dataset.icon!==glyph) {
      mute.innerHTML=icon(glyph);
      mute.dataset.icon=glyph;
    }
    mute.title=percent?tr("静音"):(tr("恢复至")+" ")+lastAudible+'%';
    mute.setAttribute('aria-label',mute.title);
    mute.setAttribute('aria-pressed',String(!percent));
    if(percent>0) lastAudible=percent;
  }
  function setVolume(percent, immediate=false) {
    percent=Math.max(0,Math.min(100,percent));
    showVolume(percent);
    clearTimeout(volumeTimer);
    const commit=()=>{
      volumeTimer=null;
      if(!percent) localStorage.setItem('phonograph.lastVolume',String(lastAudible));
      cmd('volume',{value:percent/100});
    };
    if(immediate) commit();
    else volumeTimer=setTimeout(commit,35);
  }
  volume.oninput=()=>setVolume(volume.valueAsNumber);
  mute.onclick=()=>setVolume(volume.valueAsNumber?0:lastAudible,true);
  volume.parentElement.addEventListener('wheel',e=>{
    if(e.ctrlKey || !e.deltaY) return;
    e.preventDefault();
    setVolume(volume.valueAsNumber-2*Math.sign(e.deltaY));
  },{passive:false});
  $('btnNext').onclick=()=>cmd('next');
  $('rememberPlayback').onchange=e=>cmd('rememberPlayback',{value:e.target.checked});
  $('systemMedia').onchange=e=>cmd('systemMedia',{value:e.target.checked});
  $('btnPrev').onclick=()=>cmd('prev');
  $('btnPlay').onclick=()=>{
    if(state.playerState!=='Stopped') cmd('toggle');
    else if(queuePanel.hasUpcoming) cmd('next');
    else if (state.currentPath) cmd('playPath',{path:state.currentPath});
    else play(context.items?.length?context:{name:tr("歌曲"),items:state.tracks});
  };
  $('btnShuffle').onclick=()=>cmd('setShuffle',{value:!state.shuffle});
  $('btnRepeat').onclick=()=>cmd('setRepeat',{value:{All:'One',One:'None',None:'All'}[state.repeat]});
  document.addEventListener('keydown',e=>{
    if(e.key==='Escape' && !$('menu').hidden) { e.preventDefault();hideMenu();return; }
    if(query('dialog[open]')) return;
    if(e.key==='Escape' && stage.lyricEditor.dismiss()) { e.preventDefault();return; }
    if(e.code==='Space' && e.target.closest('#lyricPanel button,#lyricOptions,.no-lyrics button')) return;
    if(e.ctrlKey && e.code==='KeyM'){
      e.preventDefault();if(!e.repeat)mini.visible?mini.close():mini.open();return;
    }
    if(mini.visible && (e.key==='Escape' || (e.ctrlKey && ['KeyF','KeyI'].includes(e.code)))) {
      e.preventDefault();mini.close();return;
    }
    if(e.key==='Escape' && !$('queue').hidden) { queuePanel.close(); return; }
    if(e.ctrlKey && e.code==='KeyI') {
      e.preventDefault();
      if(!e.repeat) stage.visible?stage.close():stage.open();
      return;
    }
    if(stage.visible && e.key==='Escape') {e.preventDefault();stage.close();return;}
    if(stage.visible && e.ctrlKey && e.code==='KeyF') stage.close();
    if(e.key==='Escape' && selecting) { e.preventDefault(); endSelection(); return; }
    if(e.ctrlKey && e.code==='KeyF') {e.preventDefault(); $('search').select(); return;}
    if(e.key==='Escape'&&state.view!=='home') { e.preventDefault(); back(); return; }
    if(['INPUT','TEXTAREA','SELECT'].includes(e.target.tagName)) return;
    if(e.code==='Space' && e.target.closest('#mute, [data-action="select"], .track-feedback, #queue button, #prefs button, #settings')) return;
    if(!mini.visible && !stage.visible && selectable(state.view) && context.items.length && e.ctrlKey && e.code==='KeyA') {
      e.preventDefault(); selectAll(); return;
    }
    if(!mini.visible && !stage.visible && selecting && e.code==='Space') {
      if(!e.target.closest('#list button, #menu button')) e.preventDefault();
      return;
    }
    if(e.code==='Space'){e.preventDefault();if(!e.repeat)$('btnPlay').click();}
    if(e.code==='ArrowLeft'||e.code==='ArrowRight'){
      e.preventDefault(); const next=e.code==='ArrowRight';
      if(e.ctrlKey) cmd(next?'next':'prev');
      else cmd('seek',{seconds:Math.max(0,state.position+(next?5:-5))});
    }
  });

  function readDsdChoices(){
    const mode=$('dsdMode').disabled?'pcm':$('dsdMode').value;
    return {
      nativeLimit:$('backend').value==='asio' && ['native','auto'].includes(mode)?Number($('nativeLimit').value):0,
      dopLimit:['dop','auto'].includes(mode)?Number($('dopLimit').value):0
    };
  }
  function updateDsd(reset=false){
    const backend=$('backend').value, id=$('device').value, driver=backend+':'+id;
    const available=backend!=='shared' && id && $('bitPerfect').checked;
    const savedDop=state.dopDevice===driver?state.dopLimit:0;
    const savedNative=backend==='asio' && state.nativeDevice===driver?state.nativeLimit:0;
    const mode=$('dsdMode');
    for(const opt of mode.options){
      if(['native','auto'].includes(opt.value)) opt.hidden=opt.disabled=backend!=='asio';
    }
    mode.disabled=!available;
    if(!available || reset){
      mode.value=!available?'pcm':savedNative?(savedDop?'auto':'native'):savedDop?'dop':'pcm';
      $('nativeLimit').value=String(savedNative || 64);
      $('dopLimit').value=String(savedDop || 64);
      $('confirmDop').checked=false;
    }
    const {nativeLimit,dopLimit}=readDsdChoices();
    $('nativeLimitRow').hidden=!nativeLimit;
    $('dopLimitRow').hidden=!dopLimit;
    const confirm=nativeLimit>savedNative || dopLimit>savedDop;
    $('dopConsent').hidden=!confirm;
    $('applyOutput').disabled=(backend==='asio' && !id) || (confirm && !$('confirmDop').checked);
    $('dopHelp').textContent=!available?tr("直通需开启位完美，并指定 ASIO 驱动或 WASAPI 独占设备。"):
      backend==='asio'?tr("请分别确认驱动的 Native 和 DoP 上限。自动模式先尝试 Native，再尝试 DoP。直通需要 100% 音量，条件不满足时转为 PCM。"):
      !dopLimit?tr("双声道 DSF 和未压缩 DFF 可选 DoP 直通。请按解码器支持的最高 DoP 规格选择。"):
      (tr("最高载波")+" ")+(dopLimit*44.1/16)+(" "+tr("kHz。直通需 100% 音量，调低音量或格式不匹配时转为 PCM。设备若无法识别 DoP 可能产生噪声，首次使用请先断开耳机。"));
  }
  for(const key of ['dsdMode','nativeLimit','dopLimit']){
    $(key).onchange=()=>{ $('confirmDop').checked=false; updateDsd(); };
  }
  $('confirmDop').onchange=()=>updateDsd();
  $('bitPerfect').onchange=()=>updateDsd(true);
  function renderDevices(){
    const asio=$('backend').value==='asio';
    const choices=asio?(state.asioInfo?.list || []).map(d=>[d.name,d.name]):
      [['',tr("系统默认设备")],...state.devices.map(d=>[d.id,d.name])];
    $('deviceLabel').textContent=asio?tr("ASIO 驱动"):tr("输出设备");
    $('device').replaceChildren(...choices.map(([id,name])=>new Option(name,id)));
    const id=asio?state.asioInfo?.current:state.deviceId;
    if(id && choices.some(([key])=>key===id)) $('device').value=id;
    if(!choices.length) $('device').append(new Option(tr("未找到可用的驱动"),''));
    $('applyOutput').disabled=!choices.length;
    $('device').onchange();
  }
  $('device').onchange=()=>{
    updateDsd(true);
    const device=state.devices.find(d=>$('device').value?d.id===$('device').value:d.isDefault);
    $('deviceInfo').textContent=$('backend').value==='asio'?tr("播放时直接使用所选驱动。"):
      !device?tr("未获取到设备信息。"):$('backend').value==='shared'?(tr("系统混音 ·")+" ")+device.mixFormat:device.describe;
  };
  $('backend').onchange=renderDevices;
  setupOutputHelp($('outputModal'));
  $('btnOutput').onclick=()=>{
    $('backend').value=state.asioInfo?.active?'asio':state.exclusivePreferred?'exclusive':'shared';
    $('bitPerfect').checked=state.bitPerfectMode;
    renderDevices(); $('outputModal').showModal();
  };
  $('applyOutput').onclick=()=>{
    cmd('configureOutput',{mode:$('backend').value,id:$('device').value,bitPerfect:$('bitPerfect').checked,
      ...readDsdChoices()});
    $('outputModal').close();
  };
  function scanStarted(){
    pendingScan=true;
    $('btnScan').disabled=true;
    $('prefCount').textContent=tr("正在扫描…");
    if(!state.tracks.length && state.view==='home')render();
  }
  $('btnScan').onclick=()=>{scanStarted();cmd('scan');};
  $('librarySourceCheck').onclick=()=>cmd('sourceCheck',{scope:'library'});
  $('addRoot').onclick=()=>cmd('pickRoot');
  function showRoots(roots) {
    state.roots=roots;
    $('roots').dataset.empty=tr("还没有音乐文件夹");
    $('roots').replaceChildren(...roots.map(path=>{
      const el=document.createElement('div');
      el.className='actions';
      el.innerHTML='<span class="flex">'+esc(path)+'</span>'+small('removeRoot',tr("移除文件夹，不删除文件"),'close');
      el.querySelector('button').onclick=()=>cmd('removeRoot',{path});
      return el;
    }));
    $('btnScan').disabled=!roots.length;
  }
  $('btnSaveCss').onclick=()=>cmd('saveCustomCss',{css:$('customCss').value});
  $('btnOpenConfig').onclick=()=>cmd('openConfigFolder');
  $('btnOpenPlugins').onclick=()=>cmd('openPluginFolder');
  $('bgOpacity').oninput=()=>previewBackground($('bgOpacity').value/100);
  $('btnApplyBg').onclick=()=>cmd('setBackground',{path:$('bgPath').value.trim(),opacity:$('bgOpacity').value/100});
  $('btnClearBg').onclick=()=>cmd('setBackground',{path:''});
  all('dialog').forEach(d=>d.addEventListener('click',e=>{
    const r=d.getBoundingClientRect();
    if(e.target===d && (e.clientX<r.left || e.clientX>r.right || e.clientY<r.top || e.clientY>r.bottom)) d.close();
  }));
  let initialTheme;
  let libraryRevision=0, incoming=[], keepShelf=false;
  function loadLibrary(offset=0,refresh=false) {
    if(!offset){libraryRevision++;incoming=[];keepShelf=refresh;}
    cmd('library',{offset,limit:1000,revision:libraryRevision});
  }
  function route(type,data) {
    // Only translate host status fields. Lyrics, tags, names and user prompts are data.
    if (type==='notice' || type==='error' || type==='sourceCheckError')
      data.text=data.text?.startsWith('DoP 未开启，改用 PCM · ') || data.text?.startsWith('音频读取失败 · ') ||
        data.text?.endsWith(' · 此 DFF 使用 DST 压缩，暂不支持播放')
        ?audioDescription(data.text):tr(data.text);
    if (typeof data.error==='string')data.error=tr(data.error);
    if (type==='analysis' || type==='modelStatus')data.message=tr(data.message);
    if (type==='lyrics' && data.source)data.source=tr(data.source);
    switch(type){
      case 'init': {
        if(data.appVersion){
          $('appVersion').textContent='Phonograph '+data.appVersion;
          $('appVersion').hidden=false;
        }
        state.fromCache=data.fromCache;
        state.sourceCheck=data.sourceCheck===true;
        $('librarySourceCheck').hidden=$('songSourceCheck').hidden=!state.sourceCheck;
        state.tagMerges=data.tagMerges || [];
        stage.lyricEditor.folder(data.lyricsFolder);
        $('rememberPlayback').checked=data.rememberPlayback;
        $('systemMedia').checked=data.systemMedia;
        state.collection={playlists:[],history:[],favorites:[],ratings:{},...data.collection};
        online.init();
        settingsPage.syncFeedback();
        genres.init();
        showRoots(data.roots || []);
        // The native frame and the analyzer read the saved profile too. Prefer it
        // over a stale WebView cache when a profile is restored or edited.
        let name=data.theme;
        if(!name){
          try { name=localStorage.getItem('phonograph.theme.v2'); } catch {}
          name ||= 'light';
        }
        $('theme').value=name;
        settingsPage.syncTheme();
        initialTheme=applyTheme(name);
        $('customCss').title=data.customCssPath || '';
        state.backgroundPath=data.backgroundPath;
        $('bgPath').value=data.backgroundPath || '';
        setBackground(data.backgroundImage,data.backgroundOpacity);
        loadLibrary();
        analysis.sync();
        if(data.scanning)scanStarted();
        else if(!data.trackCount && data.roots?.length && !pendingScan) {pendingScan=true;cmd('scan');}
        break;
      }
      case 'tagMergesSaved': tags.saved(data);break;
      case 'trackArtistsSaved': artistEditor.saved(data);break;
      case 'detailsReady': loadLibrary(0,true);break;
      case 'library':
        if(data.revision!=null && data.revision!==libraryRevision)return false;
        if(!data.offset)incoming=[];
        incoming.push(...data.items);
        if(data.items.length && incoming.length<data.total) loadLibrary(incoming.length);
        else {
          state.tracks=incoming;
          indexTracks(keepShelf);
          if(window.returnToLanguage){
            window.returnToLanguage=false;
            settingsPage.open('prefAppearance');
            $('language').focus({preventScroll:true});
          }
          // Hidden WebViews may suspend requestAnimationFrame until revealed.
          initialTheme?.then(()=>cmd('viewReady'));
          initialTheme=null;
        }
        break;
      case 'state': {
        songDetails.tick(data);
        const playbackChanged=data.state!==state.playerState;
        const changed=data.path!==state.currentPath;
        const modeChanged=state.shuffle!==data.shuffle || state.repeat!==data.repeat;
        Object.assign(state,data,{currentPath:data.path,playerState:data.state});
        moodFeedback.tick(data);
        if(changed){dragging=false;updateNow();}
        online.tick();
        if(!dragging) timeline(state.position);
        if(!dragging && data.seeking) $('timePos').textContent='…';
        const playing=data.state==='Playing';
        const symbol=(el,name)=>{ if(el.dataset.icon!==name){el.innerHTML=icon(name); el.dataset.icon=name;} };
        symbol($('btnPlay'),playing?'pause':'play');
        $('btnPlay').title=playing?tr("暂停 · 空格"):data.resumable?(tr("从")+" ")+fmtTime(data.position)+(" "+tr("继续 · 空格")):tr("播放 · 空格");
        $('btnShuffle').classList.toggle('on',data.shuffle);
        $('btnRepeat').classList.toggle('on',data.repeat!=='None');
        $('btnRepeat').classList.toggle('one',data.repeat==='One');
        $('btnRepeat').title=repeats[data.repeat];
        if((modeChanged || playbackChanged) && !$('queue').hidden)cmd('queue');
        if(!volumeTimer && !volume.matches(':active')) showVolume(Math.round(data.volume*100));
        updateOutput(data);
        stage.tick();
        break;
      }
      case 'trackLoaded': {
        moodFeedback.loaded(data);
        dragging=false;
        state.currentPath=data.path;
        state.duration=data.duration;
        updateNow();
        online.tick();
        const c=state.collection;
        queuePanel.record(data.path);
        c.history=[data.path,...c.history.filter(p=>p!==data.path)].slice(0,150);
        if(data.playlistId) c.listHistory=[data.playlistId,...(c.listHistory || []).filter(id=>id!==data.playlistId)].slice(0,25);
        save();
        if(['home','recent'].includes(state.view)) render();
        if(!$('queue').hidden) cmd('queue');
        break;
      }
      case 'lyrics': stage.lyricEditor.receive(data); break;
      case 'lyricExported': stage.lyricEditor.exported(data);break;
      case 'lyricsFolder': stage.lyricEditor.folder(data.folder,true);break;
      case 'online': online.receive(data); break;
      case 'coverSaved': if(!online.saved(data))covers.saved(data); break;
      case 'queue': queuePanel.update(data); break;
      case 'devices': state.devices=data.list; if($('outputModal').open)renderDevices(); break;
      case 'asio': state.asioInfo=data; updateOutput(state); break;
      case 'plugins': loadPlugins(data.list); break;
      case 'customCss': $('customCss').value=data.css;applyCustomCss(data.css);break;
      case 'background':
        state.backgroundPath=data.path; $('bgPath').value=data.path || '';
        setBackground(data.url,data.opacity); break;
      case 'roots':
        showRoots(data.roots);
        if(data.roots.length) scanStarted();
        else { pendingScan=false;loadLibrary();analysis.sync(); }
        break;
      case 'scanProgress':
        $('trackCount').textContent=data.done?tr("整理中"):data.parsed+'/'+data.found;
        $('prefCount').textContent=$('trackCount').textContent;
        if($('welcomeDetail'))$('welcomeDetail').textContent=(tr("已读取")+" ")+data.parsed+(" "+tr("首，发现")+" ")+data.found+(" "+tr("个文件"));
        break;
      case 'scanDone': pendingScan=false;$('btnScan').disabled=!state.roots.length;loadLibrary();analysis.sync();break;
      case 'analysis': analysis.receive(data);songDetails.analysisChanged(data);break;
      case 'listeningStats': songDetails.receive(data);break;
      case 'modelStatus': requests.status(data);break;
      case 'modelReply': requests.reply(data);break;
      case 'languageError':
        all('.language-picker').forEach(el=>{el.disabled=false;el.value=document.documentElement.lang;});
        try{sessionStorage.removeItem('phonograph.language.return');}catch{}
        toast(tr("无法保存语言设置"),'bad');break;
      case 'sourceCheckError':
        if($('songDetails').open){
          $('songSourceError').textContent=data.text;
          $('songSourceError').hidden=false;
        } else toast(data.text,'bad');
        break;
      case 'notice': toast(data.text);break;
      case 'error':
        if(pendingScan){pendingScan=false;$('btnScan').disabled=!state.roots.length;
          $('prefCount').textContent=$('trackCount').textContent=tr("{0} 首",state.tracks.length);
          if($('welcomeDetail'))render();}
        toast(data.text,'bad');break;
    }
  }
  window.phonograph.applyBackground=window.phonograph.setBackground=setBackground;
  if(window.chrome?.webview) {
    window.chrome.webview.addEventListener('message',e=>{
      const msg=typeof e.data==='string'?JSON.parse(e.data):e.data;
      if(route(msg.type,msg.data || {})!==false)emit(msg.type,msg.data || {});
    });
    cmd('init');
    cmd('modelStatus');
  } else render();
})();
