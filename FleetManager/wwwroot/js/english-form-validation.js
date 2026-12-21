(()=>{'use strict';
const owned=new WeakMap();
function message(field){
 const v=field.validity;
 if(v.valueMissing)return field.type==='checkbox'?'Select this checkbox to continue.':field.type==='radio'?'Select an option.':field.tagName==='SELECT'?'Select an option.':'Complete this required field.';
 if(v.typeMismatch)return field.type==='email'?'Enter a valid email address, for example name@company.com.':'Enter a valid URL, for example https://example.com.';
 if(v.tooShort)return `Use at least ${field.minLength} characters (currently ${field.value.length}).`;
 if(v.tooLong)return `Use no more than ${field.maxLength} characters.`;
 if(v.rangeUnderflow)return `Enter a value greater than or equal to ${field.min}.`;
 if(v.rangeOverflow)return `Enter a value less than or equal to ${field.max}.`;
 if(v.stepMismatch)return `Enter a valid value using increments of ${field.step==='any'?'1':field.step||'1'}.`;
 if(v.badInput)return 'Enter a valid number or date.';
 if(v.patternMismatch)return field.name==='username'?'Use 3–60 letters, numbers, dots, underscores or hyphens.':'Use the requested format.';
 return 'Enter a valid value.';
}
function clear(field){
 const previous=owned.get(field);
 if(previous&&field.validationMessage===previous)field.setCustomValidity('');
 owned.delete(field);
}
document.addEventListener('invalid',event=>{
 const field=event.target;if(typeof field.setCustomValidity!=='function')return;
 clear(field);
 // Preserve existing domain-specific validation messages supplied by the app.
 if(field.validity.customError)return;
 const text=message(field);field.setCustomValidity(text);owned.set(field,text);
},true);
for(const name of ['input','change'])document.addEventListener(name,event=>clear(event.target),true);
document.addEventListener('reset',event=>{for(const field of event.target.elements||[])clear(field);},true);
window.EnglishFormValidation={message};
})();
