(function(root,factory){const value=factory();if(typeof module==='object'&&module.exports)module.exports=value;else root.DispatchApiClient=value;})(typeof window==='object'?window:globalThis,()=>{
  'use strict';
  function create({base='/api/dispatch/workspace/',fetcher=(...args)=>fetch(...args),timeout=12000,delay=250}={}){
    return async function request(path,method='GET',body){
      const read=method==='GET';
      const invitation=!read&&['module-users','accounts','fleet-drivers'].includes(path)&&
        (body?.data?.inviteEmail||body?.data?.inviteSms||body?.data?.emailInvite||body?.data?.smsInvite);
      for(let attempt=0;attempt<(read?2:1);attempt++){
        const abort=new AbortController(),timer=setTimeout(()=>abort.abort(),invitation?90000:!read&&path.startsWith('billing/')?60000:timeout);
        try{
          const response=await fetcher(base+path,{method,cache:'no-store',credentials:'same-origin',signal:abort.signal,headers:body?{'Content-Type':'application/json'}:{},body:body?JSON.stringify(body):undefined});
          if(response.status===401||response.redirected&&/\/login(?:[/?]|$)/.test(response.url)){const e=new Error('Your session expired. Sign in again before continuing. Your entries have not been cleared.');e.code='auth';throw e;}
          if(response.status===403)throw new Error('You do not have permission to access this option.');
          if(read&&attempt===0&&[502,503,504].includes(response.status)){await new Promise(r=>setTimeout(r,delay));continue;}
          if(response.status===204)return null;
          let data;try{data=await response.json();}catch{throw new Error('Dispatch returned an invalid response. Refresh or sign in again; your entries have not been cleared.');}
          if(!response.ok)throw new Error(data?.mensaje||data?.message||data?.detail||data?.title||'The Dispatch request could not be completed. Please retry.');
          return data;
        }catch(e){
          const network=e instanceof TypeError||e.name==='AbortError';
          if(network&&read&&attempt===0){await new Promise(r=>setTimeout(r,delay));continue;}
          if(network){const error=new Error(read?'Unable to connect to Dispatch. Check your connection and retry.':'The connection was interrupted. Your entries remain here. Refresh to confirm whether the changes were saved before retrying.');error.code='network';throw error;}
          throw e;
        }finally{clearTimeout(timer);}
      }
    };
  }
  return {create};
});
