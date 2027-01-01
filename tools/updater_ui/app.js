'use strict';

const META={version:document.documentElement.dataset.appVersion};
const TITLE='Обновление скриптов NX';
const AUTHOR=document.documentElement.dataset.appAuthor;
const SIGN=TITLE+' — '+META.version+' — '+AUTHOR;
const KIND={update:['Обновление','update',0],manual:['Вручную','manual',1],install:['Новый скрипт','install',2],current:['Актуально','ok',3],ahead:['На ПК новее','ahead',4],blocked:['Недоступно','lock',5]};
const COLORS={neo:['Лавандовый','#877097'],green:['Зелёный','#5a8c72'],orange:['Оранжевый','#c7844e'],blue:['Синий','#708ead']};
const comparer=new Intl.Collator('ru',{numeric:true,sensitivity:'base'});
const esc=v=>String(v==null?'':v).replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
const ico=(n,cls='ic')=>'<svg class="'+cls+'" aria-hidden="true" focusable="false"><use href="#i-'+n+'"/></svg>';
const parts=v=>v===null||v===undefined?null:String(v).replace(/^[vв]/i,'').split('.').map(Number);
function versionCmp(a,b){const x=parts(a),y=parts(b);if(!x||!y)return x?1:y?-1:0;for(let i=0;i<Math.max(x.length,y.length);i++){const d=(x[i]||0)-(y[i]||0);if(d)return Math.sign(d)}return 0}
const kind=r=>r.kind;
const op=r=>r.operation;
const newer=r=>r.exists&&!!r.installed&&!!r.available&&versionCmp(r.available,r.installed)>0;
const local=r=>!r.exists?'Не установлен':r.installed||'Без версии';
const labelOp=r=>op(r)==='install'?'Установить':'Обновить';
function validDate(v){
 if(typeof v!=='string'||!/^\d{4}-\d{2}-\d{2}$/.test(v))return '';
 const y=+v.slice(0,4),m=+v.slice(5,7),d=+v.slice(8),leap=(y%4===0&&y%100!==0)||y%400===0;
 return y>=1&&m>=1&&m<=12&&d>=1&&d<=[31,leap?29:28,31,30,31,30,31,31,30,31,30,31][m-1]?v:'';
}
function dateText(iso){const v=validDate(iso);return v?v.slice(8)+'.'+v.slice(5,7)+'.'+v.slice(0,4):'—'}
function dateCell(iso){const v=validDate(iso);return v?'<time datetime="'+v+'" title="Дата выпуска доступной версии">'+dateText(v)+'</time>':'<span class="nodate" title="Дата выпуска не указана" aria-label="Дата выпуска не указана">—</span>'}
function init(){return {rows:[],catalogOK:false,chosen:new Set(),filter:'all',sort:'state',dir:1,focus:'',accent:'neo',last:null}}
function visible(s){const arr=s.rows.filter(r=>s.filter==='all'||op(r)===s.filter);return arr.sort((a,b)=>{let d=0;switch(s.sort){case 'state':d=KIND[kind(a)][2]-KIND[kind(b)][2];break;case 'installed':d=versionCmp(a.installed,b.installed)||Number(a.exists)-Number(b.exists);break;case 'available':d=versionCmp(a.available,b.available);break;
 case 'release_date':if(!!a.release_date!==!!b.release_date)return a.release_date?-1:1;d=a.release_date>b.release_date?1:a.release_date<b.release_date?-1:0;break;
 default:d=comparer.compare(a[s.sort],b[s.sort])}return d*s.dir||a.i-b.i})}
function counts(s,show=visible(s)){const list=s.rows.filter(r=>s.chosen.has(r.id)&&op(r));const v=new Set(show.map(r=>r.id));return {n:list.length,up:list.filter(r=>op(r)==='update').length,add:list.filter(r=>op(r)==='install').length,hidden:list.filter(r=>!v.has(r.id)).length,allUp:s.rows.filter(r=>op(r)==='update').length,allAdd:s.rows.filter(r=>op(r)==='install').length}}
function countLine(c){return 'Обновить: '+c.up+' · Установить: '+c.add+(c.hidden?' · Скрыто: '+c.hidden:'')}
function ensureFocus(s,list=visible(s)){if(!list.some(r=>r.id===s.focus))s.focus=list[0]?.id||'';return list}
function setFilter(s,f){s.filter=s.filter===f?'all':f;ensureFocus(s);s.last=null}
function setSort(s,k){s.dir=s.sort===k?-s.dir:(k==='release_date'?-1:1);s.sort=k;ensureFocus(s)}
function toggle(s,id,want,highlighted){
 const target=s.rows.find(r=>r.id===id);
 if(!target||!op(target))return false;
 const on=want==null?!s.chosen.has(id):want;
 // Apply the clicked checkbox state, not a separate inversion for each row.
 const group=op(target)==='update'&&highlighted.has(id);
 for(const r of s.rows){
  if(r.id!==id&&!(group&&op(r)==='update'&&highlighted.has(r.id)))continue;
  if(on)s.chosen.add(r.id);else s.chosen.delete(r.id);
 }
 s.last=null;
 return true;
}
function status(r){const k=kind(r);return '<span class="status" data-kind="'+k+'">'+ico(KIND[k][1])+esc(KIND[k][0])+'</span>'}
function cells(s,r){const active=r.id===s.focus,updated=newer(r);const loc=r.installed?esc(r.installed):'<span class="notver">'+(r.exists?'Без версии':'—')+'</span>';return '<tr data-id="'+esc(r.id)+'"'+(active?' class="current" aria-current="true" tabindex="0"':' tabindex="-1"')+'><td class="checkcell"><span class="checkwrap"><input type="checkbox" aria-label="'+esc((op(r)?labelOp(r):'Выбор недоступен')+': '+r.name)+'"'+(s.chosen.has(r.id)?' checked':'')+(op(r)?'':' disabled')+'><span class="box">'+ico('check')+'</span></span></td><td><span class="rowname" title="'+esc(r.name)+'">'+esc(r.name)+'</span><span class="filename" title="'+esc(r.file)+'">'+esc(r.file)+'</span><span class="mobile-status">'+status(r)+'</span></td><td class="vercell" title="'+esc(local(r))+'">'+loc+'</td><td class="vercell"'+(updated?' aria-label="Доступна новая версия: '+esc(r.available)+'"':'')+'>'+esc(r.available)+'</td><td class="datecell">'+dateCell(r.release_date)+'</td><td class="statecol">'+status(r)+'</td></tr>'}
function details(r,opened=false){if(!r)return '<p class="blank-detail">В этом списке нет скриптов.</p>';const k=kind(r);const statusText={update:'Доступно обновление',manual:'Требуется ручной выбор',install:'Доступен к установке',current:'Установлена эта версия',ahead:'Установлена более новая версия',blocked:'Недоступно'}[k];const val=local(r),warn=(r.reason||'')+(r.self&&op(r)?' Апдейтер заменится после закрытия окна.':'');return '<div class="detailhead"><div class="eyebrow">О скрипте <span class="format">'+esc(r.file.split('.').pop().toUpperCase())+'</span></div><h2>'+esc(r.name)+'</h2><p>'+esc(r.description)+'</p></div><div class="versions"><div class="vnode"><small>На ПК</small><b'+(r.installed?'':' class="word"')+'>'+esc(val)+'</b></div>'+ico('arrow')+'<div class="vnode target"><small>В каталоге</small><b>'+esc(r.available)+'</b></div></div><div class="infoblock"><div class="status" data-kind="'+k+'">'+ico(KIND[k][1])+esc(statusText)+'</div>'+(warn?'<p class="note">'+esc(warn.trim())+'</p>':'')+'<details class="location"'+(opened?' open':'')+'><summary>'+ico('folder')+'Расположение файлов'+ico('down','ic twist')+'</summary><dl class="filedata"><dt>'+(r.exists?'Рабочий файл':'Путь установки')+'</dt><dd><code>'+esc(r.target)+'</code></dd><dt>Источник</dt><dd><code>'+esc(r.source)+'</code></dd></dl></details></div>'}
function reviewMarkup(s,ids){return ids.map(id=>s.rows.find(r=>r.id===id)).filter(Boolean).map(r=>'<li>'+esc(r.name)+'<small>'+esc(labelOp(r)+' · '+(r.exists?local(r)+' → ':'')+r.available)+'</small>'+(r.reason?'<small class="warning">'+esc(r.reason)+'</small>':'')+(r.self?'<small>Замена после закрытия окна.</small>':'')+'</li>').join('')}
function mount(){
 const s=init(),$=v=>document.getElementById(v),root=document.documentElement,tbody=$('rows'),app=$('app'),confirm=$('confirm'),appearance=$('appearance');
 const refreshRail=attachTableScroll($('tableScroll'),$('tableRail'),$('tableThumb'),document.defaultView);
 let pending=[],returnTo=null,compactOpen=false,phase='loading',epoch=0,lastResult='',reportData=null;
 const channel=window.chrome.webview,post=(cmd,more={})=>channel.postMessage(JSON.stringify({cmd,...more}));
 let workingFolder='',folderError='',picking=false;
// Shared by the four offline WebView2 menus. Saving requires a click, never the initial render.
function backgroundOption(title, place, save) {
 const d=document.createElement('dialog');
 d.id='wv-dialog';d.setAttribute('aria-labelledby','wv-heading');d.setAttribute('aria-describedby','wv-note');
 const line='<label class="wv-line"><input id="wv-keep" type="checkbox" checked><svg class="wv-tick" viewBox="0 0 18 18" aria-hidden="true"><path d="M4.4 9l3.1 3.1 6-6.3"/></svg><span><strong>Оставить WebView2 работать в фоне</strong><small>Для ускорения работы скрипта</small></span></label>';
 d.innerHTML='<div class="wv-top"><span></span><button type="button" id="wv-dismiss" title="Закрыть без сохранения" aria-label="Закрыть без сохранения"><svg viewBox="0 0 24 24"><path d="M6 6l12 12M6 18 18 6"/></svg></button></div>'+
 '<div class="wv-body"><h2 id="wv-heading">Быстрый запуск скриптов</h2><p id="wv-note">Если оставить галочку, WebView2 останется в памяти до выхода из NX. Выбор общий для апдейтера, карты наладки V3, PATTERN_CURVE и DXF.</p>'+
 line+'<p id="wv-alert" role="alert" hidden></p><div class="wv-actions"><button type="button" id="wv-apply">Продолжить</button></div></div>';
 d.querySelector('.wv-top span').textContent=title;
 document.body.append(d);
 const input=d.querySelector('input'),ok=d.querySelector('#wv-apply'),dismiss=d.querySelector('#wv-dismiss'),err=d.querySelector('#wv-alert');
 let state=-1,asked=false,waiting=false,shortcut=null,inline=null,timer=0;
 const sync=()=>{input.checked=state!==0;if(inline)inline.checked=state===1;};
 function open(first=false){
  if(d.open)return;
  sync();err.hidden=true;ok.textContent=first?'Продолжить':'Применить';
  d.querySelector('h2').textContent=first?'Быстрый запуск скриптов':'Настройки WebView2';
  d.showModal();input.focus({preventScroll:true});
 }
 function remember(value){
  if(waiting)return;
  waiting=ok.disabled=dismiss.disabled=input.disabled=true;
  if(inline)inline.disabled=true;
  timer=setTimeout(()=>result(null),3000);
  save(value);
 }
 function result(value){
  if(!waiting)return;
  clearTimeout(timer);waiting=ok.disabled=dismiss.disabled=input.disabled=false;
  if(inline)inline.disabled=false;
  if(value===0||value===1){state=value;sync();if(d.open)d.close();}
  else{
   sync();if(!d.open)open();
   err.textContent='Не удалось сохранить выбор. Проверьте права текущего пользователя Windows.';err.hidden=false;
  }
 }
 function update(choice,initial=true){
  if(![-1,0,1].includes(choice)||waiting)return;
  state=choice;sync();
  if(initial&&choice===-1&&!asked){asked=true;open(true);}
 }
 function reset(){if(d.open)d.close();asked=false;}
 dismiss.onclick=()=>{if(!waiting)d.close()};
 ok.onclick=()=>remember(input.checked);
 d.addEventListener('cancel',e=>{if(waiting)e.preventDefault()});
 for(const name of ['keydown','change','input','keyup','mousedown','pointerup','dblclick'])d.addEventListener(name,e=>e.stopPropagation());
 d.addEventListener('pointerdown',e=>e.stopPropagation());
 d.addEventListener('click',e=>e.stopPropagation());
 if(place==='#appearance'){
  const section=document.createElement('div');section.id='wv-inline';
  section.innerHTML=line.replace('wv-keep','wv-pref')+'<p>До выхода из NX. Общая настройка для апдейтера, карты V3, PATTERN_CURVE и DXF.</p>';
  document.querySelector('#appearance .dialoginner').append(section);
  inline=section.querySelector('input');inline.onchange=e=>{e.stopPropagation();remember(inline.checked);};sync();
 }else{
  const anchor=document.querySelector(place);
  shortcut=document.createElement('button');shortcut.type='button';shortcut.id='wv-options';
  shortcut.title='Настройки WebView2';shortcut.setAttribute('aria-label',shortcut.title);shortcut.setAttribute('aria-haspopup','dialog');
  shortcut.innerHTML='<svg viewBox="0 0 24 24"><path d="M4 6h4m4 0h8M4 12h9m4 0h3M4 18h3m4 0h9"/><circle cx="10" cy="6" r="2"/><circle cx="15" cy="12" r="2"/><circle cx="9" cy="18" r="2"/></svg>';
  shortcut.onpointerdown=e=>e.stopPropagation();
  shortcut.onclick=e=>{e.stopPropagation();open();};
  anchor.before(shortcut);
 }
 return {open,update,result,reset,shortcut};
}

 const wv=backgroundOption('Апдейтер скриптов — '+root.dataset.appVersion,'#appearance',enabled=>post('wv',{enabled}));
 const locked=()=>phase!=='ready'||picking;
 document.title=SIGN;
 document.querySelectorAll('[data-author]').forEach(el=>el.textContent=AUTHOR);
 document.querySelectorAll('[data-version]').forEach(el=>el.textContent=META.version);
 document.querySelectorAll('[data-sign]').forEach(el=>el.textContent=SIGN);
 function rowEl(id){return Array.from(tbody.rows).find(el=>el.dataset.id===id)}
 function selectedRow(){return s.rows.find(r=>r.id===s.focus)}
 function foot(){const c=counts(s);$('apply').disabled=locked()||!c.n;$('summary').textContent=({loading:'Проверка каталога…',applying:'Установка и обновление…',error:'Проверка не завершена',pending:'Апдейтер готов к замене'})[phase]||'Выбрано: '+c.n;$('breakdown').textContent=phase==='ready'?(c.n?countLine(c):lastResult||countLine(c)):phase==='pending'?'Закройте окно для замены апдейтера.':'';$('breakdown').title=c.hidden?'Скрыто фильтром: '+c.hidden:''}
 function detail(){const r=selectedRow();const old=$('detailBody').querySelector('.location');const wasOpen=old?.open||false;$('detailBody').innerHTML=details(r,wasOpen);$('compactName').textContent=r?'О скрипте · '+r.name:'О скрипте';$('compactInspector').disabled=!r;$('inspector').classList.toggle('expanded',compactOpen&&!!r);$('compactInspector').setAttribute('aria-expanded',String(compactOpen&&!!r))}
 // Highlighting alone never changes the files selected for installation.
 const view=$('tableScroll'),header=view.querySelector('th');
 let anchor='',highlighted=new Set(),drag=null,frame=0,dragged=false;
 function paintRows(ids){
  highlighted=ids;
  for(const row of tbody.rows)row.classList.toggle('current',ids.has(row.dataset.id));
 }
 function inspect(tr,ids,moveFocus=false){
  const id=tr.dataset.id;
  paintRows(ids);
  if(s.focus!==id){
   const prev=rowEl(s.focus);
   if(prev){prev.removeAttribute('aria-current');prev.tabIndex=-1}
   s.focus=id;tr.setAttribute('aria-current','true');tr.tabIndex=0;detail();
  }
  if(moveFocus)tr.focus({preventScroll:true});
 }
 function focusRow(tr){
  anchor=tr.dataset.id;
  inspect(tr,new Set([anchor]));
 }
 function focusCheckbox(tr){
  // Native checkbox focus precedes change. Keep the range and its Shift anchor.
  if(highlighted.has(tr.dataset.id))inspect(tr,highlighted);
  else focusRow(tr);
 }
 function inspectRange(tr,from,base,remove=false){
  const a=from.sectionRowIndex,b=tr.sectionRowIndex,ids=new Set(base);
  for(let i=Math.min(a,b);i<=Math.max(a,b);i++){
   const id=tbody.rows[i].dataset.id;
   if(remove)ids.delete(id);else ids.add(id);
  }
  inspect(tr,ids,true);
 }
 function redraw(resetTop=false,keepRange=false){
  endDrag();
  const rows=ensureFocus(s),c=counts(s,rows);
  tbody.innerHTML=rows.map(r=>cells(s,r)).join('');
  if(keepRange)paintRows(highlighted);
  else{anchor=s.focus;highlighted=new Set(anchor?[anchor]:[])}
  $('count').textContent=s.filter==='all'?String(s.rows.length):rows.length+' из '+s.rows.length;$('nUpdate').textContent=c.allUp;$('nNew').textContent=c.allAdd;
  document.querySelectorAll('[data-filter]').forEach(el=>el.setAttribute('aria-pressed',String(el.dataset.filter===s.filter)));
  document.querySelectorAll('th[data-th]').forEach(el=>el.removeAttribute('aria-sort'));
  document.querySelectorAll('[data-sort]').forEach(el=>{const on=el.dataset.sort===s.sort;el.classList.toggle('sorted',on);el.classList.toggle('desc',on&&s.dir<0);if(on)el.closest('th').setAttribute('aria-sort',s.dir>0?'ascending':'descending');el.title=el.dataset.sort==='release_date'?'Дата выпуска доступной версии · сортировать':('Сортировать: '+el.textContent)});
  $('empty').hidden=!!rows.length;$('retry').hidden=phase!=='error';$('emptyText').textContent=!s.catalogOK?'Каталог GitHub недоступен':s.filter==='install'?'Новых скриптов нет':s.filter==='update'?'Нет доступных обновлений':'Каталог пуст';
  if(phase==='loading')$('emptyText').textContent='Загрузка каталога…';if(phase==='error')$('emptyText').textContent=folderError||'Не удалось проверить каталог';
  const needsFolder=phase==='error'&&!!folderError;
  $('pickMissing').hidden=!needsFolder;
  $('empty').classList.toggle('folder-error',needsFolder);
  $('emptyIcon').setAttribute('href',needsFolder?'#i-folder':phase==='error'?'#i-lock':'#i-ok');
  if(resetTop)$('tableScroll').scrollTop=0;detail();foot();refreshRail();
 }
 document.querySelectorAll('[data-filter]').forEach(b=>b.addEventListener('click',()=>{if(locked())return;lastResult='';setFilter(s,b.dataset.filter);redraw(true)}));
 document.querySelectorAll('[data-sort]').forEach(b=>b.addEventListener('click',()=>{if(locked())return;setSort(s,b.dataset.sort);redraw(true,true)}));
 function endDrag(e){
  if(!drag||(e?.pointerId!=null&&e.pointerId!==drag.id))return;
  const {start,id}=drag;
  drag=null;cancelAnimationFrame(frame);frame=0;
  if(start.hasPointerCapture(id))start.releasePointerCapture(id);
 }
 function dragRows(){
  frame=0;
  if(!drag)return;
  const rect=view.getBoundingClientRect(),top=header.getBoundingClientRect().bottom,bottom=rect.bottom;
  if(bottom<=top+2)return;
  const y=Math.max(top+1,Math.min(drag.y,bottom-1));
  const hit=document.elementFromPoint(rect.left+rect.width/2,y)?.closest('tr[data-id]');
  const tr=hit||(y>=tbody.getBoundingClientRect().bottom?tbody.rows[tbody.rows.length-1]:null);
  if(tr&&tr!==drag.last&&tr.parentElement===tbody){
   drag.last=tr;
   inspectRange(tr,drag.from,drag.base,drag.remove);
  }
  if(drag.released)return;
  // Keep extending the range when the mouse rests at the edge of the list.
  const edge=Math.min(24,(bottom-top)/4),before=view.scrollTop;
  const speed=Math.max(0,drag.y-bottom+edge)-Math.max(0,top+edge-drag.y);
  if(speed)view.scrollTop+=Math.max(-18,Math.min(18,speed/2));
  if(view.scrollTop!==before)frame=requestAnimationFrame(dragRows);
 }
 // A programmatic focus change during dragging can trigger :focus-visible in WebView2.
 document.addEventListener('keydown',e=>{
  if(!drag&&!['Shift','Control','Alt','Meta'].includes(e.key))tbody.removeAttribute('data-pointer');
 },true);
 tbody.addEventListener('pointerdown',e=>{
  const tr=e.target.closest('tr[data-id]');
  if(locked()||drag||!tr||!e.isPrimary||e.button!==0)return;
  tbody.setAttribute('data-pointer','');
  dragged=false;
  if(e.pointerType==='touch'||e.target.matches('input'))return;
  e.preventDefault();
  const multi=e.ctrlKey||e.metaKey,base=multi?highlighted:null;
  if(!e.shiftKey)anchor=tr.dataset.id;
  const from=rowEl(anchor)||tr,remove=multi&&!e.shiftKey&&base.has(tr.dataset.id);
  tr.setPointerCapture(e.pointerId);
  drag={id:e.pointerId,start:tr,from,base,remove,last:tr,y:e.clientY,origin:e.clientY};
  inspectRange(tr,from,base,remove);
 });
 tbody.addEventListener('pointermove',e=>{
  if(!drag||e.pointerId!==drag.id)return;
  if(!(e.buttons&1)){endDrag(e);return}
  if(!dragged&&Math.abs(e.clientY-drag.origin)<3)return;
  dragged=true;drag.y=e.clientY;
  if(!frame)frame=requestAnimationFrame(dragRows);
 });
 tbody.addEventListener('pointerup',e=>{
  if(!drag||e.pointerId!==drag.id)return;
  if(dragged||Math.abs(e.clientY-drag.origin)>=3){
   dragged=true;cancelAnimationFrame(frame);drag.y=e.clientY;drag.released=true;dragRows();
  }
  endDrag(e);
 });
 tbody.addEventListener('pointercancel',endDrag);
 tbody.addEventListener('lostpointercapture',endDrag);
 window.addEventListener('blur',endDrag);
 tbody.addEventListener('click',e=>{
  if(locked())return;
  const tr=e.target.closest('tr[data-id]');
  if(!tr)return;
  if(e.target.matches('input')){if(e.detail>1)e.preventDefault()}
  else if(!e.detail||e.pointerType==='touch')focusRow(tr);
 });
 tbody.addEventListener('change',e=>{
  const tr=e.target.closest('tr[data-id]');
  if(locked()||!tr||!e.target.matches('input'))return;
  focusCheckbox(tr);toggleRow(tr,e.target.checked);
 });
 function toggleRow(tr,want){
  if(!toggle(s,tr.dataset.id,want,highlighted))return;
  for(const row of tbody.rows){
   const input=row.querySelector('input'),checked=s.chosen.has(row.dataset.id);
   if(input.checked!==checked)input.checked=checked;
  }
  lastResult='';
  foot();
 }
 tbody.addEventListener('dblclick',e=>{
  if(locked()||dragged||e.ctrlKey||e.metaKey||e.shiftKey||e.target.closest('.checkwrap'))return;
  const tr=e.target.closest('tr[data-id]');
  if(!tr)return;
  e.preventDefault();focusRow(tr);toggleRow(tr);
 });
 tbody.addEventListener('focusin',e=>{
  const tr=e.target.closest('tr[data-id]');
  if(locked()||!tr||tr.dataset.id===s.focus)return;
  if(e.target.matches('input'))focusCheckbox(tr);else focusRow(tr);
 });
 tbody.addEventListener('keydown',e=>{
  const tr=e.target.closest('tr[data-id]');
  if(locked()||drag||!tr||e.altKey||e.ctrlKey||e.metaKey)return;
  if((e.key===' '||e.key==='Enter')&&e.target===tr){
   e.preventDefault();if(!e.repeat)toggleRow(tr);return;
  }
  const i=tr.sectionRowIndex,rows=tbody.rows;
  const next={ArrowDown:i+1,ArrowUp:i-1,Home:0,End:rows.length-1}[e.key];
  if(typeof next!=='number')return;
  e.preventDefault();
  const dest=rows[Math.max(0,Math.min(next,rows.length-1))];
  if(!e.shiftKey)anchor=dest.dataset.id;
  inspectRange(dest,rowEl(anchor)||dest);
  dest.scrollIntoView({block:'nearest',inline:'nearest'});
 });
 $('compactInspector').addEventListener('click',()=>{compactOpen=!compactOpen;detail()});
 function openDialog(d,trigger){returnTo=trigger;d.showModal()}
 function handleClose(){pending=[];if(returnTo&&!returnTo.disabled)returnTo.focus({preventScroll:true});else if(!app.hidden)$('filterUpdate').focus({preventScroll:true});returnTo=null}
 [confirm,appearance,$('report')].forEach(d=>{d.addEventListener('close',handleClose);d.querySelectorAll('[data-dismiss]').forEach(b=>b.addEventListener('click',()=>d.close()));d.addEventListener('click',e=>{const a=d.getBoundingClientRect();if(e.target===d&&(e.clientX<a.left||e.clientX>a.right||e.clientY<a.top||e.clientY>a.bottom))d.close()})});
 $('apply').addEventListener('click',()=>{const c=counts(s);if(locked()||!c.n||confirm.open)return;pending=s.rows.filter(r=>s.chosen.has(r.id)&&op(r)).map(r=>r.id);$('confirmSummary').textContent='Обновить: '+c.up+' · Установить: '+c.add;$('review').innerHTML=reviewMarkup(s,pending);
  const targets=new Set(s.rows.filter(r=>pending.includes(r.id)).map(r=>r.target.slice(0,Math.max(r.target.lastIndexOf('/'),r.target.lastIndexOf(String.fromCharCode(92)))+1)));
  $('confirmPath').textContent=targets.size===1?[...targets][0]:[...targets].join(' · ');
  $('confirmFolder').hidden=!$('confirmPath').textContent;$('confirmHidden').hidden=!c.hidden;$('confirmHidden').textContent=c.hidden?'Скрыто фильтром: '+c.hidden+'. Эти скрипты тоже выбраны.':'';openDialog(confirm,$('apply'));confirm.querySelector('[data-dismiss]').focus()});
 $('commit').addEventListener('click',()=>{if(locked()||!confirm.open||!pending.length)return;const ids=pending.slice();confirm.close();busy('applying');post('apply',{epoch,ids})});
 function updateAccent(){root.dataset.accent=s.accent;$('accentName').textContent=COLORS[s.accent][0];document.querySelectorAll('[data-color]').forEach(b=>b.setAttribute('aria-pressed',String(b.dataset.color===s.accent)))}
 $('swatches').innerHTML=Object.entries(COLORS).map(([id,v])=>'<button type="button" class="swatch" data-color="'+id+'" aria-label="'+v[0]+'" title="'+v[0]+'" style="--sw:'+v[1]+'"><i></i></button>').join('');
 $('swatches').addEventListener('click',e=>{const b=e.target.closest('button[data-color]');if(!b||!Object.prototype.hasOwnProperty.call(COLORS,b.dataset.color))return;s.accent=b.dataset.color;updateAccent()});updateAccent();
 $('accentOpen').addEventListener('click',()=>openDialog(appearance,$('accentOpen')));
 function busy(next){
  phase=next;tbody.inert=locked();
  $('filterUpdate').disabled=$('filterNew').disabled=locked();
  $('closeApp').disabled=next==='applying'||picking;
  const unavailable=picking||!['ready','error'].includes(phase);
  $('accentOpen').disabled=$('pickFolder').disabled=$('pickMissing').disabled=unavailable;
  $('retry').disabled=picking;
  $('folderPath').textContent=workingFolder||'Папка не выбрана';
  $('folderPath').title=workingFolder;
  foot()
 }
 function chooseFolder(){
  if(picking||!['ready','error'].includes(phase))return;
  picking=true;busy(phase);post('chooseFolder')
 }
 $('pickFolder').onclick=$('pickMissing').onclick=chooseFolder;
 function showReport(d){reportData=d;$('copyReport').textContent='Копировать всё';$('copyReport').removeAttribute('title');$('reportHeading').textContent=d.title;$('reportShort').textContent=d.summary;$('reportText').textContent=d.text;$('report').querySelector('details').open=false;if(!$('report').open)openDialog($('report'),$('apply'))}
 $('report').addEventListener('close',()=>{if(phase==='pending')post('close')});
 $('copyReport').addEventListener('click',()=>post('copy'));
 $('closeApp').addEventListener('click',()=>{if(phase!=='applying')post('close')});
 $('retry').addEventListener('click',()=>{if(phase==='error'){busy('loading');redraw();post('scan')}});
 document.querySelector('.bar').addEventListener('pointerdown',e=>{if(e.isPrimary&&e.button===0&&!e.target.closest('button')){e.preventDefault();post('drag')}});
 for(const [i,name] of ['w','e','n','nw','ne','s','sw','se'].entries()){const el=document.createElement('i');el.className='grip '+name;el.onpointerdown=e=>{if(e.button===0&&e.isPrimary){e.preventDefault();post('size',{edge:i+1})}};$('grips').append(el)}
 const nd=$('numberDialog'),numberInputs=['numPrefix','numStart','numEnd'];
 const mode=()=>nd.querySelector('input[name=numberMode]:checked').value;
 function numberMode(){const existing=mode()==='existing';$('registryRow').hidden=!existing;$('setNumber').textContent=existing?'Подключить':'Создать пустой реестр';}
 function numberBusy(b){for(const el of nd.querySelectorAll('button,input'))el.disabled=b}
 nd.addEventListener('change',numberMode);nd.addEventListener('cancel',e=>{e.preventDefault();if(!$('deferNumber').disabled)post('deferNumber')});
 $('deferNumber').onclick=()=>post('deferNumber');$('browseRegistry').onclick=()=>post('browseRegistry');
 $('setNumber').onclick=()=>{numberBusy(true);post('setNumber',{mode:mode(),prefix:$('numPrefix').value,start:$('numStart').value,end:$('numEnd').value})};
 channel.addEventListener('message',e=>{const m=e.data;if(!m||typeof m!=='object')return;
 if(m.type==='wv'){wv.update(m.choice);return}
 if(m.type==='wvResult'){wv.result(m.choice);return}
 if(m.type==='folderResult'){
  picking=false;
  if(m.changed){
   workingFolder=m.path;folderError='';s.filter='all';s.focus='';s.chosen.clear();pending=[];s.rows=[];
   if(appearance.open)appearance.close();
   busy('loading');redraw(true)
  }else busy(phase)
 }
 if(m.type==='state'){
  if(typeof m.workingFolder==='string')workingFolder=m.workingFolder;
  folderError=m.folderError||'';
  if(m.phase==='ready'){const oldfocus=s.focus;s.rows=m.rows;s.chosen=new Set(s.rows.filter(r=>r.checked&&op(r)).map(r=>r.id));s.focus=oldfocus;s.catalogOK=true;epoch=m.epoch;lastResult=m.result||'';$('sourceName').textContent=m.folder?'Папка':'GitHub';$('sourceLabel').textContent=m.folder?'По каталогу GitHub':'NXOpen-SCRIPTS';$('app').removeAttribute('aria-busy')}else if(m.phase==='error'||m.phase==='loading'){s.rows=[];s.focus='';s.chosen.clear();s.catalogOK=false;lastResult=''}busy(m.phase);redraw()}
 if(m.type==='number'){numberBusy(false);nd.querySelector('[value=existing]').checked=true;numberMode();for(const [i,val] of [m.prefix,m.start,m.end].entries()){const input=$(numberInputs[i]);input.value=val;input.readOnly=m.locked};$('registryPath').textContent=m.path;$('numberNote').textContent=m.message||'';if(!nd.open)nd.showModal()}
 if(m.type==='registry')$('registryPath').textContent=m.path;
 if(m.type==='numberError'){numberBusy(false);$('numberNote').textContent=m.message}
 if(m.type==='copyResult'){$('copyReport').textContent=m.ok?'Скопировано':'Повторить копирование';$('copyReport').title=m.ok?'':m.message}
 if(m.type==='numberClosed'&&nd.open)nd.close();
 if(m.type==='report'){if(m.pending)busy('pending');showReport(m)}
 });
 busy('loading');redraw();post('ready');
}
mount();
