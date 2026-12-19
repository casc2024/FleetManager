(() => {
  'use strict';
  const form = document.getElementById('lead');
  if (!form) return;
  const status = document.getElementById('formMsg');
  let pending = false;
  form.addEventListener('submit', async event => {
    event.preventDefault();
    if (pending || !form.reportValidity()) return;
    const button = form.querySelector('button[type=submit]');
    pending = true;
    button.disabled = true;
    status.textContent = 'Sending your request...';
    const abort = new AbortController();
    const timer = setTimeout(() => abort.abort(), 65000);
    try {
      if (location.protocol === 'file:') throw new Error('Open this website through the .NET server to send requests.');
      const tokenResponse = await fetch('/api/contact/token', {
        credentials: 'same-origin', cache: 'no-store', signal: abort.signal
      });
      if (!tokenResponse.ok) throw new Error('Unable to prepare the form. Refresh the page and try again.');
      const { token } = await tokenResponse.json();
      if (!token) throw new Error('Refresh the page and try again.');
      if (!form.dataset.submissionId) form.dataset.submissionId = crypto.randomUUID();
      const response = await fetch(form.action, {
        method: 'POST', credentials: 'same-origin', signal: abort.signal,
        headers: { 'X-CSRF-TOKEN': token, 'X-Submission-ID': form.dataset.submissionId },
        body: new FormData(form)
      });
      let result;
      try { result = await response.json(); }
      catch { throw new Error('The service returned an invalid response. Please try again later.'); }
      if (!response.ok || !result.ok) throw new Error(result.message || 'Your request could not be sent.');
      status.textContent = result.message || 'Thank you. Your request has been received. Our team will respond as soon as possible.';
      form.reset();
      delete form.dataset.submissionId;
    } catch (error) {
      status.textContent = (error.name === 'AbortError'
        ? 'The request timed out. Please retry or contact support@tervoxtech.com.'
        : error.message || 'Unable to send your request.') + ' Contact support@tervoxtech.com for assistance.';
    } finally {
      clearTimeout(timer);
      pending = false;
      button.disabled = false;
    }
  });
})();
