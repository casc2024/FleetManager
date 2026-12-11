(function(root){'use strict';
 const units=[['load','Load'],['tonne','Tonne'],['ton','Ton'],['yard','Yard'],['meter','Meter'],['foot','Foot'],['liter','Liter'],['hour','Hour'],['bushel','Bushel']];
 const types=['Tri-Axle Dump Truck','End Dump','Side Dump','Live-Bottom','Truck and Pup','Semi Truck/Trailer','Other','Triaxle/Triaxle Pup','Triaxle/Tandem Pup','Pneumatic Tanker','Bumper Trailer'];
 function calculate(d){
  const n=Number(d.truckCount),q=Number(d.quantityPerTruck),c=d.truckCapacity===''||d.truckCapacity==null?null:Number(d.truckCapacity),unit=d.orderUnit,cap=d.capacityUnit;
  if(!Number.isInteger(n)||n<1||n>100)throw Error('Number of Trucks must be a whole number from 1 to 100.');
  if(!Number.isFinite(q)||q<=0||q>1e9)throw Error('Enter a positive Quantity per Truck.');
  if(!units.some(x=>x[0]===unit)||!units.some(x=>x[0]===cap))throw Error('Select order and capacity units.');
  if(c!==null&&(!Number.isFinite(c)||c<=0||c>1e9))throw Error('Truck Capacity must be positive.');
  let loads=0;
  if(unit==='load'){if(!Number.isInteger(q))throw Error('Load quantities must be whole numbers.');loads=q;}
  else if(unit!=='hour'){
   if(unit!==cap||c===null)throw Error('Capacity must use the same physical unit. Ton and Tonne are different units.');
   const scaled=v=>{const s=String(v);if(!/^\d+(\.\d{1,6})?$/.test(s))throw Error('Use at most six decimal places.');const [a,b='']=s.split('.');return BigInt(a)*1000000n+BigInt(b.padEnd(6,'0'));};
   const a=scaled(d.quantityPerTruck),b=scaled(d.truckCapacity);loads=Number((a+b-1n)/b);
  }
  if(n*loads>10000)throw Error('A plan may contain at most 10,000 loads.');
  return {loadsPerTruck:loads,totalLoads:n*loads,totalQuantity:n*q,estimatedTons:unit==='ton'?n*q:unit==='load'&&cap==='ton'&&c!==null?n*loads*c:null};
 }
 const api={units,types,calculate};if(typeof module==='object'&&module.exports)module.exports=api;else root.DispatchTruckPlanning=api;
})(typeof window!=='undefined'?window:globalThis);
