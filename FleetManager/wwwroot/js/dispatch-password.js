(()=>{'use strict';
const dialog=document.querySelector('#change-password-dialog'),form=document.querySelector('#change-password-form'),message=document.querySelector('#change-password-message'),submit=form.querySelector('[type=submit]');let busy=false,done=false;
document.querySelector('#change-password-open').onclick=()=>{form.reset();message.textContent='';done=false;submit.hidden=false;submit.disabled=false;form.querySelectorAll('input').forEach(x=>x.disabled=false);dialog.showModal();form.elements.currentPassword.focus();};
document.querySelector('#change-password-close').onclick=()=>{if(!busy)dialog.close();};
dialog.addEventListener('cancel',e=>{if(busy)e.preventDefault();});dialog.addEventListener('close',()=>form.reset());
form.onsubmit=async event=>{
 event.preventDefault();if(busy||done||!form.reportValidity())return;
 const currentPassword=form.elements.currentPassword.value,newPassword=form.elements.newPassword.value,confirmPassword=form.elements.confirmPassword.value;
 if(newPassword!==confirmPassword){message.textContent='New passwords must match.';return;}
 if(currentPassword===newPassword){message.textContent='Choose a password different from your current password.';return;}
 busy=true;submit.disabled=true;message.textContent='Updating password…';
 try{
  const tokenResponse=await fetch('/api/auth/password-token',{cache:'no-store',credentials:'same-origin'});
  if(!tokenResponse.ok)throw Error('Your session is unavailable. Sign in again.');const {token}=await tokenResponse.json();
  const response=await fetch('/api/auth/change-password',{method:'POST',credentials:'same-origin',headers:{'Content-Type':'application/json','RequestVerificationToken':token},body:JSON.stringify({currentPassword,newPassword,confirmPassword})});
  const data=await response.json().catch(()=>({}));
  if(!response.ok)throw Error(response.status===429?'Too many attempts. Wait one minute and try again.':data.message||'The password could not be updated. Please try again.');
  done=true;form.reset();submit.hidden=true;form.querySelectorAll('input').forEach(x=>x.disabled=true);message.textContent=data.message+' '+(data.warning||'The confirmation email was accepted by the mail provider.');
 }catch(error){message.textContent=error.message;}finally{busy=false;submit.disabled=false;}
};
})();
