// Dispatch — driver mobile page (public, token-gated). No app install, no login.
(function () {
  const $ = (id) => document.getElementById(id);
  const esc = (s) => String(s == null ? "" : s).replace(/[&<>"']/g, (c) =>
    ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
  const money = (n) => "$" + Number(n || 0).toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 });
  const num = (n, d = 2) => Number(n || 0).toLocaleString(undefined, { minimumFractionDigits: d, maximumFractionDigits: d });
  const BADGE = { "Assigned": "assigned", "Accepted": "accepted", "In progress": "progress", "Completed": "completed", "Cancelled": "cancelled" };

  const token = $("drvToken").value;
  const base = "/api/d/" + encodeURIComponent(token);
  let order = null, photoData = null, photoMime = null;

  function toast(msg, isError) {
    const t = $("toast");
    t.textContent = msg;
    t.className = "toast show" + (isError ? " error" : "");
    setTimeout(() => (t.className = "toast"), 3000);
  }

  async function api(url, method, body) {
    const opt = { method: method || "GET", headers: { "Content-Type": "application/json" } };
    if (body !== undefined) opt.body = JSON.stringify(body);
    const res = await fetch(url, opt);
    const data = res.headers.get("content-type")?.includes("json") ? await res.json() : null;
    if (!res.ok) throw new Error((data && (data.mensaje || data.Mensaje)) || "Request failed");
    return data;
  }

  async function load() {
    try { order = await api(base); } catch { $("drvMain").innerHTML = `<div class="drv-error">This dispatch link is not valid.<br>Please contact dispatch.</div>`; return; }
    render();
  }

  function render() {
    const o = order;
    const open = o.status !== "Completed" && o.status !== "Cancelled";
    const rateTxt = o.rateType === "load" ? money(o.freightRate) + " / load" : money(o.freightRate) + " / Net Ton";
    let html = `
      <div class="drv-card">
        <h2>${esc(o.orderNo)}</h2>
        <span class="drv-badge dsp-pill ${BADGE[o.status] || ""}">${esc(o.status)}</span>
        <div class="drv-route">${esc(o.pickup || "?")} → ${esc(o.delivery || "?")}</div>
        <div class="drv-meta">
          <div><span>Material</span>${esc(o.material || "—")}</div>
          <div><span>Loads</span>${o.loadsCaptured}/${o.scheduledLoads}</div>
          <div><span>Truck</span>${esc(o.truck || "—")}</div>
          <div><span>Pickup time</span>${esc(o.pickupTime || "—")}</div>
          <div><span>Freight</span>${rateTxt}</div>
          <div><span>Driver</span>${esc(o.driverName || "—")}</div>
        </div>
        ${o.instructions ? `<div class="drv-instr">${esc(o.instructions)}</div>` : ""}
      </div>`;

    if (o.status === "Assigned") {
      html += `<button class="drv-big go" id="btnAccept">✔ Accept dispatch</button>`;
    }

    if (open && o.status !== "Assigned") {
      html += captureCard();
    }

    // captured loads
    if (o.tickets && o.tickets.length) {
      html += `<div class="drv-sec-title">Captured loads · ${num(o.netTonsTotal)} tons · ${money(o.freightTotal)}</div>`;
      html += o.tickets.map((t) => `<div class="drv-load">
        <div><b>Load ${t.loadNo || "—"}</b><small>${esc(t.ticketNumber || "no ticket #")}${t.hasPhoto ? " · photo ✓" : ""}</small></div>
        <div style="text-align:right"><b>${t.netTons != null ? num(t.netTons, 3) + " t" : "—"}</b><small>${t.freight != null ? money(t.freight) : ""}</small></div>
      </div>`).join("");
    }

    if (open && o.status !== "Assigned") {
      html += `<button class="drv-big done" id="btnComplete">Complete delivery</button>`;
    }
    if (o.status === "Completed") html += `<div class="drv-error">✔ Delivery completed. Thank you.</div>`;
    if (o.status === "Cancelled") html += `<div class="drv-error">This dispatch was cancelled.</div>`;

    $("drvMain").innerHTML = html;
    wire();
  }

  function captureCard() {
    return `<div class="drv-card drv-form">
      <div class="drv-sec-title" style="margin-top:0">Capture a ticket</div>
      <input type="file" accept="image/*" capture="environment" class="drv-photo-in" id="photoIn">
      <button type="button" class="drv-big photo" id="btnPhoto">📷 Take ticket photo</button>
      <img id="thumb" class="drv-thumb" hidden>
      <label>Ticket #</label><input id="cNumber" inputmode="text">
      <label>Gross weight (lb)</label><input id="cGross" inputmode="numeric" type="number" min="0">
      <label>Tare weight (lb)</label><input id="cTare" inputmode="numeric" type="number" min="0">
      <label>Net weight (lb) — optional if gross & tare entered</label><input id="cNet" inputmode="numeric" type="number" min="0">
      <div class="drv-calc" id="cCalc">Enter the scale weights to compute Net Tons and freight.</div>
      <button type="button" class="drv-big ghost" id="btnSaveTicket">Save ticket</button>
    </div>`;
  }

  function recalc() {
    let net = Number($("cNet").value) || 0;
    if (!net && $("cGross").value && $("cTare").value) net = Number($("cGross").value) - Number($("cTare").value);
    if (net > 0) {
      const tons = net / 2000;
      const freight = order.rateType === "load" ? order.freightRate : tons * order.freightRate;
      $("cCalc").innerHTML = `<b>${num(tons, 3)} Net Tons</b> · estimated freight <b>${money(freight)}</b>`;
    } else $("cCalc").textContent = "Enter the scale weights to compute Net Tons and freight.";
  }

  function wire() {
    const accept = $("btnAccept");
    if (accept) accept.addEventListener("click", async () => {
      accept.disabled = true;
      try { await api(base + "/accept", "POST"); toast("Dispatch accepted."); await load(); }
      catch (e) { toast(e.message, true); accept.disabled = false; }
    });

    const complete = $("btnComplete");
    if (complete) complete.addEventListener("click", async () => {
      if (!confirm("Mark this delivery as complete?")) return;
      complete.disabled = true;
      try { await api(base + "/complete", "POST"); toast("Delivery completed."); await load(); }
      catch (e) { toast(e.message, true); complete.disabled = false; }
    });

    const photoIn = $("photoIn"), btnPhoto = $("btnPhoto");
    if (btnPhoto) btnPhoto.addEventListener("click", () => photoIn.click());
    if (photoIn) photoIn.addEventListener("change", () => {
      const f = photoIn.files && photoIn.files[0];
      if (!f) return;
      const reader = new FileReader();
      reader.onload = () => { photoData = reader.result; photoMime = f.type || "image/jpeg";
        const t = $("thumb"); t.src = photoData; t.hidden = false; btnPhoto.textContent = "📷 Retake photo"; };
      reader.readAsDataURL(f);
    });

    ["cGross", "cTare", "cNet"].forEach((i) => $(i) && $(i).addEventListener("input", recalc));

    const save = $("btnSaveTicket");
    if (save) save.addEventListener("click", async () => {
      const gross = $("cGross").value ? Number($("cGross").value) : null;
      const tare = $("cTare").value ? Number($("cTare").value) : null;
      const net = $("cNet").value ? Number($("cNet").value) : null;
      if (net == null && !(gross != null && tare != null)) { toast("Enter Net, or both Gross and Tare.", true); return; }
      save.disabled = true;
      try {
        await api(base + "/ticket", "POST", {
          ticketNumber: $("cNumber").value.trim() || null,
          grossLb: gross, tareLb: tare, netLb: net,
          photoBase64: photoData, photoMime: photoMime
        });
        photoData = null; photoMime = null;
        toast("Ticket saved."); await load();
      } catch (e) { toast(e.message, true); save.disabled = false; }
    });
  }

  load();
})();
