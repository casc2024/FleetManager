/* Accessible multiple selection backed by the existing materialIds array. */
(() => {
  'use strict';
  const esc=v=>String(v??'').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
  const searchKey=v=>String(v||'').normalize('NFD').replace(/[\u0300-\u036f]/g,'').toLowerCase();
  function markup(materials,selected=[]){
    const ids=new Set(selected.map(String));
    const rows=materials.filter(m=>m.status==='Active'||ids.has(String(m.id))).sort((a,b)=>a.name.localeCompare(b.name));
    return `<div class="vendor-material-picker" data-material-picker><span class="vendor-material-label">Materials supplied</span><select hidden name="materialIds" multiple aria-label="Selected supplied materials">${rows.map(m=>`<option value="${m.id}" data-search="${esc([m.name,m.type,m.external].filter(Boolean).join(' '))}" data-inactive="${m.status!=='Active'}" ${ids.has(String(m.id))?'selected':''}>${esc(m.name+(m.status!=='Active'?' (inactive)':''))}</option>`).join('')}</select><details class="vendor-material-dropdown"><summary aria-label="Select supplied materials"><span data-material-count>Select materials</span></summary><div class="vendor-material-panel"><input type="search" data-material-query placeholder="Search materials or Material ID" aria-label="Search supplied materials" autocomplete="off"><div class="vendor-material-tools"><button type="button" data-material-command="select-results">Select results</button><button type="button" data-material-command="clear">Clear selection</button></div><div class="vendor-material-options" role="group" aria-label="Registered materials" data-material-options></div><small data-material-result-count role="status" aria-live="polite"></small></div></details><div class="vendor-material-selected" data-material-selected></div><small class="vendor-material-help">Select one or more registered materials. No Ctrl key required.</small></div>`;
  }
  function mount(form){for(const root of form.querySelectorAll('[data-material-picker]')){
    const select=root.querySelector('[name=materialIds]'),details=root.querySelector('details'),summary=root.querySelector('summary'),query=root.querySelector('[data-material-query]'),options=[...select.options],abort=new AbortController();let expanded=false;
    const readOnly=select.disabled;
    function filtered(){const q=searchKey(query.value);return options.filter(o=>searchKey(o.dataset.search||o.text).includes(q));}
    function drawOptions(){const visible=filtered();root.querySelector('[data-material-options]').innerHTML=visible.length?visible.map(o=>`<label class="vendor-material-choice"><input type="checkbox" data-material-choice="${o.value}" ${o.selected?'checked':''} ${readOnly?'disabled':''}><span>${esc(o.text)}</span></label>`).join(''):'<p>No materials match your search.</p>';root.querySelector('[data-material-result-count]').textContent=visible.length+' materials shown · '+select.selectedOptions.length+' selected';}
    function drawSelected(){
      const chosen=[...select.selectedOptions];root.querySelector('[data-material-count]').textContent=chosen.length?chosen.length+' material'+(chosen.length===1?'':'s')+' selected':'Select materials';
      const shown=expanded?chosen:chosen.slice(0,4);
      root.querySelector('[data-material-selected]').innerHTML=shown.map(o=>`<span class="vendor-material-chip" title="${esc(o.text)}"><span>${esc(o.text)}</span>${readOnly?'':`<button type="button" data-material-remove="${o.value}" aria-label="Remove ${esc(o.text)}">×</button>`}</span>`).join('')+(chosen.length>4?`<button type="button" class="vendor-material-more" data-material-command="expand" aria-expanded="${expanded}">${expanded?'Show less':'Show all ('+chosen.length+')'}</button>`:'');
      root.querySelector('[data-material-selected]').classList.toggle('expanded',expanded);
    }
    function changed(){const focused=document.activeElement?.dataset.materialChoice;drawOptions();drawSelected();if(focused)root.querySelector('[data-material-choice="'+focused+'"]')?.focus();select.dispatchEvent(new Event('change',{bubbles:true}));}
    root.addEventListener('change',e=>{if(!e.target.matches('[data-material-choice]')||readOnly)return;const option=options.find(o=>o.value===e.target.dataset.materialChoice);if(option)option.selected=e.target.checked;changed();});
    root.addEventListener('click',e=>{const b=e.target.closest('button');if(!b)return;if(b.dataset.materialCommand==='expand'){expanded=!expanded;drawSelected();return;}if(readOnly)return;
      if(b.dataset.materialRemove){const option=options.find(o=>o.value===b.dataset.materialRemove);if(option)option.selected=false;changed();summary.focus();}
      else if(b.dataset.materialCommand==='select-results'){filtered().filter(o=>o.dataset.inactive!=='true').forEach(o=>o.selected=true);changed();}
      else if(b.dataset.materialCommand==='clear'){options.forEach(o=>o.selected=false);changed();}
    });
    query.addEventListener('input',drawOptions);details.addEventListener('toggle',()=>{if(details.open){drawOptions();query.focus();}});
    root.addEventListener('keydown',e=>{if(e.key==='Escape'&&details.open){e.preventDefault();e.stopPropagation();details.open=false;summary.focus();}});
    document.addEventListener('pointerdown',e=>{if(!root.contains(e.target))details.open=false;},{signal:abort.signal});form.closest('dialog')?.addEventListener('close',()=>abort.abort(),{once:true});
    if(readOnly)root.querySelectorAll('[data-material-command]:not([data-material-command=expand])').forEach(b=>b.disabled=true);
    drawOptions();drawSelected();
  }}
  window.DispatchMaterialPicker={markup,mount};
})();
