// Staff self-service portal (/portal).
// Kept as its own file (not inline) because the Content-Security-Policy blocks inline scripts.
const ICONS = {
  phone: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7"><rect x="6" y="2" width="12" height="20" rx="2.5"/><line x1="10" y1="18" x2="14" y2="18"/></svg>',
  ring:  '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7"><path d="M18 8a6 6 0 0 0-12 0c0 7-3 9-3 9h18s-3-2-3-9"/><path d="M13.7 21a2 2 0 0 1-3.4 0"/></svg>',
  pin:   '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7"><path d="M12 21s-7-6-7-11a7 7 0 0 1 14 0c0 5-7 11-7 11z"/><circle cx="12" cy="10" r="2.5"/></svg>',
  lock:  '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7"><rect x="5" y="11" width="14" height="10" rx="2"/><path d="M8 11V7a4 4 0 0 1 8 0v4"/></svg>',
  lost:  '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7"><path d="M10.3 3.3 1.8 18a2 2 0 0 0 1.7 3h17a2 2 0 0 0 1.7-3L13.7 3.3a2 2 0 0 0-3.4 0z"/><line x1="12" y1="9" x2="12" y2="13"/><line x1="12" y1="17" x2="12.01" y2="17"/></svg>'
};
const ACTIONS = {
  RING:        { icon: 'ring', title: 'Play a sound',      desc: 'Ring at full volume, even if silent.' },
  LOCATE:      { icon: 'pin',  title: 'Locate on a map',   desc: 'Ask the device for its current location.' },
  LOCK:        { icon: 'lock', title: 'Lock the device',   desc: 'Lock the screen right away.' },
  LOST_MODE_ON:{ icon: 'lost', title: 'Mark as lost',      desc: 'Lock it and show a return message.' }
};
const esc = s => (s ?? '').replace(/[&<>"']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
const $ = s => document.querySelector(s);
const view = $('#view');
let BRAND = {}, CODE = '';

async function boot() {
  try { BRAND = await (await fetch('/api/branding')).json(); } catch { BRAND = {}; }
  const name = (BRAND.name && BRAND.name.trim()) || BRAND.organizationName || 'Device portal';
  if (BRAND.accent && /^#[0-9a-fA-F]{6}$/.test(BRAND.accent)) {
    document.documentElement.style.setProperty('--accent', BRAND.accent);
    document.documentElement.style.setProperty('--accent-soft', BRAND.accent + '1f');
  }
  const mark = BRAND.hasLogo
    ? `<img src="/brand/logo?v=${encodeURIComponent(BRAND.logoVersion||'')}" alt=""><span>${esc(name)}</span>`
    : `<span class="portal-logo-tile">${ICONS.phone}</span><span>${esc(name)}</span>`;
  $('#mark').innerHTML = mark;
  renderLookup();
}

function renderLookup(error) {
  view.innerHTML = `
    <div class="card">
      <h2>Find my device</h2>
      <p class="hint">Enter the access code you were given to locate your device and keep it safe.</p>
      <label class="fld" for="code">Access code</label>
      <input id="code" type="text" maxlength="8" autocomplete="one-time-code" placeholder="XXXXXXXX" value="${esc(CODE)}">
      <div style="height:14px"></div>
      <button class="btn" id="go">Continue</button>
      ${error ? `<div class="err">${esc(error)}</div>` : ''}
    </div>`;
  const input = $('#code'), go = $('#go');
  input.focus();
  input.addEventListener('input', () => CODE = input.value.trim().toUpperCase());
  input.addEventListener('keydown', e => { if (e.key === 'Enter') lookup(); });
  go.addEventListener('click', lookup);
}

async function lookup() {
  CODE = ($('#code')?.value || CODE).trim().toUpperCase();
  if (CODE.length < 6) return renderLookup('Please enter the full access code.');
  const go = $('#go'); if (go) { go.disabled = true; go.innerHTML = '<span class="spin"></span>'; }
  try {
    const r = await fetch('/api/portal/device', { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ code: CODE }) });
    const d = await r.json();
    if (!r.ok) return renderLookup(d.error || 'That code did not work.');
    renderDevice(d);
  } catch { renderLookup('Something went wrong. Please try again.'); }
}

function fmtAgo(iso) {
  if (!iso) return 'never';
  const s = Math.max(0, (Date.now() - new Date(iso).getTime()) / 1000);
  if (s < 60) return 'just now';
  if (s < 3600) return Math.floor(s/60) + ' min ago';
  if (s < 86400) return Math.floor(s/3600) + ' h ago';
  return Math.floor(s/86400) + ' d ago';
}

function renderDevice(d, flash) {
  const status = d.lostMode ? `<span class="pill lost">${ICONS.lost} Lost mode</span>`
    : d.online ? `<span class="pill on">● Online</span>` : `<span class="pill off">○ Offline</span>`;
  const acts = (d.actions || []).map(t => {
    const a = ACTIONS[t]; if (!a) return '';
    return `<button class="act" data-act="${t}"><span class="ai">${ICONS[a.icon]}</span>
      <span><span class="at">${esc(a.title)}</span><br><span class="ad">${esc(a.desc)}</span></span></button>`;
  }).join('');
  view.innerHTML = `
    <div class="card">
      <div class="dev-top">
        <span class="dev-ico">${ICONS.phone}</span>
        <div><div class="dev-name">${esc(d.name || 'Your device')}</div>
          <div class="dev-model">${esc(d.model || '')}</div></div>
        <div style="margin-left:auto">${status}</div>
      </div>
      <div class="facts">
        <div class="fact"><div class="k">Battery</div><div class="v">${d.batteryLevel != null ? d.batteryLevel + '%' : '—'}</div></div>
        <div class="fact"><div class="k">Last seen</div><div class="v">${esc(fmtAgo(d.lastSeenAt))}</div></div>
      </div>
      ${flash ? `<div class="ok">${esc(flash)}</div>` : ''}
      ${d.active ? `<h3 style="margin-top:4px">What would you like to do?</h3><div class="actions">${acts}</div>`
                 : `<div class="err">This device is no longer managed, so remote actions are unavailable.</div>`}
      <button class="btn ghost back" id="back">Use a different code</button>
    </div>`;
  view.querySelectorAll('.act').forEach(b => b.addEventListener('click', () => doAction(b.dataset.act, b)));
  $('#back').addEventListener('click', () => { CODE = ''; renderLookup(); });
}

async function doAction(type, btn) {
  if (type === 'LOST_MODE_ON' && !confirm('Mark this device as lost? It will lock and show a return message.')) return;
  view.querySelectorAll('.act').forEach(b => b.disabled = true);
  const label = btn.querySelector('.at').textContent;
  try {
    const r = await fetch('/api/portal/action', { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ code: CODE, type }) });
    const res = await r.json();
    if (!r.ok) { view.querySelectorAll('.act').forEach(b => b.disabled = false); return fail(res.error || 'That did not work.'); }
    // refresh the status card with a success note
    const dr = await fetch('/api/portal/device', { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ code: CODE }) });
    const d = await dr.json();
    if (dr.ok) renderDevice(d, `“${label}” sent. It runs the next time the device checks in.`);
  } catch { view.querySelectorAll('.act').forEach(b => b.disabled = false); fail('Something went wrong. Please try again.'); }
}

function fail(msg) {
  const old = view.querySelector('.err'); if (old) old.remove();
  const el = document.createElement('div'); el.className = 'err'; el.textContent = msg;
  view.querySelector('.card').appendChild(el);
}

boot();
