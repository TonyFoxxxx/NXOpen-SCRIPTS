// Test executable only: drive the same DOM and chrome.webview bridge as a real user.
let visits=0;
window.addEventListener('nx-dxf-ready',()=>setTimeout(()=>{try{
 const d=document, q=s=>d.querySelector(s), b=d.body, expect=(v,s)=>{if(!v)throw Error(s)}, press=(key)=>d.activeElement.dispatchEvent(new KeyboardEvent('keydown',{key,bubbles:true,cancelable:true}));
 visits++;
 if(b.dataset.page==='surface'){
  if(q('.note')&&q('.note').textContent.includes('Проверка размера')){expect(visits===1,'fresh document');q('[data-act=view]').click();return}
  const main=q('main');expect(main.scrollHeight<=main.clientHeight+1,'first page fits');
  if(q('.note')){expect(visits===2,'same document after face selection');q('[data-act=curves]').click();return}
  expect(visits===1,'cold page');
  expect(!d.activeElement.closest('button')&&!d.documentElement.classList.contains('keynav'),'no initial button focus');
  const x=q('.x'),r=x.getBoundingClientRect(),style=getComputedStyle(x);
  expect(Math.abs(r.width-r.height)<1&&style.borderRadius==='50%'&&x.getAttribute('aria-label'),'round close control');
  press('Tab');expect(d.documentElement.classList.contains('keynav'),'keyboard indication still available');
  expect(q('.steps').textContent.includes('щёлкните плоскую поверхность'),'visible model pick instructions');
  q('[data-act=face]').click();
 }else if(b.dataset.page==='settings'){
  const edit=q('#name'),trigger=q('#year'),orig=q('#current').textContent;
  if(q('#curvepick').dataset.count==='0'){
   expect(visits===3&&edit.value==='Деталь & №5'&&edit.selectionStart===0&&edit.selectionEnd===edit.value.length,'prefill');
   edit.value='Набор 1';q('[data-mode-id=selection]').click();return;
  }
  expect(visits===4&&edit.value==='Набор 1'&&!q('#curvepick').hidden,'picked curves restored');
  expect(q('main').scrollHeight<=q('main').clientHeight+1,'settings fit without clipping');
  trigger.click();expect(!q('#pop').hidden&&q('#pop [aria-selected=true]'),'open list');
  expect(parseFloat(getComputedStyle(q('#pop')).borderRadius)>5,'rounded dropdown');press('End');press('Escape');
  expect(q('#pop').hidden&&q('#current').textContent===orig,'Escape keeps previous format');
  trigger.click();q('#item1').click();expect(q('#current').textContent.includes('R13'),'pointer choice');
  trigger.click();press('End');press('Enter');expect(q('#current').textContent.includes('2018'),'keyboard choice');
  q('[data-mode-id=selection]').click();edit.value='Фреза %2F + Б | A || 🔩';
  edit.dispatchEvent(new MouseEvent('contextmenu',{bubbles:true,cancelable:true,clientX:30,clientY:60}));
  expect(q('#pop').getAttribute('role')==='menu'&&q('#pop').children.length===6,'edit context menu');press('Escape');
  q('[data-act=go]').click();
 }else if(b.dataset.page==='confirm'){
  expect(visits===5&&q('#text').value.includes('Контроль'),'overwrite path');q('[data-act=cancel]').click();
 }else if(b.dataset.page==='report'){expect(visits===6&&q('#text').value.includes('Диагностика'),'report text');q('[data-act=done]').click()}
}catch(e){document.title='Fixture: '+e.message;window.chrome.webview.postMessage(document.body.dataset.key+'|cancel');}},180));
