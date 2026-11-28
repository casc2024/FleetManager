// Dispatch & Ticket Management — admin console.
(function () {
  const $ = (id) => document.getElementById(id);
  const esc = (s) => String(s == null ? "" : s).replace(/[&<>"']/g, (c) =>
    ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
  const money = (n) => "$" + (Number(n || 0)).toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 });
  const num = (n, d = 2) => Number(n || 0).toLocaleString(undefined, { minimumFractionDigits: d, maximumFractionDigits: d });
  const PILL = { "Assigned": "assigned", "Accepted": "accepted", "In progress": "progress", "Completed": "completed", "Cancelled": "cancelled" };

  let orders = [], drivers = [], currentOrder = null;

  function toast(msg, isError) {
    const t = $("toast");
    t.textContent = msg;
    t.className = "toast show" + (isError ? " error" : "");
    setTimeout(() => (t.className = "toast"), 3200);
  }

  async function api(url, method, body) {
    const opt = { method: method || "GET", headers: { "Content-Type": "application/json" } };
    if (body !== undefined) opt.body = JSON.stringify(body);
    const res = await fetch(url, opt);
    if (res.status === 401 || res.status === 403) { window.location.href = "/login"; throw new Error("auth"); }
    const data = res.headers.get("content-type")?.includes("json") ? await res.json() : null;
    if (!res.ok) throw new Error((data && (data.mensaje || data.Mensaje)) || "Request failed");
    return data;
  }

  // ---- tabs --------------------------------------------------------------
  document.querySelectorAll(".dsp-tab").forEach((b) => b.addEventListener("click", () => {
    document.querySelectorAll(".dsp-tab").forEach((x) => x.classList.toggle("active", x === b));
    const t = b.dataset.tab;
    $("tabOrders").hidden = t !== "orders";
    $("tabDrivers").hidden = t !== "drivers";
    if (t === "drivers" && !drivers.length) loadDrivers();
  }));

  // ---- orders ------------------------------------------------------------
  async function loadOrders() {
    try { orders = await api("/api/dispatch/orders?status=" + encodeURIComponent($("fStatus").value)); }
    catch (e) { if (e.message !== "auth") toast("Could not load orders.", true); return; }
    renderOrders();
  }

  function renderOrders() {
    const q = $("fSearch").value.trim().toLowerCase();
    const rows = orders.filter((o) => !q ||
      `${o.orderNo} ${o.driverName || ""} ${o.pickup || ""} ${o.delivery || ""} ${o.material || ""}`.toLowerCase().includes(q));
    $("ordBody").innerHTML = rows.length ? rows.map((o) => `<tr>
        <td class="dsp-ono">${esc(o.orderNo)}</td>
        <td>${esc(o.driverName || "—")}</td>
        <td>${esc(o.pickup || "?")} → ${esc(o.delivery || "?")}</td>
        <td>${esc(o.material || "—")}</td>
        <td class="num">${o.loadsCaptured}/${o.scheduledLoads}</td>
        <td class="num">${num(o.netTonsTotal)}</td>
        <td class="num">${money(o.freightTotal)}</td>
        <td><span class="dsp-pill ${PILL[o.status] || ""}">${esc(o.status)}</span></td>
        <td><div class="dsp-row-actions"><button class="secondary" data-view="${o.idOrder}">Open</button></div></td>
      </tr>`).join("")
      : `<tr><td colspan="9" style="text-align:center;color:var(--dsp-muted);padding:22px">No dispatch orders.</td></tr>`;
    $("ordCount").textContent = `${rows.length} order${rows.length === 1 ? "" : "s"}`;
    $("ordBody").querySelectorAll("[data-view]").forEach((b) =>
      b.addEventListener("click", () => openDetail(Number(b.dataset.view))));
  }
  $("fStatus").addEventListener("change", loadOrders);
  $("fSearch").addEventListener("input", renderOrders);

  // ---- new dispatch ------------------------------------------------------
  const dlgO = $("dlgOrder");
  function openNew() {
    if (!drivers.length) { loadDrivers().then(fillDriverSelect); } else fillDriverSelect();
    $("oError").textContent = "";
    ["oTruck","oTrailer","oPickup","oDelivery","oMaterial","oTime","oInstr"].forEach((i)=>$(i).value="");
    $("oLoads").value = 1; $("oRate").value = 0; $("oRateType").value = "ton";
    dlgO.showModal();
  }
  function fillDriverSelect() {
    $("oDriver").innerHTML = '<option value="">Select driver…</option>' +
      drivers.filter((d) => d.isActive).map((d) => `<option value="${d.idDriver}">${esc(d.name)} — ${esc(d.phone)}</option>`).join("");
  }
  $("btnNew").addEventListener("click", openNew);
  $("oCancel").addEventListener("click", () => dlgO.close());
  dlgO.querySelector("form").addEventListener("submit", async (e) => {
    e.preventDefault();
    const idDriver = Number($("oDriver").value);
    if (!idDriver) { $("oError").textContent = "Select a driver."; return; }
    const loads = Number($("oLoads").value);
    if (!(loads >= 1 && loads <= 999)) { $("oError").textContent = "Scheduled loads must be 1–999."; return; }
    const rate = Number($("oRate").value);
    if (!(rate >= 0)) { $("oError").textContent = "Enter a valid freight rate."; return; }
    const body = {
      idDriver, truck: $("oTruck").value.trim(), trailer: $("oTrailer").value.trim(),
      pickup: $("oPickup").value.trim(), delivery: $("oDelivery").value.trim(),
      material: $("oMaterial").value.trim(), pickupTime: $("oTime").value.trim(),
      scheduledLoads: loads, rateType: $("oRateType").value, freightRate: rate,
      instructions: $("oInstr").value.trim()
    };
    $("oSave").disabled = true;
    try {
      const r = await api("/api/dispatch/order", "POST", body);
      dlgO.close();
      toast(r.mensaje || "Dispatch created.", !(r.datos && r.datos.smsSent));
      await loadOrders();
      if (r.datos && r.datos.idOrder) openDetail(r.datos.idOrder);
    } catch (e) { $("oError").textContent = e.message; }
    finally { $("oSave").disabled = false; }
  });

  // ---- order detail ------------------------------------------------------
  const dlgD = $("dlgDetail");
  $("detClose").addEventListener("click", () => dlgD.close());
  async function openDetail(id) {
    try { currentOrder = await api("/api/dispatch/order/" + id); } catch { toast("Could not load order.", true); return; }
    renderDetail();
    dlgD.showModal();
  }
  function renderDetail() {
    const o = currentOrder;
    $("detTitle").textContent = o.orderNo + " · " + o.status;
    const link = location.origin + "/d/" + o.token;
    const rateTxt = o.rateType === "load" ? money(o.freightRate) + " / load" : money(o.freightRate) + " / Net Ton";
    const canCancel = o.status !== "Completed" && o.status !== "Cancelled";
    $("detBody").innerHTML = `
      <div class="dsp-grid">
        <div><span>Driver</span><b>${esc(o.driverName || "—")} · ${esc(o.driverPhone || "")}</b></div>
        <div><span>Truck / Trailer</span><b>${esc(o.truck || "—")} / ${esc(o.trailer || "—")}</b></div>
        <div><span>Route</span><b>${esc(o.pickup || "?")} → ${esc(o.delivery || "?")}</b></div>
        <div><span>Material</span><b>${esc(o.material || "—")}</b></div>
        <div><span>Pickup time</span><b>${esc(o.pickupTime || "—")}</b></div>
        <div><span>Freight rate</span><b>${rateTxt}</b></div>
      </div>
      ${o.instructions ? `<div class="drv-instr">${esc(o.instructions)}</div>` : ""}
      <div class="dsp-totals">
        <div class="dsp-stat"><span>Loads</span><b>${o.loadsCaptured}/${o.scheduledLoads}</b></div>
        <div class="dsp-stat"><span>Net tons</span><b>${num(o.netTonsTotal)}</b></div>
        <div class="dsp-stat"><span>Freight total</span><b>${money(o.freightTotal)}</b></div>
      </div>
      <div class="dsp-link-row"><code>${esc(link)}</code>
        <button class="btn" id="detCopy">Copy link</button>
        <button class="btn" id="detResend">Resend SMS</button></div>
      <div class="dsp-det-actions">
        <button class="btn primary" id="detAddTicket">+ Add ticket</button>
        ${o.status !== "Completed" && o.status !== "Cancelled" ? `<button class="btn" id="detComplete">Mark complete</button>` : ""}
        ${canCancel ? `<button class="btn danger" id="detCancel">Cancel dispatch</button>` : ""}
      </div>
      <div class="dsp-tablewrap"><table class="dsp-table">
        <thead><tr><th>Load</th><th>Ticket #</th><th>Truck</th><th>Net tons</th><th>Freight</th><th>Status</th><th>Photo</th><th></th></tr></thead>
        <tbody>${o.tickets.length ? o.tickets.map(ticketRow).join("")
          : `<tr><td colspan="8" style="text-align:center;color:var(--dsp-muted);padding:18px">No tickets yet.</td></tr>`}</tbody>
      </table></div>`;

    $("detCopy").addEventListener("click", () => { navigator.clipboard?.writeText(link); toast("Link copied."); });
    $("detResend").addEventListener("click", resend);
    $("detAddTicket").addEventListener("click", openTicket);
    $("detComplete") && $("detComplete").addEventListener("click", () => changeStatus("Completed"));
    $("detCancel") && $("detCancel").addEventListener("click", () => { if (confirm("Cancel this dispatch?")) changeStatus("Cancelled"); });
    $("detBody").querySelectorAll("[data-approve]").forEach((b) => b.addEventListener("click", () => reviewTicket(Number(b.dataset.approve), "Approved")));
    $("detBody").querySelectorAll("[data-reject]").forEach((b) => b.addEventListener("click", () => reviewTicket(Number(b.dataset.reject), "Rejected")));
  }
  function ticketRow(t) {
    const p = (t.status || "").toLowerCase();
    return `<tr>
      <td class="num">${t.loadNo || "—"}</td>
      <td>${esc(t.ticketNumber || "—")}</td>
      <td>${esc(t.truck || "—")}</td>
      <td class="num">${t.netTons != null ? num(t.netTons, 3) : "—"}</td>
      <td class="num">${t.freight != null ? money(t.freight) : "—"}</td>
      <td><span class="dsp-pill ${p}">${esc(t.status)}</span></td>
      <td>${t.hasPhoto ? `<a href="/api/dispatch/ticket/${t.idTicket}/photo" target="_blank">view</a>` : "—"}</td>
      <td><div class="dsp-row-actions">
        ${t.status !== "Approved" ? `<button class="secondary" data-approve="${t.idTicket}">Approve</button>` : ""}
        ${t.status !== "Rejected" ? `<button class="danger" data-reject="${t.idTicket}">Reject</button>` : ""}
      </div></td></tr>`;
  }
  async function resend() {
    try { const r = await api("/api/dispatch/order/resend", "POST", { id: currentOrder.idOrder }); toast(r.mensaje || "SMS sent."); }
    catch (e) { toast(e.message, true); }
  }
  async function changeStatus(status) {
    try { await api("/api/dispatch/order/status", "POST", { idOrder: currentOrder.idOrder, status }); toast("Status updated."); await openDetail(currentOrder.idOrder); await loadOrders(); }
    catch (e) { toast(e.message, true); }
  }
  async function reviewTicket(idTicket, status) {
    try { await api("/api/dispatch/ticket/review", "POST", { idTicket, status }); toast("Ticket " + status.toLowerCase() + "."); await openDetail(currentOrder.idOrder); await loadOrders(); }
    catch (e) { toast(e.message, true); }
  }

  // ---- add ticket (admin) ------------------------------------------------
  const dlgT = $("dlgTicket");
  function openTicket() {
    $("tError").textContent = ""; $("tCalc").textContent = "";
    ["tLoad","tNumber","tGross","tTare","tNet"].forEach((i)=>$(i).value="");
    dlgT.showModal();
  }
  function recalc() {
    let net = Number($("tNet").value) || 0;
    if (!net && $("tGross").value && $("tTare").value) net = Number($("tGross").value) - Number($("tTare").value);
    if (net > 0) {
      const tons = net / 2000;
      const rate = currentOrder.freightRate;
      const freight = currentOrder.rateType === "load" ? rate : tons * rate;
      $("tCalc").textContent = `Net ${num(net,0)} lb = ${num(tons,3)} Net Tons · freight ${money(freight)}`;
    } else $("tCalc").textContent = "";
  }
  ["tGross","tTare","tNet"].forEach((i) => $(i).addEventListener("input", recalc));
  $("tCancel").addEventListener("click", () => dlgT.close());
  dlgT.querySelector("form").addEventListener("submit", async (e) => {
    e.preventDefault();
    const body = {
      idOrder: currentOrder.idOrder,
      loadNo: $("tLoad").value ? Number($("tLoad").value) : null,
      ticketNumber: $("tNumber").value.trim() || null,
      grossLb: $("tGross").value ? Number($("tGross").value) : null,
      tareLb: $("tTare").value ? Number($("tTare").value) : null,
      netLb: $("tNet").value ? Number($("tNet").value) : null
    };
    if (!body.netLb && !(body.grossLb != null && body.tareLb != null)) { $("tError").textContent = "Enter Net, or both Gross and Tare."; return; }
    $("tSave").disabled = true;
    try { await api("/api/dispatch/ticket", "POST", body); dlgT.close(); toast("Ticket saved."); await openDetail(currentOrder.idOrder); await loadOrders(); }
    catch (e) { $("tError").textContent = e.message; }
    finally { $("tSave").disabled = false; }
  });

  // ---- drivers -----------------------------------------------------------
  const dlgDr = $("dlgDriver");
  async function loadDrivers() {
    try { drivers = await api("/api/dispatch/drivers?all=true"); } catch { return; }
    renderDrivers();
  }
  function renderDrivers() {
    $("drvBody").innerHTML = drivers.length ? drivers.map((d) => `<tr>
        <td>${esc(d.name)}</td><td>${esc(d.phone)}</td>
        <td><span class="dsp-pill ${d.isActive ? "completed" : "cancelled"}">${d.isActive ? "Active" : "Inactive"}</span></td>
        <td><div class="dsp-row-actions">
          <button class="secondary" data-edit="${d.idDriver}">Edit</button>
          ${d.isActive ? `<button class="danger" data-del="${d.idDriver}">Remove</button>` : ""}
        </div></td></tr>`).join("")
      : `<tr><td colspan="4" style="text-align:center;color:var(--dsp-muted);padding:22px">No drivers yet.</td></tr>`;
    $("drvCount").textContent = `${drivers.length} driver${drivers.length === 1 ? "" : "s"}`;
    $("drvBody").querySelectorAll("[data-edit]").forEach((b) => b.addEventListener("click", () => openDriver(drivers.find((x) => x.idDriver == b.dataset.edit))));
    $("drvBody").querySelectorAll("[data-del]").forEach((b) => b.addEventListener("click", () => delDriver(Number(b.dataset.del))));
  }
  function openDriver(d) {
    $("dError").textContent = "";
    $("drvTitle").textContent = d ? "Edit driver" : "Add driver";
    $("dName").value = d ? d.name : "";
    $("dPhone").value = d ? d.phone : "";
    $("dActive").checked = d ? d.isActive : true;
    dlgDr.dataset.id = d ? d.idDriver : "";
    dlgDr.showModal();
  }
  $("btnNewDriver").addEventListener("click", () => openDriver(null));
  $("dCancel").addEventListener("click", () => dlgDr.close());
  dlgDr.querySelector("form").addEventListener("submit", async (e) => {
    e.preventDefault();
    const name = $("dName").value.trim();
    const phone = $("dPhone").value.trim();
    if (name.length < 2) { $("dError").textContent = "Enter the driver's name."; return; }
    if (!/^[0-9 +()\-]{7,20}$/.test(phone)) { $("dError").textContent = "Enter a valid phone."; return; }
    const id = dlgDr.dataset.id ? Number(dlgDr.dataset.id) : null;
    $("dSave").disabled = true;
    try {
      await api("/api/dispatch/driver", "POST", { idDriver: id, name, phone, isActive: $("dActive").checked });
      dlgDr.close(); toast("Driver saved."); await loadDrivers();
    } catch (e) { $("dError").textContent = e.message; }
    finally { $("dSave").disabled = false; }
  });
  async function delDriver(id) {
    if (!confirm("Remove this driver?")) return;
    try { await api("/api/dispatch/driver/delete", "POST", { id }); toast("Driver removed."); await loadDrivers(); }
    catch (e) { toast(e.message, true); }
  }

  // ---- init --------------------------------------------------------------
  async function init() {
    try {
      const cfg = await api("/api/dispatch/config");
      if (!cfg.smsConfigured) {
        $("smsNote").hidden = false;
        $("smsNote").textContent = "⚠ SMS is not configured on the server. Orders can still be created, but drivers won't receive the text link until TWILIO_ACCOUNT_SID / TWILIO_AUTH_TOKEN / TWILIO_FROM are set.";
      }
    } catch { /* ignore */ }
    loadOrders();
  }
  init();
})();
