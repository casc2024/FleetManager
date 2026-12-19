(() => {
  'use strict';
  const form = document.getElementById('aiForm');
  if (!form) return;
  const input = document.getElementById('aiInput');
  const log = document.getElementById('aiLog');
  const status = document.getElementById('aiStatus');
  const suggestions = document.getElementById('aiSuggestions');
  const greeting = log.textContent.trim();
  const questions = [
    'What does TERVOX help dispatch teams manage?',
    'How does ticket verification work?',
    'What can drivers do from their phones?',
    'What is MaterialIQ?',
    'What is Concrete Sales Radar?',
    'How much does TERVOX cost?'
  ];
  let history = [];
  let active = null;
  let generation = 0;

  function bubble(text, user = false) {
    const element = document.createElement('div');
    element.className = 'ai-bubble' + (user ? ' user' : '');
    element.style.whiteSpace = 'pre-wrap';
    element.textContent = text;
    log.append(element);
    log.scrollTop = log.scrollHeight;
    return element;
  }

  function busy(value) {
    form.querySelector('button[type="submit"]').disabled = value;
    suggestions.querySelectorAll('button').forEach(button => { button.disabled = value; });
    log.setAttribute('aria-busy', String(value));
  }

  async function ask(question) {
    question = question.trim();
    if (!question || question.length > 1000 || active) return;
    const current = ++generation;
    const controller = new AbortController();
    active = controller;
    busy(true);
    const user = bubble(question, true);
    const pending = bubble('Thinking...');
    input.value = '';
    status.textContent = 'Preparing your answer...';
    const timer = setTimeout(() => controller.abort(), 45000);
    try {
      const tokenResponse = await fetch('/api/chat/token', {
        credentials: 'same-origin', cache: 'no-store', signal: controller.signal
      });
      if (!tokenResponse.ok) throw new Error('Unable to prepare the chat. Refresh the page and try again.');
      const { token } = await tokenResponse.json();
      if (!token) throw new Error('Refresh the page and try again.');
      const messages = [...history.slice(-10), { role: 'user', content: question }];
      while (messages.length > 1 && messages.reduce((total, message) => total + message.content.length, 0) > 12000)
        messages.splice(0, 2);
      const response = await fetch('/api/chat', {
        method: 'POST', credentials: 'same-origin', signal: controller.signal,
        headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': token },
        body: JSON.stringify({ messages })
      });
      let result;
      try { result = await response.json(); }
      catch { throw new Error('The assistant returned an invalid response. Please try again later.'); }
      if (!response.ok || !result.ok || typeof result.answer !== 'string' || !result.answer.trim())
        throw new Error(result.message || 'The AI assistant is temporarily unavailable.');
      if (current !== generation) return;
      pending.textContent = result.answer;
      log.scrollTop = log.scrollHeight;
      history = [...messages, { role: 'assistant', content: result.answer }].slice(-10);
      status.textContent = 'Ready for your next question.';
    } catch (error) {
      if (current !== generation) return;
      pending.remove();
      user.remove();
      input.value = question;
      status.textContent = error.name === 'AbortError'
        ? 'The request timed out. Please try again or contact our team.'
        : error.message || 'Unable to reach the AI assistant. Please try again later.';
    } finally {
      clearTimeout(timer);
      if (current === generation) { active = null; busy(false); }
    }
  }

  questions.forEach(question => {
    const button = document.createElement('button');
    button.type = 'button';
    button.textContent = question;
    button.addEventListener('click', () => ask(question));
    suggestions.append(button);
  });
  form.addEventListener('submit', event => {
    event.preventDefault();
    if (form.reportValidity()) ask(input.value);
  });
  document.getElementById('aiReset').addEventListener('click', () => {
    generation++;
    active?.abort();
    active = null;
    history = [];
    log.replaceChildren();
    bubble(greeting);
    input.value = '';
    busy(false);
    status.textContent = 'Chat cleared. Ask a new question.';
  });
  const initialGeneration = generation;
  fetch('/api/chat/status', { credentials: 'same-origin', cache: 'no-store', signal: AbortSignal.timeout(5000) })
    .then(response => response.ok ? response.json() : Promise.reject())
    .then(result => {
      if (generation === initialGeneration) status.textContent = result.available
        ? 'Ready to answer your TERVOX questions.'
        : 'The AI assistant is currently unavailable. Please contact our team.';
    })
    .catch(() => {
      if (generation === initialGeneration) status.textContent = 'Unable to check availability. You can try asking a question.';
    });
})();
