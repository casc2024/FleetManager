(function(root,factory){const api=factory();if(typeof module==='object'&&module.exports)module.exports=api;else{root.DispatchNotifications=api;api.start();}})(typeof window!=='undefined'?window:globalThis,function(){
  'use strict';
  const acceptedText=n=>`${n.driverName||'El conductor'} aceptó el trabajo ${n.orderNo||('#'+n.jobId)}.`;
  function newUnread(rows,seen){return rows.filter(n=>!n.read&&!seen.has(String(n.id)));}
  function start(){
    const actions=document.querySelector('.enterprise-header-actions');if(!actions)return;
    const bell=document.createElement('button');bell.type='button';bell.className='dispatch-notification-bell';bell.textContent='🔔 Notificaciones';bell.setAttribute('aria-label','Notificaciones de aceptación de trabajos');actions.prepend(bell);
    const dialog=document.createElement('dialog');dialog.className='dispatch-notification-dialog';dialog.setAttribute('aria-label','Notificaciones de Dispatch');document.body.append(dialog);
    let rows=[],seen=new Set(),primed=false,loading=false,error='';
    async function request(path,body){const r=await fetch('/api/dispatch/workspace/'+path,{method:body===undefined?'GET':'POST',credentials:'same-origin',headers:{'Accept':'application/json',...(body===undefined?{}:{'Content-Type':'application/json'})},body:body===undefined?undefined:JSON.stringify(body)});if(!r.ok)throw Error(r.status===401||r.status===403?'La sesión no permite consultar estas notificaciones.':'No se pudieron cargar las notificaciones. Verifica la actualización de Dispatch.');return r.json();}
    function button(label,handler){const b=document.createElement('button');b.type='button';b.textContent=label;b.addEventListener('click',handler);return b;}
    function paint(){
      const unread=rows.filter(n=>!n.read).length;bell.textContent=`🔔 Notificaciones${unread?' ('+unread+')':''}`;
      if(!dialog.open)return;dialog.replaceChildren();
      const header=document.createElement('header'),title=document.createElement('h2');title.textContent='Notificaciones';header.append(title,button('Cerrar',()=>dialog.close()));dialog.append(header);
      const controls=document.createElement('div');controls.className='actions';controls.append(button('Marcar todas como leídas',async()=>{try{await request('notifications/0/read',{});await poll();}catch(e){error=e.message;paint();}}));
      if('Notification'in window)controls.append(button('Activar avisos de Windows',async()=>{try{const p=await Notification.requestPermission();error=p==='granted'?'Avisos habilitados mientras Dispatch permanezca abierto.':'Permiso no concedido. Revisa los permisos de Chrome/Edge.';}catch{error='Abre Dispatch mediante HTTPS para habilitar los avisos del navegador.';}paint();}));
      dialog.append(controls);
      if(error){const p=document.createElement('p');p.setAttribute('role','status');p.textContent=error;dialog.append(p);}
      if(!rows.length){const p=document.createElement('p');p.textContent='No hay aceptaciones de trabajos para mostrar.';dialog.append(p);}
      for(const n of rows){const article=document.createElement('article');article.className=n.read?'read':'unread';const text=document.createElement('strong');text.textContent=acceptedText(n);const time=document.createElement('small');time.textContent=new Date(n.createdAt).toLocaleString();article.append(text,time,button(n.read?'Leída':'Marcar leída',async()=>{try{await request(`notifications/${n.id}/read`,{});await poll();}catch(e){error=e.message;paint();}}));dialog.append(article);}
    }
    async function poll(){if(loading)return;loading=true;try{const next=await request('notifications');if(!Array.isArray(next))throw Error('Respuesta de notificaciones no válida.');if(primed){for(const n of newUnread(next,seen)){const toast=document.createElement('div');toast.className='dispatch-acceptance-toast';toast.setAttribute('role','status');toast.textContent=acceptedText(n);document.body.append(toast);setTimeout(()=>toast.remove(),9000);if('Notification'in window&&Notification.permission==='granted'){const notice=new Notification('Trabajo aceptado',{body:acceptedText(n),tag:'dispatch-accepted-'+n.id,icon:'/img/strata-logo.png'});notice.onclick=()=>{window.focus();if(!dialog.open)dialog.showModal();paint();notice.close();};}}}rows=next;for(const n of next)seen.add(String(n.id));primed=true;error='';paint();}catch(e){error=e.message;paint();}finally{loading=false;}}
    bell.addEventListener('click',()=>{if(!dialog.open)dialog.showModal();paint();void poll();});
    window.addEventListener('dispatch-state-changed',()=>void poll());document.addEventListener('visibilitychange',()=>{if(!document.hidden)void poll();});setInterval(()=>void poll(),5000);void poll();
    document.addEventListener('click',async event=>{
      const b=event.target.closest('[data-action="pair-driver"]');if(!b)return;event.preventDefault();b.disabled=true;
      try{const result=await request(`drivers/${Number(b.dataset.id)}/pairing`,{});const data=result.datos||result.data||result;const token=data.pairingToken;if(!/^[a-f0-9]{64}$/.test(token||''))throw Error('No se pudo generar el enlace de vinculación.');
        const pair=document.createElement('dialog');pair.className='dispatch-notification-dialog';const h=document.createElement('h2');h.textContent='Vincular STRATA Driver';const p=document.createElement('p');p.textContent='Comparte este enlace privado únicamente con este conductor. Expira en 15 minutos y se utiliza una sola vez. En la app, abre Settings → Identificar conductor y usa este código de activación una sola vez. Después, cada nueva orden aparecerá automáticamente en Jobs como Pendiente.';const input=document.createElement('textarea');input.readOnly=true;input.value=location.origin+'/dispatch-driver-connect/'+token;pair.append(h,p,input,button('Copiar enlace',async()=>{try{await navigator.clipboard.writeText(input.value);}catch{input.focus();input.select();}}),button('Cerrar',()=>{pair.close();pair.remove();}));document.body.append(pair);pair.showModal();
      }catch(e){alert(e.message);}finally{b.disabled=false;}
    });
  }
  return{acceptedText,newUnread,start};
});
