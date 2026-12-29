/* Company-scoped material types and material catalog. */
(() => {
  'use strict';
  class DispatchMaterialCatalog {
    constructor(c,kind){this.c=c;this.kind=kind;this.isType=kind==='material-types';this.query='';this.status='Active';this.rows=[];this.types=[];this.page=1;}
    get title(){return this.isType?'Material Types':'Materials';}
    get item(){return this.isType?'Material Type':'Material';}
    async open(){
      this.c.modal('Settings / '+this.title,'<p>Loading '+this.title.toLowerCase()+'…</p>',null);
      try{await this.load();if(this.current())this.draw();}catch(e){if(this.current())this.c.modal('Settings / '+this.title,'<p class="error">'+this.c.esc(e.message)+'</p>',null);}
    }
    current(){return document.querySelector('#editor-title')?.textContent==='Settings / '+this.title;}
    async load(){
      const [rows,types,company]=await Promise.all([this.c.request(this.kind),this.isType?Promise.resolve([]):this.c.request('material-types'),this.c.request('company-settings')]);
      this.rows=rows;this.types=types;this.company=company.company||this.c.companyName()||'Company workspace';
      if(!this.isType)this.c.onMaterials(rows);
    }
    draw(){
      const c=this.c;
      c.modal('Settings / '+this.title,`<p>${this.isType?'Organize materials into registered types.':'Maintain the materials available for projects and orders.'}</p><div class="directory-tools"><input type="search" data-catalog-search placeholder="Search ${this.title.toLowerCase()}" aria-label="Search ${this.title.toLowerCase()}" value="${c.esc(this.query)}"><select data-catalog-status aria-label="Status">${['Active','Inactive','All'].map(s=>`<option ${s===this.status?'selected':''}>${s}</option>`).join('')}</select>${c.admin()?'<button type="button" data-catalog-action="new">+ Create '+this.item+'</button>':''}</div><div id="material-catalog-table"></div>`,null);
      const form=document.querySelector('#editor-form');
      form.oninput=e=>{if(e.target.matches('[data-catalog-search]')){this.query=e.target.value;this.page=1;this.drawTable();}};
      form.onchange=e=>{if(e.target.matches('[data-catalog-status]')){this.status=e.target.value;this.page=1;this.drawTable();}};
      form.onclick=e=>{const b=e.target.closest('[data-catalog-action]');if(!b)return;e.preventDefault();const action=b.dataset.catalogAction,row=this.rows.find(r=>r.id===Number(b.dataset.id));
        if(action==='new')this.edit();else if(action==='edit')this.edit(row);else if(action==='page'){this.page+=Number(b.dataset.step);this.drawTable();}else if(action==='toggle')void this.toggle(row).catch(x=>c.notice(x.message,true));};
      this.drawTable();
    }
    drawTable(){
      const c=this.c,q=this.query.toLowerCase(),typeName=row=>this.types.find(t=>t.id===row.typeId)?.name||row.type||'—';
      const rows=this.rows.filter(r=>(this.status==='All'||r.status===this.status)&&[r.name,r.external,typeName(r)].some(v=>String(v||'').toLowerCase().includes(q))).sort((a,b)=>a.name.localeCompare(b.name));
      this.page=Math.max(1,Math.min(this.page,Math.ceil(rows.length/10)||1));
      const headers=this.isType?['Name','External ID','Company','Status','Actions']:['Name','Material Type','Company','Material ID','Status','Created On','Actions'];
      const body=rows.slice((this.page-1)*10,this.page*10).map(r=>{
        const cells=this.isType?[r.name,r.external,r.company||this.company,r.status]:[r.name,typeName(r),r.company||this.company,r.external,r.status,r.createdAt?new Date(r.createdAt).toLocaleDateString('en-US'):'—'];
        return '<tr>'+cells.map(v=>'<td>'+c.esc(v||'—')+'</td>').join('')+'<td><button type="button" data-catalog-action="edit" data-id="'+r.id+'">'+(c.admin()?'Edit':'View')+'</button> '+(c.admin()?'<button type="button" data-catalog-action="toggle" data-id="'+r.id+'">'+(r.status==='Active'?'Deactivate':'Activate')+'</button>':'')+'</td></tr>';
      }).join('');
      document.querySelector('#material-catalog-table').innerHTML='<div class="table-wrap"><table><thead><tr>'+headers.map(h=>'<th>'+c.esc(h)+'</th>').join('')+'</tr></thead><tbody>'+(body||'<tr><td colspan="'+headers.length+'">No '+this.title.toLowerCase()+' found.</td></tr>')+'</tbody></table></div><div class="pagination"><button type="button" data-catalog-action="page" data-step="-1" '+(this.page===1?'disabled':'')+'>‹ Previous</button><small>Page '+this.page+' of '+(Math.ceil(rows.length/10)||1)+' · '+rows.length+' records</small><button type="button" data-catalog-action="page" data-step="1" '+(this.page*10>=rows.length?'disabled':'')+'>Next ›</button></div>';
    }
    data(row){return this.isType?{name:row.name,external:row.external||'',status:row.status||'Active'}:{name:row.name,typeId:row.typeId??null,type:row.type||'',external:row.external||'',unit:row.unit||'TON',status:row.status||'Active',notes:row.notes||''};}
    async toggle(row){const data=this.data(row);data.status=row.status==='Active'?'Inactive':'Active';await this.c.request(this.kind,'POST',{id:row.id,revision:row.revision,data});await this.load();if(this.current())this.draw();}
    edit(row={}){
      const c=this.c,dialog=document.createElement('dialog');dialog.className='material-catalog-dialog';dialog.setAttribute('aria-labelledby','material-catalog-title');
      const types=this.types.filter(t=>t.status==='Active'||t.id===row.typeId),typeOptions=[['','Select Material Type'],...types.map(t=>[t.id,t.name+(t.status!=='Active'?' (inactive)':'')])];
      dialog.innerHTML=`<form novalidate data-settings-create="${!row.id}"><header><h2 id="material-catalog-title">${row.id?'Edit':'Create'} ${this.item}</h2><button type="button" data-catalog-close aria-label="Close">×</button></header><div class="material-catalog-fields"><label class="wide">Company *<select disabled><option>${c.esc(this.company)}</option></select></label>${c.input('name','Name *',row.name||'','text','required maxlength="120"')}${this.isType?c.input('external','External ID',row.external||'','text','maxlength="120"'):c.select('typeId','Material Type *',row.typeId||'',typeOptions)}${this.isType?'':c.input('external','Material ID',row.external||'','text','maxlength="120"')}${this.isType?'':`<label class="material-catalog-check"><input type="checkbox" name="inactive" ${row.status==='Inactive'?'checked':''}> Inactive</label>`}${!this.isType&&!this.types.some(t=>t.status==='Active')?'<p class="wide">Create a Material Type in Settings → Material Types first.</p>':''}</div><p class="error" role="alert" data-catalog-error></p><footer><button type="button" data-catalog-close>Cancel</button>${c.admin()?'<button type="submit" class="primary">'+(row.id?'Save Changes':'Create')+'</button>':''}</footer></form>`;
      document.body.append(dialog);const form=dialog.querySelector('form');let saving=false;
      const close=()=>{if(!saving)dialog.close();};dialog.querySelectorAll('[data-catalog-close]').forEach(b=>b.onclick=close);dialog.addEventListener('close',()=>dialog.remove());dialog.addEventListener('cancel',e=>{if(saving)e.preventDefault();});
      if(!c.admin())form.querySelectorAll('input,select').forEach(f=>f.disabled=true);
      form.onsubmit=async e=>{e.preventDefault();if(saving||!c.admin())return;const error=form.querySelector('[data-catalog-error]');error.textContent='';
        try{
          const name=form.elements.name.value.trim(),external=form.elements.external.value.trim();if(!name)throw Error('Enter a name.');
          for(const field of form.querySelectorAll('input'))if(!field.checkValidity())throw Error('Enter valid values within the allowed field lengths.');
          const data={...this.data(row),name,external};
          if(!this.isType){const typeId=Number(form.elements.typeId.value),type=this.types.find(t=>t.id===typeId);if(!type)throw Error('Select a registered material type.');data.typeId=typeId;data.type=type.name;data.status=form.elements.inactive.checked?'Inactive':'Active';}
          saving=true;form.querySelectorAll('button').forEach(b=>b.disabled=true);
          await c.request(this.kind,'POST',{id:row.id||null,revision:row.revision||0,data});await this.load();dialog.close();if(this.current())this.draw();c.notice(this.item+' saved.');
        }catch(x){error.textContent=x.message;}finally{saving=false;form.querySelectorAll('button').forEach(b=>b.disabled=false);}
      };dialog.showModal();form.elements.name.focus();
    }
  }
  window.DispatchMaterialCatalog=DispatchMaterialCatalog;
})();
