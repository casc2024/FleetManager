/* Current Dispatch truck registry and date-scoped scheduling; no legacy fleet data. */
(()=>{'use strict';
 const closed=s=>['Completed','Cancelled','Canceled','Declined','Ended'].includes(s);
 const key=v=>String(v??'').trim().toUpperCase();
 const owner=v=>String(v??'');
 const kind=e=>e.kind||(/^TRAILER\b/.test(e.group||'')||e.group==='Bumper Trailer'?'Trailer':'Truck');
 function build(state,day){
  const trucks=(state.equipment||[]).filter(e=>!e.deleted&&kind(e)==='Truck');
  const orders=new Map((state.orders||[]).map(o=>[Number(o.id),o]));
  const drivers=(state.drivers||[]).filter(d=>d.active&&!d.deleted);
  const jobs=(state.jobs||[]).filter(j=>{
   const order=orders.get(Number(j.orderId));
   return order&&!closed(order.status)&&!closed(j.status)&&j.status!=='Unassigned'&&
    (order.serviceDate===day||['In progress','In Transit','Paused'].includes(j.status)&&order.serviceDate<day);
  });
  function matches(job,truck){
   if(owner(job.vendorId)!==owner(truck.vendorId))return false;
   const explicit=job.truckId??job.equipmentId;
   if(explicit!=null)return Number(explicit)===Number(truck.id);
   if(key(job.truck))return key(job.truck)===key(truck.number)&&trucks.filter(e=>owner(e.vendorId)===owner(truck.vendorId)&&key(e.number)===key(truck.number)).length===1;
   const driver=drivers.find(d=>Number(d.id)===Number(job.driverId));
   return driver&&Number(driver.truckId)===Number(truck.id)&&owner(driver.vendorId)===owner(truck.vendorId);
  }
  const rows=trucks.map(truck=>{
   const assigned=drivers.filter(d=>Number(d.truckId)===Number(truck.id)&&owner(d.vendorId)===owner(truck.vendorId));
   const scheduledJobs=jobs.filter(j=>matches(j,truck));
   const ready=truck.status==='Active'&&truck.ownershipVerified!==false;
   const eligible=assigned.some(d=>d.dispatchEligible!==false);
   const scheduled=scheduledJobs.length>0;
   return {...truck,drivers:assigned,scheduledJobs,scheduled,available:ready&&eligible&&!scheduled,
    scheduling:scheduled?'Scheduled':!ready?'Unavailable':!eligible?'Driver / equipment required':'Available · Pending scheduling'};
  });
  const available=rows.filter(e=>e.available).length;
  return {rows,total:rows.length,scheduled:rows.filter(e=>e.scheduled).length,available,
   withoutDriver:rows.filter(e=>!e.scheduled&&e.status==='Active'&&e.ownershipVerified!==false&&!e.drivers.some(d=>d.dispatchEligible!==false)).length,
   unavailable:rows.filter(e=>e.status!=='Active'||e.ownershipVerified===false).length,
   availability:rows.length?available/rows.length*100:null};
 }
 window.DispatchFleetReport={build};
})();
