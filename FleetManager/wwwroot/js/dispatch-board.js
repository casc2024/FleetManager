/* Date-scoped dispatch board; all views share the same saved orders and jobs. */
(() => {
  'use strict';
  const closed = s => ['Completed','Cancelled','Declined','Ended'].includes(s);
  const statuses = ['Unassigned','Assigned','Sent','Declined','Accepted','In progress','Paused','Submitted','Completed','Cancelled','Ended'];
  const label = s => s==='In progress'?'In Transit':s;
  const iso = d => `${d.getFullYear()}-${String(d.getMonth()+1).padStart(2,'0')}-${String(d.getDate()).padStart(2,'0')}`;
  const day = v => new Date(v+'T12:00:00');
  const shift = (v,n) => {const d=day(v);d.setDate(d.getDate()+n);return iso(d);};
  const today = () => {const p=new Intl.DateTimeFormat('en-US',{timeZone:'America/Chicago',year:'numeric',month:'2-digit',day:'2-digit'}).formatToParts(new Date());return ['year','month','day'].map(k=>p.find(x=>x.type===k).value).join('-');};
  class DispatchBoard {
    constructor(context) {this.c=context;this.day=today();this.endDay='';this.week=false;this.view='Orders';this.side='Driver';this.active=false;this.status='';this.vendor='';this.vendorQuery='';this.filters=false;this.collapsed=new Set();this.expanded=new Set();this.metricToken=0;this.gpsCache=new Map();this.driverType='All';this.driverVendor='';this.driverEquipment='';this.driverAvailability='All';}
    captureScroll() {
      const root=document.querySelector('.dispatch-planner.dispatch-apex');
      if(!root)return;
      this.paneScroll=[...root.children].map(p=>({top:p.scrollTop,left:p.scrollLeft}));
    }
    mountPanes() {
      this.paneObserver?.disconnect();
      const root=document.querySelector('.dispatch-planner.dispatch-apex');
      if(!root)return;
      const resize=()=>{
        if(!root.isConnected)return;
        const top=root.getBoundingClientRect().top;
        root.style.setProperty('--dispatch-pane-height',`${Math.max(240,window.innerHeight-Math.max(0,top)-12)}px`);
      };
      resize();
      [...root.children].forEach((pane,i)=>{
        pane.setAttribute('tabindex','0');
        pane.setAttribute('role','region');
        pane.setAttribute('aria-label',i===0?'Dispatch drivers and vendors':'Dispatch orders and jobs');
        pane.scrollTop=this.paneScroll?.[i]?.top||0;
        pane.scrollLeft=this.paneScroll?.[i]?.left||0;
      });
      this.paneResizeHandler&&window.removeEventListener('resize',this.paneResizeHandler);
      this.paneResizeHandler=resize;
      window.addEventListener('resize',resize);
      this.paneObserver=new ResizeObserver(resize);
      for(const element of document.querySelectorAll('.enterprise-topbar,#notice'))this.paneObserver.observe(element);
    }
    range(week=this.week) {if(this.endDay)return {from:this.day,to:this.endDay};const d=day(this.day);if(week)d.setDate(d.getDate()-(d.getDay()+6)%7);const from=iso(d);return {from,to:shift(from,week?6:0)};}
    dateOrders(range=this.range()) {return this.c.state().orders.filter(o=>o.serviceDate>=range.from&&o.serviceDate<=range.to);}
    matchesJob(j) {return (!this.active||!closed(j.status))&&(!this.status||j.status===this.status)&&(!this.vendor||j.vendor===this.vendor);}
    selection(range=this.range()) {
      const s=this.c.state(),q=this.c.query().trim().toLowerCase(),search=x=>[x.orderNo,x.customer,x.name,x.material,x.pickup,x.delivery,x.driverName,x.vendor,x.truck,x.trailer,x.id].some(v=>String(v??'').toLowerCase().includes(q));
      const jobs=[],orders=this.dateOrders(range).filter(o=>{
        if(this.c.section()==='Assigned'&&!s.jobs.some(j=>j.orderId===o.id&&!closed(j.status)))return false;
        if(this.active&&['Completed','Cancelled','Canceled'].includes(o.status))return false;
        const all=s.jobs.filter(j=>j.orderId===o.id),matching=all.filter(j=>this.matchesJob(j)&&(!q||search(o)||search(j)));
        if((all.length||this.status||this.vendor)&&!matching.length)return false;
        if(!all.length&&q&&!search(o))return false;
        jobs.push(...matching);return true;
      });
      orders.sort((a,b)=>b.id-a.id);
      return {orders,jobs};
    }
    jobVisible(j) {return this.visibleJobs?.has(j.id)??false;}
    initials(name) {return String(name||'?').trim().split(/\s+/).map(s=>s[0]).slice(0,2).join('').toUpperCase();}
    statusPanel() {
      const c=this.c,s=c.state(),orders=this.dateOrders(),ids=new Set(orders.map(o=>o.id)),jobs=s.jobs.filter(j=>ids.has(j.orderId)),drivers=s.drivers.filter(d=>d.active),busy=new Set(jobs.filter(j=>!closed(j.status)).map(j=>j.driverId)),accepted=jobs.filter(j=>['Accepted','In progress','Paused','Submitted','Completed'].includes(j.status)).length;
      return `<section class="dispatch-status"><header class="dispatch-day-heading"><h2><span aria-hidden="true">▣</span> Daily Dispatch</h2><time>${c.date(this.range().from)}${this.range().to!==this.range().from?' – '+c.date(this.range().to):''}</time></header><div class="dispatch-status-kpis"><div><span>Jobs accepted</span><strong>${accepted} <small>/ ${jobs.length}</small></strong><small>${jobs.length?c.num(accepted/jobs.length*100)+'% of jobs':'No jobs scheduled'}</small></div><div><span>Drivers available</span><strong>${drivers.filter(d=>d.dispatchEligible!==false&&!busy.has(d.id)).length} <small>/ ${drivers.length}</small></strong><small>Active drivers in this period</small></div></div><div class="dispatch-status-counts">${[['NOT STARTED',statuses.slice(0,5)],['IN PROGRESS / CLOSED',statuses.slice(5)]].map(([title,ss])=>`<div><small>${title}</small>${ss.map(st=>`<div><span>${label(st)}</span><b class="dispatch-count-${st.replace(/ /g,'-')}">${jobs.filter(j=>j.status===st).length}</b></div>`).join('')}</div>`).join('')}</div><p class="dispatch-availability-note">Availability = active drivers with eligible equipment and no open assignment in this period.</p></section>`;
    }
    driverMatches(d){const s=this.c.state(),ids=new Set(this.dateOrders().map(o=>o.id)),busy=s.jobs.some(j=>j.driverId===d.id&&ids.has(j.orderId)&&!closed(j.status));return (this.driverType==='All'||(d.vendorId?'External':'Internal')===this.driverType)&&(!this.driverVendor||String(d.vendorId)===this.driverVendor)&&(!this.driverEquipment||d.truckType===this.driverEquipment)&&(this.driverAvailability==='All'||this.driverAvailability==='Available'&&d.dispatchEligible!==false&&!busy||this.driverAvailability==='Assigned'&&busy||this.driverAvailability==='Equipment required'&&d.dispatchEligible===false);}
    driverFilters(){const s=this.c.state(),esc=this.c.esc;const select=(id,label,value,rows)=>`<label>${label}<select id="${id}">${rows.map(([v,l])=>`<option value="${esc(v)}" ${v===value?'selected':''}>${esc(l)}</option>`).join('')}</select></label>`;return `<div class="dispatch-fleet-filters">${select('boardDriverType','Driver Type',this.driverType,[['All','All Drivers'],['Internal','Internal'],['External','External']])}${select('boardDriverVendor','Vendor Fleet',this.driverVendor,[['','All Vendor Fleets'],...(s.accounts||[]).filter(a=>window.DispatchFleet.isFleet(a)&&a.status==='Active').map(a=>[String(a.id),a.name])])}${select('boardDriverEquipment','Equipment Type',this.driverEquipment,[['','All equipment'],...[...new Set(s.drivers.map(d=>d.truckType).filter(Boolean))].map(t=>[t,t])])}${select('boardDriverAvailability','Availability',this.driverAvailability,['All','Available','Assigned','Equipment required'].map(v=>[v,v]))}</div>`;}
    sidebar() {
      const c=this.c,s=c.state(),q=c.driverQuery().toLowerCase(),drivers=s.drivers.filter(d=>d.active&&this.driverMatches(d)&&(!q||[d.name,d.phone,d.email,d.truck,d.truckType,d.vendorName,...s.jobs.filter(j=>j.driverId===d.id).map(j=>j.truck)].some(v=>String(v||'').toLowerCase().includes(q)))),ids=new Set(this.dateOrders().map(o=>o.id));
      const driverTile=d=>{
        const jobs=s.jobs.filter(j=>j.driverId===d.id&&ids.has(j.orderId)&&!closed(j.status)),transit=jobs.find(j=>j.status==='In progress'),located=jobs.find(j=>s.locations.some(l=>l.jobId===j.id)),status=d.dispatchEligible===false?'Equipment required':transit?'In transit':jobs.length?'Assigned':'Available';
        return `<article class="driver-tile ${d.dispatchEligible===false?'ineligible':jobs.length?'busy':'available'}" draggable="${d.dispatchEligible!==false}" data-board-driver="${d.id}"><div class="dispatch-driver-identity"><span class="dispatch-avatar">${c.esc(this.initials(d.name))}</span><div><strong>${c.esc(d.name)}</strong>${d.truck?`<small>${c.esc('Truck '+d.truck)}</small>`:''}<small>${c.esc(d.truckType||'No registered truck')}</small><small>${c.esc(d.vendorName||window.tervoxCompanyName||'Own company')}</small></div><span class="dispatch-resource-status ${d.dispatchEligible===false?'ineligible':jobs.length?'busy':'available'}">${status}</span></div><footer><small><span aria-hidden="true">${jobs.length?'▣':'●'}</span> ${jobs.length} open ${jobs.length===1?'job':'jobs'}</small><div class="actions">${c.vendorMode?.()?'':located?c.btn('board-gps','View GPS',located.orderId):c.btn('edit-driver','Edit',d.id)}${c.btn('pair-driver','Link app',d.id)}${c.btn('assign-driver','Assign',d.id,'class="dispatch-assign" '+(d.dispatchEligible===false?'disabled aria-disabled="true" title="Assign eligible equipment first"':''))}</div></footer></article>`;
      };
      const fleets=(c.vendorMode?.()?[]:(s.accounts||[])).filter(v=>!v.deleted&&window.DispatchFleet.isFleet(v)&&v.status==='Active'&&this.driverType!=='Internal'&&(!this.driverVendor||String(v.id)===this.driverVendor)&&(!q||v.name.toLowerCase().includes(q)||drivers.some(d=>Number(d.vendorId)===v.id)));
      const fleetTiles=fleets.map(vendor=>`<section class="dispatch-fleet-driver-group" data-board-fleet-group="${vendor.id}"><article class="driver-tile available dispatch-vendor-fleet-tile" draggable="true" data-board-vendor-fleet="${vendor.id}"><div class="dispatch-driver-identity"><span class="dispatch-avatar" aria-hidden="true">▦</span><div><strong>${c.esc(vendor.name)}</strong><small>Vendor Fleet</small></div></div><footer><small>${s.jobs.filter(j=>Number(j.vendorId)===vendor.id&&ids.has(j.orderId)&&!closed(j.status)).length} open jobs</small><div class="actions">${c.btn('new-driver','+ Driver','',`data-vendor="${vendor.id}" aria-label="Add driver to ${c.esc(vendor.name)}"`)}${c.btn('assign-vendor-fleet','Assign',vendor.id,'class="dispatch-assign"')}</div></footer></article><div class="dispatch-fleet-driver-members" aria-label="${c.esc(vendor.name)} drivers">${drivers.filter(d=>Number(d.vendorId)===vendor.id).map(driverTile).join('')||'<p class="dispatch-resource-empty">No matching drivers in this fleet. Use + Driver to register a driver.</p>'}</div></section>`).join('');
      const grouped=new Set(fleets.map(v=>v.id)),driverTiles=drivers.filter(d=>!grouped.has(Number(d.vendorId))).map(d=>driverTile(d)).join('')||(!fleetTiles?'<p class="dispatch-resource-empty">No matching drivers. Clear search or add a driver.</p>':'');
      const vendors=[...new Set(s.jobs.map(j=>j.vendor).filter(Boolean))].filter(v=>v.toLowerCase().includes(this.vendorQuery.toLowerCase())).sort();
      return `<aside class="dispatch-resource-panel">${this.statusPanel()}<div class="dispatch-resource-heading"><h3>PERSONNEL & CONTRACTORS</h3>${c.btn('new-driver','+ Driver')}</div><nav class="dispatch-resource-tabs" aria-label="Dispatch resources">${['Driver','Vendor'].map(v=>c.btn('board-side',v==='Driver'?'Drivers':'Vendors',v,`aria-pressed="${this.side===v}"`)).join('')}</nav>${this.side==='Driver'?`<div class="dispatch-resource-search"><input id="driverSearch" type="search" value="${c.esc(c.driverQuery())}" placeholder="Search drivers or Vendor Fleet" aria-label="Search drivers or Vendor Fleet">${c.driverQuery()?c.btn('board-clear-driver','×','','aria-label="Clear driver search"'):''}</div>${this.driverFilters()}<p class="muted">Drag an eligible driver or Vendor Fleet onto an order, or select Assign.</p>${fleetTiles}${driverTiles}`:`<input id="boardVendorSearch" type="search" value="${c.esc(this.vendorQuery)}" placeholder="Search vendors" aria-label="Search vendors">${c.btn('board-vendor','All vendors','',`aria-pressed="${!this.vendor}"`)}${vendors.map(v=>c.btn('board-vendor',c.esc(v),c.esc(v),`aria-pressed="${this.vendor===v}"`)).join('')||'<p>No vendors recorded on jobs.</p>'}`}</aside>`;
    }
    calendarStatus(order) {
      if(['Cancelled','Canceled'].includes(order.status))return 'cancelled';
      const jobs=this.c.state().jobs.filter(j=>j.orderId===order.id);
      if(jobs.some(j=>['In progress','In Transit'].includes(j.status)))return 'transit';
      const remaining=jobs.filter(j=>!['Cancelled','Declined','Ended'].includes(j.status));
      if(remaining.length&&remaining.every(j=>j.status==='Completed'))return 'complete';
      if(jobs.length&&jobs.every(j=>['Cancelled','Canceled'].includes(j.status)))return 'cancelled';
      if(!jobs.length&&order.status==='Completed')return 'complete';
      if(!jobs.length&&['In progress','In Transit'].includes(order.status))return 'transit';
      return '';
    }
    calendar() {
      const c=this.c,range=this.range(),selected=this.selection(range),days=Array.from({length:this.endDay?Math.round((day(range.to)-day(range.from))/86400000)+1:this.week?7:1},(_,i)=>shift(range.from,i));
      return `<div class="dispatch-calendar ${this.week?'':'single'}" aria-label="Dispatch calendar">${days.map(d=>`<section class="dispatch-calendar-day ${d===this.day?'selected':''}"><h3>${c.btn('board-day',c.date(d),d)}</h3>${selected.orders.filter(o=>o.serviceDate===d).map(o=>`<button type="button" class="dispatch-calendar-order ${this.calendarStatus(o)}" data-action="board-open-order" data-id="${o.id}"><strong>${c.esc(o.orderNo)}</strong><span>${c.esc(o.name)}</span><small>${c.esc(o.scheduledStart||'Time pending')} · ${selected.jobs.filter(j=>j.orderId===o.id).length} jobs</small></button>`).join('')||'<small>No orders</small>'}</section>`).join('')}</div>`;
    }
    drivers() {
      const c=this.c,s=c.state(),jobs=this.selection().jobs,rows=s.drivers.filter(d=>d.active&&(!(c.query()||this.status||this.vendor)||jobs.some(j=>j.driverId===d.id))&&(!c.driverQuery()||[d.name,d.phone].some(v=>String(v||'').toLowerCase().includes(c.driverQuery().toLowerCase())))),p=c.paginate(rows,'board-drivers');
      return `<div class="dispatch-driver-roster">${c.table(['Driver','Phone','Jobs in period','Open jobs','Actions'],p.rows.map(d=>`<tr><td>${c.esc(d.name)}</td><td>${c.esc(d.phone)}</td><td>${jobs.filter(j=>j.driverId===d.id).length}</td><td>${jobs.filter(j=>j.driverId===d.id&&!closed(j.status)).length}</td><td>${c.btn('assign-driver','Assign',d.id)} ${c.vendorMode?.()?'':c.btn('edit-driver','Edit',d.id)} ${c.btn('pair-driver','Link app',d.id)}</td></tr>`))}${p.html}</div>`;
    }
    manifest(selection) {
      const c=this.c,s=c.state(),p=c.paginate(selection.orders,'board-orders');
      const rows=p.rows.map(o=>{
        const jobs=selection.jobs.filter(j=>j.orderId===o.id),started=jobs.filter(j=>j.status==='In progress'),status=['Cancelled','Canceled'].includes(o.status)?'Cancelled':started.length?'In progress':jobs.length&&jobs.every(j=>j.status==='Completed')?'Completed':o.status||'Assigned',open=this.expanded.has(o.id),tons=Number(o.requestedTons)||0;
        const detail=open?c.orderCard(o,false).replace('data-order="'+o.id+'"','data-order-detail="'+o.id+'"'):'';
        return `<tr data-order="${o.id}" class="dispatch-manifest-row ${open?'expanded':''}" tabindex="0" aria-expanded="${open}" aria-label="${c.esc(o.orderNo)} details" aria-controls="dispatch-order-detail-${o.id}"><td><button type="button" class="dispatch-reference" data-action="board-toggle" data-id="${o.id}" aria-expanded="${open}">${c.esc(o.orderNo)}</button><small>${c.date(o.serviceDate)}</small></td><td><strong class="dispatch-order-name">${c.esc(o.name||'Project pending')}</strong><span class="dispatch-order-customer">${c.esc(o.customer||'Customer pending')}</span>${o.incomingSourceOrderNo?`<small>Received · ${c.esc(o.incomingSourceOrderNo)}</small>`:''}<small>⌖ ${c.esc(o.delivery||'Destination pending')}</small></td><td><span class="dispatch-material">${c.esc(o.material||'Material pending')}</span><small class="dispatch-mono">${tons?c.num(tons)+' tons scheduled':'Tonnage not recorded'}</small><small>${c.num(o.approvedTons||0)} tons verified</small></td><td>${jobs.length?jobs.slice(0,2).map(j=>`<div class="dispatch-manifest-driver"><span class="dispatch-mini-avatar">${c.esc(this.initials(j.driverName||j.vendor))}</span><div><strong>${c.esc(j.driverName||j.vendor||'Unassigned room')}</strong><small>${c.esc(j.truck||(j.assignedCompanyId?'Company assignment':'Truck pending'))}</small></div></div>`).join('')+(jobs.length>2?`<small>+${jobs.length-2} more · open details</small>`:''):'<span class="dispatch-unassigned">Unassigned</span>'}</td><td><strong class="dispatch-mono">${c.esc(o.scheduledStart||'Time pending')}</strong><small>${c.date(o.serviceDate)}</small><small>US Central</small></td><td><span class="dispatch-manifest-status ${status==='Cancelled'?'cancelled':status==='In progress'?'transit':status==='Completed'?'complete':'pending'}"><i></i>${c.esc(label(status))}</span></td><td><div class="dispatch-manifest-actions">${c.btn('new-job',c.selectedDriver?.()?'Assign '+c.esc(c.selectedDriver()):'Assign driver',o.id)}${c.btn('edit-order',c.vendorMode?.()?'Edit allocation':'Edit order',o.id)}${!c.vendorMode?.()&&!['Completed','Cancelled','Canceled','Ended'].includes(status)?c.btn('cancel-order','Cancel order',o.id,'class="danger"'):''}${!open?c.assignmentPicker?.(o.id)||'':''}</div></td></tr>${open?`<tr id="dispatch-order-detail-${o.id}" class="dispatch-expanded-row"><td colspan="7">${detail}</td></tr>`:''}`;
      });
      return `<section class="dispatch-manifest"><header><h2><span></span> LOAD & DISPATCH MANIFEST</h2><small>Showing <b>${p.rows.length}</b> of <b>${selection.orders.length}</b> orders · ${selection.jobs.length} jobs</small></header>${c.table(['Order / date','Project / customer & destination','Material / quantity','Driver & truck','Schedule','Status','Actions'],rows,'No orders for selected dates. Create a new order or change the date.')}<footer><p><span aria-hidden="true">●</span> Only verified loads contribute to delivered totals.</p>${p.html}</footer></section>`;
    }
    metrics(selection) {
      const c=this.c,ids=new Set(selection.jobs.map(j=>j.id)),tickets=c.state().tickets.filter(t=>ids.has(t.jobId)),approved=tickets.filter(t=>t.status==='Approved'),tons=selection.orders.reduce((n,o)=>n+(Number(o.requestedTons)||0),0);
      return `<div class="dispatch-summary-metrics"><article><div><small>SCHEDULED TONS</small><strong>${c.num(tons)} <span>tons</span></strong><p>${selection.orders.length} orders in the selected period</p></div><span class="dispatch-metric-icon">⚖</span></article><article><div><small>AVERAGE RECORDED CYCLE</small><strong id="dispatch-cycle-value">Pending</strong><p id="dispatch-cycle-note">Requires recorded GPS cycles</p></div><span class="dispatch-metric-icon">◷</span></article><article><div><small>VERIFIED LOAD SHARE</small><strong class="dispatch-green">${tickets.length?c.num(approved.length/tickets.length*100)+'%':'—'}</strong><p>${approved.length} of ${tickets.length} captured loads approved</p></div><span class="dispatch-metric-icon green">↗</span></article></div>`;
    }
    async loadMetrics() {
      const token=++this.metricToken,selection=this.selection(),s=this.c.state(),tracked=selection.jobs.filter(j=>s.locations.some(l=>l.jobId===j.id));
      const root=document.querySelector('#dispatch-cycle-value');if(!root||!tracked.length)return;
      root.textContent='Loading…';
      const results=await Promise.allSettled(tracked.map(j=>{const location=s.locations.find(l=>l.jobId===j.id),key=j.revision+':'+location.recordedAt,old=this.gpsCache.get(j.id);if(old?.key===key&&old.expires>Date.now())return old.promise;const promise=this.c.tracking(j.id).catch(e=>{this.gpsCache.delete(j.id);throw e;});this.gpsCache.set(j.id,{key,promise,expires:Date.now()+20000});return promise;}));
      if(token!==this.metricToken||!root.isConnected)return;
      const cycles=results.flatMap(r=>r.status==='fulfilled'?(r.value.cycles||[]):[]).filter(c=>Number.isFinite(c.seconds)&&c.seconds>=0),failed=results.filter(r=>r.status==='rejected').length;
      root.textContent=cycles.length?this.c.num(cycles.reduce((n,c)=>n+c.seconds,0)/cycles.length/60)+' min':'Pending';
      document.querySelector('#dispatch-cycle-note').textContent=cycles.length?cycles.length+' measured cycles'+(failed?' · incomplete coverage':''):failed?'GPS reports unavailable':'No completed GPS cycles recorded';
    }
    render() {
      const c=this.c,{from,to}=this.range(),selection=this.selection();this.visibleJobs=new Set(selection.jobs.map(j=>j.id));
      return `<section class="dispatch-planner dispatch-apex" aria-label="Dispatch planning workspace">${this.sidebar()}<div class="dispatch-planner-main"><div class="dispatch-primary-row"><nav class="dispatch-view-tabs" aria-label="Dispatch views">${[['Orders','☷'],['Calendar','▣'],['Drivers','♟']].map(([v,glyph])=>c.btn('board-view','<span aria-hidden="true">'+glyph+'</span> '+v,v,`aria-pressed="${this.view===v}"`)).join('')}</nav>${c.btn('refresh','↻','','class="dispatch-refresh" aria-label="Refresh"')}</div><div class="dispatch-board-tools">${c.vendorMode?.()?'':c.btn('board-export','▣ Export Jobs Excel','','class="dispatch-export" aria-label="Export Jobs Excel"') }<div class="dispatch-active-switch">${c.btn('board-active','Active Jobs Only','true',`aria-pressed="${this.active}"`)}${c.btn('board-active','All Jobs','false',`aria-pressed="${!this.active}"`)}</div></div><div class="dispatch-board-dates">${c.btn('board-step','‹','-1','aria-label="Previous period"')}${c.dateInput('boardDate',this.day,'Service date')}${c.btn('board-today','Today')}${c.btn('board-step','›','1','aria-label="Next period"')}${c.btn('board-week',this.endDay?'Range':this.week?'Week':'Day','',`aria-pressed="${this.week}"`)}<span class="dispatch-range">Range: <strong>${c.date(from)} — ${c.date(to)}</strong></span></div><div class="dispatch-board-command-row">${c.btn('order-mode',c.section()==='Assigned'?'All orders':'✓ Assigned orders')}${c.btn('section','<span aria-hidden="true">♟</span> Approvals','Approvals')}${c.vendorMode?.()?'':c.btn('new-order','+ New Order','','class="dispatch-new-order"')}</div><div class="dispatch-board-filters"><input id="search" type="search" value="${c.esc(c.query())}" placeholder="Search orders, customers, materials or drivers" aria-label="Search orders, jobs, drivers">${c.btn('board-filters','Filters','','aria-expanded="'+this.filters+'"')}${c.btn('board-expand','Expand all','true')}${c.btn('board-expand','Collapse all','false')}${c.btn('board-clear','Clear filters','','class="dispatch-clear-filters"')}</div>${this.filters?`<div class="dispatch-board-filter-options"><label>Job status<select id="boardStatus"><option value="">All statuses</option>${statuses.map(st=>`<option value="${st}" ${this.status===st?'selected':''}>${label(st)}</option>`).join('')}</select></label><label>Vendor<select id="boardVendor"><option value="">All vendors</option>${[...new Set(c.state().jobs.map(j=>j.vendor).filter(Boolean))].sort().map(v=>`<option value="${c.esc(v)}" ${this.vendor===v?'selected':''}>${c.esc(v)}</option>`).join('')}</select></label></div>`:''}${c.assignmentHint?.()||''}<div class="dispatch-board-results">${this.view==='Drivers'?this.drivers():this.view==='Calendar'?this.calendar():this.manifest(selection)}</div>${this.metrics(selection)}</div></section>`;
    }
    action(b) {
      const c=this.c,a=b.dataset.action,id=b.dataset.id;
      if(a==='board-view'){this.view=id;if(id==='Calendar'&&!this.endDay)this.week=true;}
      if(a==='board-side')this.side=id;
      if(a==='board-active')this.active=id==='true';
      if(a==='board-today'){this.day=today();this.endDay='';this.week=false;}
      if(a==='board-gps'){const o=c.state().orders.find(o=>o.id===Number(id));this.day=o.serviceDate;this.endDay='';this.week=false;this.view='Orders';c.setQuery('');this.status='';this.vendor='';this.active=false;this.expanded.add(o.id);c.openMap(o.id);const index=this.selection().orders.findIndex(x=>x.id===o.id);c.setPage('board-orders',Math.floor(Math.max(0,index)/10)+1);}
      if(a==='board-step'){const span=this.endDay?Math.round((day(this.endDay)-day(this.day))/86400000)+1:this.week?7:1;this.day=shift(this.day,Number(id)*span);if(this.endDay)this.endDay=shift(this.endDay,Number(id)*span);}
      if(a==='board-week'){this.endDay='';this.week=!this.week;}
      if(a==='board-day'){this.day=id;this.endDay='';this.week=false;this.view='Orders';}
      if(a==='board-open-order'){const o=c.state().orders.find(o=>o.id===Number(id));this.day=o.serviceDate;this.endDay='';this.week=false;this.view='Orders';this.collapsed.delete(o.id);this.expanded.add(o.id);}
      if(a==='board-vendor')this.vendor=id;
      if(a==='board-filters')this.filters=!this.filters;
      if(a==='board-clear-driver')c.setDriverQuery('');
      if(a==='board-clear'){c.setQuery('');this.active=false;this.status='';this.vendor='';}
      if(a==='board-toggle'){const n=Number(id);if(this.expanded.has(n))this.expanded.delete(n);else this.expanded.add(n);}
      if(a==='board-expand')for(const o of this.selection().orders)if(id==='true')this.expanded.add(o.id);else this.expanded.delete(o.id);
      if(a==='board-export'){const {from,to}=this.range();location.href='/api/dispatch/workspace/export?'+new URLSearchParams({scope:'jobs',board:'true',from,to,activeOnly:String(this.active),jobStatus:this.status,search:c.query(),vendor:this.vendor,assignedOnly:String(c.section()==='Assigned')});return;}
      if(['board-today','board-step','board-week','board-day'].includes(a))c.setPage('board-orders',1);
      c.render();
    }
    change(t) {
      if(t.dataset.calendar==='boardDate'){this.day=t.value||today();this.endDay='';this.week=false;this.c.setPage('board-orders',1);this.c.render();return true;}
      if(t.dataset.dateText==='boardDate'){try{const parts=t.value.split(/\s+[–-]\s+/),from=this.c.isoDate(parts[0]),to=parts[1]?this.c.isoDate(parts[1]):'';if(to&&(!from||to<from))throw Error('The end date must be on or after the start date.');this.day=from||today();this.endDay=to;this.week=false;this.c.setPage('board-orders',1);this.c.render();}catch(e){this.c.notice(e.message,true);}return true;}
      const driverFilters={boardDriverType:'driverType',boardDriverVendor:'driverVendor',boardDriverEquipment:'driverEquipment',boardDriverAvailability:'driverAvailability'};
      if(driverFilters[t.id]){this[driverFilters[t.id]]=t.value;this.c.render();return true;}
      if(t.id==='boardStatus'){this.status=t.value;this.c.render();return true;}
      if(t.id==='boardVendor'){this.vendor=t.value;this.c.render();return true;}
      return false;
    }
    attach() {
      const rowTarget=e=>e.target.closest('.dispatch-manifest-row');
      const interactive=t=>t.closest('button,a,input,select,textarea,label,[data-action],[contenteditable="true"],[role="button"]');
      const toggleRow=row=>this.action({dataset:{action:'board-toggle',id:row.dataset.order}});
      document.addEventListener('click',e=>{const row=rowTarget(e);if(row&&!interactive(e.target))toggleRow(row);});
      document.addEventListener('keydown',e=>{const row=rowTarget(e);if(row&&e.target===row&&(e.key==='Enter'||e.key===' ')){e.preventDefault();const id=row.dataset.order;toggleRow(row);document.querySelector('.dispatch-manifest-row[data-order="'+id+'"]')?.focus({preventScroll:true});}});
      const clearDrag=()=>{this.draggedDriver=null;this.draggedVendorFleet=null;document.body.classList.remove('dispatch-driver-dragging');document.querySelectorAll('.dispatch-drop-target').forEach(el=>el.classList.remove('dispatch-drop-target'));};
      document.addEventListener('dragstart',e=>{
        const tile=e.target.closest('[data-board-driver],[data-board-vendor-fleet]');if(!tile||tile.draggable===false||!e.dataTransfer)return;
        clearDrag();const vendor=tile.dataset.boardVendorFleet;
        if(vendor){this.draggedVendorFleet=Number(vendor);e.dataTransfer.setData('application/x-dispatch-vendor-fleet',vendor);e.dataTransfer.setData('text/plain','vendor-fleet:'+vendor);}
        else{this.draggedDriver=Number(tile.dataset.boardDriver);e.dataTransfer.setData('application/x-dispatch-driver',tile.dataset.boardDriver);e.dataTransfer.setData('text/plain',tile.dataset.boardDriver);}
        document.body.classList.add('dispatch-driver-dragging');e.dataTransfer.effectAllowed='copy';
      });
      document.addEventListener('dragend',clearDrag);
      const target=e=>e.target.closest('.dispatch-planner [data-order-detail],.dispatch-planner [data-order]');
      const accepts=e=>this.draggedDriver||this.draggedVendorFleet||Array.from(e.dataTransfer?.types||[]).some(type=>['application/x-dispatch-driver','application/x-dispatch-vendor-fleet'].includes(type));
      document.addEventListener('dragover',e=>{const card=target(e);if(card&&accepts(e)){e.preventDefault();e.dataTransfer.dropEffect='copy';const highlight=e.target.closest('[data-job-row]')||card;document.querySelectorAll('.dispatch-drop-target').forEach(el=>{if(el!==highlight)el.classList.remove('dispatch-drop-target');});highlight.classList.add('dispatch-drop-target');}});
      document.addEventListener('dragleave',e=>{const highlight=e.target.closest('.dispatch-drop-target');if(highlight&&!highlight.contains(e.relatedTarget))highlight.classList.remove('dispatch-drop-target');});
      document.addEventListener('drop',e=>{
        const card=target(e);if(!card||!e.dataTransfer)return;
        const vendorId=Number(e.dataTransfer.getData('application/x-dispatch-vendor-fleet'))||this.draggedVendorFleet;
        const driverId=Number(e.dataTransfer.getData('application/x-dispatch-driver'))||this.draggedDriver;
        if(!vendorId&&!driverId)return;e.preventDefault();
        const s=this.c.state(),order=s.orders.find(o=>o.id===Number(card.dataset.order||card.dataset.orderDetail)),room=e.target.closest('[data-job-row]');
        clearDrag();if(!order)return;
        if(['Completed','Cancelled','Ended'].includes(order.status)){this.c.notice('Choose an active order before assigning a driver or Vendor Fleet.',true);return;}
        const jobId=room?Number(room.dataset.jobRow):null;
        if(vendorId){if((s.accounts||[]).some(v=>v.id===vendorId&&!v.deleted&&v.status==='Active'&&window.DispatchFleet.isFleet(v)))this.c.assignVendorFleet?.(vendorId,order.id,jobId);return;}
        const driver=s.drivers.find(d=>d.id===driverId&&d.active);if(driver)this.c.assign(driver.id,order.id,jobId);
      });
      document.addEventListener('change',e=>{if(this.change(e.target))e.stopImmediatePropagation();},true);
      document.addEventListener('input',e=>{if(e.target.id!=='boardVendorSearch')return;this.vendorQuery=e.target.value;const pos=e.target.selectionStart;this.c.render();const input=document.querySelector('#boardVendorSearch');input.focus();input.setSelectionRange(pos,pos);});
    }
  }
  window.DispatchBoard=DispatchBoard;
})();
