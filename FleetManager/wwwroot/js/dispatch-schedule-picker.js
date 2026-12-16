/* Shared dispatch dates stay MM/DD/YYYY; persisted times stay HH:mm (US Central). */
(() => {
  'use strict';
  for (const root of document.querySelectorAll('#project-editor, #editor, #content')) {
  const popupId=root.id+'-schedule-popup';
  const pad = n => String(n).padStart(2, '0');
  const formatDate = d => `${pad(d.getMonth()+1)}/${pad(d.getDate())}/${d.getFullYear()}`;
  const dateValue = s => {
    const m = /^(\d{2})\/(\d{2})\/(\d{4})$/.exec(s);
    if (!m) return null;
    const d = new Date(+m[3], +m[1]-1, +m[2], 12);
    return formatDate(d) === s ? d : null;
  };
  const button = (text, action, extra='') => `<button type="button" data-pick="${action}" ${extra}>${text}</button>`;
  let active = null;
  function close(restore=false) {
    if (!active) return;
    const {panel, trigger} = active;
    panel.remove(); trigger.setAttribute('aria-expanded', 'false'); active = null;
    if (restore) trigger.focus();
    root.dispatchEvent(new CustomEvent('dispatch-schedule-close',{bubbles:true}));
  }
  function commit(value) {
    const input = active.input;
    input.value = value;
    const native = input.closest('.date-input')?.querySelector('[data-calendar]');
    if (native) { const d=dateValue(value.split(' – ')[0]); native.value=d ? `${d.getFullYear()}-${pad(d.getMonth()+1)}-${pad(d.getDate())}` : ''; }
    input.dispatchEvent(new Event('input', {bubbles:true}));
    input.dispatchEvent(new Event('change', {bubbles:true}));
    close(true);
  }
  function chooseDate(value) {
    const a=active;
    if(a.rangePicker&&a.range){
      if(!a.awaitingEnd){a.rangeStart=value;a.rangeEnd='';a.draft=value;a.awaitingEnd=true;calendar();return;}
      const dates=[a.rangeStart,value].sort((x,y)=>dateValue(x)-dateValue(y));
      a.input.dataset.rangeEnd=`${dateValue(dates[1]).getFullYear()}-${pad(dateValue(dates[1]).getMonth()+1)}-${pad(dateValue(dates[1]).getDate())}`;
      return commit(dates[0]+' – '+dates[1]);
    }
    a.draft=value;
    if(a.autoApply){a.input.dataset.rangeEnd='';return commit(value);}
    calendar();a.panel.querySelector('.selected')?.focus();
  }
  function position() {
    if (!active) return;
    const {panel, trigger} = active, r=trigger.closest('.schedule-control').getBoundingClientRect();
    panel.style.left = `${Math.max(8, Math.min(r.left, innerWidth-panel.offsetWidth-8))}px`;
    const below=innerHeight-r.bottom-8, above=r.top-8;
    panel.style.top = `${Math.max(8, below>=panel.offsetHeight || below>=above ? Math.min(r.bottom+6,innerHeight-panel.offsetHeight-8) : r.top-panel.offsetHeight-6)}px`;
  }
  function calendar() {
    const a=active, y=a.month.getFullYear(), m=a.month.getMonth(), first=new Date(y,m,1,12), offset=first.getDay();
    const monthNames=Array.from({length:12},(_,i)=>new Date(2026,i,1).toLocaleString('en-US',{month:'long'}));
    let cells='';
    for(let i=0;i<42;i++) {
      const d=new Date(y,m,1-offset+i,12), value=formatDate(d), selected=value===a.draft||value===a.rangeStart||value===a.rangeEnd, today=value===formatDate(new Date());
      cells+=button(d.getDate(),'day',`data-value="${value}" aria-label="${d.toLocaleDateString('en-US',{month:'long',day:'numeric',year:'numeric'})}" aria-pressed="${selected}" class="schedule-day ${d.getMonth()!==m?'outside':''} ${selected?'selected':''} ${today?'today':''}" tabindex="${selected||!a.draft&&i===offset?'0':'-1'}"`);
    }
    a.panel.innerHTML=`${a.rangePicker?`<div class="schedule-selection-mode">${button('Single date','single-mode',`aria-pressed="${!a.range}"`)}${button('Date range','range-mode',`aria-pressed="${a.range}"`)}</div><p class="schedule-range-help">${a.range?(a.awaitingEnd?'Select the end date':'Select the start date, then the end date'):'Select a date to filter immediately'}</p>`:''}<div class="schedule-shortcuts">${button('Today','today')}${button('Tomorrow','tomorrow')}${button('+1 Week','week')}${button('+1 Month','month')}</div><div class="schedule-month">${button('‹','previous','aria-label="Previous month"')}<select aria-label="Month">${monthNames.map((n,i)=>`<option value="${i}" ${i===m?'selected':''}>${n}</option>`).join('')}</select><input type="number" aria-label="Year" min="1900" max="9999" value="${y}">${button('›','next','aria-label="Next month"')}</div><div class="schedule-weekdays" aria-hidden="true">${['Su','Mo','Tu','We','Th','Fr','Sa'].map(d=>`<span>${d}</span>`).join('')}</div><div class="schedule-days" role="group" aria-label="Calendar days">${cells}</div><div class="schedule-bottom">${button('Clear','clear')}${button('Cancel','cancel')}${!a.autoApply?button('Apply','apply','class="schedule-primary"'):''}</div>`;
    position();
  }
  function time() {
    const a=active, hour=a.hour, display=a.mode===24?pad(hour):`${pad(hour%12||12)}`;
    const list=(kind,count,current,start=0)=>`<div class="schedule-time-list" role="group" aria-label="${kind}">${Array.from({length:count},(_,i)=>button(pad(i+start),kind.toLowerCase(),`data-value="${i+start}" aria-pressed="${i+start===current}" class="${i+start===current?'selected':''}"`)).join('')}</div>`;
    a.panel.innerHTML=`<div class="schedule-time-heading"><span>Time <strong>${display}:${pad(a.minute)}${a.mode===12?(hour>=12?' PM':' AM'):''}</strong></span><div>${button('24H','24','aria-pressed="'+(a.mode===24)+'"')}${button('12H','12','aria-pressed="'+(a.mode===12)+'"')}</div></div><div class="schedule-clock"><div><small>Hours</small>${list('Hours',a.mode===24?24:12,a.mode===24?hour:hour%12||12,a.mode===24?0:1)}</div><div><small>Minutes</small>${list('Minutes',60,a.minute)}</div></div>${a.mode===12?`<div class="schedule-period">${button('AM','am','aria-pressed="'+(hour<12)+'"')}${button('PM','pm','aria-pressed="'+(hour>=12)+'"')}</div>`:''}<small class="schedule-zone">Schedule · US Central</small><div class="schedule-shifts"><small>Operating shifts</small>${button('06:00 Morning','shift','data-value="6"')}${button('14:00 Afternoon','shift','data-value="14"')}${button('22:00 Night','shift','data-value="22"')}</div><div class="schedule-bottom">${button('Now','now')}${button('Clear','clear')}${button('Confirm','apply','class="schedule-primary"')}</div>`;
    a.panel.querySelectorAll('.schedule-time-list .selected').forEach(el=>{el.parentElement.scrollTop=el.offsetTop-(el.parentElement.clientHeight-el.offsetHeight)/2;});
    position();
  }
  function open(input, trigger) {
    if(active?.input===input) {close(true);return;}
    close();
    const panel=document.createElement('div'), isDate=!!input.dataset.dateText;
    panel.className='schedule-popup'; panel.id=popupId; panel.setAttribute('role','dialog');panel.setAttribute('aria-label',isDate?'Choose date':'Choose time');
    root.append(panel);trigger.setAttribute('aria-expanded','true');
    const d=dateValue(input.value.split(' – ')[0])||new Date(), parts=/^(\d{2}):(\d{2})$/.exec(input.value);
    active={input,trigger,panel,isDate,draft:dateValue(input.value)?input.value:'',month:new Date(d.getFullYear(),d.getMonth(),1,12),hour:parts?+parts[1]:6,minute:parts?+parts[2]:0,mode:24,rangePicker:input.dataset.rangePicker==='true',autoApply:input.dataset.autoApply==='true',range:input.dataset.selectionMode==='range',rangeStart:'',rangeEnd:'',awaitingEnd:false};
    if(active.rangePicker&&active.range){const dates=input.value.split(' – ');active.rangeStart=dates[0]||'';active.rangeEnd=dates[1]||'';active.draft=active.rangeStart;}
    if(isDate)calendar();else time();
    panel.addEventListener('click',e=>{
      const b=e.target.closest('[data-pick]');if(!b)return;e.preventDefault();
      const action=b.dataset.pick,a=active;if(!a)return;
      if(action==='cancel')return close(true);
      if(action==='clear'){a.input.dataset.rangeEnd='';return commit('');}
      if(action==='apply') {if(a.isDate&&!a.draft)return;return commit(a.isDate?a.draft:`${pad(a.hour)}:${pad(a.minute)}`);}
      if(a.isDate){
        if(action==='single-mode'||action==='range-mode'){a.range=action==='range-mode';a.input.dataset.selectionMode=a.range?'range':'single';a.awaitingEnd=false;a.rangeStart='';a.rangeEnd='';calendar();return;}
        if(action==='day')return chooseDate(b.dataset.value);
        if(action==='previous'||action==='next')a.month=new Date(a.month.getFullYear(),a.month.getMonth()+(action==='next'?1:-1),1,12);
        else {const d=new Date();d.setHours(12,0,0,0);if(action==='tomorrow')d.setDate(d.getDate()+1);if(action==='week')d.setDate(d.getDate()+7);if(action==='month'){const day=d.getDate();d.setDate(1);d.setMonth(d.getMonth()+1);d.setDate(Math.min(day,new Date(d.getFullYear(),d.getMonth()+1,0).getDate()));}a.draft=formatDate(d);a.month=new Date(d.getFullYear(),d.getMonth(),1,12);if(a.autoApply)return chooseDate(a.draft);}
        calendar();
      }else{
        if(action==='hours')a.hour=a.mode===24?+b.dataset.value:(+b.dataset.value%12)+(a.hour>=12?12:0);
        if(action==='minutes')a.minute=+b.dataset.value;
        if(action==='12'||action==='24')a.mode=+action;
        if(action==='am')a.hour%=12;if(action==='pm')a.hour=a.hour%12+12;
        if(action==='shift'){a.hour=+b.dataset.value;a.minute=0;}
        if(action==='now'){const parts=new Intl.DateTimeFormat('en-US',{timeZone:'America/Chicago',hour:'2-digit',minute:'2-digit',hourCycle:'h23'}).formatToParts(new Date());a.hour=+parts.find(p=>p.type==='hour').value;a.minute=+parts.find(p=>p.type==='minute').value;}
        time();a.panel.querySelector(`[data-pick="${action}"]${b.dataset.value?`[data-value="${b.dataset.value}"]`:''}`)?.focus({preventScroll:true});
      }
    });
    panel.addEventListener('change',e=>{if(!active?.isDate)return;const y=+panel.querySelector('[aria-label="Year"]').value,m=+panel.querySelector('[aria-label="Month"]').value;if(y>=1900&&y<=9999){active.month=new Date(y,m,1,12);calendar();}});
    panel.addEventListener('keydown',e=>{
      if(!active?.isDate||!e.target.matches('.schedule-day'))return;
      const step={ArrowLeft:-1,ArrowRight:1,ArrowUp:-7,ArrowDown:7}[e.key];if(!step)return;e.preventDefault();const d=dateValue(e.target.dataset.value);d.setDate(d.getDate()+step);active.draft=formatDate(d);active.month=new Date(d.getFullYear(),d.getMonth(),1,12);calendar();panel.querySelector('.selected')?.focus();
    });
    panel.querySelector('.selected,button')?.focus({preventScroll:true});
  }
  function enhance() {
    root.querySelectorAll('[data-date-text],input[type="time"]').forEach(input=>{
      if(input.dataset.scheduleEnhanced)return;input.dataset.scheduleEnhanced='true';
      const isDate=!!input.dataset.dateText;
      let wrap=isDate?input.closest('.date-input'):null;
      if(!wrap){wrap=document.createElement('span');input.before(wrap);wrap.append(input);}
      wrap.classList.add('schedule-control');
      if(isDate){const native=wrap.querySelector('[data-calendar]');if(native){native.hidden=true;native.tabIndex=-1;}}
      else {input.type='text';input.inputMode='numeric';input.placeholder='HH:mm';input.maxLength=5;input.pattern='([01][0-9]|2[0-3]):[0-5][0-9]';input.title='Enter time as HH:mm (00:00–23:59), US Central.';}
      const trigger=document.createElement('button');trigger.type='button';trigger.className='schedule-trigger';trigger.setAttribute('aria-label','Choose '+(input.closest('label')?.childNodes[0]?.textContent.trim()||(isDate?'date':'time')));trigger.setAttribute('aria-haspopup','dialog');trigger.setAttribute('aria-controls',popupId);trigger.setAttribute('aria-expanded','false');
      trigger.innerHTML=isDate?'<svg viewBox="0 0 24 24"><rect x="4" y="5" width="16" height="16" rx="2"/><path d="M8 3v4m8-4v4M4 11h16"/></svg>':'<svg viewBox="0 0 24 24"><circle cx="12" cy="12" r="9"/><path d="M12 6v6l4 2"/></svg>';
      wrap.append(trigger);trigger.addEventListener('click',e=>{e.preventDefault();open(input,trigger);});
      input.addEventListener('keydown',e=>{if(e.key==='ArrowDown'&&e.altKey){e.preventDefault();open(input,trigger);}});
    });
  }
  new MutationObserver(()=>{if(active&&!active.input.isConnected)close();enhance();}).observe(root,{childList:true,subtree:true});enhance();
  document.addEventListener('pointerdown',e=>{if(active&&!active.panel.contains(e.target)&&!active.input.closest('.schedule-control').contains(e.target))close();},true);
  root.addEventListener('keydown',e=>{if(e.key==='Escape'&&active){e.preventDefault();e.stopImmediatePropagation();close(true);}},true);
  root.addEventListener('cancel',e=>{if(active){e.preventDefault();close(true);}});
  root.addEventListener('close',()=>close());
  root.addEventListener('scroll',()=>close());window.addEventListener('resize',position);
  }
})();
