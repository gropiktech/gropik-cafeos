'use strict';
// Gropik CaféOS dashboard. Plain JS, no build step. All dynamic text goes through textContent (no innerHTML).

const S = {
  token: sessionStorage.getItem('gt') || '', uid: +sessionStorage.getItem('gi') || 0, role: sessionStorage.getItem('gr') || '', name: sessionStorage.getItem('gn') || '',
  pcs: [], fetchedAt: 0, sel: null, filter: 'all', view: 'pcs', settings: {}, audit: [], auditOk: null, pairing: null, info: null, staff: [], plans: [], info: {}, hist: {}, rep: { preset: '7d', from: '', to: '', data: null },
};

const h = (tag, attrs = {}, ...kids) => {
  const e = document.createElement(tag);
  for (const [k, v] of Object.entries(attrs)) {
    if (k === 'class') e.className = v;
    else if (k.startsWith('on')) e.addEventListener(k.slice(2), v);
    else if (v !== false && v != null) e.setAttribute(k, v === true ? '' : v);
  }
  for (const c of kids.flat()) { if (c == null || c === false) continue; e.append(c.nodeType ? c : document.createTextNode(String(c))); }
  return e;
};

async function api(path, method = 'GET', body) {
  const res = await fetch('/api' + path, {
    method, headers: { ...(body ? { 'Content-Type': 'application/json' } : {}), ...(S.token ? { Authorization: 'Bearer ' + S.token } : {}) },
    body: body ? JSON.stringify(body) : undefined,
  });
  if (res.status === 401 && S.token && path !== '/auth/login') { signOut(); throw new Error('Session expired. Please sign in again.'); }
  const text = await res.text();
  let data = null; try { data = text ? JSON.parse(text) : null; } catch { /* not json */ }
  if (!res.ok) throw new Error((data && data.error) || `Request failed (${res.status})`);
  return data;
}

let toastT;
function toast(msg, err = false) {
  const t = document.getElementById('toast');
  t.textContent = msg; t.className = err ? 'err' : ''; t.style.display = 'block';
  clearTimeout(toastT); toastT = setTimeout(() => (t.style.display = 'none'), err ? 6000 : 2500);
}

const pad = n => String(n).padStart(2, '0');
// Money is whole minor units (1000 = 10.00). The symbol is a setting. Nothing here knows a price.
const money = m => { const v = (m || 0) / 100; return (S.settings.currency_symbol ?? '₹') + (Number.isInteger(v) ? v : v.toFixed(2)); };
const toMinor = txt => { const n = parseFloat(txt); return Number.isFinite(n) && n >= 0 ? Math.round(n * 100) : null; };
const fmtMinutes = n => n >= 60 && n % 60 === 0 ? `${n / 60} hour${n === 60 ? '' : 's'}` : n > 60 ? `${Math.floor(n / 60)} h ${n % 60} min` : `${n} min`;
const planSub = p => p.kind === 'open' ? `Open timer${p.ratePerHourMinor ? ` · ${money(p.ratePerHourMinor)}/hour` : ''}` : `${fmtMinutes(p.minutes)} · ${money(p.priceMinor)}`;
const fmt = sec => { sec = Math.max(0, Math.floor(sec)); return `${Math.floor(sec / 3600)}:${pad(Math.floor(sec % 3600 / 60))}:${pad(sec % 60)}`; };
const fmtTime = iso => { const d = new Date(iso); return isNaN(d) ? '' : d.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }); };

// ---- derived PC state -------------------------------------------------------
function status(p) {
  if (!p.online) return { key: 'offline', label: 'Offline', cls: 'bad' };
  if (p.maintenance) return { key: 'maintenance', label: 'Maintenance', cls: 'warn' };
  if (!p.session) return { key: 'idle', label: 'No session', cls: 'idle' };
  switch (p.session.phase) {
    case 'Paused': return { key: 'paused', label: 'Paused', cls: 'warn' };
    case 'Grace': return { key: 'grace', label: 'Grace', cls: 'bad' };
    default: return { key: 'active', label: 'Active', cls: 'ok' };
  }
}

function timerText(p) {
  if (p.maintenance) return fmt(p.maintenance.remainingSeconds - (Date.now() - S.fetchedAt) / 1000);
  const s = p.session; if (!s) return '—';
  const d = (Date.now() - S.fetchedAt) / 1000, paused = s.phase === 'Paused';
  if (s.mode === 'Open') return fmt(s.elapsedSeconds + (paused ? 0 : d));
  const rem = s.remainingSeconds - (paused ? 0 : d);
  if (s.phase === 'Grace' || (!paused && rem <= 0)) {
    const grace = s.graceEndsAt && s.activeEndsAt ? (new Date(s.graceEndsAt) - new Date(s.activeEndsAt)) / 1000 : 0;
    return fmt(grace + rem);
  }
  return fmt(rem);
}
const timerLabel = p => p.maintenance ? 'Auto-relock in' : !p.session ? '' : p.session.mode === 'Open' ? 'Elapsed' : p.session.phase === 'Grace' ? 'Grace time left' : 'Time remaining';

// ---- modals -----------------------------------------------------------------
function modal(build) {
  const root = document.getElementById('modal-root');
  const close = () => root.replaceChildren();
  const dlg = h('div', { class: 'dlg', role: 'dialog', 'aria-modal': 'true' });
  build(dlg, close);
  root.replaceChildren(h('div', { class: 'overlay', onclick: e => { if (e.target.classList.contains('overlay')) close(); } }, dlg));
  const first = dlg.querySelector('input,button'); if (first) first.focus();
}

function startDialog(pc) {
  const plans = S.plans.filter(p => p.active);
  const st = { plan: plans.length ? plans[0].id : 'custom', open: false };
  modal((dlg, close) => {
    const cur = () => plans.find(p => p.id === st.plan);
    const price = h('input', { type: 'number', min: '0', step: '0.01' });
    const minutes = h('input', { type: 'number', min: '1', max: '10080', value: 60 });
    const openBox = h('input', { type: 'checkbox' });
    const free = h('input', { type: 'number', min: '0', value: S.settings.free_minutes ?? 5 });
    const grace = h('input', { type: 'number', min: '0', value: S.settings.grace_minutes ?? 2 });
    const grid = h('div', { class: 'plans' });
    const customRow = h('div', {}, h('label', { class: 'f', style: 'margin-top:0' }, 'Minutes', minutes), h('label', { class: 'chk' }, openBox, 'Open timer (counts up, no limit)'));
    const priceLabel = h('label', { class: 'f' }, 'Price (blank = plan price)', price);
    const sum = h('div', { class: 'sum' });
    const refresh = () => {
      const p = cur(), isOpen = p ? p.kind === 'open' : openBox.checked;
      customRow.style.display = p ? 'none' : 'block'; priceLabel.style.display = isOpen ? 'none' : 'block';
      price.placeholder = p && p.kind === 'timed' ? String(p.priceMinor / 100) : '0';
      if (isOpen) { sum.textContent = `Open timer: counts up until you end it.${p && p.ratePerHourMinor ? ` Charged ${money(p.ratePerHourMinor)} per hour` + (p.minMinutes ? `, at least ${p.minMinutes} min.` : '.') : ''}`; return; }
      const mins = p ? p.minutes : (+minutes.value || 0), total = mins + (+free.value || 0);
      const cost = price.value !== '' ? toMinor(price.value) : (p ? p.priceMinor : 0);
      sum.textContent = `${total} min total (${mins} + ${+free.value || 0} free)${cost ? `, ${money(cost)}` : ''}. Ends at ${new Date(Date.now() + total * 60000).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })}, then ${+grace.value || 0} min grace, then the PC locks.`;
    };
    const draw = () => {
      grid.replaceChildren(...plans.map(p => h('button', { class: 'plan' + (st.plan === p.id ? ' on' : ''), onclick: () => {
        st.plan = p.id; free.value = p.freeMinutes ?? S.settings.free_minutes ?? 5; grace.value = p.graceMinutes ?? S.settings.grace_minutes ?? 2; price.value = ''; draw(); refresh();
      } }, h('b', {}, p.name), h('span', {}, planSub(p)))),
        h('button', { class: 'plan' + (st.plan === 'custom' ? ' on' : ''), onclick: () => { st.plan = 'custom'; draw(); refresh(); } }, h('b', {}, 'Custom'), h('span', {}, 'any time, any price')));
    };
    for (const el of [price, minutes, free, grace, openBox]) el.addEventListener('input', refresh);
    draw(); refresh();
    const go = h('button', { class: 'btn p', onclick: async () => {
      const body = { freeMinutes: +free.value || 0, graceMinutes: +grace.value || 0 };
      if (st.plan === 'custom') { body.mode = openBox.checked ? 'Open' : 'Countdown'; body.minutes = +minutes.value || 0; } else body.planId = st.plan;
      const open = st.plan === 'custom' ? openBox.checked : cur().kind === 'open';
      if (!open && price.value !== '') { const pm = toMinor(price.value); if (pm === null) return toast('Enter a valid price.', true); body.priceMinor = pm; }
      go.disabled = true;
      try { await api(`/pcs/${pc.id}/session`, 'POST', body); close(); toast('Session started'); await refresh_(); }
      catch (e) { toast(e.message, true); go.disabled = false; }
    } }, 'Start session');
    dlg.append(h('h2', {}, `Start session · ${pc.name}`),
      plans.length ? null : h('div', { class: 'muted' }, 'No plans yet. Use Custom, or ask the owner to create plans on the Plans page.'),
      grid, customRow, priceLabel,
      h('div', { class: 'row' }, h('label', { class: 'f' }, 'Free time (min)', free), h('label', { class: 'f' }, 'Grace time (min)', grace)),
      sum, h('div', { class: 'row', style: 'justify-content:flex-end' }, h('button', { class: 'btn g', onclick: close }, 'Cancel'), go));
  });
}

function extendDialog(pc) {
  modal((dlg, close) => {
    const minutes = h('input', { type: 'number', min: '1', max: '10080', value: 30 });
    const price = h('input', { type: 'number', min: '0', step: '0.01', placeholder: '0' });
    const go = h('button', { class: 'btn p', onclick: async () => {
      const body = { minutes: +minutes.value || 0 };
      if (price.value !== '') { const pm = toMinor(price.value); if (pm === null) return toast('Enter a valid price.', true); body.priceMinor = pm; }
      go.disabled = true;
      try { await api(`/pcs/${pc.id}/session/extend`, 'POST', body); close(); toast('Time added'); await refresh_(); }
      catch (e) { toast(e.message, true); go.disabled = false; }
    } }, 'Add time');
    dlg.append(h('h2', {}, `Add time · ${pc.name}`), h('label', { class: 'f', style: 'margin-top:0' }, 'Minutes', minutes), h('label', { class: 'f' }, 'Price (optional)', price),
      h('div', { class: 'row', style: 'justify-content:flex-end' }, h('button', { class: 'btn g', onclick: close }, 'Cancel'), go));
  });
}

function planDialog(plan) {
  modal((dlg, close) => {
    const p = plan || { name: '', kind: 'timed', minutes: 60, priceMinor: 0, ratePerHourMinor: 0, minMinutes: 0, freeMinutes: null, graceMinutes: null, active: true, sortOrder: 50 };
    const f = {
      name: h('input', { type: 'text', maxlength: '40', value: p.name, style: 'max-width:none' }),
      kind: h('select', {}, h('option', { value: 'timed' }, 'Timed (fixed minutes, fixed price)'), h('option', { value: 'open' }, 'Open timer (counts up)')),
      minutes: h('input', { type: 'number', min: '1', max: '10080', value: p.minutes ?? 60 }),
      price: h('input', { type: 'number', min: '0', step: '0.01', value: p.priceMinor / 100 }),
      rate: h('input', { type: 'number', min: '0', step: '0.01', value: p.ratePerHourMinor / 100 }),
      min: h('input', { type: 'number', min: '0', max: '1440', value: p.minMinutes }),
      free: h('input', { type: 'number', min: '0', max: '1440', value: p.freeMinutes ?? '', placeholder: 'default' }),
      grace: h('input', { type: 'number', min: '0', max: '1440', value: p.graceMinutes ?? '', placeholder: 'default' }),
      sort: h('input', { type: 'number', min: '-1000', max: '1000', value: p.sortOrder }),
      active: h('input', { type: 'checkbox' }),
    };
    f.kind.value = p.kind; f.active.checked = p.active;
    const timed = h('div', {}, h('label', { class: 'f' }, 'Minutes', f.minutes), h('label', { class: 'f' }, `Price (${S.settings.currency_symbol ?? '₹'})`, f.price));
    const open = h('div', {}, h('label', { class: 'f' }, `Rate per hour (${S.settings.currency_symbol ?? '₹'}, 0 = timer only)`, f.rate), h('label', { class: 'f' }, 'Minimum minutes charged', f.min));
    const sync = () => { timed.style.display = f.kind.value === 'timed' ? 'block' : 'none'; open.style.display = f.kind.value === 'open' ? 'block' : 'none'; };
    f.kind.addEventListener('change', sync); sync();
    const go = h('button', { class: 'btn p', onclick: async () => {
      const t = f.kind.value === 'timed';
      const body = { name: f.name.value, kind: f.kind.value, minutes: t ? +f.minutes.value || 0 : null, priceMinor: t ? toMinor(f.price.value) ?? -1 : 0,
        ratePerHourMinor: t ? 0 : toMinor(f.rate.value) ?? -1, minMinutes: t ? 0 : +f.min.value || 0,
        freeMinutes: f.free.value === '' ? null : +f.free.value, graceMinutes: f.grace.value === '' ? null : +f.grace.value, active: f.active.checked, sortOrder: +f.sort.value || 0 };
      go.disabled = true;
      try { if (plan) await api(`/plans/${plan.id}`, 'PUT', body); else await api('/plans', 'POST', body); close(); toast('Plan saved'); await loadPlans(); }
      catch (e) { toast(e.message, true); go.disabled = false; }
    } }, 'Save plan');
    dlg.append(h('h2', {}, plan ? `Edit plan · ${plan.name}` : 'New plan'),
      h('div', { class: 'muted' }, 'Changing a plan never changes a session that has already started.'),
      h('label', { class: 'f', style: 'margin-top:0' }, 'Name', f.name), h('label', { class: 'f' }, 'Type', f.kind), timed, open,
      h('div', { class: 'row' }, h('label', { class: 'f' }, 'Free time (min)', f.free), h('label', { class: 'f' }, 'Grace time (min)', f.grace)),
      h('div', { class: 'row' }, h('label', { class: 'f' }, 'Order in lists', f.sort), h('label', { class: 'chk' }, f.active, 'Available')),
      h('div', { class: 'row', style: 'justify-content:flex-end' }, h('button', { class: 'btn g', onclick: close }, 'Cancel'), go));
  });
}

function messageDialog(pc) {
  modal((dlg, close) => {
    const inp = h('input', { type: 'text', maxlength: '300', style: 'max-width:none', placeholder: 'e.g. Your time ends in 5 minutes' });
    const send = h('button', { class: 'btn p', onclick: async () => {
      if (!inp.value.trim()) return;
      send.disabled = true;
      try { await api(`/pcs/${pc.id}/command`, 'POST', { type: 'message', arg: inp.value.trim() }); close(); toast('Message sent'); }
      catch (e) { toast(e.message, true); send.disabled = false; }
    } }, 'Send');
    dlg.append(h('h2', {}, `Message · ${pc.name}`), inp, h('div', { class: 'row', style: 'justify-content:flex-end' }, h('button', { class: 'btn g', onclick: close }, 'Cancel'), send));
  });
}

function maintenanceDialog(pc) {
  modal((dlg, close) => {
    const reason = h('input', { type: 'text', maxlength: '200', style: 'max-width:none', placeholder: 'e.g. Driver update' });
    const mins = h('input', { type: 'number', min: '1', max: '480', value: S.settings.maintenance_minutes ?? 30 });
    const go = h('button', { class: 'btn p', onclick: async () => {
      go.disabled = true;
      try { await api(`/pcs/${pc.id}/maintenance`, 'POST', { reason: reason.value, minutes: +mins.value || null }); close(); toast('Maintenance started'); await refresh_(); }
      catch (e) { toast(e.message, true); go.disabled = false; }
    } }, 'Start maintenance');
    dlg.append(h('h2', {}, `Maintenance · ${pc.name}`),
      h('div', { class: 'muted' }, 'The PC unlocks with no billing and relocks by itself. Your name and the reason are written to the audit log.'),
      h('label', { class: 'f', style: 'margin-top:0' }, 'Reason (required)', reason),
      h('label', { class: 'f' }, 'Auto-relock after (min)', mins),
      h('div', { class: 'row', style: 'justify-content:flex-end' }, h('button', { class: 'btn g', onclick: close }, 'Cancel'), go));
  });
}

function secretDialog(title, hint, label, numeric, onSubmit) {
  modal((dlg, close) => {
    const inp = h('input', { type: 'password', autocomplete: 'new-password', style: 'max-width:none', ...(numeric ? { inputmode: 'numeric', maxlength: '12' } : {}) });
    const go = h('button', { class: 'btn p', onclick: async () => {
      go.disabled = true;
      try { await onSubmit(inp.value); close(); } catch (e) { toast(e.message, true); go.disabled = false; }
    } }, 'Save');
    inp.addEventListener('keydown', e => { if (e.key === 'Enter') go.click(); });
    dlg.append(h('h2', {}, title), h('div', { class: 'muted' }, hint), h('label', { class: 'f', style: 'margin-top:0' }, label, inp),
      h('div', { class: 'row', style: 'justify-content:flex-end' }, h('button', { class: 'btn g', onclick: close }, 'Cancel'), go));
  });
}


// ---- remote view and control ------------------------------------------------
// The sign-in token goes in the first WebSocket message, never in the URL. Control stays off until the staff member turns it on.
// One video frame: a header, then only the screen blocks that changed, each a JPEG. Strict about sizes, since the bytes come from a PC.
function parsePacket(buf) {
  if (buf.byteLength < 16) return null;
  const v = new DataView(buf);
  if (v.getUint8(0) !== 0x47 || v.getUint8(1) !== 1) return null;
  const w = v.getUint16(6, true), h = v.getUint16(8, true), n = v.getUint16(14, true);
  if (!w || !h || n > 4096) return null;
  const tiles = []; let o = 16;
  for (let i = 0; i < n; i++) {
    if (o + 12 > buf.byteLength) return null;
    const x = v.getUint16(o, true), y = v.getUint16(o + 2, true), tw = v.getUint16(o + 4, true), th = v.getUint16(o + 6, true), len = v.getUint32(o + 8, true);
    o += 12;
    if (!tw || !th || x + tw > w || y + th > h || !len || len > buf.byteLength - o) return null;
    tiles.push({ x, y, w: tw, h: th, bytes: new Uint8Array(buf, o, len) }); o += len;
  }
  return o === buf.byteLength ? { seq: v.getUint32(2, true), w, h, flags: v.getUint8(10), level: v.getUint8(11), rtt: v.getUint16(12, true), tiles } : null;
}

function remoteViewer(pc) {
  const root = document.getElementById('modal-root');
  const canvas = h('canvas', { tabindex: '0', 'aria-label': `Screen of ${pc.name}` });
  const ctx = canvas.getContext('2d');
  const status = h('span', { class: 'note' }, 'Connecting…');
  const pressed = new Set();
  let ws = null, control = false, closed = false, lastMove = 0;

  const send = o => { if (ws && ws.readyState === 1) ws.send(JSON.stringify(o)); };
  const releaseKeys = () => { for (const code of pressed) send({ t: 'k', code, down: false }); pressed.clear(); };
  const pos = e => { const r = canvas.getBoundingClientRect(); return { x: Math.min(1, Math.max(0, (e.clientX - r.left) / r.width)), y: Math.min(1, Math.max(0, (e.clientY - r.top) / r.height)) }; };
  const btn = e => e.button === 2 ? 1 : e.button === 1 ? 2 : 0;       // browser: 0 left, 1 middle, 2 right; wire: 0 left, 1 right, 2 middle
  const notch = v => Math.max(-20, Math.min(20, v / 100));

  const ctlBtn = h('button', { class: 'btn', onclick: () => send({ t: 'c', down: !control }) }, 'View only');
  const qsel = h('select', { style: 'width:auto;margin:0;height:40px', title: 'Picture quality', onchange: e => { localStorage.setItem('gq', e.target.value); send({ t: 'q', code: e.target.value }); } },
    ...[['auto', 'Auto quality'], ['low', 'Low (fastest)'], ['balanced', 'Balanced'], ['high', 'High'], ['max', 'Max (original size)']].map(([v, l]) => h('option', { value: v }, l)));
  qsel.value = localStorage.getItem('gq') || 'auto';
  const stats = h('span', { class: 'note' }, '');
  let chain = Promise.resolve(), frames = 0, bytes = 0, lastStat = performance.now();

  // Frames are drawn strictly in order. Every frame is acknowledged once drawn (even if it could not be): that tells the PC it may send
  // the next one, which keeps latency low, and its round trip time steers the automatic quality.
  async function drawFrame(buf) {
    const p = parsePacket(buf); if (!p) return;
    try {
      if (canvas.width !== p.w || canvas.height !== p.h) { canvas.width = p.w; canvas.height = p.h; }
      const bmps = await Promise.all(p.tiles.map(t => createImageBitmap(new Blob([t.bytes], { type: 'image/jpeg' }))));
      p.tiles.forEach((t, i) => { ctx.drawImage(bmps[i], t.x, t.y); bmps[i].close(); });
      frames++; bytes += buf.byteLength;
      const now = performance.now();
      if (now - lastStat > 1000) {
        const secs = (now - lastStat) / 1000;
        stats.textContent = `${p.w}×${p.h} · ${Math.round(frames / secs)} fps · ${(bytes * 8 / secs / 1e6).toFixed(1)} Mbps · ${p.rtt} ms · level ${p.level + 1}/6${p.flags & 2 ? ' · sharp' : ''}`;
        frames = 0; bytes = 0; lastStat = now;
      }
    } catch { /* a bad block: the next frame repairs it */ }
    finally { send({ t: 'a', seq: p.seq }); }
  }
  const full = h('button', { class: 'btn', onclick: () => { if (document.fullscreenElement) document.exitFullscreen(); else document.getElementById('rv').requestFullscreen().catch(() => {}); } }, 'Full screen');
  const stop = () => { closed = true; releaseKeys(); try { ws && ws.close(); } catch { /* already closed */ } if (document.fullscreenElement) document.exitFullscreen().catch(() => {}); root.replaceChildren(); };

  canvas.addEventListener('mousemove', e => { if (!control) return; const t = performance.now(); if (t - lastMove < 33) return; lastMove = t; send({ t: 'm', ...pos(e) }); });
  canvas.addEventListener('mousedown', e => { canvas.focus(); if (!control) return; e.preventDefault(); send({ t: 'd', ...pos(e), button: btn(e) }); });
  canvas.addEventListener('mouseup', e => { if (!control) return; e.preventDefault(); send({ t: 'u', ...pos(e), button: btn(e) }); });
  canvas.addEventListener('contextmenu', e => e.preventDefault());
  canvas.addEventListener('wheel', e => { if (!control) return; e.preventDefault(); send({ t: 'w', dx: notch(e.deltaX), dy: notch(e.deltaY) }); }, { passive: false });
  canvas.addEventListener('keydown', e => { if (!control) return; e.preventDefault(); pressed.add(e.code); send({ t: 'k', code: e.code, down: true }); });
  canvas.addEventListener('keyup', e => { if (!control) return; e.preventDefault(); pressed.delete(e.code); send({ t: 'k', code: e.code, down: false }); });
  canvas.addEventListener('blur', releaseKeys);

  const proto = location.protocol === 'https:' ? 'wss:' : 'ws:';
  ws = new WebSocket(`${proto}//${location.host}/ws/remote/${pc.id}`);
  ws.binaryType = 'arraybuffer';
  ws.onopen = () => ws.send(JSON.stringify({ token: S.token, maxWidth: 1280 }));
  ws.onmessage = async ev => {
    if (typeof ev.data === 'string') {
      const m = JSON.parse(ev.data);
      if (m.type === 'status') {
        status.textContent = m.text; status.style.color = m.error ? 'var(--rd)' : '';
        if (m.text === 'Connected') send({ t: 'q', code: qsel.value });
        if (m.control !== undefined) { control = m.control; ctlBtn.textContent = control ? 'Control is ON' : 'View only'; ctlBtn.className = control ? 'btn p' : 'btn'; canvas.className = control ? 'ctl' : ''; if (control) canvas.focus(); else releaseKeys(); }
      }
      return;
    }
    chain = chain.then(() => drawFrame(ev.data)).catch(() => {});
  };
  ws.onclose = () => { if (!closed) { status.textContent = 'Disconnected'; control = false; ctlBtn.textContent = 'View only'; ctlBtn.className = 'btn'; } };

  root.replaceChildren(h('div', { class: 'rv', id: 'rv' },
    h('div', { class: 'bar' }, h('b', {}, pc.name), status, stats, h('span', { style: 'flex:1' }), qsel, ctlBtn, full, h('button', { class: 'btn d', onclick: stop }, 'Disconnect')),
    h('div', { class: 'stage' }, canvas),
    h('div', { class: 'bar note', style: 'border-top:1px solid var(--line);border-bottom:0' }, 'The customer sees a red banner while you are connected. Windows secure screens (UAC prompts, Ctrl+Alt+Del) cannot be shown or controlled. Everything here is logged; keystrokes are not.')));
}


// ---- PC details, programs, commands ------------------------------------------------
const PROTECTED = new Set(['system', 'idle', 'registry', 'smss', 'csrss', 'wininit', 'winlogon', 'services', 'lsass', 'lsm', 'dwm', 'fontdrvhost', 'memory compression', 'gropikagent', 'gropiklauncher', 'gropikserver']);
const protectedName = n => PROTECTED.has(String(n).toLowerCase().replace(/\.exe$/, ''));      // the server and the PC enforce this too
const gb = b => `${(b / 1073741824).toFixed(b >= 1e10 ? 0 : 1)} GB`;
const mb = b => `${Math.round(b / 1048576)} MB`;
const kbps = v => v >= 1000 ? `${(v / 1000).toFixed(1)} Mbps` : `${Math.round(v)} kbps`;
const fmtUptime = s => { const d = Math.floor(s / 86400), hh = Math.floor(s % 86400 / 3600), m = Math.floor(s % 3600 / 60); return d ? `${d}d ${hh}h` : hh ? `${hh}h ${m}m` : `${m}m`; };
const liveText = p => p.live ? `CPU ${Math.round(p.live.cpu)}% · RAM ${Math.round(p.live.ram)}%` : '';
const kv = (label, value) => h('div', { class: 'kv' }, h('span', { class: 'muted' }, label), h('span', {}, String(value)));
const bar = (label, pct, text) => h('div', { class: 'kv col' },
  h('div', { class: 'kv' }, h('span', { class: 'muted' }, label), h('span', {}, text)),
  h('div', { class: 'meter' }, h('i', { style: `width:${Math.max(0, Math.min(100, pct))}%;background:${pct > 90 ? 'var(--rd)' : pct > 75 ? 'var(--am)' : 'var(--ac)'}` })));

let infoBusy = false;
async function loadInfo(id) {
  if (infoBusy) return; infoBusy = true;
  try { S.info[id] = await api(`/pcs/${id}/info`); paintDetails(); } catch { /* the next poll tries again */ } finally { infoBusy = false; }
}

// Painted into its own box (not by a full re-render) so buttons never move under the mouse while numbers change.
function paintDetails() {
  const box = document.getElementById('details-box'); if (!box) return;
  const pc = S.pcs.find(p => p.id === S.sel), d = S.info[S.sel];
  if (!pc || !d) { box.replaceChildren(h('div', { class: 'muted' }, 'Loading details…')); return; }
  const live = d.live, info = d.info, hist = S.hist[S.sel], parts = [h('div', { class: 'lbl', style: 'margin-top:6px' }, 'Live')];
  if (live) {
    parts.push(bar('CPU', live.cpuPercent, `${live.cpuPercent.toFixed(0)}%`), bar('Memory', live.ramPercent, `${live.ramPercent.toFixed(0)}%${info ? ` · ${gb(live.ramUsedBytes)} of ${gb(info.ramBytes)}` : ''}`));
    if (hist && hist.cpu.length > 1) {
      const pts = hist.cpu.map((v, i) => `${(i / Math.max(1, hist.cpu.length - 1) * 260).toFixed(1)},${(38 - v / 100 * 36).toFixed(1)}`).join(' ');
      parts.push(sv('svg', { viewBox: '0 0 260 40', role: 'img', 'aria-label': 'CPU over the last few minutes', style: 'width:100%;height:40px' }, sv('polyline', { points: pts, fill: 'none', style: 'stroke:var(--ac);stroke-width:1.5' })));
    }
    parts.push(kv('Signed in', live.user ?? 'nobody'), kv('Network', `↓ ${kbps(live.netDownKbps)}   ↑ ${kbps(live.netUpKbps)}`), kv('Up for', fmtUptime(live.uptimeSeconds)), kv('Programs running', live.processes));
  } else parts.push(h('div', { class: 'muted' }, d.online ? 'Waiting for live numbers…' : 'Offline. Showing the last known hardware details.'));
  if (info) {
    parts.push(h('div', { class: 'lbl', style: 'margin-top:12px' }, 'This PC'), kv('Windows', info.os), kv('Processor', `${info.cpu} (${info.cores} threads)`), kv('Memory', gb(info.ramBytes)),
      kv('Graphics', info.gpu ? `${info.gpu}${info.gpuBytes ? ` · ${gb(info.gpuBytes)}` : ''}` : 'unknown'),
      ...info.disks.map(dk => bar(`Disk ${dk.name}`, 100 - dk.freeBytes * 100 / Math.max(1, dk.totalBytes), `${gb(dk.totalBytes - dk.freeBytes)} used of ${gb(dk.totalBytes)}`)),
      ...info.nics.map(n => kv(n.name, `${n.ip} · ${n.mac}${n.speedMbps ? ` · ${n.speedMbps} Mbps` : ''}`)),
      kv('Last started', new Date(info.bootTime).toLocaleString()), kv('Agent version', info.agentVersion), kv('Details updated', new Date(d.infoAt).toLocaleTimeString()));
  } else parts.push(h('div', { class: 'muted', style: 'margin-top:8px' }, 'Hardware details appear after the PC connects.'));
  box.replaceChildren(...parts);
}

function processDialog(pc) {
  const st = { rows: [], sort: 'cpu', filter: '' };
  modal((dlg, close) => {
    dlg.style.width = 'min(780px,100%)';
    const body = h('div', { style: 'max-height:55vh;overflow:auto' }), status = h('span', { class: 'muted' }, 'Loading…');
    const heads = [['name', 'Program'], ['cpu', 'CPU'], ['mem', 'Memory'], [null, 'Window'], [null, '']];
    const draw = () => {
      const rows = st.rows.filter(r => !st.filter || r.name.toLowerCase().includes(st.filter) || (r.title || '').toLowerCase().includes(st.filter))
        .sort((a, b) => st.sort === 'cpu' ? b.cpuPercent - a.cpuPercent : st.sort === 'mem' ? b.memoryBytes - a.memoryBytes : a.name.localeCompare(b.name));
      const closeBtn = r => h('button', { class: 'btn d', style: 'height:30px', onclick: () => confirmThen(`Force close ${r.name} on ${pc.name}? Unsaved work in it is lost.`, async () => {
        try { await api(`/pcs/${pc.id}/process/kill`, 'POST', { pid: r.pid, name: r.name }); toast('Closed'); load(); } catch (e) { toast(e.message, true); }
      }) }, 'Close');
      const row = r => h('tr', {},
        h('td', {}, r.name, h('span', { class: 'muted' }, ` (${r.pid})`)),
        h('td', {}, `${r.cpuPercent}%`), h('td', {}, mb(r.memoryBytes)), h('td', { class: 'm' }, r.title ?? ''),
        h('td', {}, protectedName(r.name) ? h('span', { class: 'muted' }, 'protected') : closeBtn(r)));
      const head = ([k, l]) => h('th', k ? { style: 'cursor:pointer', onclick: () => { st.sort = k; draw(); } } : {}, l + (k === st.sort ? ' ▾' : ''));
      body.replaceChildren(h('table', {}, h('thead', {}, h('tr', {}, heads.map(head))), h('tbody', {}, rows.map(row))));
      status.textContent = `${rows.length} of ${st.rows.length} shown. Only the busiest 80 are listed.`;
    };
    const load = async () => { status.textContent = 'Loading…'; try { st.rows = await api(`/pcs/${pc.id}/processes`, 'POST'); draw(); } catch (e) { status.textContent = e.message; } };
    dlg.append(h('h2', {}, `Programs · ${pc.name}`),
      h('div', { class: 'row' }, h('input', { type: 'text', placeholder: 'Search', style: 'max-width:240px;margin:0', oninput: e => { st.filter = e.target.value.toLowerCase(); draw(); } }), h('button', { class: 'btn', onclick: load }, 'Refresh'), status),
      body, h('div', { class: 'row', style: 'justify-content:flex-end' }, h('button', { class: 'btn g', onclick: close }, 'Close')));
    load();
  });
}

function commandDialog(pc) {
  modal((dlg, close) => {
    dlg.style.width = 'min(720px,100%)';
    const shell = h('select', {}, h('option', { value: 'cmd' }, 'Command Prompt (cmd)'), h('option', { value: 'powershell' }, 'PowerShell'));
    const script = h('textarea', { rows: '3', spellcheck: 'false', placeholder: 'for example: ipconfig /all' });
    const pw = h('input', { type: 'password', autocomplete: 'current-password', placeholder: 'Your password', style: 'max-width:240px' });
    const secs = h('input', { type: 'number', min: '5', max: '120', value: S.settings.shell_timeout_seconds ?? 30, style: 'max-width:100px' });
    const out = h('pre', { class: 'term' }, '');
    const go = h('button', { class: 'btn p', onclick: async () => {
      go.disabled = true; out.textContent = 'Running…';
      try {
        const r = await api(`/pcs/${pc.id}/exec`, 'POST', { script: script.value, shell: shell.value, timeoutSeconds: +secs.value || null, password: pw.value });
        out.textContent = (r.output || '') + (r.error ? `\n[${r.error}]` : '') + (r.exitCode != null ? `\n[exit code ${r.exitCode}]` : '');
      } catch (e) { out.textContent = ''; toast(e.message, true); }
      pw.value = ''; go.disabled = false;                     // the password is asked again for every command
    } }, 'Run');
    dlg.append(h('h2', {}, `Run a command · ${pc.name}`),
      h('div', { class: 'warnbox' }, 'This runs on the PC as the system account, with full control. It cannot be typed into afterwards. The command, who ran it and how it ended are written to the audit log (the output is not).'),
      h('label', { class: 'f' }, 'Program', shell), h('label', { class: 'f' }, 'Command', script),
      h('div', { class: 'row' }, h('label', { class: 'f' }, 'Your password', pw), h('label', { class: 'f' }, 'Time limit (seconds)', secs)),
      h('div', { class: 'row', style: 'justify-content:flex-end' }, h('button', { class: 'btn g', onclick: close }, 'Close'), go), out);
    script.focus();
  });
}

// ---- actions ----------------------------------------------------------------
async function act(fn, okMsg) {
  try { await fn(); if (okMsg) toast(okMsg); } catch (e) { toast(e.message, true); }
  await refresh_();
}
const cmd = (pc, type, label) => act(() => api(`/pcs/${pc.id}/command`, 'POST', { type }), label);
const sess = (pc, what, body, label) => act(() => api(`/pcs/${pc.id}/session/${what}`, 'POST', body), label);
const confirmThen = (msg, fn) => { if (window.confirm(msg)) fn(); };

async function bulk(type, label) {
  const targets = S.pcs.filter(p => p.online);
  if (!targets.length) return toast('No PCs are online.', true);
  if (!window.confirm(`${label} on ${targets.length} online PC(s)?`)) return;
  const rs = await Promise.allSettled(targets.map(p => api(`/pcs/${p.id}/command`, 'POST', { type })));
  const bad = rs.filter(r => r.status === 'rejected');
  toast(bad.length ? `${label}: ${rs.length - bad.length} done, ${bad.length} failed. ${bad[0].reason.message}` : `${label}: ${rs.length} PCs`, bad.length > 0);
}

// ---- views ------------------------------------------------------------------
function pcsView() {
  const counts = { all: S.pcs.length };
  for (const p of S.pcs) { const k = status(p).key; counts[k] = (counts[k] || 0) + 1; }
  const chips = [['all', 'All'], ['active', 'Active'], ['paused', 'Paused'], ['grace', 'Grace'], ['idle', 'No session'], ['maintenance', 'Maintenance'], ['offline', 'Offline']]
    .filter(([k]) => k === 'all' || counts[k]).map(([k, l]) => h('button', { class: 'chip' + (S.filter === k ? ' on' : ''), onclick: () => { S.filter = k; render(); } }, `${l} ${counts[k] || 0}`));
  const list = S.pcs.filter(p => S.filter === 'all' || status(p).key === S.filter);
  const grid = list.length ? h('div', { class: 'grid' }, list.map(p => {
    const st = status(p);
    return h('button', { class: 'card' + (S.sel === p.id ? ' sel' : ''), onclick: () => { S.sel = p.id; render(); loadInfo(p.id); } },
      h('div', { class: 'row', style: 'justify-content:space-between;width:100%' }, h('b', {}, p.name), h('span', { class: 'st ' + st.cls }, h('i'), st.label)),
      h('div', { class: 't', 'data-pc': p.id }, p.session || p.maintenance ? timerText(p) : '—'),
      h('div', { class: 'muted', 'data-live': p.id }, liveText(p)));
  })) : h('p', { class: 'muted' }, S.pcs.length ? 'No PCs match this filter.' : 'No PCs yet. Open Settings, create a pairing code, and pair a client PC.');
  const pc = S.pcs.find(p => p.id === S.sel);
  return h('div', { class: 'body' }, h('div', { class: 'content' }, h('div', { class: 'chips' }, chips), grid), pc ? panel(pc) : null);
}

function panel(pc) {
  const st = status(pc), s = pc.session, m = pc.maintenance, on = pc.online;
  const mm = S.settings.maintenance_minutes ?? 30;
  const quick = S.plans.filter(p => p.active && p.kind === 'timed').slice(0, 3);
  return h('div', { class: 'panel' },
    h('div', { class: 'row', style: 'justify-content:space-between' }, h('b', { style: 'font-size:20px' }, pc.name), h('span', { class: 'st ' + st.cls }, h('i'), st.label)),
    m ? h('div', { class: 'big' }, h('div', { class: 'muted' }, timerLabel(pc)), h('div', { class: 't', 'data-pc': pc.id }, timerText(pc)),
      h('div', { class: 'muted' }, `${m.staff}: ${m.reason}`)) : null,
    m ? h('div', { class: 'g2' },
      h('button', { class: 'btn', onclick: () => act(() => api(`/pcs/${pc.id}/maintenance/extend`, 'POST', { minutes: mm }), `+${mm} min`) }, `+${mm}m`),
      h('button', { class: 'btn d', onclick: () => confirmThen(`End maintenance on ${pc.name} and lock it?`, () => act(() => api(`/pcs/${pc.id}/maintenance/end`, 'POST'), 'Maintenance ended')) }, 'End and relock')) : null,
    m ? null : s ? h('div', { class: 'big' }, h('div', { class: 'muted' }, timerLabel(pc)), h('div', { class: 't', 'data-pc': pc.id }, timerText(pc)),
      s.planName || s.amountMinor ? h('div', { class: 'muted' }, `${s.planName ?? 'Custom'} · to collect ${money(s.amountMinor)}`) : null,
      s.phase === 'Paused' && s.pauseReason === 'power_interruption' ? h('div', { class: 'muted' }, 'Paused after a power interruption. Resume when the customer is back.') : null,
      s.mode === 'Countdown' && s.activeEndsAt && s.phase !== 'Paused' ? h('div', { class: 'muted' }, `Ends ${fmtTime(s.activeEndsAt)}`) : null)
      : h('button', { class: 'btn p', disabled: !on, onclick: () => startDialog(pc) }, 'Start session'),
    s ? h('div', { class: 'gq' }, [...quick.map(p => h('button', { class: 'btn', disabled: s.mode === 'Open', title: `${p.name} · ${money(p.priceMinor)}`, onclick: () => sess(pc, 'extend', { planId: p.id }, `Added ${p.name}`) }, `+${p.name}`)),
      h('button', { class: 'btn', disabled: s.mode === 'Open', onclick: () => extendDialog(pc) }, 'Custom…')]) : null,
    s ? h('div', { class: 'g3' },
      s.phase === 'Paused' ? h('button', { class: 'btn', onclick: () => sess(pc, 'resume', null, 'Resumed') }, 'Resume') : h('button', { class: 'btn', onclick: () => sess(pc, 'pause', null, 'Paused') }, 'Pause'),
      h('button', { class: 'btn', onclick: () => confirmThen(`Reset the timer on ${pc.name}? It goes back to the start of the time already sold. No extra charge.`, () => sess(pc, 'reset', null, 'Timer reset')) }, 'Reset'),
      h('button', { class: 'btn d', onclick: () => confirmThen(`End the session on ${pc.name}?`, () => sess(pc, 'end', null, 'Session ended')) }, 'End')) : null,
    h('button', { class: 'btn p', disabled: !on, title: on ? '' : 'The PC is offline', onclick: () => remoteViewer(pc) }, 'Remote view and control'),
    h('div', { class: 'lbl' }, 'PC control'),
    h('div', { class: 'g2' },
      h('button', { class: 'btn', disabled: !on, onclick: () => cmd(pc, 'lock', 'Locked') }, 'Lock'),
      h('button', { class: 'btn', disabled: !on, onclick: () => cmd(pc, 'unlock', 'Unlocked') }, 'Unlock'),
      h('button', { class: 'btn', disabled: !on, onclick: () => confirmThen(`Restart ${pc.name}?`, () => cmd(pc, 'restart', 'Restarting')) }, 'Restart'),
      h('button', { class: 'btn', disabled: !on, onclick: () => confirmThen(`Shut down ${pc.name}?`, () => cmd(pc, 'shutdown', 'Shutting down')) }, 'Shutdown'),
      h('button', { class: 'btn', disabled: !on, onclick: () => messageDialog(pc) }, 'Message'),
      h('button', { class: 'btn', disabled: !on || !!s || !!m, title: s ? 'End the session first' : m ? 'Already in maintenance' : '', onclick: () => maintenanceDialog(pc) }, 'Maintenance')),
    !on ? h('div', { class: 'muted' }, 'This PC is offline. Controls need a connected agent.') : null,
    h('div', { class: 'lbl' }, 'Tools'),
    h('div', { class: 'g2' },
      h('button', { class: 'btn', disabled: !on, onclick: () => processDialog(pc) }, 'Programs'),
      h('button', { class: 'btn', disabled: !on || S.role !== 'owner' || !S.settings.remote_shell_enabled, title: S.role !== 'owner' ? 'Owner only' : !S.settings.remote_shell_enabled ? 'Turn this on in Settings first' : '', onclick: () => commandDialog(pc) }, 'Run command'),
      h('button', { class: 'btn', disabled: !on, onclick: () => confirmThen(`Sign the customer out of ${pc.name}? Unsaved work is lost.`, () => cmd(pc, 'logoff', 'Signed out')) }, 'Sign user out'),
      h('button', { class: 'btn', disabled: on, title: on ? 'Already on' : 'Needs Wake-on-LAN switched on in the PC', onclick: () => act(() => api(`/pcs/${pc.id}/wake`, 'POST'), 'Wake signal sent') }, 'Wake up')),
    h('div', { id: 'details-box', style: 'display:flex;flex-direction:column;gap:8px' }));
}

function auditView() {
  const rows = S.audit.map(a => h('tr', {}, h('td', { class: 'm' }, new Date(a.at).toLocaleString()), h('td', {}, a.staff), h('td', {}, a.pc || '—'), h('td', {}, a.action), h('td', { class: 'm' }, a.detail)));
  return h('div', { class: 'content' },
    h('div', { class: 'row', style: 'margin-bottom:16px' },
      h('button', { class: 'btn', onclick: loadAudit }, 'Refresh'),
      h('button', { class: 'btn', onclick: async () => { try { S.auditOk = (await api('/audit/verify')).ok; render(); } catch (e) { toast(e.message, true); } } }, 'Verify log integrity'),
      S.auditOk === null ? null : h('span', { class: S.auditOk ? 'ok' : 'bad' }, S.auditOk ? 'Log chain is intact' : 'Log chain is BROKEN')),
    h('table', {}, h('thead', {}, h('tr', {}, ['Time', 'Staff', 'PC', 'Action', 'Detail'].map(x => h('th', {}, x)))), h('tbody', {}, rows)));
}
async function loadAudit() { try { S.audit = await api('/audit?limit=200'); render(); } catch (e) { toast(e.message, true); } }

const SETTING_DEFS = [['free_minutes', 'Free time', 'min'], ['grace_minutes', 'Grace time', 'min'], ['warn_minutes', 'Warn before end', 'min'],
  ['maintenance_minutes', 'Maintenance auto-relock', 'min'], ['pin_min_length', 'Minimum staff PIN length', 'digits'],
  ['staff_view_reports', 'Staff can see Reports (1 = yes, 0 = owner only)', ''],
  ['offline_free_use', 'If a PC cannot reach this server for a while, let it be used freely (1 = yes, 0 = keep it locked)', ''], ['offline_free_use_minutes', 'Free use starts after the PC has been out of contact for', 'min'],
  ['offline_needs_network', 'Only if the PC\'s own network is connected, so pulling a cable earns nothing (1 = yes)', ''], ['offline_return_seconds', 'Warning before it locks again when the server returns', 'sec'],
  ['remote_shell_enabled', 'Let the owner run commands on client PCs, with full control of them (1 = yes, 0 = off)', ''], ['shell_timeout_seconds', 'Default time limit for a command', 'sec'], ['outage_auto_resume', 'After a power cut or restart, resume automatically (1 = yes, 0 = wait for staff)', ''], ['outage_max_credit_minutes', 'Resume automatically only if the PC was down at most', 'min']];
function settingsView() {
  const owner = S.role === 'owner', inputs = {};
  const cur = h('input', { type: 'text', maxlength: '4', value: S.settings.currency_symbol ?? '₹', disabled: !owner, style: 'max-width:120px' });
  const fields = SETTING_DEFS.map(([k, l, u]) => h('label', { class: 'f' }, `${l} (${u})`, inputs[k] = h('input', { type: 'number', min: '0', max: '1440', value: S.settings[k] ?? '', disabled: !owner })));
  const save = h('button', { class: 'btn p', disabled: !owner, onclick: async () => {
    try {
      for (const [k] of SETTING_DEFS) if (String(S.settings[k]) !== inputs[k].value) await api(`/settings/${k}?value=${encodeURIComponent(inputs[k].value)}`, 'PUT');
      if (cur.value !== (S.settings.currency_symbol ?? '')) await api(`/settings/currency_symbol?value=${encodeURIComponent(cur.value)}`, 'PUT');
      await loadSettings(); toast('Settings saved');
    } catch (e) { toast(e.message, true); }
  } }, 'Save changes');
  const code = S.pairing ? S.pairing.code : '<code>';
  const addrs = S.info && S.info.addresses.length ? S.info.addresses.map(a => `https://${a}:${S.info.port}`) : [];
  const cmdBox = text => h('div', { class: 'cmd' }, text);
  const pair = h('div', { class: 'box' }, h('h2', {}, 'Add a PC'), h('div', { class: 'muted' }, 'Generate a one-time code (valid 10 minutes), then run the install script as Administrator on the client PC.'),
    S.pairing ? h('div', { class: 'code' }, S.pairing.code) : null,
    S.pairing ? h('div', { class: 'muted' }, `Expires ${fmtTime(S.pairing.expiresAt)} · single use`) : null,
    h('div', { class: 'lbl', style: 'margin-top:16px' }, 'Automatic (finds this server on the network)'),
    cmdBox(`.\\setup.ps1 -Role Client -Code ${code} -Name PC-01`),
    S.info && !S.info.discoveryEnabled ? h('div', { class: 'muted' }, 'Automatic discovery is turned off on this server. Use the manual command.') : null,
    h('div', { class: 'lbl', style: 'margin-top:16px' }, 'Manual (type this server\'s address)'),
    addrs.length ? addrs.map(a => cmdBox(`.\\setup.ps1 -Role Client -Server ${a} -Fingerprint ${S.info.fingerprint} -Code ${code} -Name PC-01`)) : h('div', { class: 'muted' }, 'No network address found on this PC.'),
    S.info ? h('div', { style: 'margin-top:16px' }, h('div', { class: 'lbl' }, 'This server\'s certificate fingerprint'), cmdBox(S.info.fingerprint), h('div', { class: 'muted' }, 'On a new client, setup shows a fingerprint and asks you to confirm it matches this one. That stops an impostor server.')) : null,
    h('div', { class: 'muted', style: 'margin-top:8px' }, 'Tip: give this PC a fixed IP (a reservation on your router) so the manual address never changes.'),
    h('div', { style: 'margin-top:14px' }, h('button', { class: 'btn', disabled: !owner, onclick: async () => { try { S.pairing = await api('/pairing-codes', 'POST'); render(); } catch (e) { toast(e.message, true); } } }, S.pairing ? 'Generate new code' : 'Generate pairing code')));
  return h('div', { class: 'content' },
    h('div', { class: 'box' }, h('h2', {}, 'Timer defaults'), h('div', { class: 'muted' }, 'Used when staff start a session. A plan or a single session can override them. Prices live on the Plans page.'), h('label', { class: 'f' }, 'Currency symbol', cur), fields, h('div', { style: 'margin-top:18px' }, save),
      owner ? null : h('div', { class: 'muted', style: 'margin-top:10px' }, 'Only the owner can change settings.')), pair);
}
async function loadSettings() { const [rows, info] = await Promise.all([api('/settings'), api('/server-info')]); S.settings = Object.fromEntries(rows.map(r => [r.key, r.value !== '' && !isNaN(+r.value) ? +r.value : r.value])); S.info = info; render(); }



// ---- reports (earnings and analytics) -------------------------------------------
const SVGNS = 'http://www.w3.org/2000/svg';
const sv = (tag, attrs = {}, ...kids) => {
  const e = document.createElementNS(SVGNS, tag);
  for (const [k, v] of Object.entries(attrs)) e.setAttribute(k, v);
  for (const c of kids.flat()) { if (c == null) continue; e.append(c.nodeType ? c : document.createTextNode(String(c))); }
  return e;
};
const ymd = d => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
const addDays = (d, n) => { const x = new Date(d); x.setDate(x.getDate() + n); return x; };
function rangeFor(preset) {
  const t = new Date();
  switch (preset) {
    case 'today': return [ymd(t), ymd(t)];
    case 'yesterday': return [ymd(addDays(t, -1)), ymd(addDays(t, -1))];
    case '30d': return [ymd(addDays(t, -29)), ymd(t)];
    case 'month': return [ymd(new Date(t.getFullYear(), t.getMonth(), 1)), ymd(t)];
    default: return [ymd(addDays(t, -6)), ymd(t)];
  }
}
const h12 = n => `${((n % 24) + 11) % 12 + 1} ${n % 24 < 12 ? 'AM' : 'PM'}`;
const hoursOf = m => `${(m / 60).toFixed(1)} h`;
const niceMax = v => { const p = Math.pow(10, Math.floor(Math.log10(v))); for (const m of [1, 2, 2.5, 5, 10]) if (m * p >= v) return m * p; return 10 * p; };

function barChart(items, { fmt = String, color = 'var(--ac)', height = 210 } = {}) {
  const W = 720, H = height, L = 56, B = 26, T = 10, R = 8;
  const top = niceMax(Math.max(1, ...items.map(i => i.value)));
  const bw = (W - L - R) / Math.max(1, items.length);
  const g = [];
  for (let i = 0; i <= 4; i++) {
    const y = T + (H - T - B) * (1 - i / 4);
    g.push(sv('line', { x1: L, x2: W - R, y1: y, y2: y, style: 'stroke:var(--line)' }), sv('text', { x: L - 6, y: y + 4, 'text-anchor': 'end', style: 'fill:var(--muted);font-size:11px' }, fmt(top * i / 4)));
  }
  items.forEach((it, i) => {
    const bh = (H - T - B) * (it.value / top);
    g.push(sv('rect', { x: L + i * bw + bw * 0.15, y: H - B - bh, width: bw * 0.7, height: Math.max(0, bh), rx: 2, style: `fill:${color}` }, sv('title', {}, it.tip ?? `${it.label}: ${fmt(it.value)}`)));
  });
  const every = Math.ceil(items.length / 12);
  items.forEach((it, i) => { if (i % every === 0) g.push(sv('text', { x: L + i * bw + bw / 2, y: H - 8, 'text-anchor': 'middle', style: 'fill:var(--muted);font-size:11px' }, it.label)); });
  return sv('svg', { viewBox: `0 0 ${W} ${H}`, role: 'img', style: 'width:100%;height:auto' }, g);
}

function delta(cur, prev) {
  if (!prev) return cur ? h('span', { class: 'muted' }, 'new') : h('span', { class: 'muted' }, '—');
  const p = (cur - prev) / prev * 100;
  return h('span', { class: p >= 0 ? 'up' : 'down' }, `${p >= 0 ? '▲' : '▼'} ${Math.abs(p).toFixed(0)}%`);
}

async function loadReport() {
  const r = S.rep;
  if (!r.from) [r.from, r.to] = rangeFor(r.preset);
  try { r.data = await api(`/reports?from=${r.from}&to=${r.to}`); render(); } catch (e) { toast(e.message, true); }
}

async function downloadCsv() {
  try {
    const res = await fetch(`/api/reports/sessions.csv?from=${S.rep.from}&to=${S.rep.to}`, { headers: { Authorization: 'Bearer ' + S.token } });
    if (!res.ok) throw new Error((await res.json().catch(() => ({}))).error || 'Export failed');
    const url = URL.createObjectURL(await res.blob());
    const a = h('a', { href: url, download: `sessions-${S.rep.from}-to-${S.rep.to}.csv` });
    document.body.append(a); a.click(); a.remove(); URL.revokeObjectURL(url);
  } catch (e) { toast(e.message, true); }
}

function insights(d) {
  const c = d.current, out = [];
  const peak = d.byHour.reduce((a, b) => b.busyMinutes > a.busyMinutes ? b : a, d.byHour[0]);
  if (peak && peak.busyMinutes > 0) out.push(`Busiest hour: ${h12(peak.hour)} to ${h12(peak.hour + 1)} (${hoursOf(peak.busyMinutes)} of PC use in total).`);
  if (d.granularity !== 'hour') { const best = d.series.reduce((a, b) => b.revenueMinor > a.revenueMinor ? b : a, d.series[0]); if (best && best.revenueMinor > 0) out.push(`Best ${d.granularity}: ${best.label} with ${money(best.revenueMinor)}.`); }
  if (d.days >= 7) { const wd = d.byWeekday.reduce((a, b) => b.revenueMinor > a.revenueMinor ? b : a, d.byWeekday[0]); if (wd.revenueMinor > 0) out.push(`Strongest weekday: ${['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'][wd.weekday]}.`); }
  if (d.byPlan[0] && c.revenueMinor > 0) out.push(`Top plan: ${d.byPlan[0].name}, ${Math.round(d.byPlan[0].revenueMinor / c.revenueMinor * 100)}% of revenue.`);
  if (d.byPc[0] && c.revenueMinor > 0) out.push(`Top PC: ${d.byPc[0].name} with ${money(d.byPc[0].revenueMinor)}.`);
  if (d.idlePcs.length) out.push(`No sessions at all on: ${d.idlePcs.join(', ')}.`);
  if (c.runningSessions) out.push(`${c.runningSessions} session(s) running now, ${money(c.runningMinor)} owed so far (already included above).`);
  if (c.freeSessions) out.push(`${c.freeSessions} session(s) with no charge.`);
  if (d.resets) out.push(`Timer resets: ${d.resets}${d.byStaff.filter(s => s.resets).map(s => ` (${s.name}: ${s.resets})`).join('')}.`);
  return out;
}

function reportsView() {
  const r = S.rep, d = r.data;
  if (!r.from) [r.from, r.to] = rangeFor(r.preset);
  const chip = ([k, l]) => h('button', { class: 'chip' + (r.preset === k ? ' on' : ''), onclick: () => { r.preset = k; if (k !== 'custom') [r.from, r.to] = rangeFor(k); loadReport(); } }, l);
  const bar = h('div', { class: 'row', style: 'margin-bottom:18px' },
    ...[['today', 'Today'], ['yesterday', 'Yesterday'], ['7d', 'Last 7 days'], ['30d', 'Last 30 days'], ['month', 'This month'], ['custom', 'Custom']].map(chip),
    h('input', { type: 'date', value: r.from, style: 'width:150px;margin:0', onchange: e => { r.from = e.target.value; r.preset = 'custom'; loadReport(); } }),
    h('input', { type: 'date', value: r.to, style: 'width:150px;margin:0', onchange: e => { r.to = e.target.value; r.preset = 'custom'; loadReport(); } }),
    h('span', { style: 'flex:1' }), h('button', { class: 'btn', onclick: downloadCsv }, 'Export sessions (CSV)'));
  if (!d) return h('div', { class: 'content' }, bar, h('p', { class: 'muted' }, 'Loading…'));

  const c = d.current, p = d.previous;
  const kpi = (label, value, sub) => h('div', { class: 'kpi' }, h('div', { class: 'muted' }, label), h('div', { class: 'v' }, value), h('div', { class: 'muted' }, sub));
  const vs = `vs previous ${d.days} day${d.days === 1 ? '' : 's'}`;
  const kpis = h('div', { class: 'kpis' },
    kpi('Revenue', money(c.revenueMinor), h('span', {}, delta(c.revenueMinor, p.revenueMinor), ' ', vs)),
    kpi('Sessions', String(c.sessions), h('span', {}, delta(c.sessions, p.sessions), ' ', vs)),
    kpi('Average per session', money(c.avgPerSessionMinor), h('span', {}, delta(c.avgPerSessionMinor, p.avgPerSessionMinor), ' ', vs)),
    kpi('PC time used', hoursOf(c.playMinutes), h('span', {}, delta(c.playMinutes, p.playMinutes), ' ', vs)),
    kpi('Revenue per PC hour', money(c.perPcHourMinor), h('span', {}, delta(c.perPcHourMinor, p.perPcHourMinor), ' ', vs)),
    kpi('Added time sold', money(c.extensionsMinor), `${c.extensionCount} extension${c.extensionCount === 1 ? '' : 's'}`));

  const total = Math.max(1, c.revenueMinor);
  const table = (heads, rows) => h('table', {}, h('thead', {}, h('tr', {}, heads.map(x => h('th', {}, x)))), h('tbody', {}, rows));
  const share = v => h('td', {}, h('div', { class: 'meter', title: `${Math.round(v / total * 100)}%` }, h('i', { style: `width:${Math.min(100, v / total * 100)}%` })));
  const planRows = d.byPlan.map(x => h('tr', {}, h('td', {}, x.name), h('td', {}, x.sessions), h('td', {}, money(x.revenueMinor)), share(x.revenueMinor)));
  const pcRows = d.byPc.map(x => h('tr', {}, h('td', {}, x.name), h('td', {}, x.sessions), h('td', {}, hoursOf(x.playMinutes)), h('td', {}, money(x.revenueMinor)), share(x.revenueMinor)));
  const staffRows = d.byStaff.map(x => h('tr', {}, h('td', {}, x.name), h('td', {}, x.sessions), h('td', {}, money(x.revenueMinor)), h('td', { class: x.resets ? 'warn' : 'm' }, x.resets)));
  const none = h('p', { class: 'muted' }, 'No sessions in this period.');
  const ins = insights(d);

  return h('div', { class: 'content' }, bar, kpis,
    h('div', { class: 'card2', style: 'margin-bottom:18px' }, h('h3', {}, d.granularity === 'hour' ? 'Revenue by hour of the day' : d.granularity === 'week' ? 'Revenue by week' : 'Revenue by day'),
      barChart(d.series.map(b => ({ label: b.label, value: b.revenueMinor, tip: `${b.label}: ${money(b.revenueMinor)} from ${b.sessions} session${b.sessions === 1 ? '' : 's'}` })), { fmt: money })),
    h('div', { class: 'cols2' },
      h('div', { class: 'card2' }, h('h3', {}, 'Revenue by plan'), d.byPlan.length ? table(['Plan', 'Sessions', 'Revenue', 'Share'], planRows) : none),
      h('div', { class: 'card2' }, h('h3', {}, 'Revenue by PC'), d.byPc.length ? table(['PC', 'Sessions', 'Time used', 'Revenue', 'Share'], pcRows) : none)),
    h('div', { class: 'cols2' },
      h('div', { class: 'card2' }, h('h3', {}, 'When PCs are busy (hours of use, by hour started and running)'),
        barChart(d.byHour.map(x => ({ label: String(x.hour), value: Math.round(x.busyMinutes / 6) / 10, tip: `${h12(x.hour)}: ${hoursOf(x.busyMinutes)} of use, ${x.sessions} session${x.sessions === 1 ? '' : 's'} started` })), { fmt: v => `${v} h`, color: 'var(--bl)', height: 190 })),
      h('div', { class: 'card2' }, h('h3', {}, 'Revenue by weekday'),
        barChart(d.byWeekday.map(x => ({ label: ['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat'][x.weekday], value: x.revenueMinor, tip: `${money(x.revenueMinor)} from ${x.sessions} session${x.sessions === 1 ? '' : 's'}` })), { fmt: money, color: 'var(--am)', height: 190 }))),
    h('div', { class: 'cols2' },
      h('div', { class: 'card2' }, h('h3', {}, 'By staff member (who started the session)'), d.byStaff.length ? table(['Staff', 'Sessions', 'Revenue', 'Resets'], staffRows) : none),
      h('div', { class: 'card2' }, h('h3', {}, 'What stands out'), ins.length ? h('ul', { class: 'ins' }, ins.map(t => h('li', {}, t))) : h('p', { class: 'muted' }, 'Nothing to report yet.'))),
    h('p', { class: 'muted', style: 'max-width:760px' }, 'How to read this: every figure is counted on the day and hour the session started, in this PC\'s local time. Revenue is what plans, added time and open timers add up to; it does not say whether the customer paid in cash or UPI. Sessions still running are included at what they owe so far.'));
}

// ---- plans (the price list) ---------------------------------------------------
async function loadPlans() { try { S.plans = await api('/plans' + (S.role === 'owner' ? '?all=true' : '')); render(); } catch (e) { if (S.token) toast(e.message, true); } }

function plansView() {
  const owner = S.role === 'owner';
  const rows = S.plans.map(p => h('tr', {},
    h('td', {}, p.name), h('td', {}, p.kind === 'timed' ? 'Timed' : 'Open timer'),
    h('td', {}, p.kind === 'timed' ? fmtMinutes(p.minutes) : (p.ratePerHourMinor ? `${money(p.ratePerHourMinor)}/hour${p.minMinutes ? `, min ${p.minMinutes} min` : ''}` : 'timer only')),
    h('td', {}, p.kind === 'timed' ? money(p.priceMinor) : '—'),
    h('td', { class: 'm' }, p.freeMinutes ?? 'default'), h('td', { class: 'm' }, p.graceMinutes ?? 'default'),
    h('td', { class: p.active ? 'ok' : 'bad' }, p.active ? 'Available' : 'Off'),
    h('td', {}, owner ? h('div', { class: 'row' },
      h('button', { class: 'btn', onclick: () => planDialog(p) }, 'Edit'),
      h('button', { class: p.active ? 'btn d' : 'btn', onclick: async () => {
        try { await api(`/plans/${p.id}`, 'PUT', { name: p.name, kind: p.kind, minutes: p.minutes, priceMinor: p.priceMinor, ratePerHourMinor: p.ratePerHourMinor, minMinutes: p.minMinutes, freeMinutes: p.freeMinutes, graceMinutes: p.graceMinutes, active: !p.active, sortOrder: p.sortOrder }); await loadPlans(); }
        catch (e) { toast(e.message, true); }
      } }, p.active ? 'Turn off' : 'Turn on')) : null)));
  return h('div', { class: 'content' },
    h('div', { class: 'row', style: 'margin-bottom:16px;justify-content:space-between' },
      h('div', { class: 'muted', style: 'max-width:560px' }, 'Plans are your price list. Staff pick one when starting a session or adding time, or use Custom for anything else. Nothing is fixed in the program.'),
      owner ? h('button', { class: 'btn p', onclick: () => planDialog(null) }, 'New plan') : null),
    h('table', {}, h('thead', {}, h('tr', {}, ['Name', 'Type', 'Time / rate', 'Price', 'Free', 'Grace', 'Status', ''].map(x => h('th', {}, x)))), h('tbody', {}, rows)));
}

// ---- staff ------------------------------------------------------------------
async function loadStaff() { try { S.staff = await api('/staff'); render(); } catch (e) { toast(e.message, true); } }

function staffView() {
  const owner = S.role === 'owner';
  const own = id => id === S.uid;
  const rows = S.staff.map(u => h('tr', {},
    h('td', {}, u.displayName), h('td', { class: 'm' }, u.username), h('td', {}, u.role),
    h('td', { class: u.hasPin ? 'ok' : 'warn' }, u.hasPin ? 'Set' : 'Not set'), h('td', { class: u.active ? 'ok' : 'bad' }, u.active ? 'Active' : 'Disabled'),
    h('td', {}, h('div', { class: 'row' },
      h('button', { class: 'btn', onclick: () => secretDialog(`PIN · ${u.displayName}`, `Used on a PC's lock screen for maintenance. Digits only, at least ${S.settings.pin_min_length ?? 6}, no patterns like 123456.`, 'New PIN', true,
        async v => { await api(`/staff/${u.id}/pin`, 'PUT', { pin: v }); toast('PIN saved'); await loadStaff(); }) }, 'Set PIN'),
      h('button', { class: 'btn', onclick: () => secretDialog(`Password · ${u.displayName}`, 'At least 10 characters. The person is signed out everywhere.', 'New password', false,
        async v => { await api(`/staff/${u.id}/password`, 'PUT', { password: v }); toast('Password changed'); if (own(u.id)) signOut(); else await loadStaff(); }) }, 'Password'),
      owner && !own(u.id) ? h('button', { class: u.active ? 'btn d' : 'btn', onclick: async () => { try { await api(`/staff/${u.id}/active`, 'PUT', { active: !u.active }); await loadStaff(); } catch (e) { toast(e.message, true); } } }, u.active ? 'Disable' : 'Enable') : null))));
  const f = { user: h('input', { type: 'text', autocomplete: 'off' }), name: h('input', { type: 'text' }), role: h('select', {}, h('option', { value: 'staff' }, 'Staff'), h('option', { value: 'owner' }, 'Owner')),
    pw: h('input', { type: 'password', autocomplete: 'new-password' }), pin: h('input', { type: 'password', inputmode: 'numeric', maxlength: '12', autocomplete: 'off' }) };
  const add = owner ? h('div', { class: 'box', style: 'margin-top:20px' }, h('h2', {}, 'Add staff'), h('div', { class: 'muted' }, 'Each person gets their own sign-in, so the audit log shows who did what. Maintenance mode uses username + PIN.'),
    h('label', { class: 'f' }, 'Username (lowercase)', f.user), h('label', { class: 'f' }, 'Display name', f.name), h('label', { class: 'f' }, 'Role', f.role),
    h('label', { class: 'f' }, 'Password (10+ characters)', f.pw), h('label', { class: 'f' }, 'Maintenance PIN (optional)', f.pin),
    h('div', { style: 'margin-top:18px' }, h('button', { class: 'btn p', onclick: async () => {
      try {
        await api('/staff', 'POST', { username: f.user.value, displayName: f.name.value, role: f.role.value, password: f.pw.value, pin: f.pin.value || null });
        toast('Staff added'); await loadStaff();
      } catch (e) { toast(e.message, true); }
    } }, 'Add'))) : null;
  return h('div', { class: 'content' }, h('table', {}, h('thead', {}, h('tr', {}, ['Name', 'Username', 'Role', 'PIN', 'Status', ''].map(x => h('th', {}, x)))), h('tbody', {}, rows)), add);
}

// ---- shell ------------------------------------------------------------------
function loginView() {
  const u = h('input', { type: 'text', autocomplete: 'username', value: 'owner' }), p = h('input', { type: 'password', autocomplete: 'current-password' });
  const go = async () => {
    try {
      const r = await api('/auth/login', 'POST', { username: u.value, password: p.value });
      S.token = r.token; S.role = r.role; S.name = r.displayName; S.uid = r.id;
      sessionStorage.setItem('gt', S.token); sessionStorage.setItem('gr', S.role); sessionStorage.setItem('gn', S.name); sessionStorage.setItem('gi', S.uid);
      boot();
    } catch (e) { toast(e.message, true); }
  };
  p.addEventListener('keydown', e => { if (e.key === 'Enter') go(); });
  return h('div', { class: 'login' }, h('div', { class: 'brand', style: 'padding:0 0 18px' }, 'Gropik ', h('span', {}, 'CaféOS')),
    h('label', { class: 'f', style: 'margin-top:0' }, 'Username', u), h('label', { class: 'f' }, 'Password', p),
    h('div', { style: 'margin-top:18px' }, h('button', { class: 'btn p', onclick: go }, 'Sign in')));
}

function signOut() {
  if (S.token) fetch('/api/auth/logout', { method: 'POST', headers: { Authorization: 'Bearer ' + S.token } }).catch(() => {});   // end the session on the server too
  S.token = ''; sessionStorage.clear(); render();
}

const TITLES = { pcs: 'PCs', plans: 'Plans', reports: 'Reports', audit: 'Audit log', staff: 'Staff', settings: 'Settings' };
const canSee = k => k !== 'reports' || S.role === 'owner' || S.settings.staff_view_reports === 1;
function render() {
  const app = document.getElementById('app');
  if (!S.token) { app.replaceChildren(loginView()); return; }
  const nav = Object.entries(TITLES).filter(([k]) => canSee(k)).map(([k, l]) => h('a', { class: 'nav' + (S.view === k ? ' on' : ''), href: '#' + k }, l));
  const body = S.view === 'reports' ? reportsView() : S.view === 'plans' ? plansView() : S.view === 'audit' ? auditView() : S.view === 'staff' ? staffView() : S.view === 'settings' ? settingsView() : pcsView();
  const theme = document.documentElement.dataset.theme === 'light';
  app.replaceChildren(h('div', { class: 'shell' },
    h('nav', { class: 'side' }, h('div', { class: 'brand' }, 'Gropik ', h('span', {}, 'CaféOS')), nav, h('div', { class: 'who' }, `${S.name} (${S.role})`)),
    h('div', { class: 'main' },
      h('header', { class: 'top' }, h('h1', {}, TITLES[S.view]),
        h('div', { class: 'row' },
          S.view === 'pcs' ? [h('button', { class: 'btn', onclick: () => bulk('lock', 'Lock all') }, 'Lock all'), h('button', { class: 'btn', onclick: () => bulk('unlock', 'Unlock all') }, 'Unlock all')] : null,
          h('button', { class: 'btn g', onclick: () => { document.documentElement.dataset.theme = theme ? 'dark' : 'light'; localStorage.setItem('gtheme', theme ? 'dark' : 'light'); render(); } }, theme ? 'Dark' : 'Light'),
          h('button', { class: 'btn g', onclick: signOut }, 'Sign out'),
          h('span', { class: 'clock', id: 'clock' }, new Date().toLocaleTimeString([], { hour12: false })))),
      body)));
  paintDetails();
}

async function refresh_() {
  if (!S.token) return;
  try {
    const pcs = await api('/pcs');
    // Re-render only when something other than a ticking timer changed, so clicks are never lost mid-render.
    const sig = x => JSON.stringify(x.map(p => [p.id, p.name, p.online, p.session && [p.session.phase, p.session.mode, p.session.activeEndsAt, p.session.graceEndsAt], p.maintenance && p.maintenance.endsAt]));
    const changed = sig(pcs) !== sig(S.pcs);
    S.pcs = pcs; S.fetchedAt = Date.now();
    for (const p of pcs) if (p.live) { const hh = S.hist[p.id] ??= { cpu: [], ram: [] }; hh.cpu.push(p.live.cpu); hh.ram.push(p.live.ram); if (hh.cpu.length > 60) { hh.cpu.shift(); hh.ram.shift(); } }
    if (S.sel && !S.pcs.some(p => p.id === S.sel)) S.sel = null;
    if (S.view === 'pcs' && (changed || !document.querySelector('.shell')) && !document.querySelector('.overlay, .rv')) render();
    if (S.view === 'pcs' && S.sel) loadInfo(S.sel);
  }
  catch (e) { if (S.token) console.warn(e.message); }
}

function route() { const v = location.hash.slice(1); S.view = TITLES[v] && canSee(v) ? v : 'pcs'; if (S.token) { if (S.view === 'reports') loadReport(); if (S.view === 'plans') loadPlans(); if (S.view === 'audit') loadAudit(); if (S.view === 'staff') { loadStaff(); loadSettings().catch(() => {}); } if (S.view === 'settings') loadSettings().catch(e => toast(e.message, true)); render(); } }
function boot() { route(); refresh_(); loadSettings().catch(() => {}); loadPlans(); }

document.documentElement.dataset.theme = localStorage.getItem('gtheme') || 'dark';
window.addEventListener('hashchange', route);
setInterval(refresh_, 2000);
setInterval(() => {
  document.querySelectorAll('[data-live]').forEach(el => { const p = S.pcs.find(x => x.id === +el.dataset.live); const t = p ? liveText(p) : ''; if (el.textContent !== t) el.textContent = t; });
  const c = document.getElementById('clock'); if (c) c.textContent = new Date().toLocaleTimeString([], { hour12: false });
  document.querySelectorAll('[data-pc]').forEach(el => {
    const p = S.pcs.find(x => x.id === +el.dataset.pc);
    if (p && (p.session || p.maintenance)) { const t = timerText(p); if (el.textContent !== t) el.textContent = t; }
  });
}, 1000);
render(); if (S.token) boot();
