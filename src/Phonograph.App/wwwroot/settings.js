// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
'use strict';

function createSettingsPage({state,stage,navigate,back,feedback,queuePanel,previewBackground,applyTheme,onReturn}){
  const $=id=>document.getElementById(id);
  const page=$('prefs'),content=$('content'),tabs=[...$('prefTabs').children];
  const panel=tab=>$(tab.getAttribute('aria-controls'));
  let last='prefLibrary',resume=null;

  const license=$('sourceLicense');
  license.ontoggle=async()=>{
    const text=license.querySelector('pre');
    if(!license.open || text.dataset.ready)return;
    try {
      const response=await fetch('GPL-3.0.txt');
      if(!response.ok)return;
      text.textContent=await response.text();
      const permission=await fetch('WINDOWS-PERMISSION.txt');
      if(permission.ok)text.textContent=(await permission.text())+'\n\n'+text.textContent;
      text.dataset.ready='1';
    } catch { /* The LICENSE file also sits beside the executable. */ }
  };

  function select(id,animate=false){
    const selected=tabs.find(tab=>panel(tab).id===id) || tabs[0];
    state.key=last=panel(selected).id;
    for(const tab of tabs){
      const active=tab===selected;
      tab.setAttribute('aria-selected',String(active));
      tab.tabIndex=active?0:-1;
      panel(tab).hidden=!active;
    }
    if(animate){
      content.scrollTop=0;
      motion.enter(panel(selected),{opacity:.2,transform:'translateY(6px)'},160);
    }
    return selected;
  }
  for(const tab of tabs)tab.onclick=()=>select(panel(tab).id,tab.tabIndex!==0);
  // Consume arrow keys inside option groups before the global seek shortcuts.
  page.addEventListener('keydown',e=>{
    const group=e.target.closest('#prefTabs,.segments,#themeOptions');
    if(!group || !e.target.matches('button') || e.ctrlKey || e.altKey)return;
    const choices=[...group.children],i=choices.indexOf(e.target);
    const next={ArrowLeft:i-1,ArrowRight:i+1,Home:0,End:choices.length-1}[e.key];
    if(next===undefined)return;
    e.stopPropagation();e.preventDefault();
    const button=choices[(next+choices.length)%choices.length];
    button.focus({preventScroll:true});
    button.click();
  });
  function open(id=last){
    if(state.view==='settings'){
      stage.close();
      select(id,id!==state.key).focus({preventScroll:true});
      return;
    }
    // Temporarily leave a rule editor without submitting it. A normal sidebar
    // navigation abandons the return path, just like any other page.
    const dialog=document.querySelector('#mixEditor[open],#mixRequest[open],#genreReview[open]');
    const focus=document.activeElement;
    if(dialog){
      const top=dialog.scrollTop;
      dialog.close('settings');
      resume=()=>{
        dialog.showModal();
        onReturn();
        dialog.scrollTop=top;
        if(dialog.contains(focus))focus.focus({preventScroll:true});
      };
    }else if(stage.visible)resume=()=>stage.open();
    navigate('settings',id);
    $('prefTabs').querySelector('[aria-selected=true]').focus({preventScroll:true});
  }
  function show(){
    const entering=page.hidden;
    page.hidden=false;
    select(state.key,entering);
    if(entering)motion.enter($('prefTabs'),{opacity:.3});
  }
  function leave(returning){
    page.hidden=true;
    $('bgPath').value=state.backgroundPath || '';
    previewBackground(state.backgroundOpacity ?? .35);
    const restore=resume;
    resume=null;
    if(returning)return restore || (()=>$('settings').focus({preventScroll:true}));
  }
  $('settings').onclick=()=>open();
  $('prefsBack').onclick=back;
  $('prefOutput').onclick=()=>$('btnOutput').click();

  const hints={
    every:tr("每首歌听够时间后问一次"),
    often:tr("至少隔 3 首，24 小时最多 3 次"),
    occasional:tr("至少隔 10 首，7 天最多 2 次")
  };
  function syncFeedback(){
    const active=feedback.enabled(),mode=feedback.frequency();
    $('moodAsk').checked=active;
    $('askOption').hidden=!active;
    $('askHint').textContent=hints[mode];
    for(const b of $('askFrequency').children)b.setAttribute('aria-pressed',String(mode===b.value));
  }
  $('moodAsk').onchange=()=>{
    queuePanel.dismissQuestion();
    feedback.setEnabled($('moodAsk').checked);
    syncFeedback();
  };
  $('askFrequency').onclick=e=>{
    const b=e.target.closest('button');
    if(!b)return;
    feedback.setFrequency(b.value);
    syncFeedback();
  };

  // Read the same palettes the player applies, with the plain picker as a
  // fallback for an unavailable preview. Never apply a theme while loading it.
  const theme=$('theme'),options=$('themeOptions');
  function syncTheme(){
    for(const b of options.children)b.setAttribute('aria-pressed',String(b.value===theme.value));
  }
  async function previews(){
    const buttons=await Promise.all(Array.from(theme.options,async option=>{
      const palette=await (await fetch('theme/'+option.value+'.json')).json();
      const b=document.createElement('button');
      b.value=option.value;
      b.innerHTML='<span class="theme-sample" aria-hidden="true"><i></i></span>';
      b.append(option.text);
      for(const [prop,key] of Object.entries({canvas:'bg',side:'bg-elev',tiles:'bg-elev-2',tone:'accent',ink:'text'}))
        b.style.setProperty('--'+prop,palette[key]);
      b.onclick=()=>{theme.value=b.value;theme.dispatchEvent(new Event('change'));};
      return b;
    }));
    options.replaceChildren(...buttons);
    theme.hidden=true;
    syncTheme();
  }
  theme.onchange=()=>{syncTheme();applyTheme(theme.value);};
  previews().catch(()=>{theme.hidden=false;});
  return {open,show,leave,syncFeedback,syncTheme};
}
