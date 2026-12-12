(async function exerciseWindow() {
  const pause = () => new Promise(resolve => setTimeout(resolve, 25));
  async function waitFor(test) {
    const deadline = Date.now() + 8000;
    while (!test()) { if (Date.now() > deadline) throw Error('Timed out ' + test); await pause(); }
  }
  const click = action => [...document.querySelectorAll('[data-action]')].find(b => b.dataset.action === action && b.getClientRects().length).click();
  function check(value, message) { if (!value) throw Error(message); }
  function checkLauncher(){
    const bar=$('dialog').querySelector('.caption').getBoundingClientRect();
    for(const item of $('dialog').querySelectorAll('.appmark,#close-x')){
      const box=item.getBoundingClientRect(),top=box.top-bar.top,bottom=bar.bottom-box.bottom;
      check(Math.min(top,bottom)>=10 && Math.abs(top-bottom)<=1,'launcher padding '+top+' / '+bottom);
    }
    const panel=$('panel');
    check(panel.querySelectorAll('.route-choice').length===2 && panel.scrollHeight<=panel.clientHeight &&
          panel.scrollWidth<=panel.clientWidth,'launcher overflow '+innerWidth+'x'+innerHeight);
  }
  async function points(){
    for(const i of [1,2,0]){
      click('point-'+i);await waitFor(()=>!busy && s.points[i]);
    }
    const row=()=>document.querySelector('[data-action="point-2"]').closest('.step,.point-row');
    row().scrollIntoView({block:'center'});
    const top=row().getBoundingClientRect().top,scroll=$('panel').scrollTop,height=$('panel').scrollHeight;
    click('point-2');await waitFor(()=>!busy);
    check(s.points[2][1]===-24 && !document.querySelector('.point-notice') && !$('notice').classList.contains('show'),'silent cancellation');
    check(Math.abs(row().getBoundingClientRect().top-top)<=1 && $('panel').scrollTop===scroll && $('panel').scrollHeight===height,'layout after cancellation');
  }
  try {
    await waitFor(() => $('dialog').getBoundingClientRect().width || s.page==='report');
    await new Promise(resolve=>setTimeout(resolve,300));
    if (s.page === 'report') {
      send('qa-size',s.page);
      check($('dialog').hidden && $('report-text').textContent==='fixture report','report');
      send('qa','report'); click('close'); return;
    }
    checkLauncher();
    if(!window.testRestart){
      const scale=devicePixelRatio;
      send('qa-size','menu-2x');
      await waitFor(()=>devicePixelRatio===scale*2 && innerWidth===465 && innerHeight===288);
      checkLauncher();
      send('qa-size','menu-min');
      await waitFor(()=>devicePixelRatio===scale && innerWidth===332 && innerHeight===245);
      checkLauncher();
    }
    send('qa-size','menu');
    await waitFor(()=>innerWidth===398 && innerHeight===261);
    checkLauncher();
    send('qa','menu');click('enter-curves');await waitFor(()=>!busy && s.page==='curves');
    click('curves');await waitFor(()=>!busy && s.geometry===1);
    send('qa-size','curves');await points();
    check(document.querySelector('.classic .circle-check'),'geometry checkmark');
    send('qa','curves');click('home');await waitFor(()=>!busy && s.page==='menu');
    click('enter-boundaries');await waitFor(()=>!busy && s.page==='boundaries');
    send('qa-size','boundaries');await points();
    check(document.querySelector('.boundary-number').textContent==='№1','Part number');
    click('scope-1');check(document.querySelector('.boundary-number').textContent==='№1','Blank number');
    click('scope-both');check(document.querySelectorAll('.boundary-number').length===2,'both numbers');click('scope-0');
    const grip=$('list-grip'),list=$('contour-list');
    if(window.testRestart){check(listHeight===160 && list.offsetHeight===160,'restored list height');}
    else{
      grip.dispatchEvent(new KeyboardEvent('keydown',{key:'Home',bubbles:true}));
      grip.dispatchEvent(new KeyboardEvent('keydown',{key:'ArrowDown',bubbles:true}));
      check(list.offsetHeight===64,'list keyboard size');
      // Synthetic pointer events have no OS pointer capture. Exercise the actual resize handlers.
      grip.setPointerCapture=()=>{};
      for(const [type,y] of [['pointerdown',20],['pointermove',116],['pointerup',116]])
        grip.dispatchEvent(new PointerEvent(type,{clientY:y,pointerId:7,bubbles:true}));
      check(list.offsetHeight===160,'resize by dragging');
    }
    for(const i of [0,1]) {
      const input=$('count-'+i);input.value='10';input.dispatchEvent(new Event('input',{bubbles:true}));input.focus();input.click();
      check(input.selectionStart===0 && input.selectionEnd===2,'count selection');
    }
    $('route-mode').scrollIntoView({block:'center'});
    $('route-mode').click();
    check($('choice-popup').querySelector('[aria-selected=true]').textContent==='Как в операции','selected option');
    check(getComputedStyle($('route-mode')).outlineOffset==='0px','focus outline');
    $('route-mode').dispatchEvent(new KeyboardEvent('keydown',{key:'Escape',bubbles:true}));
    check($('choice-popup').hidden && s.page==='boundaries' && !$('apply').disabled,'popup escape');
    send('qa','boundaries');click('apply');
  } catch(error) {send('qa','ERROR '+error.stack);send('close');}
})();
