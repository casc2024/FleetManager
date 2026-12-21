/* Inline job equipment planning. Saving equipment never assigns a driver or sends a job. */
(() => {
  'use strict';
  const esc = value => String(value ?? '').replace(/[&<>"']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
  const kind = item => item.kind || (String(item.group || '').startsWith('TRAILER') || item.group === 'Bumper Trailer' ? 'Trailer' : 'Truck');
  const normalize = value => String(value || '').replace(/[- ]/g, '').toLowerCase().replace(/^pneumatictanker$/, 'pneumatic');
  const matchesType = (item, type) => !type || type === 'Other' || String(item.group || '').startsWith('TRUCK') || item.group === 'Other' || normalize(item.group) === normalize(type);

  class JobEquipment {
    constructor(options) {
      this.options = options;
      this.equipment = null;
      this.loading = null;
      this.failed = false;
      this.expires = 0;
      this.saving = new Set();
      document.addEventListener('change', event => {
        if (event.target.matches('[data-job-equipment-field]')) void this.change(event.target);
      });
      document.addEventListener('click', event => {
        if (event.target.closest('[data-equipment-retry]')) { this.failed = false; void this.refresh(true); }
      });
      window.addEventListener('dispatch-state-changed', () => { this.expires = 0; });
    }
    editable(job) {
      return ['Unassigned', 'Assigned', 'Sent', 'Accepted', 'Declined'].includes(job.status) &&
        !job.startAt && !job.endAt && !job.workApproved && !job.payableApproved && !job.receivableApproved &&
        !this.options.state().tickets.some(ticket => ticket.jobId === job.id);
    }
    cell(order, job) {
      if (!this.editable(job)) return `${esc(job.equipmentType || order.equipmentType || '—')}<br>${esc(job.truck || 'Truck pending')} / ${esc(job.trailer || '—')}`;
      return `<div class="job-equipment-picker" data-job-equipment="${job.id}">${this.controls(order, job)}</div>`;
    }
    choices(job, type) {
      return (this.equipment || []).filter(item => item.status === 'Active' && kind(item) === type &&
        (job.vendorId ? Number(item.vendorId) === Number(job.vendorId) : (item.vendorName || '') === (job.vendor || '')) &&
        (type !== 'Truck' || matchesType(item, job.equipmentType)));
    }
    controls(order, job) {
      const unavailable = this.equipment === null || this.saving.has(job.id);
      const types = [...new Set([...(window.DispatchTruckPlanning?.types || []),
        ...(this.equipment || []).filter(item => kind(item) === 'Truck').map(item => item.group), job.equipmentType || order.equipmentType].filter(Boolean))];
      let html = `<label>Truck type<select data-job-equipment-field="equipmentType" aria-label="Truck type for job ${job.id}" ${unavailable ? 'disabled' : ''}>` +
        types.map(value => `<option value="${esc(value)}" ${value === (job.equipmentType || order.equipmentType) ? 'selected' : ''}>${esc(value)}</option>`).join('') + '</select></label>';
      for (const field of ['truck']) {
        const items = this.choices({...job, equipmentType: job.equipmentType || order.equipmentType}, field === 'truck' ? 'Truck' : 'Trailer');
        const selected = Number(job[field + 'Id']) || items.find(item => item.number === job[field])?.id;
        const legacy = job[field] && !items.some(item => Number(item.id) === selected);
        html += `<label>${field === 'truck' ? 'Truck number' : 'Trailer number'}<select data-job-equipment-field="${field}Id" aria-label="${field === 'truck' ? 'Truck' : 'Trailer'} number for job ${job.id}" ${unavailable ? 'disabled' : ''}>` +
          `<option value="" ${!selected && !legacy ? 'selected' : ''}>${this.equipment === null ? 'Loading equipment…' : 'No ' + field}</option>` +
          (legacy ? `<option value="legacy" selected disabled>${esc(job[field])} · unavailable</option>` : '') +
          items.map(item => `<option value="${item.id}" ${Number(item.id) === selected ? 'selected' : ''}>${esc(item.number + ' · ' + item.group)}</option>`).join('') + '</select></label>';
      }
      if (this.failed) html += '<small role="alert">Unable to load equipment. <button type="button" data-equipment-retry>Retry</button></small>';
      else if (this.equipment && !this.equipment.length) html += '<small>Add active equipment in Settings → Equipment Management.</small>';
      else if (this.saving.has(job.id)) html += '<small role="status">Saving equipment…</small>';
      return html;
    }
    paint() {
      const state = this.options.state();
      document.querySelectorAll('[data-job-equipment]').forEach(element => {
        if (element.contains(document.activeElement) && !this.saving.has(Number(element.dataset.jobEquipment))) return;
        const job = state.jobs.find(item => item.id === Number(element.dataset.jobEquipment));
        const order = job && state.orders.find(item => item.id === job.orderId);
        if (job && order) element.innerHTML = this.controls(order, job);
      });
    }
    async refresh(force = false) {
      if (!document.querySelector('[data-job-equipment]')) return;
      if (this.loading) return this.loading;
      if (!force && (this.failed || this.equipment !== null && Date.now() < this.expires)) { this.paint(); return; }
      this.loading = (async () => {
        try {
          const rows = await this.options.request('equipment');
          if (!Array.isArray(rows)) throw new Error('Unable to load equipment.');
          this.equipment = rows;
          this.failed = false;
          this.expires = Date.now() + 30000;
        } catch { this.failed = true; }
        finally { this.loading = null; this.paint(); }
      })();
      return this.loading;
    }
    async change(field) {
      const id = Number(field.closest('[data-job-equipment]').dataset.jobEquipment);
      const state = this.options.state();
      const job = state.jobs.find(item => item.id === id);
      if (!job || !this.editable(job) || this.saving.has(id) || field.value === 'legacy') return;
      const key = field.dataset.jobEquipmentField;
      const data = { [key]: key === 'equipmentType' ? field.value : field.value ? Number(field.value) : null };
      if (key === 'equipmentType') {
        const truck = (this.equipment || []).find(item => Number(item.id) === Number(job.truckId) || !job.truckId && item.number === job.truck);
        if (truck && !matchesType(truck, field.value)) data.truckId = null;
      }
      this.saving.add(id);
      this.paint();
      try { await this.options.save(job, data); }
      catch (error) { this.options.notice(error.message || 'Unable to save job equipment.', true); }
      finally { this.saving.delete(id); this.paint(); }
    }
  }
  window.DispatchJobEquipmentUI = JobEquipment;
})();
