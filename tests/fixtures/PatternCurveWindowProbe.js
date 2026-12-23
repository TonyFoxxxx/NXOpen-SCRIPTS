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
  function stock(value){
    const box=$('stock-value');
    box.value=value;box.dispatchEvent(new Event('input',{bubbles:true}));
  }
  async function directCurves(){
    function checkCounts(...expected){
      for(const [r,value] of expected.entries()){
        const label=document.querySelector('[data-dest="'+r+'"]').closest('label');
        const badge=label.querySelector('.boundary-count'),row=label.closest('.dest-row');
        check(badge.textContent.replace(/\s/g,'')===value && badge.classList.contains('has-rows')===(Number(value)>0),'existing contours '+r+' = '+value);
        check(badge.offsetWidth>0 && row.scrollWidth<=row.clientWidth+1 &&
          badge.getBoundingClientRect().right<row.querySelector('.position-pair').getBoundingClientRect().left,'count layout '+r);
      }
    }
    async function choose(index){
      const op=$('operation');op.value=String(index);op.dispatchEvent(new Event('change',{bubbles:true}));
      await waitFor(()=>!busy && s.selected===index);
    }
    function count(i,value){
      const input=$('count-'+i);
      input.value=value;input.dispatchEvent(new Event('input',{bubbles:true}));
    }
    check($('count-0') && $('apply').disabled,'array by default');
    checkCounts('31','0');
    check(!$('use-stock').checked && $('stock-value').disabled && document.querySelector('.stock-field').textContent==='мм','stock opt in');
    const replace=()=>$('replace-curves'),scope=()=>document.querySelector('.replace-curves small').textContent;
    check(!replace().checked && scope().includes('Только из Part.'),'append by default');
    count(0,'10');count(1,'');
    click('curve-direct');
    check(!document.querySelector('[data-action^="point-"],.counts') && $('apply').disabled,'no points, curves required');
    check(!document.querySelector('.side-row'),'ON hides sides by default');
    const pick=document.querySelector('[data-action="curves"]');
    check(pick.textContent==='Выбрать' && pick.closest('.step').textContent.includes('Кривые и кромки'),'edge picking control');
    click('curves');await waitFor(()=>!busy && s.geometry===1);
    check(!$('apply').disabled && !$('total') && !s.points.some(Boolean),'ready without a grid');
    $('use-stock').click();
    check(document.activeElement===$('stock-value'),'stock focused');
    for(const value of ['','--2','1.2.3','NaN','2e4']) {
      stock(value);
      check($('apply').disabled && $('stock-value').getAttribute('aria-invalid')==='true','invalid stock '+value);
    }
    stock('0');
    check(!$('apply').disabled && $('stock-value').getAttribute('aria-invalid')==='false','stock zero');
    replace().click();
    document.querySelector('[data-dest="0"]').click();
    check($('apply').disabled && replace().disabled && !replace().checked,'no destination resets replacement');
    checkCounts('31','0');
    check(!$('use-stock').checked && $('use-stock').disabled && $('stock-value').disabled,'no override for Blank');
    document.querySelector('[data-dest="1"]').click();
    check(!$('apply').disabled && !replace().disabled && scope().includes('Только из Blank.'),'blank only');
    document.querySelector('[data-dest="0"]').click();click('pos-1-TANTO');
    const side=(r,v)=>document.querySelector('[data-action="side-'+r+'-'+v+'"]');
    check(!$('side-row-0') && $('side-row-1') && side(1,'Inside').textContent==='Inside','only TANTO shows a side');
    click('side-1-Outside');click('pos-0-TANTO');click('side-0-Inside');
    check(side(1,'Outside').getAttribute('aria-pressed')==='true'&&side(0,'Inside').getAttribute('aria-pressed')==='true','independent sides');
    for(const row of document.querySelectorAll('.side-row'))check(row.scrollWidth<=row.clientWidth+1,'tool side row width');
    click('pos-0-ON');check(!$('side-row-0') && $('side-row-1'),'hide when ON');
    click('pos-0-TANTO');check(side(0,'auto').getAttribute('aria-pressed')==='true','no latent override');
    click('pos-0-ON');
    click('plane');await waitFor(()=>!busy && s.plane);
    check(document.querySelector('.step .value').textContent===s.plane && !$('count-0'),'selected plane');
    click('apply');await waitFor(()=>!busy);
    check(!s.notice,'direct payload '+s.notice);
    replace().click();
    $('use-stock').click();stock('-0,025');
    check(!$('apply').disabled && document.querySelector('.stock-row').scrollWidth<=document.querySelector('.stock-row').clientWidth,'negative comma and layout');
    check(replace().checked && scope().includes('Part и Blank') && $('apply').textContent==='Заменить границы','replace both');
    checkCounts('31','0');
    click('apply');await waitFor(()=>!busy);
    check(!s.notice && replace().checked,'replace payload '+s.notice);
    click('auto-plane');await waitFor(()=>!busy && !s.plane);
    click('curve-array');
    check(replace().checked && $('use-stock').checked && $('stock-value').value==='-0,025','also available for grids');
    await choose(1);checkCounts('0','100');
    check(!document.querySelector('.side-row'),'operation resets side');
    check(!$('use-stock').checked && $('stock-value').disabled && document.querySelector('.stock-field').textContent==='in','other operation resets stock');
    check(!replace().checked && $('apply').textContent==='Добавить в операцию','new operation resets replacement');
    await choose(2);checkCounts('—','3100');
    check(!$('use-stock') && !$('stock-value'),'unsupported operation');
    check(document.querySelector('[data-dest="0"]').disabled && scope().includes('Только из Blank.'),'unsupported Part');
    await choose(0);checkCounts('31','0');
    check($('count-0').value==='10' && $('count-1').value==='' && $('apply').disabled,'restore array inputs');
    count(0,'1');count(1,'1');check(!$('apply').disabled,'1x1 needs no points');
    count(0,'2');count(1,'2');check($('apply').disabled,'array needs points');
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
    if (window.testReopen) {
      check(s.page==='menu' && !window.switched,'new menu');
      click('enter-curves');await waitFor(()=>window.switched && !busy && s.page==='curves');
      check(!$('use-stock').checked && !s.geometry && !s.plane && !s.points.some(Boolean) && !$('replace-curves').checked &&
            s.existing.join(',')==='7,2' && $('apply').disabled,'old part or stale form restored');
      send('qa','fresh');click('close');return;
    }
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
    send('qa','menu');click('enter-curves');await waitFor(()=>window.switched && !busy && s.page==='curves');
    await directCurves();
    send('qa-size','curves');await points();
    click('curve-direct');click('curve-array');
    check(!$('apply').disabled && s.points.every(Boolean),'restore array after changing mode');
    check(document.querySelector('.classic .circle-check'),'geometry checkmark');
    send('qa','curves');click('home');await waitFor(()=>!busy && s.page==='menu');
    click('enter-boundaries');await waitFor(()=>!busy && s.page==='boundaries');
    check(!$('replace-curves'),'never replace the source of an operation pattern');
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
    check(!$('use-stock').checked,'stock does not cross modes');
    $('use-stock').click();stock('0.12');
    check(!$('apply').disabled,'positive dot stock');
    const setMode=value=>{const el=$('mode-0');el.value=value;el.dispatchEvent(new Event('change',{bubbles:true}));};
    check(!$('side-row-0'),'inherit hides sides');
    setMode('TANTO');
    check(document.querySelector('[data-action="side-0-Inside"]').textContent==='Left','open contour uses Left');
    click('side-0-Outside');setMode('ON');check(!$('side-row-0'),'operation ON hides sides');
    setMode('TANTO');click('side-0-Inside');
    check($('stock-value').value==='0.12','stock survives side change');
    send('qa','boundaries');click('apply');
  } catch(error) {send('qa','ERROR '+error.stack);send('close');}
})();
