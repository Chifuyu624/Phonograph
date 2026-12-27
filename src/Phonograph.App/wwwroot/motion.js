// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
'use strict';
const motion = (() => {
  const key='phonograph.motion', toggle=document.getElementById('motionEnabled');
  const system=matchMedia('(prefers-reduced-motion: reduce)');
  const options=document.getElementById('motionLevel');
  const hints={gentle:tr("简短淡入淡出，减少位移"),standard:tr("平滑切换页面和菜单"),vivid:tr("转场更舒展，带轻微回弹")};
  let preference=null,level='standard';
  try {
    preference=localStorage.getItem(key);
    const saved=localStorage.getItem(key+'.level');
    if(Object.hasOwn(hints,saved))level=saved;
  } catch {}
  const active=new Map();
  function apply() {
    toggle.checked=preference===null?!system.matches:preference==='on';
    document.documentElement.classList.toggle('motion',toggle.checked);
    document.documentElement.dataset.motion=level;
    document.getElementById('motionOption').hidden=!toggle.checked;
    document.getElementById('motionHint').textContent=hints[level];
    for(const b of options.children)b.setAttribute('aria-pressed',String(level===b.value));
    for(const anim of active.values())anim.cancel();
    active.clear();
  }
  function enter(el,from,ms=195) {
    if(!el) return;
    active.get(el)?.cancel();
    if(!toggle.checked || !el.animate) return;
    if(level==='gentle' && from.opacity===undefined)return;
    const start=level==='gentle'?{opacity:Math.max(.35,from.opacity)}:from;
    const duration=level==='gentle'?Math.min(125,ms*.65):level==='vivid'?ms*1.38:ms;
    const easing=level==='vivid'?'cubic-bezier(.18,.88,.28,1.13)':'cubic-bezier(.2,.75,.24,1)';
    const anim=el.animate([start,{}],{duration,easing});
    active.set(el,anim);
    anim.oncancel=anim.onfinish=()=>{ if(active.get(el)===anim) active.delete(el); };
  }
  toggle.onchange=()=>{
    preference=toggle.checked?'on':'off';
    try {localStorage.setItem(key,preference);} catch {}
    apply();
  };
  options.onclick=e=>{
    const choice=e.target.closest('button')?.value;
    if(!Object.hasOwn(hints,choice) || choice===level)return;
    level=choice;
    try {localStorage.setItem(key+'.level',level);} catch {}
    apply();
    for(const sample of document.querySelectorAll('.theme-sample'))
      enter(sample,{opacity:.15,transform:'translateY(7px)'},240);
  };
  system.addEventListener('change',apply);
  apply();
  return {enter,get enabled(){return toggle.checked;},get gentle(){return level==='gentle';}};
})();
