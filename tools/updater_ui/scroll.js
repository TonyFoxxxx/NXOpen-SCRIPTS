// The list itself scrolls natively. This control only mirrors and changes scrollTop.
function railGeometry(viewHeight,contentHeight,headerHeight,trackHeight){
 const track=Math.max(0,trackHeight),max=Math.max(0,contentHeight-viewHeight);
 const page=Math.max(0,viewHeight-headerHeight),body=Math.max(1,contentHeight-headerHeight);
 const enabled=max>1&&page>0&&track>8;
 const size=enabled?Math.min(track-1,Math.max(Math.min(28,Math.round(track*.65)),Math.round(track*page/body))):0;
 return {max,page,size,travel:enabled?track-size:0,enabled};
}
function attachTableScroll(view,rail,thumb,win){
 const noop=()=>{};
 if(!win||!view||!rail||!thumb||!win.PointerEvent||!win.ResizeObserver||typeof rail.setPointerCapture!=='function')return noop;
 const card=view.parentElement,table=view.querySelector('table'),head=table&&table.tHead;
 if(!card||!head)return noop;
 const clamp=(v,min,max)=>Math.max(min,Math.min(max,v));
 let g=railGeometry(0,0,0,0),drag=null,ticket=0,aria=-1,lastOffset=-1;
 function sync(){
   if(!g.enabled||rail.hidden)return;
   const current=clamp(view.scrollTop,0,g.max),offset=Math.round(current*g.travel/g.max*100)/100,value=Math.round(current);
   if(offset!==lastOffset){thumb.style.transform='translateY('+offset+'px)';lastOffset=offset}
   if(value!==aria){rail.setAttribute('aria-valuenow',String(value));rail.setAttribute('aria-valuetext',Math.round(current/g.max*100)+' %');aria=value}
 }
 function stop(e){
   if(!drag||(e&&e.pointerId!=null&&e.pointerId!==drag.id))return;
   const id=drag.id;drag=null;rail.removeAttribute('data-dragging');
   if(rail.hasPointerCapture&&rail.hasPointerCapture(id))rail.releasePointerCapture(id);
 }
 function measure(){
   const h=Math.ceil(head.getBoundingClientRect().height),top=h+6,room=view.clientHeight-top-12;
   rail.style.top=top+'px';
   g=railGeometry(view.clientHeight,view.scrollHeight,h,room);
   if(!g.enabled){
     stop();rail.hidden=true;rail.tabIndex=-1;lastOffset=-1;aria=-1;
     rail.setAttribute('aria-valuemax','0');rail.setAttribute('aria-valuenow','0');rail.setAttribute('aria-valuetext','0 %');return;
   }
   rail.hidden=false;rail.tabIndex=0;thumb.style.height=g.size+'px';rail.setAttribute('aria-valuemax',String(Math.round(g.max)));aria=-1;sync();
 }
 function schedule(){if(!ticket)ticket=win.requestAnimationFrame(()=>{ticket=0;measure()})}
 function setPosition(next){if(g.enabled){view.scrollTop=clamp(next,0,g.max);sync()}}
 function dragTo(clientY){if(!drag||!g.travel)return;const y=clientY-rail.getBoundingClientRect().top;setPosition((y-g.size*drag.fraction)*g.max/g.travel)}
 const obs=new win.ResizeObserver(schedule);
 card.setAttribute('data-custom-scroll','');
 view.addEventListener('scroll',sync,{passive:true});obs.observe(view);obs.observe(table);obs.observe(head);win.addEventListener('resize',schedule,{passive:true});
 rail.addEventListener('pointerdown',e=>{
   if(e.button!==0||e.isPrimary===false||drag)return;measure();if(!g.enabled)return;
   const y=e.clientY-rail.getBoundingClientRect().top,offset=clamp(view.scrollTop,0,g.max)*g.travel/g.max;
   const fraction=y>=offset&&y<=offset+g.size?clamp((y-offset)/g.size,0,1):.5;
   e.preventDefault();rail.focus({preventScroll:true});
   try{rail.setPointerCapture(e.pointerId)}catch(_){return}
   drag={id:e.pointerId,fraction};rail.setAttribute('data-dragging','');dragTo(e.clientY);
 });
 rail.addEventListener('pointermove',e=>{if(drag&&e.pointerId===drag.id)dragTo(e.clientY)});
 rail.addEventListener('pointerup',stop);rail.addEventListener('pointercancel',stop);rail.addEventListener('lostpointercapture',stop);win.addEventListener('blur',()=>stop());
 rail.addEventListener('keydown',e=>{
   if(!g.enabled||e.ctrlKey||e.altKey||e.metaKey)return;const at=view.scrollTop,step=40;
   const next={ArrowUp:at-step,ArrowDown:at+step,PageUp:at-g.page,PageDown:at+g.page,Home:0,End:g.max,' ':at+(e.shiftKey?-1:1)*g.page}[e.key];
   if(typeof next==='number'){e.preventDefault();setPosition(next)}
 });
 rail.addEventListener('wheel',e=>{if(!g.enabled||e.ctrlKey||!e.deltaY)return;const step=e.deltaMode===1?16:e.deltaMode===2?g.page:1;
   const next=clamp(view.scrollTop+e.deltaY*step,0,g.max);if(next!==view.scrollTop){e.preventDefault();setPosition(next)}
 },{passive:false});
 measure();return measure;
}
