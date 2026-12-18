(function(root,factory){const maps=factory();if(typeof module==='object'&&module.exports)module.exports=maps;else root.DispatchDriverMaps=maps;})(typeof window==='object'?window:globalThis,()=>{
  'use strict';
  const esc=value=>String(value??'').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
  function destinationUrl(site,address){
    const destination=String(address||'').trim()||String(site||'').trim();
    if(!destination)return '';
    try{
      const url=new URL(destination);
      if(url.protocol==='https:'&&url.username===''&&url.password===''&&(
        ['maps.google.com','maps.app.goo.gl'].includes(url.hostname)||
        ['www.google.com','google.com'].includes(url.hostname)&&/^\/maps(?:\/|$)/.test(url.pathname)||
        url.hostname==='goo.gl'&&url.pathname.startsWith('/maps/')))return url.href;
    }catch{}
    return 'https://www.google.com/maps/dir/?api=1&destination='+encodeURIComponent(destination)+'&travelmode=driving';
  }
  function link(site,address,label,kind){
    const text=String(label||site||address||'').trim(),url=destinationUrl(site,address);
    return url?`<a class="tvx-map-link" data-map-site="${esc(kind)}" href="${esc(url)}" target="_blank" rel="noopener noreferrer" aria-label="${esc('Open '+(kind==='pickup'?'pickup':'drop-off')+' in Google Maps: '+text)}">${esc(text)} <span aria-hidden="true">↗</span></a>`:esc(text);
  }
  return {destinationUrl,link};
});
