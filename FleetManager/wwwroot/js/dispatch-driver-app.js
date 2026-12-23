/* TERVOX Driver — full driver experience on the web.
   Mirrors the mobile app: device activation, jobs, ticket capture, history,
   timesheets and settings. Reuses the same server API as the native app:
   /api/dispatch/workspace/driver-device/*  and  /api/dispatch/workspace/mobile/{token}/*  */
(function () {
  "use strict";
  var API = "/api/dispatch/workspace";
  var LS = { install: "tervox.install", device: "tervox.device", jobs: "tervox.jobs" };

  /* ---------- storage ---------- */
  function read(key, fallback) {
    try { var v = localStorage.getItem(key); return v ? JSON.parse(v) : fallback; }
    catch (e) { return fallback; }
  }
  function write(key, value) { try { localStorage.setItem(key, JSON.stringify(value)); } catch (e) {} }
  function installationId() {
    var id = read(LS.install, null);
    if (!id) {
      id = (crypto.randomUUID && crypto.randomUUID()) ||
        "xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx".replace(/[xy]/g, function (c) {
          var r = Math.random() * 16 | 0, v = c === "x" ? r : (r & 0x3 | 0x8); return v.toString(16);
        });
      write(LS.install, id);
    }
    return id;
  }
  function record(value) { return value !== null && typeof value === 'object' && !Array.isArray(value); }
  function device() {
    var saved = read(LS.device, null);
    return record(saved) && typeof saved.deviceToken === 'string' && saved.deviceToken ? saved : null;
  }
  function jobStore() {
    var saved = read(LS.jobs, {}), result = Object.create(null);
    if (!record(saved)) return result;
    Object.keys(saved).forEach(function (token) {
      var entry = saved[token];
      if (!record(entry) || !record(entry.job)) return;
      result[token] = Object.assign({}, entry, {
        token: token, order: record(entry.order) ? entry.order : {},
        tickets: Array.isArray(entry.tickets) ? entry.tickets.filter(t=>record(t)&&t.status!=="Voided") : [],
        messages: Array.isArray(entry.messages) ? entry.messages.filter(record) : []
      });
    });
    return result;
  }

  /* ---------- helpers ---------- */
  var state = { view: "jobs", token: null, photo: null, busy: false, allDates: false };
  function $(id) { return document.getElementById(id); }
  function esc(s) {
    return String(s == null ? "" : s).replace(/[&<>"']/g, function (c) {
      return { "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c];
    });
  }
  function toast(msg, isError) {
    var t = $("tvxToast"); t.textContent = msg; t.className = "tvx-toast show" + (isError ? " err" : "");
    clearTimeout(toast._t); toast._t = setTimeout(function () { t.className = "tvx-toast"; }, 3200);
  }
  function num(v) { return v == null || v === "" ? null : Number(v); }
  function tons(v) { return v == null ? "—" : Number(v).toFixed(3); }
  function fmtDateTime(iso) {
    if (!iso) return "—";
    var d = new Date(iso); if (isNaN(d)) return "—";
    return d.toLocaleString([], { month: "short", day: "numeric", hour: "2-digit", minute: "2-digit" });
  }
  function fmtTime(iso) {
    if (!iso) return "—";
    var d = new Date(iso); if (isNaN(d)) return "—";
    return d.toLocaleString([], { hour: "2-digit", minute: "2-digit" });
  }
  function statusClass(s) {
    return "tvx-badge st-" + String(s || "").toLowerCase().replace(/[^a-z]+/g, "-");
  }

  /* ---------- api ---------- */
  function api(path, opts) {
    opts = opts || {};
    var headers = { "Accept": "application/json" };
    if (opts.body !== undefined) headers["Content-Type"] = "application/json";
    if (opts.auth) {
      var dev = device();
      if (!dev || !dev.deviceToken) return Promise.reject(new Error("This device is not activated."));
      headers["Authorization"] = "Bearer " + dev.deviceToken;
    }
    return fetch(API + path, {
      method: opts.method || "GET",
      headers: headers,
      cache: "no-store",
      body: opts.body !== undefined ? JSON.stringify(opts.body) : undefined
    }).then(function (res) {
      if (res.status === 401) {
        if (opts.auth) { write(LS.device, null); render(); }
        return res.json().catch(function () { return {}; }).then(function (j) {
          throw new Error(j.mensaje || "Session expired. Activate this device again.");
        });
      }
      return res.text().then(function (text) {
        var data = null; try { data = text ? JSON.parse(text) : null; } catch (e) {}
        if (!res.ok) throw new Error((data && (data.mensaje || data.message)) || (path === "/driver-device/pair" ? "The activation service is temporarily unavailable. This does not mean your code expired. Retry or contact Dispatch." : "The driver service is temporarily unavailable. Retry shortly."));
        if (data === null) throw new Error("The server returned an invalid response. Retry or contact Dispatch.");
        return data;
      });
    }).catch(function (error) {
      if (error instanceof TypeError && /fetch|network|load failed/i.test(error.message)) throw new Error("Unable to reach Dispatch. Check your connection and retry; this is not a code-expiry response.");
      throw error;
    });
  }

  /* ---------- data sync ---------- */
  var syncInFlight = null;
  function syncJobs() {
    if (syncInFlight) return syncInFlight;
    var list = [];
    function page(after) {
      return api('/driver-device/jobs?after=' + after, { auth: true }).then(function (res) {
        if (!res || !Array.isArray(res.jobs)) throw new Error('Invalid assignment list.');
        var rows = res.jobs;
        rows.forEach(function (j) {
          if (!(j.id > after) || !j.token) throw new Error('Invalid assignment page.');
          after = j.id; list.push(j);
        });
        if (res.hasMore) {
          if (!rows.length) throw new Error('Invalid assignment pagination.');
          return page(after);
        }
      });
    }
    syncInFlight = page(0).then(function () {
      return Promise.all(list.map(function (j) {
        return api('/mobile/' + encodeURIComponent(j.token)).then(function (full) {
          return { token: j.token, listStatus: j.status, full: full };
        }).catch(function () { return { token: j.token, listStatus: j.status }; });
      }));
    }).then(function (rows) {
      var old = jobStore(), storeMap = {};
      rows.forEach(function (r) {
        if (r.full && Number(old[r.token]?.job?.revision||0)>Number(r.full.job?.revision||0)) storeMap[r.token]=old[r.token];
        else if (r.full) storeMap[r.token] = {
          token: r.token, job: r.full.job, order: r.full.order,
          tickets: r.full.tickets || [], messages: r.full.messages || [], at: Date.now()
        };
        else if (old[r.token]) {
          storeMap[r.token] = old[r.token];
          if(storeMap[r.token].job.status!=='Completed'||r.listStatus==='Cancelled')storeMap[r.token].job.status = r.listStatus;
        }
      });
      write(LS.jobs, storeMap);
      return storeMap;
    }).finally(function () { syncInFlight = null; });
    return syncInFlight;
  }
  function loadJob(token) {
    return api("/mobile/" + encodeURIComponent(token)).then(function (full) {
      var storeMap = jobStore();
      if(Number(storeMap[token]?.job?.revision||0)>Number(full.job?.revision||0))return storeMap[token];
      storeMap[token] = {
        token: token, job: full.job, order: full.order,
        tickets: full.tickets || [], messages: full.messages || [], at: Date.now()
      };
      write(LS.jobs, storeMap);
      return storeMap[token];
    });
  }

  /* ---------- activation view ---------- */
  function renderActivation() {
    var app = $("tvxApp");
    app.innerHTML =
      '<div class="tvx-activate">' +
      '  <img class="tvx-logo-xl" src="/img/tervox-logo.png" alt="TERVOX">' +
      '  <h1>TERVOX Driver</h1>' +
      '  <p class="tvx-sub">Activate this device to see your dispatched jobs.</p>' +
      '  <label class="tvx-label" for="tvxCode">Activation code</label>' +
      '  <input id="tvxCode" class="tvx-code-in" inputmode="latin" autocomplete="one-time-code" ' +
      '         maxlength="14" placeholder="XXXX-XXXX-XXXX" spellcheck="false">' +
      '  <button id="tvxActivate" class="tvx-primary">Activate</button>' +
      '  <p id="tvxActivationError" class="tvx-activation-error" role="alert" aria-live="polite"></p>' +
      '  <p class="tvx-hint">Ask Dispatch for your activation code. It expires 15 minutes after it is issued and works once.</p>' +
      '</div>';
    var input = $("tvxCode");
    input.addEventListener("input", function () {
      var raw = input.value.toUpperCase().replace(/[^0-9A-Z]/g, "").slice(0, 12);
      input.value = raw.replace(/(.{4})(?=.)/g, "$1-");
    });
    input.addEventListener("keydown", function (e) { if (e.key === "Enter") activate(); });
    $("tvxActivate").addEventListener("click", activate);
  }
  function activate() {
    if (state.busy) return;
    var code = ($("tvxCode").value || "").toUpperCase().replace(/[^0-9A-Z]/g, "");
    if (code.length !== 12) { toast("Enter the 12-character activation code.", true); return; }
    $("tvxActivationError").textContent = "";
    try { localStorage.setItem("tervox.storage-check", "x".repeat(1024)); localStorage.removeItem("tervox.storage-check"); }
    catch (e) { $("tvxActivationError").textContent = "Allow website storage in this browser before activating the device."; return; }
    state.busy = true; $("tvxActivate").disabled = true;
    api("/driver-device/pair", {
      method: "POST",
      body: { pairingToken: code, installationId: installationId(), platform: "web" }
    }).then(function (res) {
      if (!res || !/^[a-f0-9]{64}$/.test(res.deviceToken || "") || !res.driverId) throw new Error("The server did not confirm activation. Contact Dispatch before requesting another code.");
      write(LS.device, { deviceToken: res.deviceToken, driverName: res.driverName, driverId: res.driverId });
      write(LS.jobs, {});
      state.busy = false; state.view = "jobs";
      toast("Device activated. Welcome, " + (res.driverName || "driver") + ".");
      return refreshAndRender();
    }).catch(function (e) {
      state.busy = false; var b = $("tvxActivate"); if (b) b.disabled = false;
      var error = $("tvxActivationError"); if (error) error.textContent = e.message;
      else toast(e.message, true);
    });
  }

  /* ---------- shell ---------- */
  var TABS = [
    { id: "jobs", label: "Jobs", icon: "📋" },
    { id: "history", label: "History", icon: "🧾" },
    { id: "timesheets", label: "Timesheets", icon: "⏱️" },
    { id: "settings", label: "Settings", icon: "⚙️" }
  ];
  function renderShell(bodyHtml) {
    var dev = device() || {};
    var nav = TABS.map(function (t) {
      return '<button class="tvx-nav-btn' + (state.view === t.id ? " active" : "") +
        '" data-tab="' + t.id + '"><span class="tvx-nav-ico">' + t.icon + '</span>' + t.label + '</button>';
    }).join("");
    $("tvxApp").innerHTML =
      '<header class="tvx-top">' +
      '  <img class="tvx-logo" src="/img/tervox-logo.png" alt="TERVOX">' +
      '  <div class="tvx-top-id"><strong>TERVOX Driver</strong><span>' + esc(dev.driverName || "") + '</span></div>' +
      '  <button class="tvx-sync" id="tvxSync" title="Sync">⟳</button>' +
      '</header>' +
      '<main class="tvx-main" id="tvxMain">' + bodyHtml + '</main>' +
      '<nav class="tvx-nav">' + nav + '</nav>';
    Array.prototype.forEach.call(document.querySelectorAll(".tvx-nav-btn"), function (b) {
      b.addEventListener("click", function () { state.view = b.getAttribute("data-tab"); state.token = null; render(); });
    });
    $("tvxSync").addEventListener("click", function () {
      toast("Syncing…");
      syncJobs().then(function () { toast("Up to date."); render(); }).catch(function (e) { toast(e.message, true); });
    });
  }

  /* ---------- jobs ---------- */
  function sortedJobs() {
    var map = jobStore();
    return Object.keys(map).map(function (k) { return map[k]; }).sort(function (a, b) {
      return (b.job && b.job.id || 0) - (a.job && a.job.id || 0);
    });
  }
  function assignedLoads(job) {
    const value=job.plannedLoads ?? job.requestedLoads;
    if(value==null||value==='')return '—';
    const loads=Number(value);
    return Number.isInteger(loads)&&loads>=0?String(loads):'—';
  }
  function captureAvailable(entry) {
    const job=entry.job||{}, limit=assignedLoads(job);
    return ['In progress','In Transit'].includes(job.status)&&entry.order?.status!=='Cancelled'&&(limit==='—'||(entry.tickets||[]).filter(t=>t.status!=='Voided').length<Number(limit));
  }
  function localDay() {
    var d = new Date(); return d.getFullYear() + '-' + String(d.getMonth()+1).padStart(2,'0') + '-' + String(d.getDate()).padStart(2,'0');
  }
  function serviceDay(entry) { return String(entry.order?.serviceDate || '').slice(0,10); }
  function displayDay(value) { return /^\d{4}-\d{2}-\d{2}$/.test(value) ? value.slice(5,7)+'/'+value.slice(8,10)+'/'+value.slice(0,4) : 'Date not set'; }
  function jobCard(entry) {
    var j = entry.job || {}, o = entry.order || {};
    return '<button class="tvx-card" data-open="' + esc(entry.token) + '">' +
      '<div class="tvx-card-top"><span class="tvx-order">Order ' + esc(o.orderNo || "—") + '</span>' +
      '<span class="' + statusClass(j.status) + '">' + esc(j.status || "—") + '</span></div>' +
      '<div class="tvx-route"><span>' + esc(o.pickup || "—") + '</span><span class="tvx-arrow">→</span><span>' + esc(o.delivery || "—") + '</span></div>' +
      '<div class="tvx-card-meta"><strong>Date: ' + esc(displayDay(serviceDay(entry))) + '</strong></div>' +
      '<div class="tvx-card-meta">' + esc(o.material || "Material from Dispatch") +
      ' · ' + assignedLoads(j) + ' load(s)' +
      (o.scheduledStart ? ' · ' + esc(o.scheduledStart) : "") + '</div>' +
      '</button>';
  }
  function renderJobs() {
    var today = localDay();
    var jobs = sortedActive().filter(e=>state.allDates || serviceDay(e)===today);
    var body = jobs.length
      ? '<div class="tvx-list">' + jobs.map(jobCard).join("") + '</div>'
      : '<div class="tvx-empty">No assigned jobs for this date.<br>New assignments appear automatically.</div>';
    var cancelled = sortedJobs().filter(function (entry) { return entry.job && entry.job.status === 'Cancelled' && (state.allDates || serviceDay(entry)===today); });
    if (cancelled.length) body += '<h3 class="tvx-h3">Cancelled by Dispatch</h3><div class="tvx-list">' + cancelled.map(jobCard).join('') + '</div>';
    renderShell('<h2 class="tvx-h2">'+(state.allDates?'Assigned jobs':'Today’s jobs · '+esc(displayDay(today)))+'</h2><div class="tvx-actions"><button class="tvx-ghost" id="tvxToday" aria-pressed="'+!state.allDates+'">Today</button><button class="tvx-ghost" id="tvxAllDates" aria-pressed="'+state.allDates+'">All dates</button></div>' + body);
    $('tvxToday').onclick=()=>{state.allDates=false;renderJobs();};
    $('tvxAllDates').onclick=()=>{state.allDates=true;renderJobs();};
    bindOpeners();
  }
  function sortedActive() {
    var active = { "Sent": 1, "Accepted": 1, "In progress": 1, "In Transit": 1, "Paused": 1 };
    return sortedJobs().filter(function (e) { return e.job && active[e.job.status]; });
  }
  function bindOpeners() {
    Array.prototype.forEach.call(document.querySelectorAll("[data-open]"), function (b) {
      b.addEventListener("click", function () {
        state.token = b.getAttribute("data-open"); state.view = "job"; state.photo = null;
        toast("Loading job…");
        loadJob(state.token).then(render).catch(function (e) { toast(e.message, true); render(); });
      });
    });
  }

  /* ---------- job detail ---------- */
  function statusActions(status) {
    var map = {
      "Sent": [["Accepted", "Accept", "primary"], ["Declined", "Decline", "ghost"]],
      "Accepted": [["In progress", "Start job", "primary"]],
      "In progress": [["Paused", "Pause", "ghost"], ["Completed", "Complete job", "primary"]],
      "Paused": [["In progress", "Resume", "primary"]]
    };
    return map[status] || [];
  }
  function renderJob() {
    var entry = jobStore()[state.token];
    if (!entry) { state.view = "jobs"; return renderJobs(); }
    var j = entry.job || {}, o = entry.order || {}, tickets = (entry.tickets || []).filter(t=>t.status!=="Voided");
    var actions = statusActions(j.status).map(function (a) {
      return '<button class="tvx-' + a[2] + '" data-status="' + a[0] + '">' + a[1] + '</button>';
    }).join("");
    var rows = [
      ["Pickup", o.pickup, "pickup"], ["Pickup address", o.pickupAddress, "pickup"], ["Drop-off", o.delivery, "delivery"], ["Drop-off address", o.deliveryAddress, "delivery"], ["Material", o.material || "From Dispatch"],
      ["Scheduled", o.scheduledStart], ["Loads", (tickets.filter(t=>t.status!=='Voided').length) + " / " + assignedLoads(j)],
      ["Truck", j.truck], ["Driver rate", j.driverRate==null?null:new Intl.NumberFormat('en-US',{style:'currency',currency:'USD',maximumFractionDigits:4}).format(j.driverRate)+' / '+j.driverRateType], ["Instructions", o.instructions]
    ].filter(function (r) { return r[1]; }).map(function (r) {
      var value = r[2] ? window.DispatchDriverMaps.link(o[r[2]], o[r[2]+'Address'], r[1], r[2]) : esc(r[1]);
      return '<div class="tvx-row"><span>' + esc(r[0]) + '</span><b>' + value + '</b></div>';
    }).join("");

    var canCapture = captureAvailable(entry);
    var capture = canCapture ? captureCard() : "";

    var ticketRows = tickets.length ? tickets.map(function (t) {
      var thumb = t.hasPhoto
        ? '<img class="tvx-thumb" src="' + API + '/mobile/' + encodeURIComponent(state.token) + '/photo/' + t.id + '" alt="ticket photo">'
        : '<div class="tvx-thumb none">no photo</div>';
      return '<div class="tvx-ticket" role="button" tabindex="0" data-ticket-open="'+t.id+'">' + thumb +
        '<div class="tvx-ticket-body"><b>Load ' + (t.loadNo || "—") + '</b>' +
        '<span>#' + esc(t.ticketNumber || "—") + '</span>' +
        '<span>' + tons(t.netTons) + ' net tons</span>' +
        '<span class="' + statusClass(t.status) + '">' + esc(t.status || "") + '</span></div></div>';
    }).join("") : '<div class="tvx-empty sm">No tickets captured yet.</div>';

    var body =
      '<button class="tvx-back" id="tvxBack">‹ Jobs</button>' +
      '<div class="tvx-detail-head"><span class="tvx-order">Order ' + esc(o.orderNo || "—") + '</span>' +
      '<span class="' + statusClass(j.status) + '">' + esc(j.status || "—") + '</span></div>' +
      (j.status==='Completed'?'<p class="tvx-panel" role="status"><strong>Job completed</strong></p>':(actions ? '<div class="tvx-actions">' + actions + '</div>' : "")) +
      (j.status==='Completed'?'':'<a class="tvx-back" href="#tvxMessages">Messages with Dispatch ↓</a>') +
      '<section class="tvx-panel">' + rows + '</section>' +
      capture +
      '<h3 class="tvx-h3">Tickets</h3>' + ticketRows +
      (j.status==='Completed'?'':messageCard(o, j));

    renderShell(body);
    wireJob(o, j);
  }
  function openTicket(ticket) {
    if(!ticket)return;
    const token=state.token,entry=jobStore()[token],dialog=document.createElement('dialog');dialog.className='tvx-panel';dialog.style.cssText='max-width:92vw;width:480px;max-height:90vh;overflow:auto';
    const editable=ticket.status!=='Voided'&&['In progress','In Transit'].includes(entry.job.status)&&entry.order.status!=='Cancelled';
    dialog.innerHTML='<h3>Ticket #'+esc(ticket.ticketNumber)+'</h3><p>'+esc(ticket.status)+' · '+esc(ticket.netTons)+' net tons</p>'+(ticket.hasPhoto?'<img style="max-width:100%;max-height:55vh;object-fit:contain" src="'+API+'/mobile/'+encodeURIComponent(token)+'/photo/'+ticket.id+'" alt="Original ticket">':'')+'<div class="tvx-actions">'+(editable?'<button type="button" class="tvx-primary" data-correction="replace">Replace ticket</button>':'')+'<button type="button" class="tvx-ghost" data-correction="close">Close</button></div>';
    document.body.append(dialog);dialog.addEventListener('close',()=>dialog.remove());dialog.showModal();
    dialog.addEventListener('click',async e=>{const b=e.target.closest('[data-correction]');if(!b)return;const action=b.dataset.correction;if(action==='close'){dialog.close();return;}if(action!=='replace'||state.busy||!editable)return;
      if(!confirm('Void this ticket and free its assigned load? The original image and history will be kept. A new ticket requires Dispatch approval.'))return;
      state.busy=true;dialog.querySelectorAll('button').forEach(b=>b.disabled=true);
      try{await api('/mobile/'+encodeURIComponent(token)+'/ticket/'+ticket.id+'/void',{method:'POST',body:{revision:ticket.revision}});state.photo=null;await loadJob(token);dialog.close();render();document.querySelector('#tvxPhotoBtn')?.scrollIntoView({block:'center'});toast('Choose the corrected ticket photo. The new ticket will be reviewed by Dispatch.');}
      catch(error){toast(error.message,true);dialog.querySelectorAll('button').forEach(b=>b.disabled=false);}finally{state.busy=false;}
    });
  }
  function captureCard() {
    return '<section class="tvx-panel tvx-capture">' +
      '<h3 class="tvx-h3">Capture a ticket</h3>' +
      '<input type="file" accept="image/*" capture="environment" id="tvxPhoto" class="tvx-file">' +
      '<button type="button" class="tvx-ghost" id="tvxPhotoBtn">📷 Take ticket photo</button>' +
      '<div id="tvxPreview" class="tvx-preview"></div>' +
      '<label class="tvx-label">Ticket number</label>' +
      '<input id="tvxTicketNo" class="tvx-in" maxlength="40" placeholder="e.g. 100245">' +
      '<label class="tvx-label">Net US short tons</label><input id="tvxTons" class="tvx-in" inputmode="decimal" placeholder="Enter net tons">' +
      '<p id="tvxOcrStatus" role="status">Ticket number and net tons are read automatically after selecting a photo.</p>' +
      '<label><input type="checkbox" id="tvxVerified"> I checked the ticket number and net tons against the photo.</label>' +
      '<button type="button" class="tvx-primary" id="tvxSaveTicket">Submit ticket</button>' +
      '</section>';
  }
  function messageThread(messages) {
    return messages.length ? messages.map(function (m) {
      var own = String(m.sender || '').indexOf('driver:') === 0;
      return '<article class="tvx-message' + (own ? ' own' : '') + '"><strong>' +
        esc(own ? 'You' : 'Dispatch') + '</strong><time>' + esc(fmtDateTime(m.created_at)) +
        '</time><p>' + esc(m.body) + '</p></article>';
    }).join('') : '<p class="tvx-empty sm">No messages yet. You can send a message to Dispatch below.</p>';
  }
  function updateMessageThread(entry) {
    var thread = $("tvxMessages"); if (!thread) return;
    var html = messageThread(entry.messages || []);
    if (thread.innerHTML !== html) thread.innerHTML = html;
  }
  function messageCard(o, j) {
    var entry = jobStore()[state.token] || {};
    return '<section class="tvx-panel">' +
      '<h3 class="tvx-h3">Messages with Dispatch</h3>' +
      '<div id="tvxMessages" class="tvx-messages" role="log" aria-live="polite" aria-label="Conversation with Dispatch">' + messageThread(entry.messages || []) + '</div>' +
      '<textarea id="tvxMsg" class="tvx-in" rows="2" maxlength="1600" aria-label="Message to Dispatch" placeholder="Send a note to Dispatch"></textarea>' +
      '<button type="button" class="tvx-ghost" id="tvxSendMsg">Send message</button>' +
      '</section>';
  }
  function wireJob(o, j) {
    $("tvxBack").addEventListener("click", function () { state.view = "jobs"; state.token = null; state.photo = null; render(); });
    Array.prototype.forEach.call(document.querySelectorAll("[data-status]"), function (b) {
      b.addEventListener("click", function () { changeStatus(b.getAttribute("data-status")); });
    });
    document.querySelectorAll('[data-ticket-open]').forEach(el=>{const open=()=>openTicket((jobStore()[state.token]?.tickets||[]).find(t=>String(t.id)===el.dataset.ticketOpen));el.addEventListener('click',open);el.addEventListener('keydown',e=>{if(e.key==='Enter'||e.key===' '){e.preventDefault();open();}});});
    var file = $("tvxPhoto"), btn = $("tvxPhotoBtn");
    if (btn) btn.addEventListener("click", function () { file.click(); });
    if (file) file.addEventListener("change", function () {
      var f = file.files && file.files[0]; if (!f) return;
      if(f.size>8388608||!['image/jpeg','image/png','image/webp'].includes(f.type)){toast('Use a JPEG, PNG or WebP photo up to 8 MB.',true);return;}
      const sequence=(file.ticketSequence||0)+1;file.ticketSequence=sequence;
      var reader = new FileReader();
      reader.onload = async function () {
        if(file.ticketSequence!==sequence||!file.isConnected)return;
        var dataUrl = reader.result;
        var comma = dataUrl.indexOf(","); var base64 = comma >= 0 ? dataUrl.slice(comma + 1) : dataUrl;
        const selectedPhoto = { base64: base64, mime: f.type || "image/jpeg", dataUrl: dataUrl };
        state.photo = selectedPhoto;
        const numberField=$("tvxTicketNo"),tonsField=$("tvxTons"),status=$("tvxOcrStatus"),verified=$("tvxVerified");
        numberField.value='';tonsField.value='';verified.checked=false;status.textContent='Reading ticket number and net tons…';
        $("tvxPreview").innerHTML = '<img src="' + dataUrl + '" alt="ticket preview">';
        try {
          const result=await window.DispatchTicketOcr.recognize(f);
          if(state.photo!==selectedPhoto||!status.isConnected)return;
          const values=window.DispatchTicketOcr.parse(result.text);
          if(!numberField.value&&values.number)numberField.value=values.number;
          if(!tonsField.value&&values.tons!=null)tonsField.value=String(values.tons);
          selectedPhoto.ocrText=result.text;verified.checked=false;
          status.textContent=values.number&&values.tons!=null?'Ticket read. Check both values against the photo.':'Some values could not be read. Enter the ticket number and net tons manually.';
        }catch(e){if(state.photo===selectedPhoto&&status.isConnected)status.textContent='Automatic reading unavailable. Enter the ticket number and net tons manually.';}

      };
      reader.readAsDataURL(f);
    });
    ['tvxTicketNo','tvxTons'].forEach(id=>{if($(id))$(id).addEventListener('input',()=>{$("tvxVerified").checked=false;});});
    var save = $("tvxSaveTicket"); if (save) save.addEventListener("click", submitTicket);
    var send = $("tvxSendMsg");
    if (send) send.addEventListener("click", function () {
      var input = $("tvxMsg"), token = state.token;
      var body = (input.value || "").trim(); if (!body) { toast("Type a message first.", true); return; }
      send.disabled = true;
      api("/mobile/" + encodeURIComponent(token) + "/message", {
        method: "POST", body: { orderId: o.id, jobId: j.id, body: body, sendSms: false }
      }).then(function () {
        input.value = ""; send.disabled = false; toast("Message sent to Dispatch.");
        return loadJob(token).then(function (entry) { if (state.token === token) updateMessageThread(entry); });
      })
        .catch(function (e) { toast(e.message, true); send.disabled = false; });
    });
  }
  function changeStatus(status) {
    if (state.busy) return; state.busy = true;
    api("/mobile/" + encodeURIComponent(state.token) + "/status", { method: "POST", body: { status: status } })
      .then(function () {
        state.busy = false;
        toast(status === "Declined" ? "Job declined." : "Job updated: " + status + ".");
        return loadJob(state.token).then(function () {
          if (status === "Declined") { state.view = "jobs"; state.token = null; }
          render();
        });
      }).catch(function (e) { state.busy = false; toast(e.message, true); });
  }
  function submitTicket() {
    if (state.busy) return;
    if(!captureAvailable(jobStore()[state.token]||{})){toast('All assigned loads already have tickets. Contact Dispatch for an additional load.',true);return;}
    var ticketNumber = ($("tvxTicketNo").value || "").trim();
    var netTons = num($("tvxTons").value);
    if (!ticketNumber) { toast("Enter the ticket number.", true); return; }
    if (!state.photo) { toast("A ticket photo is required.", true); return; }
    if (!$("tvxVerified").checked) { toast("Check the ticket number and net tons against the photo.",true); return; }
    if (netTons == null || netTons <= 0 || netTons > 250) { toast("Net tons must be between 0 and 250.", true); return; }
    state.busy = true; $("tvxSaveTicket").disabled = true;
    api("/mobile/" + encodeURIComponent(state.token) + "/ticket", {
      method: "POST",
      body: {
        jobId: (jobStore()[state.token].job || {}).id,
        ticketNumber: ticketNumber, netTons: netTons,
        photoBase64: state.photo.base64, photoMime: state.photo.mime,
        extraction: { reviewed: true, ocrText: state.photo.ocrText || "", locationSource: "manual" },
        clientSubmissionId: (crypto.randomUUID && crypto.randomUUID()) || null
      }
    }).then(function () {
      state.busy = false; state.photo = null;
      toast("Ticket submitted. Dispatch will review it.");
      return loadJob(state.token).then(render);
    }).catch(function (e) {
      state.busy = false; var b = $("tvxSaveTicket"); if (b) b.disabled = false; toast(e.message, true);
    });
  }

  /* ---------- history ---------- */
  function renderHistory() {
    var today = localDay();
    var jobs = sortedJobs().filter(function (entry) { var day=serviceDay(entry);return /^\d{4}-\d{2}-\d{2}$/.test(day) && day < today; });
    jobs.sort(function(a,b){return serviceDay(b).localeCompare(serviceDay(a)) || (b.job.id||0)-(a.job.id||0);});
    var previous='', body='';
    jobs.forEach(function(entry){
      var day=serviceDay(entry);
      if(day!==previous){body+='<h3 class="tvx-h3">'+esc(displayDay(day))+'</h3>';previous=day;}
      body+=jobCard(entry)+'<p class="tvx-sub sm">'+(entry.tickets||[]).filter(t=>t.status!=='Voided').length+' ticket(s) · Open job to view tickets</p>';
    });
    renderShell('<h2 class="tvx-h2">Previous jobs</h2><p class="tvx-sub sm">Jobs from previous service dates, including jobs without tickets.</p>'+(body||'<div class="tvx-empty">No jobs from previous days.</div>'));
    bindOpeners();
  }

  /* ---------- timesheets ---------- */
  function workedHours(j) {
    if (!j || !j.startAt) return null;
    var start = new Date(j.startAt); if (isNaN(start)) return null;
    var end = j.endAt ? new Date(j.endAt) : new Date();
    var mins = (end - start) / 60000 - (Number(j.pauseMinutes) || 0);
    return Math.max(0, mins) / 60;
  }
  function renderTimesheets() {
    var rows = sortedJobs().filter(function (e) { return e.job && e.job.startAt; });
    var totalH = 0;
    var body = rows.length ? '<div class="tvx-list">' + rows.map(function (e) {
      var j = e.job, o = e.order || {};
      var h = workedHours(j); if (h != null) totalH += h;
      return '<div class="tvx-ts">' +
        '<div class="tvx-ts-top"><b>Order ' + esc(o.orderNo || "—") + '</b>' +
        '<span class="' + statusClass(j.status) + '">' + esc(j.status) + '</span></div>' +
        '<div class="tvx-ts-grid">' +
        '<div><span>Start</span>' + fmtTime(j.startAt) + '</div>' +
        '<div><span>End</span>' + (j.endAt ? fmtTime(j.endAt) : (j.status === "In progress" ? "in progress" : "—")) + '</div>' +
        '<div><span>Break</span>' + (Math.round(Number(j.pauseMinutes) || 0)) + ' min</div>' +
        '<div><span>Worked</span>' + (h == null ? "—" : h.toFixed(2) + " h") + '</div>' +
        '</div></div>';
    }).join("") + '</div>' : '<div class="tvx-empty">No time recorded yet.<br>Start a job to begin a timesheet.</div>';
    renderShell('<h2 class="tvx-h2">Timesheets</h2>' +
      (rows.length ? '<div class="tvx-total">Total worked: <b>' + totalH.toFixed(2) + ' h</b></div>' : "") + body);
  }

  /* ---------- settings ---------- */
  function renderSettings() {
    var dev = device() || {};
    var body =
      '<section class="tvx-panel">' +
      '<div class="tvx-row"><span>Driver</span><b>' + esc(dev.driverName || "—") + '</b></div>' +
      '<div class="tvx-row"><span>Server</span><b>' + esc(location.host) + '</b></div>' +
      '<div class="tvx-row"><span>Active jobs</span><b>' + sortedActive().length + '</b></div>' +
      '</section>' +
      '<button class="tvx-primary" id="tvxSyncNow">Sync now</button>' +
      '<button class="tvx-danger" id="tvxUnlink">Unlink this device</button>' +
      '<p class="tvx-hint">Unlinking signs this device out. You will need a new activation code from Dispatch to link again.</p>';
    renderShell('<h2 class="tvx-h2">Settings</h2>' + body);
    $("tvxSyncNow").addEventListener("click", function () {
      toast("Syncing…"); syncJobs().then(function () { toast("Up to date."); render(); }).catch(function (e) { toast(e.message, true); });
    });
    $("tvxUnlink").addEventListener("click", function () {
      if (!confirm("Unlink this device from " + (dev.driverName || "this driver") + "?")) return;
      api("/driver-device/revoke", { method: "POST", auth: true }).catch(function () {})
        .then(function () { write(LS.device, null); write(LS.jobs, {}); state.view = "jobs"; toast("Device unlinked."); render(); });
    });
  }

  /* ---------- router ---------- */
  function render() {
    try {
      if (!device()) return renderActivation();
      switch (state.view) {
        case "job": return renderJob();
        case "history": return renderHistory();
        case "timesheets": return renderTimesheets();
        case "settings": return renderSettings();
        default: return renderJobs();
      }
    } catch (_) {
      // Preserve activation and saved submissions; offer recovery instead of a blank page.
      var app = $("tvxApp");
      app.innerHTML = '<div class="tvx-activate"><h1>TERVOX Driver</h1><p role="alert">Unable to display saved jobs. Retry loading from Dispatch. Your device activation has been kept.</p><button type="button" id="tvxRetryLoad" class="tvx-primary">Retry loading</button></div>';
      $("tvxRetryLoad").onclick = function () { state.view = 'jobs'; state.token = null; return refreshAndRender(); };
    }
  }
  function refreshAndRender() {
    return syncJobs().then(render).catch(function (e) { toast(e.message, true); render(); });
  }

  function backgroundSync() {
    if (!device() || document.hidden || state.busy) return;
    var previous = state.token && jobStore()[state.token];
    var previousStatus = previous && previous.job.status;
    syncJobs().then(function (jobs) {
      if (state.view === 'job' && !jobs[state.token]) {
        state.view = 'jobs'; state.token = null; state.photo = null; render();
      } else if (state.view === 'jobs' || state.view === 'history' ||
                 (state.view === 'job' && jobs[state.token].job.status !== previousStatus)) {
        render();
      } else if (state.view === 'job') {
        updateMessageThread(jobs[state.token]);
      }
    }).catch(function () {}); // Keep the last verified list while offline.
  }
  window.setInterval(backgroundSync, 10000);
  document.addEventListener('visibilitychange', function () { if (!document.hidden) backgroundSync(); });
  window.addEventListener('focus', backgroundSync);

  /* ---------- boot ---------- */
  if (device()) { render(); refreshAndRender(); } else { renderActivation(); }
})();
