(() => {
  const button=document.getElementById('materialiqSignOut');
  if(!button)return;
  button.addEventListener('click',async()=>{
    button.disabled=true;button.textContent='Signing out…';
    const error=document.getElementById('materialiqSessionError');error.textContent='';
    try{
      const response=await fetch('/api/auth/logout',{method:'POST',credentials:'same-origin'});
      if(!response.ok&&response.status!==401)throw new Error('Unable to sign out. Please try again.');
      window.location.replace('/login');
    }catch(e){
      error.textContent=e.message||'Unable to sign out. Check your connection and retry.';
      button.disabled=false;button.textContent='Sign out';
    }
  });
})();
