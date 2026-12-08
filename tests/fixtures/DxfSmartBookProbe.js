// Test executable only: drive the same DOM and chrome.webview bridge as a real user.
setTimeout(()=>{try{
 const d=document, q=s=>d.querySelector(s), b=d.body, expect=(v,s)=>{if(!v)throw Error(s)}, press=(key)=>d.activeElement.dispatchEvent(new KeyboardEvent('keydown',{key,bubbles:true,cancelable:true}));
 if(b.dataset.page==='surface'){
  expect(q('.steps').textContent.includes('щёлкните плоскую поверхность'),'visible model pick instructions');
  q('[data-act=face]').click();
 }else if(b.dataset.page==='settings'){
  const edit=q('#name'),trigger=q('#year'),orig=q('#current').textContent;
  expect(edit.value==='Деталь & №5'&&edit.selectionStart===0&&edit.selectionEnd===edit.value.length,'prefill');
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
  expect(q('#text').value.includes('Контроль'),'overwrite path');q('[data-act=cancel]').click();
 }else if(b.dataset.page==='report'){expect(q('#text').value.includes('Диагностика'),'report text');q('[data-act=done]').click()}
}catch(e){document.title='Fixture: '+e.message;window.chrome.webview.postMessage(document.body.dataset.key+'|cancel');}},180);
