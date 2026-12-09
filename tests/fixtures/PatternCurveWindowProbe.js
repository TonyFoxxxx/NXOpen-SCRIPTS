(async function exerciseWindow() {
  const pause = () => new Promise(resolve => setTimeout(resolve, 25));
  async function waitFor(test) {
    const deadline = Date.now() + 8000;
    while (!test()) { if (Date.now() > deadline) throw Error('Timed out ' + test); await pause(); }
  }
  const click = action => [...document.querySelectorAll('[data-action]')].find(b => b.dataset.action === action && b.getClientRects().length).click();
  function check(value, message) { if (!value) throw Error(message); }
  try {
    await waitFor(() => $('dialog').getBoundingClientRect().width || s.page==='report');
    await new Promise(resolve=>setTimeout(resolve,300));
    if (s.page === 'report') {
      check($('dialog').hidden && $('report-text').textContent==='fixture report','report');
      send('qa','report'); click('close'); return;
    }
    check(document.querySelectorAll('.route-choice').length===2,'launcher');
    send('qa','menu');click('enter-curves');await waitFor(()=>!busy && s.page==='curves');
    click('curves');await waitFor(()=>!busy && s.geometry===1);
    check(document.querySelector('.classic .circle-check'),'geometry checkmark');
    send('qa','curves');click('home');await waitFor(()=>!busy && s.page==='menu');
    click('enter-boundaries');await waitFor(()=>!busy && s.page==='boundaries');
    for(const i of [0,1]) {
      const input=$('count-'+i);input.value='10';input.dispatchEvent(new Event('input',{bubbles:true}));input.focus();input.click();
      check(input.selectionStart===0 && input.selectionEnd===2,'count selection');
    }
    $('route-mode').click();
    check($('choice-popup').querySelector('[aria-selected=true]').textContent==='Как в операции','selected option');
    check(getComputedStyle($('route-mode')).outlineOffset==='0px','focus outline');
    $('route-mode').dispatchEvent(new KeyboardEvent('keydown',{key:'Escape',bubbles:true}));
    check($('choice-popup').hidden && s.page==='boundaries' && !$('apply').disabled,'popup escape');
    send('qa','boundaries');click('apply');
  } catch(error) {send('qa','ERROR '+error);send('close');}
})();
