// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
'use strict';
var tr=globalThis.tr || require('./locale.js');

// Local, deterministic translation into a partial smart rule. A missing field is
// deliberately different from an explicit "不限". The caller owns the preview.
const requestParser=(()=>{
  const normalize=s=>s.normalize('NFKC').toLowerCase().trim().replace(/[‐‑–—]/g,'-').replace(/\s+/g,'');
  const digit=c=>'零一二三四五六七八九'.indexOf(c);
  function number(word){
    const s=word.replaceAll('两','二').replaceAll('〇','零');
    if(/^\d+$/.test(s))return Number(s);
    if(s==='百')return 100;
    if(s.length===1 && digit(s)>=0)return digit(s);
    // "两三首" is an approximation, not twenty-three.
    const m=s.match(/^(?:([一二三四五六七八九])百零?)?(?:([一二三四五六七八九]?)十)?([一二三四五六七八九])?$/);
    if(!m)return NaN;
    const hundreds=m[1]?digit(m[1])*100:0;
    const tens=m[2]===undefined?0:(m[2]?digit(m[2]):1)*10;
    return hundreds+tens+(m[3]?digit(m[3]):0);
  }
  const moods=[
    ['relaxed',/(?:别|不要|不)太?吵|放松|轻松|舒缓|舒适|安静|宁静|平静|静谧|悠闲|惬意|慵懒|助眠|睡前|入睡|减压|解压|(?<![a-z])chill(?![a-z])/g],
    ['sad',/伤感|悲伤|悲情|悲凉|哀伤|哀愁|忧伤|忧郁|感伤|伤心|难过|催泪|心碎|失落|惆怅|(?<![a-z])emo(?![a-z])/g],
    ['happy',/欢快|欢乐|开心|快乐|愉快|喜悦|轻快|活泼|欢脱|明快|俏皮|欢欣/g],
    ['positive',/积极|正能量|励志|振作|振奋|鼓舞|打起精神|打起鸡血|提振|元气|充满希望|重拾信心|充满活力|有动力|乐观|向上/g],
    ['aggressive',/激烈|热血|高燃|燃起来|燃一?点|燃的|激情|激昂|强劲|劲爆|狂野|炸裂|动感|很燃|超燃/g]
  ];
  const styles=[
    ['日摇','日系摇滚','日本摇滚','日语摇滚','日式摇滚','j-rock','jrock'],
    ['摇滚','rock','ロック','搖滾','록'],['J-Pop','jpop','日系流行','日语流行','日本流行'],
    ['K-Pop','kpop','韩语流行','韩国流行'],['C-Pop','cpop','华语流行'],
    ['流行','pop','ポップス','팝'],['爵士','jazz','ジャズ','재즈'],['古典','classical','クラシック','클래식'],['电子','electronic','電子','エレクトロニック','일렉트로닉'],
    ['动漫','动画','二次元','anime'],['嘻哈','hiphop','hip-hop'],['说唱','rap'],
    ['纯音乐','instrumental'],['金属','metal'],['民谣','folk'],['蓝调','blues'],
    ['乡村','country'],['原声带','ost','soundtrack'],['未分类','没有风格标签','未分類','uncategorized','미분류']
  ];
  function negative(before,after){
    return /(?:不要|不想|别|不喜欢|排除|去掉|跳过|除了|避免|避开|不能|没有|不)(?:给我|只|听|再|想|来|放|选|要|让我|让人|那种|有|过于|太|那么|特别|很|偏|是|带|的|些|点){0,6}$/.test(before)
      || /^(?:的|歌曲|音乐|曲风|歌|都|就|也|版|先){0,4}(?:不要|别放|别来|不听|排除|跳过|去掉)/.test(after);
  }
  function scanMoods(s,fields,note){
    const hits=[];
    let excluded=false;
    for(const [key,pattern] of moods){
      for(const m of s.matchAll(pattern)){
        const before=s.slice(0,m.index),after=s.slice(m.index+m[0].length);
        if(/(?:心情|我(?:今天|现在)?)(?:非常|很|特别|有些|有点|挺|比较|感到)?$/.test(before) && /想听|让我|来点|来些/.test(after))continue;
        if(negative(before,after)){
          excluded=true;
          note(tr("暂不支持排除特定听感，这一项未加入。"));
        }
        else hits.push({index:m.index,key});
      }
    }
    hits.sort((a,b)=>a.index-b.index);
    const keys=[...new Set(hits.map(h=>h.key))];
    if(keys.length>2)note(tr("一次最多组合两种听感，请在条件里选择。"));
    else if(keys.length===2 && /或|二选一|哪种都行/.test(s.slice(hits[0].index,hits.at(-1).index)))
      note(tr("听感组合需同时满足，请选择一种或调整条件。"));
    else if(keys.length)fields.moods=keys;
    else if(!excluded){
      const scenes=[
        ['relaxed',/夜归|深夜|独处|看书|阅读|冥想|午休|被安慰|静下心/,tr("放松")],
        ['positive',/早起|起床|提神|打气|加油鼓劲/,tr("积极")],
        ['aggressive',/健身|撸铁|冲刺|力量训练/,tr("激烈")]
      ].filter(([,re])=>re.test(s));
      if(scenes.length===1){
        const [key,re,label]=scenes[0],m=s.match(re);
        if(!negative(s.slice(0,m.index),s.slice(m.index+m[0].length))){
          fields.moods=[key];
          note(tr("根据「")+tr(m[0])+tr("」推测你想听")+label+tr("的歌，可在下一步调整。"));
        }
      }
    }
  }

  // Exact local matches only. Resolve overlapping names before looking for
  // moods or numbers so an artist name does not become a second instruction.
  function matchArtists(text,names){
    const raw=text.normalize('NFKC').toLowerCase().replace(/[‐‑–—]/g,'-').trim();
    const notes=[],artists=[],s=normalize(raw);
    // Preserve word boundaries until the multilingual rules run. Keep indices in
    // UTF-16 units so names with non-BMP characters are masked correctly too.
    const offsets=[];
    for(let j=0;j<raw.length;j++)if(!/\s/.test(raw[j]))offsets.push(j);
    const spaced=raw.split('');
    const known=new Map();
    for(const name of names){
      if(!name || name==='未知艺术家')continue;
      const key=normalize(name);
      if(key.length>=2 && !/^\d+$/.test(key) && s.includes(key))known.set(key,name);
    }
    let masked=s;
    for(const key of [...known.keys()].sort((a,b)=>b.length-a.length)){
      const i=masked.indexOf(key);
      if(i<0)continue;
      const before=masked.slice(0,i),after=masked.slice(i+key.length);
      const start=offsets[i],end=offsets[i+key.length-1]+1;
      if(/^[a-z0-9]/.test(key) && /[a-z0-9]$/.test(raw.slice(0,start)) ||
        /[a-z0-9]$/.test(key) && /^[a-z0-9]/.test(raw.slice(end)))continue;
      const lead=raw.slice(0,start);
      if(!/^(?:的|演唱|唱的|和|、|与|與|の曲|の歌|의곡|의노래|[,。]|$)/.test(after) &&
        !/(?:听|聽|选|選|放|来|來|歌手|艺术家|藝人|和|与|與|、)$/.test(before) &&
        !/\b(?:by|artist|from)\s+$/.test(lead))continue;
      if(negative(before,after)||/\b(?:no|not|without|except|skip|exclude)\s+(?:(?:songs |tracks )?by )?$/.test(lead)){
        notes.push(tr("暂不支持排除指定艺术家，这一项未加入。"));
      }else if(!artists.includes(known.get(key)))artists.push(known.get(key));
      masked=before+','.repeat(key.length)+after;
      spaced.fill(',',start,end);
    }
    return {artists,notes,masked,spaced:spaced.join('')};
  }

  // Translate supported predicates only, never library labels or saved prompts.
  // The same parser below enforces limits, exclusions and conflict handling.
  function localSyntax(raw){
    const traditional={
      來:'来',適:'适',鬆:'松',傷:'伤',隨:'随',機:'机',選:'选',搖:'摇',滾:'滚',
      聽:'听',過:'过',現:'现',場:'场',從:'从',沒:'没',兩:'两',歡:'欢',輕:'轻',
      別:'别',複:'复',靜:'静',書:'书',積:'积',極:'极',評:'评',級:'级',點:'点',
      顆:'颗',週:'周',個:'个',無:'无',專:'专',輯:'辑',語:'语',樂:'乐',時:'时',
      還:'还',簡:'简',單:'单',種:'种',曆:'历',勵:'励',隻:'只',與:'与',愛:'爱',
      緩:'缓',寧:'宁',憂:'忧',鬱:'郁',難:'难',開:'开',奮:'奋',區:'区'
    };
    return raw
      .replace(/藝人|藝術家/g,'艺术家')
      .replace(/[\u3400-\u9fff]/g,c=>traditional[c]||c)
      .replace(/\b(?:max(?:imum)?|up to|at most)?\s*(\d+)\s+(?:songs?\s+|tracks?\s+)?per artist\b|(?:各?アーティスト(?:ごとに|につき)?|(?:가수|아티스트)당)\s*(?:最大|최대)?\s*(\d+)\s*[曲곡]/g,
        (_,n,m)=>'每位最多'+(n||m)+'首')
      .replace(/\bno repeat artists?\b|アーティストの重複なし|아티스트\s*중복\s*없이/g,'歌手别重复')
      .replace(/\b(?:skip|exclude|avoid|omit)(?: songs played in)? (?:the )?(?:last |past )?(\d+) days?\b|(?:過去|过去|直近|最近|최근)\s*(\d+)\s*(?:日間?|일)(?:以内|간)?\s*(?:を|の曲を|に聴いた曲を|재생한\s*곡)?\s*(?:除外|제외)/g,
        (_,n,m)=>'排除近'+(n||m)+'天')
      .replace(/\b(?:skip|no|exclude|without|avoid) live(?: tracks?| versions?| songs?)?\b|ライブ(?:版|音源)?(?:を)?(?:なし|除外)|라이브\s*(?:버전\s*)?제외/g,'跳过现场版')
      .replace(/\b([1-5])[- ]stars?(?: or (?:more|higher|above))?\b|(?:星|별)\s*([1-5])(?:개)?\s*(?:以上|이상)?/g,(_,n,m)=>(n||m)+'星')
      .replace(/\b(\d+)(?= (?:[a-z-]+ ){0,5}(?:tracks?|songs?|favou?rites?)\b)/g,'$1首')
      .replace(/(\d+)\s*곡/g,'$1首')
      .replace(/\b(?:no|not|without|exclude|skip)\b/g,'不要')
      .replace(/\b(?:random(?:ly)?|shuffle)\b|ランダム|무작위|랜덤/g,'随机')
      .replace(/\bleast recent(?:ly played)?\b|久しぶり|오래\s*안\s*들(?:은|었던)/g,'很久没听')
      .replace(/\bfavou?rites?\b|お気に入り|즐겨찾기/g,'收藏')
      .replace(/\b(?:relaxed|relaxing|quiet|calm|chill|peaceful)\b|リラックス|静かな|穏やか|편안|조용|차분/g,'放松')
      .replace(/\b(?:sad|melancholy|melancholic)\b|切な|悲し|슬프|슬픈|슬픔/g,'伤感')
      .replace(/\b(?:happy|cheerful|upbeat)\b|楽しい|楽しく|明るい|즐겁|즐거|신나는/g,'欢快')
      .replace(/\b(?:positive|uplifting|motivating)\b|前向き|긍정적/g,'积极')
      .replace(/\b(?:intense|aggressive|energetic)\b|激しい|激しめ|강렬|격렬/g,'激烈')
      .replace(/\bworkouts?\b|運動|운동/g,'健身')
      .replace(/\bor\b|または|또는/g,'或')
      // Keep English words apart while leaving "不要rock" intact for negative().
      .replace(/(?<=[a-z0-9])\s+(?=[a-z0-9])/g,',')
      .replace(/\s+/g,'');
  }

  // Match the longest literal label first, so J-Pop is not also treated as Pop.
  // Library labels are data, never part of a regular expression.
  function scanGenres(s,names,fields,note,exact=false){
    const known=new Map(names.filter(x=>typeof x==='string' && x.trim()).map(x=>[normalize(x),x]));
    const dictionary=new Map(known);
    for(const group of styles){
      const terms=group.map(normalize);
      const preferred=terms.map(term=>known.get(term)).find(Boolean) || (!known.size?group[0]:null);
      for(const term of terms)if(!known.has(term))dictionary.set(term,preferred);
    }
    const rock=styles[1].map(name=>known.get(normalize(name))).find(Boolean);
    const tokens=[...dictionary.keys()].filter(k=>exact?k===s:s.includes(k)).sort((a,b)=>b.length-a.length);
    const hits=[];
    for(let i=0;i<s.length;i++){
      const term=tokens.find(k=>s.startsWith(k,i) &&
        !(/[a-z0-9]/.test(s[i-1] || '') && /^[a-z0-9]/.test(k)) &&
        !(/[a-z0-9]$/.test(k) && /[a-z0-9]/.test(s[i+k.length] || '')));
      if(!term)continue;
      const name=dictionary.get(term);
      if(negative(s.slice(0,i),s.slice(i+term.length)))note(tr("暂不支持排除风格，这一项未加入。"));
      else if(name)hits.push(name);
      else if(styles[0].includes(term) && rock){
        hits.push(rock);
        note(tr("曲库缺少日摇标签，先按摇滚筛选，无法确认语种。"));
      }else note(tr("曲库中没有对应的风格标签，这一项未加入。"));
      i+=term.length-1;
    }
    const unique=[...new Set(hits)];
    if(unique.length>6)note(tr("最多选六种风格，请在条件里选择。"));
    else if(unique.length)fields.genres=unique;
  }
  function parse(text,genreNames=[],artistNames=[]){
    const fields={},notes=[];
    const note=t=>{if(!notes.includes(t))notes.push(t);};
    if(typeof text!=='string'||!text.trim())return {fields,notes:[tr("先输入想听的歌。")]};
    if(text.length>2000)return {fields,notes:[tr("这句话有点长，请用更短的描述。")]};
    const match=matchArtists(text.replace(/[\r\n]+/g,','),artistNames);
    if(match.artists.length)fields.artists=match.artists;
    match.notes.forEach(note);
    const s=localSyntax(match.spaced).replace(/[。；;!?！？]/g,',');
    const conflict=new Set();
    function set(key,value){
      if(conflict.has(key))return;
      if(key in fields && fields[key]!==value){
        conflict.add(key);
        delete fields[key];
        note(tr("同一条件有多个不同要求，请在预览时确认。"));
      }else fields[key]=value;
    }
    function bounded(key,n,min,max,message){
      if(Number.isInteger(n) && n>=min && n<=max)set(key,n);
      else note(message);
    }
    const numeric=s.replace(/[零〇一二三四五六七八九十百两]+(?=个?(?:[首曲颗星天周月年日分]|小时|星期))/g,word=>{
      const value=number(word);
      if(!Number.isFinite(value))note(tr("有些数字不够明确，可以改用阿拉伯数字。"));
      return String(value);
    });
    for(const clause of numeric.split(',')){
      // Strip artist quotas before looking for a playlist length.
      let rest=clause.replace(/(?:歌手|艺人|艺术家|乐队|每个?人|每位|同[1一]个人)(?:的歌曲|的歌|的作品)?(?:各|都|上限|只能|只|最多|至多|不超过|不能超过|不要超过|别超过|不得超过|限制|选|放|来|给|保留|留|在|为|要|限|出|挑|听|有|不多于|不超|≤|<=){0,5}(\d+)首/g,(_,v)=>{
        bounded('perArtist',Number(v),1,100,tr("每位艺术家可选 1 到 100 首，或选择不限。"));
        return ',';
      });
      if(/(?:歌手|艺人|艺术家|乐队)(?:都|先)?(?:别|不要|不)重复|(?:不要|不想要|别)重复的?(?:歌手|艺人|艺术家|乐队)/.test(rest))set('perArtist',1);
      if(/(?:歌手|艺人|艺术家|乐队)(?:数量|首数|的歌|上限)?不限|不限(?:制)?(?:歌手|艺人|艺术家|乐队)/.test(rest))set('perArtist',0);
      for(const m of rest.matchAll(/(\d+)(?:首|曲(?!风))/g)){
        if(/(?:到|至|[-~.]|不要|别来|至少)$/.test(rest.slice(0,m.index)))note(tr("请指定一个明确的歌曲数量。"));
        else bounded('limit',Number(m[1]),1,100,tr("歌曲数量支持 1 到 100 首。"));
      }
      for(const m of rest.matchAll(/(\d+)颗?星(?!期)(?:级)?|(?:评分|星级)(?:为|至少|不低于|大于等于|以上|>=|≥|超过|高于|大于|>|低于|小于|不超过|至多)?(\d+)分?/g)){
        const before=rest.slice(0,m.index),after=rest.slice(m.index+m[0].length);
        if(/^(?:及?以下|以内)/.test(after)||/(?:低于|小于|不超过|至多|<)$/.test(before.replace(/不低于$/,''))||/(?:不超过|至多|小于|^(?:评分|星级)低于)/.test(m[0])||negative(before,after))
          note(tr("只支持按最低星级筛选，这一项未加入。"));
        else{
          const strict=/(?:高于|超过|大于|>)$/.test(before)||/(?:高于|超过|大于(?!等于)|>(?!=))/.test(m[0]);
          bounded('rating',Number(m[1]||m[2])+Number(strict),1,5,tr("最低星级支持 1 到 5 星。"));
        }
      }
      if(/(?:评分|星级)不限|不限(?:评分|星级)/.test(rest))set('rating',0);

      if(/(?:不限|不只|不限于|不限制|不要只)(?:于|听|选|看|是否)?(?:我的|已)?收藏|收藏不限/.test(rest))set('liked',false);
      else for(const m of rest.matchAll(/收藏|红心|喜欢过的|我(?:最)?喜欢的歌/g)){
        const before=rest.slice(0,m.index),after=rest.slice(m.index+m[0].length);
        if(/(?:未|没|没有|没被)$/.test(before)||negative(before.replace(/(?:我|我的|已)$/,''),after.replace(/^过/,'')))
          note(tr("暂不支持排除已收藏的歌曲。"));
        else set('liked',true);
      }
      for(const m of rest.matchAll(/现场(?:版|录音)?|演唱会(?:版)?|(?<![a-z])live(?![a-z])(?:版)?/g)){
        const before=rest.slice(0,m.index),after=rest.slice(m.index+m[0].length);
        if(negative(before,after)||/(?:过滤|剔除|跳过|去除|不含|非|排除掉)$/.test(before))set('excludeLive',true);
        else if(/^(?:也|都)?(?:行|可以|不限|没关系)/.test(after))set('excludeLive',false);
        else note(tr("支持跳过现场版，暂时不能只选现场版。"));
      }
      for(const [order,pattern] of [
        ['random',/随机|随便(?:来|挑|选|放)|打乱/],
        ['oldest',/(?:很久|好久|许久|久|长时间)(?:都)?(?:没|未)(?:有)?(?:听|放|播)|最久没听|优先没听过/],
        ['taste',/为我推荐|按(?:照)?我(?:的)?(?:偏好|喜好|口味)|为你推荐/]
      ]){
        const m=rest.match(pattern);
        if(m && !negative(rest.slice(0,m.index),rest.slice(m.index+m[0].length)))set('order',order);
      }

      rest=rest.replace(/(\d+|半)个?(天|日(?!摇|本|系|语)|星期|周|月|年|小时)/g,(match,v,unit,index)=>{
        const before=rest.slice(0,index),after=rest.slice(index+match.length);
        const excluded=/(?:不要|不放|不选|不听|别放|排除|跳过|去除|去掉|剔除|过滤)(?:过去|最近|近|前|这)?$/.test(before)
          || /^(?:之?内|以来|里|都|先|暂时|也|的|刚|我|播放|放|播|听|过|歌|歌曲){0,8}(?:未|没|不再|别|不想|不要|不重复|不放|不听|不选|排除|跳过|避免|去掉)/.test(after);
        const n=v==='半'?.5:Number(v);
        if(unit==='小时' && !excluded)return match;
        if(excluded){
          const days=n*({天:1,日:1,周:7,星期:7,月:30,年:365,小时:1/24})[unit];
          bounded('days',days,1,365,tr("排除近期播放支持 1 到 365 个整天。"));
        }else if(/听过|播放过/.test(rest))note(tr("目前只能排除最近播放的歌曲。"));
        return ',';
      });
      if(/(?:\d+|半)个?(?:小时|分钟|分半|秒钟?)|半小时|半刻钟/.test(rest))
        note(tr("暂不支持按时长选歌，可在条件里改为首数。"));
      if(/(?:排除|跳过|不重复|别重复|没听|没播)/.test(rest) && /最近|近期/.test(rest) && !fields.days)
        note(tr("要排除最近播放的歌，请写明天数。"));
    }
    scanMoods(s,fields,note);
    scanGenres(s,Array.isArray(genreNames)?genreNames:[],fields,note);
    if(/(?:日本|日语|英语|韩语|中文|英文|国语|粤语|韩文|日文)(?:的|唱的)?(?:歌曲|歌|音乐|曲子)/.test(s))
      note(tr("没有按歌曲语言筛选，语言需要另行核对。"));
    if(!Object.keys(fields).length && !notes.length)note(tr("没找到明确的条件，可以试试听感、风格或首数。"));
    return {fields,notes};
  }
  function genreLabel(name,names){
    const fields={},notes=[];
    scanGenres(normalize(name),names,fields,n=>notes.push(n),true);
    return {label:fields.genres?.[0],notes};
  }
  return {parse,matchArtists,genreLabel};
})();
if(typeof module!=='undefined' && module.exports)module.exports=requestParser;
