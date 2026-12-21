(()=>{'use strict';
// Local usability feedback only; the password never leaves the form to obtain a score.
function estimate(value){
 if(!value)return {score:0,label:'Not entered'};
 const lower=value.toLowerCase(),common=['password','qwerty','letmein','welcome','tervox','123456'];
 if(value.length<12||/^(.)\1+$/.test(value)||common.some(word=>lower.includes(word)))return {score:1,label:'Weak'};
 const types=[/[a-z]/,/[A-Z]/,/[0-9]/,/[^a-zA-Z0-9]/].filter(re=>re.test(value)).length;
 if(value.length>=20||value.length>=16&&types>=3)return {score:4,label:'Strong'};
 if(value.length>=16||types>=3)return {score:3,label:'Good'};
 return {score:2,label:'Fair'};
}
function reset(form){form.querySelectorAll('[data-password-toggle]').forEach(button=>{const input=form.querySelector('#'+button.dataset.passwordToggle);input.type='password';button.textContent='Show';button.setAttribute('aria-pressed','false');button.setAttribute('aria-label','Show '+(input.id==='confirm'?'confirmation password':'new password'));});const meter=form.querySelector('#password-strength');if(meter)meter.value=0;const label=form.querySelector('#password-strength-label');if(label)label.textContent='Password strength: Not entered';}
function attach(form){
 form.querySelectorAll('[data-password-toggle]').forEach(button=>button.onclick=()=>{const input=form.querySelector('#'+button.dataset.passwordToggle),show=input.type==='password';input.type=show?'text':'password';button.textContent=show?'Hide':'Show';button.setAttribute('aria-pressed',String(show));button.setAttribute('aria-label',(show?'Hide ':'Show ')+(input.id==='confirm'?'confirmation password':'new password'));});
 form.querySelector('#password').addEventListener('input',event=>{const result=estimate(event.target.value);form.querySelector('#password-strength').value=result.score;form.querySelector('#password-strength-label').textContent='Password strength: '+result.label;});
}
window.TervoxPasswordFeedback={estimate,attach,reset};
})();
