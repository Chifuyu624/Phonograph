// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
'use strict';
var tr=globalThis.tr || require('./locale.js');

// Pure selection logic. Songs, user data and the clock are supplied by the caller.
const smartSelection=(()=>{
  const defaults={order:'taste',genres:[],mood:'',mood2:'',excludeLive:false,liked:false,rating:0,days:0,limit:20,perArtist:2,seed:0};
  const moodNames={relaxed:tr("放松"),aggressive:tr("激烈"),happy:tr("欢快"),positive:tr("积极"),sad:tr("伤感")};
  const requestedMoods=rule=>[...new Set([rule.mood,rule.mood2].filter(Boolean))];
  // Trial bands for the discogs-v1 worker only, not confidence percentages.
  // Positive comes from a multi-label head on a very different scale.
  const bands={
    relaxed:[.45,.55], aggressive:[.45,.60], happy:[.50,.65],
    positive:[.04,.05], sad:[.25,.35]
  };
  function support(key,score){
    if(!Object.hasOwn(bands,key) || !Number.isFinite(score) || score<0 || score>1)return 0;
    const [weak,strong]=bands[key];
    return score>=strong?2:score>=weak?1:0;
  }
  // Compare only explicit opinions for the same mood. No listening history,
  // star ratings or other missing labels are treated as negative examples.
  const axes=Object.keys(moodNames);
  function vector(scores){
    if(!scores || !axes.every(k=>Number.isFinite(scores[k]) && scores[k]>=0 && scores[k]<=1))return null;
    return axes.map(k=>k==='positive'?Math.min(1,scores[k]*10):scores[k]);
  }
  const artistLabel=name=>name.trim().normalize('NFKC').toLowerCase();
  const namesOf=t=>t.artists?.length?t.artists:[t.artist || ''];
  function similarityBias(v,samples,excludeArtists){
    if(!v)return 0;
    let yes=0,no=0,y=0,n=0;
    for(const sample of samples){
      if(excludeArtists && sample.credits.some(name=>excludeArtists.includes(name)))continue;
      let distance=0;
      for(let i=0;i<v.length;i++)distance+=(v[i]-sample.v[i])**2;
      const near=Math.exp(-3*distance);
      if(sample.vote){yes+=near;y++;}else {no+=near;n++;}
    }
    return n && y?yes/y-no/n:0;
  }
  function preference(tracks,moods,collection,key){
    const rows=[],seen=new Set();
    for(const t of tracks){
      const vote=collection.moodOverrides?.[t.path]?.[key];
      if(typeof vote!=='boolean' || seen.has(t.path))continue;
      const v=vector(moods?.[t.path]);
      if(!v)continue;
      seen.add(t.path);
      rows.push({v,vote,credits:namesOf(t).map(artistLabel).filter(a=>a && a!=='未知艺术家')});
    }
    const yes=rows.filter(r=>r.vote).length;
    const artists=new Set(rows.flatMap(r=>r.credits));
    if(rows.length<6 || artists.size<3 || yes<2 || rows.length-yes<2)return null;
    // Bounded check on other artists before applying any adjustment. Re-evaluate
    // on each new batch, so undo/revisions need no separate training state.
    const step=Math.max(1,Math.ceil(rows.length/24));
    let correct=0,wrong=0,positive=false,negative=false;
    for(let i=0;i<rows.length;i+=step){
      const r=rows[i];
      if(!r.credits.length)continue;
      const prediction=similarityBias(r.v,rows,r.credits);
      if(Math.abs(prediction)<.04)continue;
      if((prediction>0)===r.vote)correct++;else wrong++;
      if(r.vote)positive=true;else negative=true;
    }
    if(!positive || !negative || correct+wrong<4 || correct<=wrong)return null;
    return scores=>similarityBias(vector(scores),rows);
  }

  // Check only descriptive markers. Titles like “Live Forever” and “Long Live”
  // contain the same word but don't identify a recording as a live performance.
  function liveMarker(value,album=false){
    if(!value)return false;
    const name=value.normalize('NFKC').trim();
    return /现场(?:版|录音|录制|演唱)|現場(?:版|錄音|錄製|演唱)|演唱[会會]|ライブ(?:版|音源|録音)/u.test(name) ||
      /\blive\s+(?:ver(?:sion)?|recording|album|session|tour|concert|(?:19|20)\d{2})\b/i.test(name) ||
      /(?:^|[([{【「\-–—~|:])\s*(?:live|现场|現場|ライブ)\s*(?:$|[)\]}】」])/i.test(name) ||
      /(?:^|[([{【「\-–—~|:])\s*live(?:\s+(?:at|from)\s+|\s*@\s*)\S/i.test(name) ||
      /[([{【「\-–—~|:]\s*live\s+(?:in|on)\s+\S/i.test(name) ||
      (album && /\blive(?:\s+in\s+|[-~].+[-~]\s+at\s+)\S/i.test(name));
  }

  // Each classifier has its own scale. Rank within the analyzed library before
  // applying other filters so a genre or favorite cannot change a song's rank.
  function moodRanking(tracks,moods,key){
    const scores=new Map(),ranks=new Map();
    if(Object.hasOwn(moodNames,key))for(const {path} of tracks){
      const value=moods?.[path]?.[key];
      if(path && Number.isFinite(value) && value>=0 && value<=1)scores.set(path,value);
    }
    const entries=[...scores].sort((a,b)=>b[1]-a[1]);
    let rank=0,strongCount=0;
    for(let i=0;i<entries.length;i++){
      if(!i || entries[i][1]!==entries[i-1][1])rank=i+1;
      ranks.set(entries[i][0],rank);
      if(support(key,entries[i][1])===2)strongCount++;
    }
    return {ranks,strongCount};
  }
  function period(date){
    const hour=date.getHours();
    return hour<6?tr("深夜"):hour<11?tr("早间"):hour<14?tr("午间"):hour<18?tr("午后"):hour<22?tr("晚间"):tr("深夜");
  }
  function record(collection,path,at){
    // Keep one timestamp per song, independent of the 300-entry history window.
    if(!collection.lastPlayed){
      collection.lastPlayed={};
      for(const row of collection.playLog || []){
        if(row.path && Number.isFinite(row.at))
          collection.lastPlayed[row.path]=Math.max(collection.lastPlayed[row.path] || 0,row.at);
      }
    }
    collection.lastPlayed[path]=at;
  }
  function seedFor(key){
    let x=2166136261;
    for(const ch of key)x=Math.imul(x^ch.charCodeAt(0),16777619);
    return ()=>{
      x^=x<<13;x^=x>>>17;x^=x<<5;
      return ((x>>>0)+1)/4294967297;
    };
  }
  function select({tracks,collection,genreKeys,moods,explain=false},rule,now=Date.now()){
    const r={...defaults,...rule};
    const criteria=requestedMoods(r).map(key=>({key,...moodRanking(tracks,moods,key),
      bias:r.order==='taste' && !r.confirmedOnly?preference(tracks,moods,collection,key):null}));
    const blend=criteria.length===2 && r.blend && !r.confirmedOnly;
    const day=new Date(now),slot=period(day);
    const random=seedFor(day.toDateString()+slot+':'+r.seed);
    const wanted=new Set(r.genres),favorites=new Set(collection.favorites);
    const artists=new Set((r.artists || []).map(artistLabel));
    const ratings=collection.ratings || {};
    const last=new Map(),habit=new Map(),familiar=new Map();
    for(const {path,at} of collection.playLog || []){
      if(!Number.isFinite(at))continue;
      last.set(path,Math.max(last.get(path)||0,at));
      if(period(new Date(at))===slot)habit.set(path,1+(habit.get(path)||0));
    }
    // A collaboration credits each artist once. Punctuation in an original
    // tag is never a separator, and missing tags don't share a quota.
    const artistKeys=t=>[...new Set(namesOf(t).map(name=>{
      const label=artistLabel(name);
      return !label || label==='未知艺术家'?'file:'+t.path:'artist:'+label;
    }))];
    for(const t of tracks){
      const visits=habit.get(t.path);
      if(!visits)continue;
      for(const key of artistKeys(t))familiar.set(key,(familiar.get(key)||0)+visits);
    }
    const candidates=[],seen=new Set(),misses=new Map();
    const cutoff=now-r.days*86400000;
    const previous=collection.lastPlayed || {};
    songs: for(const song of tracks){
      const path=song.path;
      if(!path || seen.has(path))continue;
      seen.add(path);
      let miss='';
      if(artists.size && !namesOf(song).some(name=>artists.has(artistLabel(name))))miss=tr("指定艺术家");
      const liked=favorites.has(path),rating=ratings[path] || 0;
      if(r.liked && !liked){if(miss)continue;miss=tr("仅收藏");}
      if(rating<r.rating){if(miss)continue;miss=tr("星级限制");}
      const played=Math.max(previous[path] || 0,last.get(path)||0);
      if(r.days && played && played>=cutoff){if(miss)continue;miss=tr("排除近期播放");}
      if(!explain && miss)continue;
      if(wanted.size && !genreKeys(song).some(k=>wanted.has(k))){if(miss)continue;miss=tr("风格限制");}
      if(r.excludeLive && (liveMarker(song.title) || liveMarker(song.album,true))){if(miss)continue;miss=tr("跳过现场版");}
      if(!explain && miss)continue;
      let confirmed=0,strength=0,personal=0,partial=false,missedMood=false;
      for(const {key,ranks,strongCount,bias} of criteria){
        const opinion=collection.moodOverrides?.[path]?.[key];
        if(opinion===true){confirmed++;continue;}
        const scores=moods?.[path];
        const level=opinion===false || r.confirmedOnly?0:support(key,scores?.[key]);
        const rank=ranks.get(path);
        if(!level || (level===1 && !blend)){
          if(miss || partial || !explain)continue songs;
          missedMood=true;
          miss=moodNames[key];
          continue;
        }
        if(level===1){
          // Two weak matches cannot be rescued by dropping either criterion.
          if(partial || missedMood)continue songs;
          partial=true;
        }
        if(level===2)strength+=(strongCount-rank)/strongCount;
        if(bias)personal+=bias(scores);
      }
      const credits=artistKeys(song);
      // Only tracks missing exactly one condition count towards that alternative.
      // Keep these out of the random sequence and apply the artist cap below.
      if(miss){
        if(!misses.has(miss))misses.set(miss,[]);
        misses.get(miss).push(credits);
        continue;
      }
      let weight=1;
      if(r.order==='taste'){
        const visits=credits.reduce((max,a)=>Math.max(max,familiar.get(a)||0),0);
        weight+=Math.min(3,Math.sqrt(visits))+(liked?2:0);
        if(rating)weight*=([1,.18,.45,1,1.6,2.2][rating] || 1);
        if(played)weight*=Math.max(.12,Math.min(1,(now-played)/604800000));
        // Average the automatic ranks so a second mood doesn't overpower taste.
        if(criteria.length>confirmed){
          weight*=1+2*strength/(criteria.length-confirmed);
          weight*=1+.15*personal/(criteria.length-confirmed);
        }
      }
      // Weighted sampling without replacement. Random ties also vary the "least recent" pool.
      candidates.push({song,credits,played,partial,preferred:r.order==='taste'?confirmed:0,
        priority:-Math.log(random())/weight});
    }
    candidates.sort((a,b)=>a.partial-b.partial || b.preferred-a.preferred || (r.order==='oldest'?a.played-b.played:0) || a.priority-b.priority);
    const counts=new Map(),pool=[];
    function fitsCap(credits,used){
      if(!r.perArtist)return true;
      if(credits.some(a=>used.get(a)>=r.perArtist))return false;
      for(const a of credits)used.set(a,(used.get(a)||0)+1);
      return true;
    }
    for(const entry of candidates){
      if(fitsCap(entry.credits,counts))pool.push(entry);
    }
    // Pick membership before spacing out artists. A recent track must not displace
    // an older one just because it comes from a different artist.
    const available=pool.length,items=[];
    if(pool.length>r.limit)pool.length=r.limit;
    const remaining=new Map();
    for(const x of pool)for(const a of x.credits)remaining.set(a,(remaining.get(a)||0)+1);
    let previousArtists=[];
    const different=x=>!x.credits.some(a=>previousArtists.includes(a));
    while(pool.length){
      // An artist with more than half the remaining songs needs the next slot.
      let i=pool.findIndex(x=>different(x) && x.credits.some(a=>remaining.get(a)>pool.length/2));
      if(i<0)i=pool.findIndex(different);
      if(i<0)i=0;
      const [next]=pool.splice(i,1);
      items.push(next.song);
      previousArtists=next.credits;
      for(const a of previousArtists)remaining.set(a,remaining.get(a)-1);
    }
    const result={items,available,eligible:candidates.length,slot};
    if(explain && available<r.limit){
      let best=available;
      const consider=(label,n)=>{
        // Extra songs beyond the requested size aren't a larger improvement.
        // Prefer lifting the cap to abandoning a named artist in a tie.
        n=Math.min(r.limit,n);
        if(n<=best)return;
        best=n;
        result.suggestion=tr("取消「{0}」可选 {1} 首",label,n);
      };
      consider(tr("每位首数上限"),candidates.length);
      for(const [label,extras] of misses){
        let n=available;
        const used=new Map(counts);
        for(const credits of extras)if(fitsCap(credits,used))n++;
        consider(label,n);
      }
    }
    return result;
  }
  return {defaults,moodNames,moodRanking,requestedMoods,period,record,select,bands,support,preference};
})();
if(typeof module!=='undefined' && module.exports)module.exports=smartSelection;
