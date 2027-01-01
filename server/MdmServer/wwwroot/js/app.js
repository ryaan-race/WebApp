/* MDM admin console: a dependency-free single-page app served by MdmServer. */
'use strict';

// ---------- helpers ----------
const $ = (sel, root = document) => root.querySelector(sel);
const $$ = (sel, root = document) => [...root.querySelectorAll(sel)];
const esc = v => String(v ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const state = { me: null, org: '', refreshTimer: null, brand: {} };

// Custom branding: accent colour, console name and logo. Fetched once (public endpoint).
async function loadBranding() {
  try { state.brand = await api('/api/branding') || {}; } catch { state.brand = {}; }
  applyBranding();
}
function applyBranding() {
  const a = state.brand.accent;
  const root = document.documentElement;
  if (a && /^#[0-9a-f]{6}$/i.test(a)) { root.style.setProperty('--accent', a); root.style.setProperty('--accent-soft', a + '1f'); }
  else { root.style.removeProperty('--accent'); root.style.removeProperty('--accent-soft'); }
}
const brandName = () => state.brand.name || 'Prime Shield';
const brandMark = cls => state.brand.hasLogo
  ? `<img class="brand-img ${cls || ''}" src="/brand/logo?v=${encodeURIComponent(state.brand.logoVersion || '')}" alt="">`
  : `<div class="brand-mark ${cls || ''}">${ICONS.policies.replace('stroke="currentColor"', 'stroke="#fff"')}</div>`;

// Thin top progress bar shown while any request is in flight.
let _netInflight = 0, _netTimer = null;
function netBar(on) {
  let el = document.getElementById('netbar');
  if (!el) { el = document.createElement('div'); el.id = 'netbar'; document.body.appendChild(el); }
  if (on) {
    _netInflight++;
    el.classList.add('on');
  } else {
    _netInflight = Math.max(0, _netInflight - 1);
    if (_netInflight === 0) {
      el.classList.add('done');
      clearTimeout(_netTimer);
      _netTimer = setTimeout(() => el.classList.remove('on', 'done'), 280);
    }
  }
}
async function api(path, opts = {}) {
  const init = { method: opts.method || 'GET', headers: {}, credentials: 'same-origin' };
  if (opts.body instanceof FormData) init.body = opts.body;
  else if (opts.body !== undefined) { init.body = JSON.stringify(opts.body); init.headers['Content-Type'] = 'application/json'; }
  netBar(true);
  let res;
  try { res = await fetch(path, init); }
  catch { throw new Error('No connection to the server. Check your internet and try again.'); }
  finally { netBar(false); }
  if (res.status === 401 && !path.startsWith('/api/auth/')) { state.me = null; renderLogin(); throw new Error('Signed out'); }
  const type = res.headers.get('content-type') || '';
  const data = type.includes('json') ? await res.json() : await res.text();
  if (!res.ok) throw new Error((data && data.error) || (res.status === 403 ? 'You do not have permission to do that.' : res.status >= 500 ? `The server had a problem (${res.status}). Please try again.` : res.status === 404 ? 'This item was not found. It may have been deleted.' : `Request failed (${res.status})`));
  return data;
}

function toast(msg, bad = false) {
  const t = document.createElement('div');
  t.className = 'toast' + (bad ? ' bad' : '');
  t.textContent = msg;
  $('#toasts').appendChild(t);
  setTimeout(() => t.remove(), 4000);
}
const fail = e => { if (e.message !== 'Signed out') toast(e.message, true); };
// Skeleton table rows shown while a list loads.
const skelRows = (cols, n = 5) => Array.from({ length: n }, () =>
  `<tr class="skel-row">${Array.from({ length: cols }, (_, i) =>
    `<td><div class="skel skel-line" style="width:${i === 0 ? 70 : 40 + (i * 7) % 45}%"></div></td>`).join('')}</tr>`).join('');

function ago(iso) {
  if (!iso) return 'Never';
  const s = Math.round((Date.now() - new Date(iso).getTime()) / 1000);
  if (s < 60) return 'Just now';
  if (s < 3600) return `${Math.floor(s / 60)} min ago`;
  if (s < 86400) return `${Math.floor(s / 3600)} h ago`;
  return `${Math.floor(s / 86400)} d ago`;
}
const dt = iso => iso ? new Date(iso).toLocaleString() : '—';
const dtDate = iso => iso ? new Date(iso).toLocaleDateString(undefined, { year: 'numeric', month: 'short', day: 'numeric' }) : '—';
const minToHHMM = m => `${String(Math.floor((m || 0) / 60)).padStart(2, '0')}:${String((m || 0) % 60).padStart(2, '0')}`;
const hhmmToMin = v => { const [h, mi] = (v || '0:0').split(':').map(Number); return (h || 0) * 60 + (mi || 0); };
const isoDate = iso => iso ? new Date(iso).toISOString().slice(0, 10) : '';
/** Green/amber/expired badge for a warranty end date. */
function warrantyBadge(iso) {
  const days = Math.round((new Date(iso).getTime() - Date.now()) / 864e5);
  if (days < 0) return '<span class="badge bad">Expired</span>';
  const months = Math.round(days / 30);
  return `<span class="badge ${days < 45 ? 'warn' : 'ok'}">${months >= 1 ? `${months} month${months === 1 ? '' : 's'} left` : `${days} days left`}</span>`;
}
function dur(sec) {
  sec = Math.round(sec || 0);
  if (sec < 60) return `${sec}s`;
  const h = Math.floor(sec / 3600), m = Math.round((sec % 3600) / 60);
  if (h > 0) return m > 0 ? `${h}h ${m}m` : `${h}h`;
  return `${m}m`;
}
function bytes(n) {
  if (n == null) return '—';
  const u = ['B', 'KB', 'MB', 'GB', 'TB']; let i = 0;
  while (n >= 1024 && i < u.length - 1) { n /= 1024; i++; }
  return `${n.toFixed(i > 1 ? 1 : 0)} ${u[i]}`;
}
const isAdmin = () => state.me && state.me.role === 'Admin';
const adminOnly = html => isAdmin() ? html : '';
/** What the signed-in user may do. The server checks every request too; this only decides what to show. */
const can = p => isAdmin() || !!(state.perms && state.perms.has(p));
const allow = (p, html) => can(p) ? html : '';
const allowAny = (ps, html) => ps.some(can) ? html : '';
const bulkOnly = html => allowAny(['broadcast.send', 'policies.assign'], html);
// Mirrors Permissions.ForCommand on the server.
const COMMAND_PERM = { SYNC: 'cmd.basic', LOCK: 'cmd.basic', RING: 'cmd.basic', MESSAGE: 'cmd.basic', LOCATE: 'cmd.locate', RESET_PASSWORD: 'cmd.passcode', REBOOT: 'cmd.reboot',
  LOST_MODE_ON: 'cmd.lost', LOST_MODE_OFF: 'cmd.lost', REMOTE_VIEW_ON: 'cmd.screen', REMOTE_VIEW_OFF: 'cmd.screen', INSTALL_APP: 'cmd.apps', UNINSTALL_APP: 'cmd.apps', HIDE_APP: 'cmd.apps',
  UNHIDE_APP: 'cmd.apps', CLEAR_APP_DATA: 'cmd.apps', PUSH_FILE: 'cmd.apps', KIOSK_ON: 'cmd.kiosk', KIOSK_OFF: 'cmd.kiosk', WIPE: 'cmd.wipe', RETIRE: 'cmd.wipe' };
const maySend = type => can(COMMAND_PERM[type]);
const SENDABLE = Object.keys(COMMAND_PERM);
const deviceTabOpen = k => ({ overview: true, timeline: true, commands: true, apps: can('activity.view'), usage: can('activity.view'), data: can('activity.view'), history: can('activity.view'), location: can('location.view'), screen: can('cmd.screen') })[k];

function onlineBadge(d) {
  if (d.status && d.status !== 'Active') return `<span class="badge">${esc(d.status)}</span>`;
  return d.online ? '<span class="badge ok"><i class="dot"></i>Online</span>' : '<span class="badge"><i class="dot"></i>Offline</span>';
}
const riskBadges = d => `${d.lostMode ? '<span class="badge bad">Lost mode</span>' : ''} ${d.isRooted ? '<span class="badge bad">Rooted</span>' : ''} ${d.simChanged ? '<span class="badge warn">SIM changed</span>' : ''}`;
const tagChips = tags => { const t = (tags || '').split(',').map(x => x.trim()).filter(Boolean); return t.length ? `<div class="tag-chips">${t.map(x => `<span class="tag-chip">${esc(x)}</span>`).join('')}</div>` : ''; };
const complianceBadge = d => d.compliant ? '<span class="badge ok">Compliant</span>' : '<span class="badge warn">Not compliant</span>';
function battery(d) {
  if (d.batteryLevel == null) return '—';
  const cls = d.batteryLevel < 15 ? 'bad' : d.batteryLevel < 30 ? 'warn' : '';
  return `<span class="meter ${cls}"><i style="width:${d.batteryLevel}%"></i></span> ${d.batteryLevel}%${d.charging ? ' ⚡' : ''}`;
}
const BATTERY_HEALTH = { GOOD: ['Good', 'ok'], OVERHEAT: ['Overheating', 'bad'], DEAD: ['Dead', 'bad'], OVER_VOLTAGE: ['Over-voltage', 'bad'], COLD: ['Cold', 'warn'], FAILURE: ['Failure', 'bad'] };
function batteryHealthBadge(d) {
  const parts = [];
  const h = BATTERY_HEALTH[d.batteryHealth];
  if (h) parts.push(`<span class="badge ${h[1]}">${h[0]}</span>`);
  if (d.batteryTemperatureC != null) parts.push(`${d.batteryTemperatureC.toFixed(1)}°C`);
  return parts.length ? ' · ' + parts.join(' · ') : '';
}
async function loadBatteryTrend(d) {
  const el = $('#battery-trend');
  if (!el) return;
  let samples;
  try { samples = await api(`/api/devices/${d.id}/battery?hours=48`); } catch { return; }
  if (!$('#battery-trend')) return;
  if (!samples.length) {
    el.innerHTML = `<h2>Battery health</h2><p class="muted">No battery history yet. Trends appear after a few check-ins.</p>`;
    return;
  }
  // Simple SVG line chart of charge level over the last 48h, with charging spans highlighted.
  const W = 600, H = 120, pad = 6;
  const t0 = new Date(samples[0].at).getTime(), t1 = new Date(samples[samples.length - 1].at).getTime();
  const span = Math.max(1, t1 - t0);
  const x = s => pad + (new Date(s.at).getTime() - t0) / span * (W - 2 * pad);
  const y = lvl => H - pad - (lvl || 0) / 100 * (H - 2 * pad);
  const pts = samples.map(s => `${x(s).toFixed(1)},${y(s.level).toFixed(1)}`).join(' ');
  const area = `${pad},${H - pad} ${pts} ${(W - pad)},${H - pad}`;
  const charging = samples.filter(s => s.charging).map(s => `<circle cx="${x(s).toFixed(1)}" cy="${y(s.level).toFixed(1)}" r="2.4" fill="#12805c"/>`).join('');
  const temps = samples.map(s => s.temperatureC).filter(t => t != null);
  const tempNote = temps.length ? ` · temp ${Math.min(...temps).toFixed(0)}–${Math.max(...temps).toFixed(0)}°C` : '';
  el.innerHTML = `<h2>Battery health</h2>
    <svg viewBox="0 0 ${W} ${H}" class="spark" preserveAspectRatio="none" role="img" aria-label="Battery charge over 48 hours">
      <polyline points="${area}" fill="rgba(37,99,235,.10)" stroke="none"/>
      <polyline points="${pts}" fill="none" stroke="#2563eb" stroke-width="2" stroke-linejoin="round"/>
      ${charging}
    </svg>
    <p class="muted">Charge level, last 48h · ${samples.length} readings${tempNote}. Green dots = charging.${d.batteryVoltageMv ? ` · ${(d.batteryVoltageMv / 1000).toFixed(2)} V` : ''}</p>`;
}
function storage(d) {
  if (!d.storageTotal) return '—';
  const used = d.storageTotal - d.storageFree, pct = Math.round(used * 100 / d.storageTotal);
  return `<span class="meter ${pct > 90 ? 'bad' : pct > 80 ? 'warn' : ''}"><i style="width:${pct}%"></i></span> ${bytes(d.storageFree)} free`;
}

// ---------- modal ----------
function modal({ title, body, actions = [], wide = false, onOpen }) {
  return new Promise(resolve => {
    const root = $('#modal-root');
    root.innerHTML = `<div class="backdrop"><div class="modal ${wide ? 'wide' : ''}" role="dialog" aria-modal="true">
      <header>${esc(title)}</header><div class="body">${body}</div>
      <footer>${actions.map((a, i) => `<button data-i="${i}" class="${a.cls || ''}">${esc(a.label)}</button>`).join('')}</footer></div></div>`;
    const onKey = e => { if (e.key === 'Escape') close(null); };
    const close = v => { document.removeEventListener('keydown', onKey); root.innerHTML = ''; resolve(v); };
    document.addEventListener('keydown', onKey);
    $('.backdrop', root).addEventListener('mousedown', e => { if (e.target.classList.contains('backdrop')) close(null); });
    $$('footer button', root).forEach(b => b.addEventListener('click', async () => {
      const a = actions[+b.dataset.i];
      if (!a.handler) return close(a.value ?? null);
      b.disabled = true;
      try { const v = await a.handler($('.modal', root)); if (v !== false) close(v ?? true); }
      catch (e) { fail(e); }
      finally { b.disabled = false; }
    }));
    onOpen && onOpen($('.modal', root));
    const first = $('.modal input, .modal select, .modal textarea', root); first && first.focus();
  });
}
const confirmDialog = (title, text, label = 'Confirm', danger = false) =>
  modal({ title, body: `<p>${text}</p>`, actions: [{ label: 'Cancel' }, { label, cls: danger ? 'danger solid' : 'primary', value: true }] });

// ---------- icons ----------
const icon = p => `<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">${p}</svg>`;
const ICONS = {
  overview: icon('<rect x="3" y="3" width="7" height="9" rx="1.5"/><rect x="14" y="3" width="7" height="5" rx="1.5"/><rect x="14" y="12" width="7" height="9" rx="1.5"/><rect x="3" y="16" width="7" height="5" rx="1.5"/>'),
  devices: icon('<rect x="6" y="2" width="12" height="20" rx="2.5"/><path d="M11 18h2"/>'),
  policies: icon('<path d="M12 3l8 3v6c0 4.5-3.4 8.3-8 9-4.6-.7-8-4.5-8-9V6z"/><path d="M9 12l2 2 4-4"/>'),
  apps: icon('<rect x="3" y="3" width="7" height="7" rx="1.5"/><rect x="14" y="3" width="7" height="7" rx="1.5"/><rect x="3" y="14" width="7" height="7" rx="1.5"/><path d="M17.5 14v7M14 17.5h7"/>'),
  enroll: icon('<rect x="3" y="3" width="7" height="7"/><rect x="14" y="3" width="7" height="7"/><rect x="3" y="14" width="7" height="7"/><path d="M14 14h3v3h-3zM20 14v.01M14 20h.01M17 20h4v-3"/>'),
  audit: icon('<path d="M8 6h13M8 12h13M8 18h13M3 6h.01M3 12h.01M3 18h.01"/>'),
  compliance: icon('<path d="M9 11l3 3L22 4"/><path d="M21 12v7a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h11"/>'),
  alerts: icon('<path d="M18 8A6 6 0 0 0 6 8c0 7-3 9-3 9h18s-3-2-3-9"/><path d="M13.7 21a2 2 0 0 1-3.4 0"/>'),
  settings: icon('<circle cx="12" cy="12" r="3"/><path d="M19.4 15a1.7 1.7 0 0 0 .3 1.8l.1.1a2 2 0 1 1-2.8 2.8l-.1-.1a1.7 1.7 0 0 0-1.8-.3 1.7 1.7 0 0 0-1 1.5V21a2 2 0 1 1-4 0v-.1a1.7 1.7 0 0 0-1.1-1.5 1.7 1.7 0 0 0-1.8.3l-.1.1a2 2 0 1 1-2.8-2.8l.1-.1a1.7 1.7 0 0 0 .3-1.8 1.7 1.7 0 0 0-1.5-1H3a2 2 0 1 1 0-4h.1a1.7 1.7 0 0 0 1.5-1.1 1.7 1.7 0 0 0-.3-1.8l-.1-.1a2 2 0 1 1 2.8-2.8l.1.1a1.7 1.7 0 0 0 1.8.3H9a1.7 1.7 0 0 0 1-1.5V3a2 2 0 1 1 4 0v.1a1.7 1.7 0 0 0 1 1.5 1.7 1.7 0 0 0 1.8-.3l.1-.1a2 2 0 1 1 2.8 2.8l-.1.1a1.7 1.7 0 0 0-.3 1.8V9a1.7 1.7 0 0 0 1.5 1H21a2 2 0 1 1 0 4h-.1a1.7 1.7 0 0 0-1.5 1z"/>'),
  menu: icon('<path d="M3 6h18M3 12h18M3 18h18"/>'),
  back: icon('<path d="m15 18-6-6 6-6"/>'),
  close: icon('<path d="M18 6L6 18M6 6l12 12"/>'),
  geofence: icon('<path d="M12 21s-6-5.3-6-10a6 6 0 1 1 12 0c0 4.7-6 10-6 10z"/><circle cx="12" cy="11" r="2.2"/>'),
  groups: icon('<path d="M12 2l9 5-9 5-9-5 9-5z"/><path d="M3 12l9 5 9-5"/><path d="M3 17l9 5 9-5"/>'),
  backup: icon('<ellipse cx="12" cy="5" rx="8" ry="3"/><path d="M4 5v6c0 1.7 3.6 3 8 3s8-1.3 8-3V5"/><path d="M4 11v6c0 1.7 3.6 3 8 3 1.2 0 2.3-.1 3.3-.3"/><path d="M18 14v6M15 17h6"/>'),
  broadcast: icon('<circle cx="12" cy="12" r="2"/><path d="M16.2 7.8a6 6 0 0 1 0 8.4M7.8 16.2a6 6 0 0 1 0-8.4M19 5a10 10 0 0 1 0 14M5 19A10 10 0 0 1 5 5"/>'),
  schedule: icon('<circle cx="12" cy="12" r="9"/><path d="M12 7v5l3.5 2"/>'),
  report: icon('<path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"/><path d="M14 2v6h6"/><path d="M8 13h8M8 17h5"/>'),
  logout: icon('<path d="M9 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h4"/><path d="M16 17l5-5-5-5"/><path d="M21 12H9"/>'),
  collapse: icon('<path d="M15 6l-6 6 6 6"/><path d="M20 6l-6 6 6 6"/>'),
  expand: icon('<path d="M9 6l6 6-6 6"/><path d="M4 6l6 6-6 6"/>'),
  sidebar: icon('<rect x="3" y="3" width="18" height="18" rx="2"/><path d="M9 3v18"/>'),
  sun: icon('<circle cx="12" cy="12" r="4"/><path d="M12 2v2M12 20v2M4.9 4.9l1.4 1.4M17.7 17.7l1.4 1.4M2 12h2M20 12h2M4.9 19.1l1.4-1.4M17.7 6.3l1.4-1.4"/>'),
  moon: icon('<path d="M21 12.8A9 9 0 1 1 11.2 3a7 7 0 0 0 9.8 9.8z"/>'),
  map: icon('<path d="M9 3L3 5.5v15L9 18l6 3 6-2.5v-15L15 6 9 3z"/><path d="M9 3v15M15 6v15"/>'),
  content: icon('<path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"/><path d="M14 2v6h6"/><path d="M12 18v-6M9 15h6"/>'),
  demo: icon('<rect x="3" y="4" width="18" height="13" rx="2"/><path d="M10.500 8v5l4-2.500zM8 21h8"/>'),
  support: icon('<circle cx="12" cy="12" r="9"/><path d="M9.3 9.2a2.8 2.8 0 0 1 5.2 1.3c0 1.8-2.7 2.3-2.7 4"/><path d="M12 17h.01"/>'),
  search: icon('<circle cx="11" cy="11" r="7"/><path d="M20 20l-4-4"/>'),
  down: icon('<path d="M6 9l6 6 6-6"/>'),
  right: icon('<path d="M9 6l6 6-6 6"/>'),
  check: icon('<path d="M5 12l5 5L20 7"/>'),
  more: icon('<path d="M5 12h.01M12 12h.01M19 12h.01" stroke-width="3"/>'),
  system: icon('<rect x="3" y="4" width="18" height="12" rx="2"/><path d="M8 20h8M12 16v4"/>'),
  user: icon('<circle cx="12" cy="8" r="4"/><path d="M4 21a8 8 0 0 1 16 0"/>'),
  users: icon('<circle cx="9" cy="8" r="3.5"/><path d="M2.500 20a6.500 6.500 0 0 1 13 0M16 4.800a3.500 3.500 0 0 1 0 6.400M18.500 14.500a6.500 6.500 0 0 1 3 5.500"/>'),
  eye: icon('<path d="M2 12s3.500-7 10-7 10 7 10 7-3.500 7-10 7S2 12 2 12z"/><circle cx="12" cy="12" r="3"/>'),
  eyeoff: icon('<path d="M10.600 5.100A10 10 0 0 1 12 5c6.500 0 10 7 10 7a17 17 0 0 1-3 3.900M6.500 6.600A17 17 0 0 0 2 12s3.500 7 10 7a10 10 0 0 0 5.400-1.600M9.900 9.900a3 3 0 0 0 4.200 4.200M3 3l18 18"/>'),
  lock: icon('<rect x="5" y="11" width="14" height="10" rx="2"/><path d="M8 11V7a4 4 0 0 1 8 0v4"/>'),
  sync: icon('<path d="M20 11a8 8 0 0 0-14.500-4L3 9M4 13a8 8 0 0 0 14.500 4L21 15M3 4v5h5M21 20v-5h-5"/>'),
  message: icon('<path d="M21 15a2 2 0 0 1-2 2H8l-5 4V5a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2z"/>'),
  battery: icon('<rect x="2" y="7" width="17" height="10" rx="2"/><path d="M22 11v2M6 10.500v3"/>'),
  storage: icon('<ellipse cx="12" cy="5" rx="8" ry="3"/><path d="M4 5v14c0 1.700 3.600 3 8 3s8-1.300 8-3V5M4 12c0 1.700 3.600 3 8 3s8-1.300 8-3"/>'),
  root: icon('<path d="M12 3l8 3v6c0 4.500-3.400 8.300-8 9-4.600-.700-8-4.500-8-9V6z"/><path d="M12 8v5M12 16h.01"/>'),
  bolt: icon('<path d="M13 2L4 14h7l-1 8 9-12h-7z"/>'),
  download: icon('<path d="M12 3v12"/><path d="M7 11l5 4 5-4"/><path d="M5 21h14"/>'),
  wifi: icon('<path d="M2 9a15 15 0 0 1 20 0M5.500 12.500a10 10 0 0 1 13 0M9 16a5 5 0 0 1 6 0M12 19.500h.01"/>'),
  key: icon('<circle cx="8" cy="15" r="4"/><path d="M11 12l9-9M17 6l3 3"/>'),
  mail: icon('<rect x="3" y="5" width="18" height="14" rx="2"/><path d="M3 7l9 6 9-6"/>'),
  globe: icon('<circle cx="12" cy="12" r="9"/><path d="M3 12h18M12 3c4 5 4 13 0 18M12 3c-4 5-4 13 0 18"/>'),
  sim: icon('<path d="M7 3h7l4 4v12a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2z"/><rect x="8.500" y="11" width="6" height="6" rx="1"/>'),
  activity: icon('<path d="M3 12h4l3 8 4-16 3 8h4"/>'),
  policydoc: icon('<rect x="8" y="3" width="8" height="4" rx="1"/><path d="M9 5H6a2 2 0 0 0-2 2v12a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V7a2 2 0 0 0-2-2h-3"/><path d="M9 12h6M9 16h4"/>')
};
// Sidebar nav, grouped by section
const NAV_GROUPS = [
  ['Monitor', [['overview', 'Overview'], ['devices', 'Devices'], ['map', 'Fleet map'], ['alerts', 'Alerts'], ['help', 'Help requests'], ['compliance', 'Compliance'], ['geofences', 'Geofences']]],
  ['Manage', [['policies', 'Policies'], ['smart-groups', 'Smart groups'], ['broadcast', 'Broadcast'], ['apps', 'Apps'], ['content', 'Content'], ['contacts', 'Work contacts'], ['app-events', 'App activity'], ['schedules', 'Scheduled tasks'], ['enrollment', 'Enrollment']]],
  ['System', [['reports', 'Reports'], ['audit', 'Audit log'], ['approvals', 'Approvals'], ['dr', 'Disaster recovery'], ['devicepolicy', 'Device-use policy'], ['support', 'Support'], ['access', 'Users and access'], ['demo-access', 'Demo access'], ['settings', 'Settings']]]
];
const navIcon = { overview: 'overview', devices: 'devices', map: 'map', alerts: 'alerts', help: 'support', contacts: 'user', compliance: 'compliance', geofences: 'geofence', policies: 'policies', 'smart-groups': 'groups', broadcast: 'broadcast', apps: 'apps', content: 'content', 'app-events': 'activity', schedules: 'schedule', enrollment: 'enroll', reports: 'report', audit: 'audit', dr: 'backup', settings: 'settings', support: 'support', devicepolicy: 'policydoc', access: 'users', 'demo-access': 'demo', approvals: 'check' };

// ---------- auth screens ----------
async function renderLogin() {
  clearInterval(state.refreshTimer);
  const link = location.hash.startsWith('#/reset') ? new URLSearchParams(location.hash.split('?')[1] || '').get('t') || '' : null;
  if (link !== null) history.replaceState(null, '', '/#/login'); // keep the link out of the browser history
  let needsSetup = false, sso = null, canReset = false;
  await loadBranding();
  try { const st = await api('/api/auth/setup-status'); needsSetup = st.needsSetup; sso = st.ssoEnabled ? st.ssoLabel : null; canReset = st.canReset; } catch { }
  const ssoError = { failed: 'Microsoft sign-in did not complete.', noemail: 'Your Microsoft account has no email address.', disabled: 'This account is turned off. Ask an admin to turn it on.', notallowed: 'Your Microsoft account has no access to this console. Ask an admin to add your email.' }[new URLSearchParams(location.hash.split('?')[1] || '').get('sso')];
  const bname = brandName();
  const phone = state.brand.hasLogo
    ? `<img class="brand-img" src="/brand/logo?v=${encodeURIComponent(state.brand.logoVersion || '')}" alt="">`
    : ICONS.policies;
  const feat = (ic, t, s) => `<div class="auth-feat"><span class="ic"><svg viewBox="0 0 24 24" fill="none" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">${ic}</svg></span><div><b>${t}</b><span>${s}</span></div></div>`;
  $('#app').innerHTML = `<div class="auth">
    <aside class="auth-hero">
      <div class="auth-logo"><span class="mk">${phone}</span> ${esc(bname)}</div>
      <div>
        <h1>${needsSetup ? `Set up your ${esc(bname)}.` : 'Manage every device from one place.'}</h1>
        <p class="lead">${needsSetup ? 'Create the first administrator account to start enrolling and managing your devices.' : "Enroll, secure and support your organization's Android fleet — policies, live location and remote help, all in one console."}</p>
        <div class="auth-feats">
          ${feat('<path d="M12 2l8 3v6c0 5-3.5 8.5-8 10-4.5-1.5-8-5-8-10V5z"/>', 'Security &amp; compliance', 'Enforce passcodes, encryption and rules automatically.')}
          ${feat('<path d="M12 21s-7-5.2-7-11a7 7 0 0114 0c0 5.8-7 11-7 11z"/><circle cx="12" cy="10" r="2.5"/>', 'Live location &amp; geofencing', 'Track devices and get alerts when they leave a zone.')}
          ${feat('<rect x="3" y="4" width="18" height="13" rx="2"/><line x1="8" y1="21" x2="16" y2="21"/>', 'Remote support', "See a device's screen — with the user's consent.")}
        </div>
      </div>
      <div class="foot">Secured with 2-factor authentication</div>
    </aside>
    <section class="auth-side">
      <div class="auth-mhead">
        <div class="auth-logo"><span class="mk">${phone}</span> ${esc(bname)}</div>
        <div class="tag">${needsSetup ? 'First-time setup' : "Your company's phones, safe and in one place"}</div>
      </div>
      <form class="auth-form" id="auth-form">
        <div class="auth-top"><span class="mk">${phone}</span><div><b>${needsSetup ? 'Create admin account' : 'Welcome back'}</b><small>${needsSetup ? 'First-time setup' : 'Sign in to manage devices'}</small></div></div>
        <p class="auth-code-info">Open your authenticator app and type the 6-digit code for <b id="code-user"></b>.</p>
        ${needsSetup ? `<label class="field"><span>Organization name</span><input name="organizationName" required placeholder="Acme Ltd"></label>
        <label class="field"><span>Your name</span><input name="displayName"></label>` : ''}
        <label class="field cred"><span>Username</span><span class="auth-in">${ICONS.user}<input name="username" autocomplete="username" autocapitalize="none" autocorrect="off" spellcheck="false" enterkeyhint="next" required></span></label>
        <label class="field cred"><span>Password</span><span class="auth-in">${ICONS.lock}<input name="password" type="password" enterkeyhint="go" autocomplete="${needsSetup ? 'new-password' : 'current-password'}" required ${needsSetup ? 'minlength="10"' : ''}><button type="button" class="auth-eye" aria-label="Show password" aria-pressed="false">${ICONS.eye}</button></span>
          ${needsSetup ? '<small>At least 10 characters.</small>' : ''}</label>
        <label class="field" id="code-field" hidden><span>Authenticator code</span><input name="code" inputmode="numeric" autocomplete="one-time-code" maxlength="8" enterkeyhint="go" placeholder="000000"></label>
        ${needsSetup ? '' : '<label class="auth-remember cred"><input type="checkbox" name="remember" checked> Keep me signed in</label>'}
        <p class="error" id="auth-error" role="alert">${esc(ssoError || '')}</p>
        <button class="primary" id="auth-go" style="width:100%;justify-content:center">${needsSetup ? 'Create account' : 'Sign in'}</button>
        ${needsSetup ? '' : '<button type="button" class="ghost" id="auth-back">Use another account</button>'}
        ${sso && !needsSetup ? `<div class="or cred">or</div><a class="btn sso cred" style="width:100%" href="/api/auth/sso/login"><svg width="16" height="16" viewBox="0 0 23 23"><rect x="1" y="1" width="10" height="10" fill="#f35325"/><rect x="12" y="1" width="10" height="10" fill="#81bc06"/><rect x="1" y="12" width="10" height="10" fill="#05a6f0"/><rect x="12" y="12" width="10" height="10" fill="#ffba08"/></svg> ${esc(sso)}</a>` : ''}
        ${needsSetup ? '' : '<div class="auth-secure"><svg viewBox="0 0 24 24"><rect x="4" y="10" width="16" height="11" rx="2"/><path d="M8 10V7a4 4 0 018 0v3"/></svg> Protected by 2-factor authentication</div><p class="auth-help cred">' + (canReset ? '<button type="button" class="ghost" id="auth-forgot">Forgot your password?</button>' : 'Forgot your password? Ask another admin to set a new one.') + '</p>'}
      </form>
    </section>
  </div>`;
  if (link !== null && !needsSetup) return resetStep(link);
  const authForm = $('#auth-form'), goBtn = $('#auth-go'), goText = goBtn.textContent;
  wireEye(authForm);
  if ($('#auth-forgot')) $('#auth-forgot').addEventListener('click', () => forgotStep(authForm.username.value));
  // The code is its own step: the name and password make room for it.
  const codeStep = on => {
    authForm.classList.toggle('code-step', on); $('#code-field').hidden = !on; $('#code-user').textContent = authForm.username.value; $('#auth-error').textContent = '';
    goBtn.textContent = on ? 'Verify code' : goText; authForm.code.value = '';
    if (on) authForm.code.focus(); else { authForm.password.value = ''; authForm.username.focus(); }
  };
  if ($('#auth-back')) $('#auth-back').addEventListener('click', () => codeStep(false));
  authForm.addEventListener('submit', async e => {
    e.preventDefault();
    const form = e.target;
    if (goBtn.disabled) return;
    goBtn.disabled = true; goBtn.classList.add('busy'); $('#auth-error').textContent = '';
    const body = Object.fromEntries(new FormData(form));
    if (!needsSetup) body.remember = form.remember ? form.remember.checked : true;
    try {
      const r = await api(needsSetup ? '/api/auth/setup' : '/api/auth/login', { method: 'POST', body });
      if (r && r.needsCode) return codeStep(true);
      history.replaceState(null, '', '/#/overview');
      await boot();
    } catch (err) { $('#auth-error').textContent = err.message; if (authForm.classList.contains('code-step')) authForm.code.select(); }
    finally { goBtn.disabled = false; goBtn.classList.remove('busy'); }
  });
}

function wireEye(form) {
  const eye = $('.auth-eye', form), input = $('input', eye.parentElement);
  eye.addEventListener('click', () => {
    const show = input.type === 'password';
    input.type = show ? 'text' : 'password';
    eye.innerHTML = show ? ICONS.eyeoff : ICONS.eye;
    eye.setAttribute('aria-pressed', String(show)); eye.setAttribute('aria-label', show ? 'Hide password' : 'Show password');
  });
}
/** Swaps the sign-in form for another step. `send` runs on submit; its errors show in the form. */
function authStep(title, sub, body, button, send) {
  const form = document.createElement('form'); form.className = 'auth-form';
  form.innerHTML = `<div class="auth-top"><span class="mk">${$('.auth-side .mk').innerHTML}</span><div><b>${title}</b><small>${sub}</small></div></div>${body}
    <p class="error" role="alert"></p>${button ? `<button class="primary" style="width:100%;justify-content:center">${button}</button>` : ''}
    <button type="button" class="ghost auth-alt">Back to sign in</button>`;
  $('.auth-form').replaceWith(form);
  $('.auth-alt', form).addEventListener('click', renderLogin);
  form.addEventListener('submit', async e => {
    e.preventDefault();
    const b = $('.primary', form); if (!b || b.disabled) return;
    b.disabled = true; $('.error', form).textContent = '';
    try { await send(form); } catch (err) { $('.error', form).textContent = err.message; }
    b.disabled = false;
  });
  const first = $('input:not([hidden])', form); if (first) first.focus();
  return form;
}
function forgotStep(name = '') {
  authStep('Forgot your password?', 'We email you a link to choose a new one', `<label class="field"><span>Username or work email</span><span class="auth-in">${ICONS.user}<input name="username" value="${esc(name)}" autocomplete="username" autocapitalize="none" autocorrect="off" spellcheck="false" enterkeyhint="send" required></span></label>`, 'Send the link', async form => {
    const r = await api('/api/auth/forgot', { method: 'POST', body: { username: form.username.value } });
    authStep('Check your email', 'The link works once', `<p class="auth-note">If <b>${esc(form.username.value.trim())}</b> has an account with a work email, a link is on its way. It works for ${Number(r.minutes)} minutes.</p><p class="auth-note muted">Nothing after a few minutes? Look in the spam folder, or ask another admin to set a new password.</p>`);
  });
}
async function resetStep(token) {
  let who;
  try { who = (await api('/api/auth/reset/check', { method: 'POST', body: { token } })).username; }
  catch (err) { authStep('This link does not work', 'Links work once, for a short time', `<p class="auth-note">${esc(err.message)}</p>`, 'Ask for a new link', async () => forgotStep()); return; }
  const form = authStep('Choose a new password', `For the account ${esc(who)}`, `<input name="username" value="${esc(who)}" autocomplete="username" hidden readonly>
    <label class="field"><span>New password</span><span class="auth-in">${ICONS.lock}<input name="password" type="password" autocomplete="new-password" minlength="10" enterkeyhint="go" required><button type="button" class="auth-eye" aria-label="Show password" aria-pressed="false">${ICONS.eye}</button></span><small>At least 10 characters. Every device that is signed in now will be signed out.</small></label>`, 'Save the new password', async f => {
    await api('/api/auth/reset', { method: 'POST', body: { token, newPassword: f.password.value } });
    await renderLogin(); $('#auth-form').username.value = who; $('#auth-form').password.focus(); toast('Password saved. Sign in with the new one.');
  });
  wireEye(form);
}

// ---------- shared layout pieces ----------
/** Page title row. `actions` is ready-made HTML for the buttons on the right. */
const pageHead = (title, sub, actions = '') => `<div class="page-head"><div><h1>${title}</h1>${sub ? `<div class="sub">${sub}</div>` : ''}</div>${actions ? `<div class="btn-row">${actions}</div>` : ''}</div>`;
/** A key number with an icon. */
const kpi = ({ icon: ic, tone = '', value, of, label, href }) => {
  const inner = `<span class="ic ${tone}">${ic}</span><span><span class="value">${value}${of != null ? `<span class="of"> / ${of}</span>` : ''}</span><span class="label">${label}</span></span>`;
  return href ? `<a class="kpi" href="${href}">${inner}</a>` : `<div class="kpi">${inner}</div>`;
};
/** One line in a card list: icon, title, detail, and something on the right. */
const listRow = ({ icon: ic, tone = '', title, sub, right = '', href }) => {
  const inner = `<span class="ic ${tone}">${ic}</span><span class="lr-main"><b>${title}</b>${sub ? `<small>${sub}</small>` : ''}</span>${right}`;
  return href ? `<a class="list-row" href="${href}">${inner}</a>` : `<div class="list-row">${inner}</div>`;
};
/** A button that opens a small menu. Handled by the click listener below. */
const popMenu = (button, items, cls = '') => `<div class="pop-wrap ${cls}">${button}<div class="pop" hidden>${items}</div></div>`;
function closePops() {
  $$('.pop:not([hidden])').forEach(p => { p.hidden = true; const b = $('[data-pop]', p.parentElement); if (b) b.setAttribute('aria-expanded', 'false'); });
}
document.addEventListener('click', e => {
  const opener = e.target.closest('[data-pop]');
  if (opener) {
    const pop = $('.pop', opener.parentElement), open = pop.hidden;
    closePops();
    pop.hidden = !open;
    opener.setAttribute('aria-expanded', String(open));
    return;
  }
  const inside = e.target.closest('.pop');
  if (!inside || e.target.closest('.pop a, .pop button')) closePops();
});
/** True while a dialog or a menu inside the page is open, so automatic redraws wait. */
const isBusy = () => !!($('#modal-root').innerHTML || $('#view .pop:not([hidden])'));

/** On a phone a row of tabs scrolls sideways. Bring the open tab into view. */
function showActiveTab(view) {
  const row = $('.tabs', view), a = row && $('.active', row);
  if (a && row.scrollWidth > row.clientWidth) row.scrollLeft = a.offsetLeft - row.offsetLeft - (row.clientWidth - a.offsetWidth) / 2;
}

/**
 * Splits a long page into sections with a side list (a scrolling row on phones). Every element with
 * data-sec="key" (space-separated for several) is shown only while that section is open.
 */
function sectionNav(view, sections, current, basePath) {
  const keys = sections.map(s => s[0]);
  const nav = $('.sec-nav', view);
  const badge = {};
  const show = (key, remember = true) => {
    if (!keys.includes(key)) key = keys[0];
    $$('[data-sec]', view).forEach(el => { el.hidden = !el.dataset.sec.split(' ').includes(key); });
    $$('button', nav).forEach(b => { const on = b.dataset.go === key; b.classList.toggle('active', on); if (on) b.setAttribute('aria-current', 'true'); else b.removeAttribute('aria-current'); });
    const act = $('button.active', nav);
    if (act && nav.scrollWidth > nav.clientWidth) nav.scrollLeft = act.offsetLeft - 14;
    // replaceState does not fire hashchange, so unsaved edits in other sections survive.
    if (remember) history.replaceState(history.state, '', `#${basePath}?s=${key}`);
  };
  nav.innerHTML = sections.map(([k, label, ic]) => `<button type="button" data-go="${k}">${ic}<span>${label}</span><em hidden></em></button>`).join('');
  $$('button', nav).forEach(b => { badge[b.dataset.go] = $('em', b); b.addEventListener('click', () => show(b.dataset.go)); });
  show(current, false);
  return { show, setBadge: (key, text) => { if (badge[key]) { badge[key].hidden = !text; badge[key].textContent = text || ''; } } };
}

// Dark / light theme. 'light', 'dark' or 'system' (follow the computer), saved in this browser.
const darkQuery = window.matchMedia('(prefers-color-scheme: dark)');
function themePref() {
  let t; try { t = localStorage.getItem('mdm.theme'); } catch { }
  return t === 'dark' || t === 'light' ? t : 'system';
}
function applyTheme() {
  const pref = themePref(), dark = pref === 'dark' || (pref === 'system' && darkQuery.matches);
  if (dark) document.documentElement.dataset.theme = 'dark';
  else delete document.documentElement.dataset.theme;
  $$('[data-theme-set]').forEach(b => b.setAttribute('aria-pressed', String(b.dataset.themeSet === pref)));
  $$('[data-theme-flip]').forEach(b => { b.setAttribute('aria-checked', String(dark)); b.title = dark ? 'Switch to light' : 'Switch to dark'; });
}
function setTheme(t) {
  try { localStorage.setItem('mdm.theme', t); } catch { }
  applyTheme();
}
darkQuery.addEventListener('change', applyTheme);
document.addEventListener('click', e => { const b = e.target.closest('[data-theme-set]'); if (b) setTheme(b.dataset.themeSet); else if (e.target.closest('[data-theme-flip]')) setTheme(document.documentElement.dataset.theme === 'dark' ? 'light' : 'dark'); });
applyTheme();

function setMe(me) {
  state.me = { ...me.user, planName: me.planName }; state.org = me.organizationName; state.perms = new Set(me.permissions);
}
/** An admin changed someone's access: read ours again and redraw if it is different. */
async function refreshAccess() {
  try {
    const me = await api('/api/auth/me');
    const before = JSON.stringify([state.me, [...state.perms]]);
    setMe(me);
    if (before === JSON.stringify([state.me, [...state.perms]])) return;
    if (isBusy()) { toast('Your access was changed by an admin.'); return; }
    renderShell(); route(); toast('Your access was changed by an admin.');
  } catch { stopLive(); state.me = null; renderLogin(); }
}
function renderOffline() {
  $('#app').innerHTML = `<main class="offline"><div class="panel"><h1>You're offline</h1>
    <p class="muted">Prime Shield can't reach the server. Check your internet connection. It opens by itself when the connection is back.</p>
    <button class="primary" id="retry">Try again</button></div></main>`;
  const again = () => { window.removeEventListener('online', again); boot(); };
  $('#retry').addEventListener('click', again);
  window.addEventListener('online', again);
}
async function boot() {
  if (location.hash.startsWith('#/reset')) return renderLogin();
  try {
    const me = await api('/api/auth/me');
    setMe(me);
    await loadBranding();
  } catch (e) {
    // fetch() rejects with a TypeError when the server cannot be reached: that is not the same as signed out.
    if (e instanceof TypeError) return renderOffline();
    return renderLogin();
  }
  if (location.hash.startsWith('#/login')) history.replaceState(null, '', '/#/overview');
  renderShell();
  route();
}

// The permission each page needs. 'admin' pages cannot be granted to anyone else.
const PAGE_PERM = { map: 'location.view', geofences: 'location.view', alerts: 'alerts.view', help: 'alerts.view', compliance: 'compliance.view', policies: 'policies.view', broadcast: 'broadcast.send', apps: 'library.view',
  content: 'library.view', contacts: 'admin', 'app-events': 'activity.view', schedules: 'schedules.view', enrollment: 'enrollment.view', reports: 'reports.view', audit: 'audit.view', dr: 'admin', support: 'admin', devicepolicy: 'admin', access: 'admin', 'demo-access': 'admin', approvals: 'admin' };
// The demo itself has no page for giving out demo logins.
const navVisible = k => !(k === 'demo-access' && window.IS_DEMO) && (!PAGE_PERM[k] || (PAGE_PERM[k] === 'admin' ? isAdmin() : can(PAGE_PERM[k]) && (k !== 'audit' || !state.me.allowedGroups)));
const navGroups = () => NAV_GROUPS.map(([g, items]) => [g, items.filter(([k]) => navVisible(k))]).filter(([, items]) => items.length);

function renderShell() {
  document.body.classList.remove('drawer-open');
  const initial = esc((state.me.displayName || '?').trim().charAt(0).toUpperCase());
  const alertCount = '<em class="count" data-alert-count hidden></em>';
  const approvalCount = '<em class="count" data-approval-count hidden></em>';
  const helpCount = '<em class="count" data-help-count hidden></em>';
  $('#app').innerHTML = `<button type="button" class="skip-link" id="skip-link">Skip to content</button><div class="shell">
    <aside class="side" id="side">
      <div class="brand">${brandMark()}<div class="brand-txt">${esc(brandName())}<small id="org-name">${esc(state.org)}</small></div>
        <button class="icon-btn drawer-close" id="menu-close" aria-label="Close menu">${ICONS.close}</button></div>
      <nav class="nav" aria-label="Main">${navGroups().map(([g, items]) => `<div class="nav-group">${g}</div>` + items.map(([k, l]) =>
        `<a href="#/${k}" data-nav="${k}">${ICONS[navIcon[k]]}<span class="nav-lbl">${l}</span>${k === 'alerts' ? alertCount : k === 'approvals' ? approvalCount : k === 'help' ? helpCount : ''}</a>`).join('')).join('')}</nav>
    </aside>
    <div class="side-scrim" id="side-scrim"></div>
    <div class="content">
      <header class="topbar">
        <button class="icon-btn" id="menu-btn" aria-label="Open menu" aria-controls="side" aria-expanded="false">${ICONS.menu}</button>
        <button class="icon-btn" id="side-toggle" aria-label="Sidebar" aria-controls="side">${ICONS.sidebar}</button>
        <button type="button" class="back-btn" id="back-btn" hidden>${ICONS.back}<span class="back-word">Back</span><span class="back-to"></span></button>
        <a class="topbar-brand" href="#/overview">${brandMark('sm')}<span>${esc(brandName())}</span></a>
        <div class="crumbs" id="crumbs"></div>
        <button class="search-btn" id="search-btn">${ICONS.search}<span>Search devices, pages, settings</span><kbd>${/Mac|iPhone|iPad/.test(navigator.platform) ? '⌘ K' : 'Ctrl K'}</kbd></button>
        <span class="live" id="live" title="Live updates"><i></i><span class="live-lbl">Connecting…</span></span>
        <button type="button" class="theme-sw" id="theme-btn" role="switch" data-theme-flip aria-label="Dark theme"><span class="track">${ICONS.sun}${ICONS.moon}<i class="knob"></i></span></button>
        ${allow('alerts.view', `<a class="icon-btn" href="#/alerts" title="Alerts" aria-label="Alerts">${ICONS.alerts}${alertCount}</a>`)}
        <span class="topbar-sep"></span>
        ${popMenu(`<button class="user-btn" id="user-btn" data-pop aria-expanded="false" aria-label="Your account"><span class="avatar" aria-hidden="true">${initial}</span><span class="user-meta"><b>${esc(state.me.displayName)}</b><small>${esc(state.me.planName)}</small></span>${ICONS.down}</button>`,
          `<div class="pop-user"><b>${esc(state.me.displayName)}</b><small>${esc(state.me.planName)}${state.me.allowedGroups ? ` · ${esc(state.me.allowedGroups)}` : ''}</small></div>
          <a href="#/settings?s=account">${ICONS.user}<span>Your account</span></a>
          <button type="button" id="install-app" hidden>${ICONS.download}<span>Install as app</span></button>
          <button type="button" id="user-tour">${ICONS.support}<span>Take a tour</span></button>
          <button type="button" id="logout">${ICONS.logout}<span>Sign out</span></button>`)}
      </header>
      <main class="main" id="view" tabindex="-1"></main>
    </div>
    <nav class="tabbar" aria-label="Shortcuts">${[['overview', 'Overview'], ['devices', 'Devices'], ['map', 'Map'], ['alerts', 'Alerts']].filter(([k]) => navVisible(k)).map(([k, l]) =>
      `<a href="#/${k}" data-tab="${k}">${ICONS[navIcon[k]]}<span>${l}</span>${k === 'alerts' ? alertCount : ''}</a>`).join('')}<button type="button" id="tab-more" aria-controls="side" aria-expanded="false">${ICONS.more}<span>More</span></button></nav>
  </div>`;
  $('#back-btn').addEventListener('click', goBack);
  $('#menu-btn').addEventListener('click', () => setDrawer(true));
  $('#tab-more').addEventListener('click', () => setDrawer(true));
  $('#menu-close').addEventListener('click', () => setDrawer(false));
  $('#side-scrim').addEventListener('click', () => setDrawer(false));
  $('.nav').addEventListener('click', e => {
    const a = e.target.closest('a');
    if (!a || !drawerOpen() || e.ctrlKey || e.metaKey || e.shiftKey) return;
    // Take the place of the menu's own history entry, so Back returns to the page before.
    e.preventDefault();
    const same = a.hash === location.hash;
    setDrawer(false, same);
    if (!same) location.replace(a.href);
  });
  // Swipe left to close the menu.
  let touch = null;
  for (const el of [$('#side'), $('#side-scrim')]) {
    el.addEventListener('touchstart', e => { touch = e.touches.length === 1 ? [e.touches[0].clientX, e.touches[0].clientY] : null; }, { passive: true });
    el.addEventListener('touchend', e => {
      if (!touch) return;
      const dx = e.changedTouches[0].clientX - touch[0], dy = e.changedTouches[0].clientY - touch[1]; touch = null;
      if (dx < -60 && Math.abs(dy) < 50) setDrawer(false);
    }, { passive: true });
  }
  $('#skip-link').addEventListener('click', () => $('#view').focus());
  $('#side-toggle').addEventListener('click', () => setSideHidden(!document.body.classList.contains('side-hidden')));
  $('#search-btn').addEventListener('click', openSearch);
  $('#user-tour').addEventListener('click', () => startTour());
  setupInstall();
  $('#logout').addEventListener('click', async () => { stopLive(); await api('/api/auth/logout', { method: 'POST' }); state.me = null; renderLogin(); });
  let hidden = false; try { hidden = localStorage.getItem('mdm.sideHidden') === '1'; } catch { }
  setSideHidden(hidden);
  applyTheme();
  startLive();
  refreshAlertCount();
  refreshApprovalCount();
  refreshHelpCount();
  maybeAutoTour();
}

// Feature 15: offer "Install as app" in the account menu when the browser says the console is installable.
function setupInstall() {
  const btn = $('#install-app');
  if (!btn || !window.PWA) return;
  const sync = () => { btn.hidden = PWA.isInstalled() || !PWA.canInstall(); };
  sync();
  document.addEventListener('pwa-installable', sync);
  document.addEventListener('pwa-installed', () => { btn.hidden = true; toast('Prime Shield installed'); });
  btn.addEventListener('click', async () => {
    const ok = await PWA.install();
    if (ok) toast('Installing Prime Shield…'); else sync();
  });
}
const drawerOpen = () => document.body.classList.contains('drawer-open');
let drawerOpener = null;
/** Opens or closes the menu on phones and tablets. While it is open, only the menu can be used. */
function setDrawer(open, goBack = true) {
  const side = $('#side'); if (!side || open === drawerOpen()) return;
  if (open) drawerOpener = document.activeElement;
  document.body.classList.toggle('drawer-open', open);
  for (const b of [$('#menu-btn'), $('#tab-more')]) b.setAttribute('aria-expanded', String(open));
  for (const el of [$('.content'), $('.tabbar'), $('#skip-link')]) el.inert = open;
  if (open) {
    side.setAttribute('role', 'dialog'); side.setAttribute('aria-modal', 'true'); side.setAttribute('aria-label', 'Menu');
    // The phone's Back button then closes the menu instead of leaving the page.
    history.pushState({ drawer: true }, '');
    showActiveNav();
    $('#menu-close').focus({ preventScroll: true });
  } else {
    for (const a of ['role', 'aria-modal', 'aria-label']) side.removeAttribute(a);
    if (goBack && history.state && history.state.drawer) history.back();
    if (drawerOpener && drawerOpener.isConnected) drawerOpener.focus({ preventScroll: true });
    drawerOpener = null;
  }
}
window.addEventListener('popstate', () => setDrawer(false, false));
// Turning a tablet can switch to the desktop layout, which has no separate menu.
window.matchMedia('(max-width: 960px)').addEventListener('change', e => { if (!e.matches) setDrawer(false); });
/** Scrolls the sidebar, not the page, so that the current page's item is visible. */
function showActiveNav() {
  const side = $('#side'), a = $('.nav a.active'); if (!a || !a.offsetHeight) return;
  const s = side.getBoundingClientRect(), r = a.getBoundingClientRect();
  if (r.top < s.top + 76 || r.bottom > s.bottom - 36) side.scrollTop += r.top - s.top - (s.height - r.height) / 2;
}
/** Full show/hide of the sidebar on desktop, remembered in this browser. */
function setSideHidden(h) {
  document.body.classList.toggle('side-hidden', h);
  try { localStorage.setItem('mdm.sideHidden', h ? '1' : '0'); } catch { }
  const t = $('#side-toggle'); if (!t) return;
  t.setAttribute('aria-expanded', String(!h));
  t.title = `${h ? 'Show' : 'Hide'} sidebar (${/Mac|iPhone|iPad/.test(navigator.platform) ? '⌘ B' : 'Ctrl+B'})`;
  if (h && $('#side').contains(document.activeElement)) t.focus();
  if (!h) showActiveNav();
  window.dispatchEvent(new Event('resize')); // maps on the page fill the new width
}
// Keyboard shortcuts. Registered once, because renderShell runs again after branding changes.
window.addEventListener('keydown', e => {
  if (!state.me || !$('.shell')) return;
  if (e.key === 'Escape') { setDrawer(false); closePops(); return; }
  if (e.key === '/' && !e.ctrlKey && !e.metaKey && !e.altKey && !$('#modal-root').innerHTML && !$('.tour') && !/^(INPUT|TEXTAREA|SELECT)$/.test(e.target.tagName || '') && !e.target.isContentEditable) { e.preventDefault(); openSearch(); return; }
  if (!(e.ctrlKey || e.metaKey) || e.altKey || e.shiftKey) return;
  const key = e.key.toLowerCase();
  if (key === 'k') { e.preventDefault(); if (!$('#modal-root').innerHTML) openSearch(); return; }
  const el = e.target;
  if (key !== 'b' || $('#modal-root').innerHTML || $('#search-pop') || $('.tour') || /^(INPUT|TEXTAREA|SELECT)$/.test(el.tagName || '') || el.isContentEditable) return;
  e.preventDefault();
  if (window.matchMedia('(max-width: 960px)').matches) setDrawer(!drawerOpen());
  else setSideHidden(!document.body.classList.contains('side-hidden'));
});
/** Where you are, in the top bar. `parent` is [label, href]. */
function setCrumbs(parent, label) {
  const el = $('#crumbs'); if (!el) return;
  el.innerHTML = `${parent ? (parent[1] ? `<a href="${parent[1]}">${esc(parent[0])}</a>` : `<span>${esc(parent[0])}</span>`) + '<span aria-hidden="true">/</span>' : ''}<b>${esc(label)}</b>`;
}

/** Sections of the Settings page: [key, label, icon, admins only, words people search for]. */
const settingsSections = () => [
  ['appearance', 'Appearance', ICONS.sun, 0, 'theme dark light branding logo accent colour color console name'], ['org', 'Organization', ICONS.overview, 0, 'organisation server url public address'],
  ['company', 'Company', ICONS.content, 1, 'logo address phone it contact details'], ['notify', 'Notifications', ICONS.alerts, 1, 'webhook slack teams siem audit forwarding'],
  ['email', 'Email and SMTP', ICONS.mail, 1, 'mail server gmail password sender'], ['health', 'Health email', ICONS.report, 1, 'daily system status'],
  ['push', 'Instant push', ICONS.bolt, 0, 'firebase fcm google services'], ['agent', 'Android agent', ICONS.devices, 0, 'apk update rollout release test devices phone app version'],
  ['account', 'Your account', ICONS.user, 0, 'password two-factor 2fa signed-in devices sessions'], ['security', 'Security', ICONS.policies, 1, 'approval second admin'],
  ['sso', 'Single sign-on', ICONS.lock, 1, 'microsoft entra azure login'], ['api', 'API keys', ICONS.key, 1, 'integration token']
].filter(x => !x[3] || isAdmin());

// Other words for a page, so that search finds it by what it does.
const PAGE_WORDS = {
  overview: 'home dashboard', devices: 'phones list add remove', map: 'location live tracking gps', alerts: 'sos warnings critical low battery digest', help: 'staff support request problem',
  compliance: 'rules violations rooted', geofences: 'area zone boundary', policies: 'restrictions kiosk wi-fi web filter working hours theft passcode', 'smart-groups': 'filter dynamic',
  broadcast: 'message send command all', apps: 'apk install catalog', content: 'files documents push', contacts: 'phone numbers address book', 'app-events': 'installed removed usage',
  schedules: 'timer automatic recurring', enrollment: 'add phone qr code token new device', reports: 'export csv download email', audit: 'history who changed', approvals: 'second admin wipe confirm',
  dr: 'backup restore retention data', devicepolicy: 'staff rules print', support: 'help guide adb script', access: 'users roles permissions plans helpdesk viewer', 'demo-access': 'client trial login password time limit prospect', settings: 'configuration options'
};
const searchActions = () => [
  ['Enroll a phone', '#/enrollment', 'enroll', 'enrollment.view', 'add new device qr'], ['New policy', '#/policies/new', 'policies', 'policies.manage', 'create'],
  ['Send a message to many phones', '#/broadcast', 'broadcast', 'broadcast.send', 'announcement'], ['Add a console user', '#/access/user/new', 'users', 'admin', 'create admin helpdesk'],
  ['Update the phone app', '#/settings?s=agent', 'devices', 'admin', 'agent apk upload rollout'], ['Change your password', '#/settings?s=account', 'lock', '', 'two-factor 2fa account']
].filter(a => !a[3] || (a[3] === 'admin' ? isAdmin() : can(a[3])));

/** Search over devices, pages, settings, policies, apps and work contacts (Ctrl+K). */
function openSearch() {
  if ($('#search-pop')) return;
  const entry = (group, title, sub, href, icon, words) => ({ group, title, sub, href, icon, words: `${sub || ''} ${words || ''}`.toLowerCase() });
  const actions = searchActions().map(([t, href, ic, , w]) => entry('Quick actions', t, '', href, ICONS[ic], w));
  const pages = navGroups().flatMap(([g, items]) => items.map(([k, l]) => entry('Pages', l, g, '#/' + k, ICONS[navIcon[k]], PAGE_WORDS[k])));
  const settings = settingsSections().map(([k, l, ic, , w]) => entry('Settings', l, 'Settings', '#/settings?s=' + k, ic, w));
  let library = [], devices = [];
  const back = document.activeElement;
  const root = document.createElement('div');
  root.id = 'search-pop'; root.className = 'backdrop search-pop';
  root.innerHTML = `<div class="search-box" role="dialog" aria-modal="true" aria-label="Search">
    <div class="search-in">${ICONS.search}<input type="text" placeholder="Search devices, pages, settings and more" role="combobox" aria-label="Search" aria-expanded="true" aria-controls="search-list" aria-autocomplete="list" autocomplete="off" autocapitalize="off" spellcheck="false" enterkeyhint="go"><button class="small" type="button" data-x>Close</button></div>
    <div class="search-res" id="search-list" role="listbox" aria-label="Results"></div>
    <div class="search-foot" aria-hidden="true"><span><kbd>↑</kbd><kbd>↓</kbd> Move</span><span><kbd>Enter</kbd> Open</span><span><kbd>Esc</kbd> Close</span></div></div>`;
  document.body.appendChild(root);
  const input = $('input', root), res = $('.search-res', root);
  let sel = 0, timer, seq = 0, note = '';
  const close = () => { clearTimeout(timer); seq++; root.remove(); if (back && back.isConnected) back.focus(); };
  const mark = scroll => $$('a', res).forEach((a, i) => {
    a.classList.toggle('active', i === sel); a.setAttribute('aria-selected', String(i === sel));
    if (i === sel) { input.setAttribute('aria-activedescendant', a.id); if (scroll) a.scrollIntoView({ block: 'nearest' }); }
  });
  const words = () => input.value.trim().toLowerCase().split(/\s+/).filter(Boolean);
  /** 0 = no match. A match in the title counts more than one in the other words, and at the start of a word more still. */
  const score = (e, ws) => {
    const title = e.title.toLowerCase(); let total = 0;
    for (const w of ws) {
      const s = title.startsWith(w) ? 5 : ` ${title}`.includes(' ' + w) ? 4 : title.includes(w) ? 3 : ` ${e.words}`.includes(' ' + w) ? 2 : 0;
      if (!s) return 0;
      total += s;
    }
    return total;
  };
  const highlight = (text, ws) => {
    if (!ws.length) return esc(text);
    const rx = new RegExp(`(${ws.map(w => w.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')).join('|')})`, 'ig');
    return String(text).split(rx).map((part, i) => i % 2 ? `<mark>${esc(part)}</mark>` : esc(part)).join('');
  };
  const draw = keep => {
    const ws = words(), before = keep && $$('a', res)[sel] && $$('a', res)[sel].getAttribute('href');
    const find = (list, max) => ws.length ? list.map(e => [score(e, ws), e]).filter(x => x[0]).sort((a, b) => b[0] - a[0]).slice(0, max).map(x => x[1]) : [];
    const groups = ws.length ? [devices, find(pages, 6), find(settings, 5), find(library, 8), find(actions, 4)] : [actions, pages];
    const list = groups.flat();
    // The group whose best entry fits best comes first; devices stay on top because people search for them most.
    let head = '';
    res.innerHTML = list.map((e, i) => `${e.group !== head ? `<div class="search-h" role="presentation">${head = e.group}</div>` : ''}<a href="${esc(e.href)}" id="sr-${i}" role="option" tabindex="-1">${e.icon}<span><b>${highlight(e.title, ws)}</b>${e.sub ? `<small>${esc(e.sub)}</small>` : ''}</span></a>`).join('')
      + (note ? `<p class="search-note">${note}</p>` : !list.length ? '<p class="empty">Nothing found. Try a device name, serial number, owner or page.</p>' : '');
    const at = before ? list.findIndex(e => e.href === before) : -1;
    sel = Math.max(0, at); mark(false);
  };
  // Policies, apps and contacts change rarely and are few, so read them once and match here.
  const load = (perm, url, toEntry) => (perm === 'admin' ? isAdmin() : can(perm)) && api(url).then(list => { library = library.concat(list.map(toEntry)); if (root.isConnected && words().length) draw(true); }).catch(() => { });
  load('policies.view', '/api/policies', p => entry('Policies', p.name, p.description || 'Policy', '#/policies/' + p.id, ICONS.policies));
  load('library.view', '/api/apps', a => entry('Apps', a.name, a.packageName, '#/apps', ICONS.apps));
  load('admin', '/api/work-contacts', c => entry('Work contacts', c.name, [c.title, c.phone].filter(Boolean).join(' · '), '#/contacts', ICONS.user, c.email));
  input.addEventListener('input', () => {
    clearTimeout(timer);
    const q = input.value.trim(), mine = ++seq;
    devices = []; note = q ? 'Searching devices…' : ''; res.scrollTop = 0;
    draw();
    if (q) timer = setTimeout(async () => {
      try {
        const list = await api('/api/devices?' + new URLSearchParams({ search: q }));
        if (mine !== seq) return;
        devices = list.slice(0, 8).map(d => entry('Devices', d.name, [[d.manufacturer, d.model].filter(Boolean).join(' '), d.group, d.ownerName].filter(Boolean).join(' · '), '#/devices/' + d.id, ICONS.devices));
        note = list.length > 8 ? `Showing 8 of ${list.length} devices. Type more to narrow it down.` : '';
      } catch (e) { if (mine !== seq) return; note = 'Device search failed. Check your connection.'; }
      // Keep the chosen entry if the person already moved, but let a found device take the top place otherwise.
      draw(sel > 0);
    }, 180);
  });
  root.addEventListener('keydown', e => {
    const n = $$('a', res).length;
    if (e.key === 'Escape') { e.stopPropagation(); close(); }
    else if ((e.key === 'ArrowDown' || e.key === 'ArrowUp') && n) { e.preventDefault(); sel = (sel + (e.key === 'ArrowDown' ? 1 : n - 1)) % n; mark(true); }
    else if (e.key === 'Enter' && e.target === input) { e.preventDefault(); const a = $$('a', res)[sel]; if (a) { close(); go(a.getAttribute('href').slice(1)); } }
    else if (e.key === 'Tab') { e.preventDefault(); (document.activeElement === input ? $('[data-x]', root) : input).focus(); }
  });
  root.addEventListener('mousedown', e => { if (e.target === root) close(); });
  root.addEventListener('click', e => { if (e.target.closest('a, [data-x]')) close(); });
  draw(); input.focus();
}

// ---------- live updates (Server-Sent Events) ----------
function startLive() {
  stopLive();
  const es = new EventSource('/api/live');
  state.live = es;
  const setStatus = ok => { const el = $('#live'); if (!el) return; el.classList.toggle('on', ok); $('span', el).textContent = ok ? 'Live' : 'Reconnecting…'; };
  es.onopen = () => setStatus(true);
  es.onerror = () => setStatus(false);
  let timer;
  const kick = (alert) => {
    clearTimeout(timer);
    timer = setTimeout(() => {
      if (alert) refreshAlertCount();
      if (state.liveRefresh && !document.hidden && !isBusy()) state.liveRefresh().catch(() => { });
    }, 400);
  };
  ['device', 'command', 'policy', 'geofence'].forEach(t => es.addEventListener(t, ev => {
    const data = JSON.parse(ev.data || '{}');
    if (!state.liveFilter || state.liveFilter(t, data)) kick(false);
  }));
  es.addEventListener('access', () => refreshAccess());
  es.addEventListener('alert', ev => {
    const a = JSON.parse(ev.data || '{}');
    if (a.severity !== 'info') toast(`Alert: ${a.title}`, a.severity === 'critical');
    kick(true);
  });
  es.addEventListener('approval', () => { refreshApprovalCount(); if (location.hash.startsWith('#/approvals') && state.liveRefresh) kick(false); });
  es.addEventListener('help', () => { refreshHelpCount(); if (location.hash.startsWith('#/help') && state.liveRefresh) kick(false); });
}
function stopLive() { if (state.live) { state.live.close(); state.live = null; } }
async function refreshAlertCount() {
  if (!can('alerts.view')) return;
  try {
    const list = await api('/api/alerts');
    const n = list.filter(a => a.severity !== 'info').length;
    $$('[data-alert-count]').forEach(el => { el.hidden = n === 0; el.textContent = n > 99 ? '99+' : n; });
  } catch { }
}
async function refreshApprovalCount() {
  if (!isAdmin()) return;
  try {
    const { pending } = await api('/api/approvals/count');
    $$('[data-approval-count]').forEach(el => { el.hidden = !pending; el.textContent = pending > 99 ? '99+' : pending; });
  } catch { }
}
async function refreshHelpCount() {
  if (!can('alerts.view')) return;
  try {
    const { open } = await api('/api/help-requests/count');
    $$('[data-help-count]').forEach(el => { el.hidden = !open; el.textContent = open > 99 ? '99+' : open; });
  } catch { }
}

// ---------- back button ----------
// Each history entry carries its position (history.state.i); `trail` holds the page at each position.
let trail = [], trailPos = -1, edited = false;
try { trail = JSON.parse(sessionStorage.getItem('mdm.trail')) || []; } catch { }
if (!Array.isArray(trail) || trail.length > history.length) trail = [];
trailPos = trail.length - 1;
const pathOf = h => h.split('?')[0], sectionOf = h => h.split('/')[1].split('?')[0];
const isSubpage = h => pathOf(h).split('/').length > 2;

/** The page the back button opens: the one before this in the console, or else the page above it. */
function backTarget() {
  const here = trail[trailPos];
  for (let i = trailPos - 1; i >= 0; i--) {
    const h = trail[i];
    if (pathOf(h) === pathOf(here) || pathOf(h).endsWith('/new')) continue;
    // From a list, do not step back into its own detail pages: they may be finished or deleted.
    if (!isSubpage(here) && sectionOf(h) === sectionOf(here)) continue;
    return { hash: h, steps: i - trailPos };
  }
  const up = !isSubpage(here) ? '/overview' : here.startsWith('/access/plan/') ? '/access?s=plans' : '/' + sectionOf(here);
  return { hash: up, steps: 0 };
}
function trackPage(hash) {
  edited = false;
  if (!drawerOpen()) {
    const i = history.state && history.state.i;
    if (Number.isInteger(i)) trailPos = i;
    else { trailPos++; trail.length = trailPos; history.replaceState({ i: trailPos }, ''); }
    trail[trailPos] = hash;
    try { sessionStorage.setItem('mdm.trail', JSON.stringify(trail)); } catch { }
  }
  const b = $('#back-btn'), show = sectionOf(hash) !== 'overview';
  b.hidden = !show; document.body.classList.toggle('has-back', show);
  if (!show) return;
  const to = backTarget().hash, key = sectionOf(to);
  const page = isSubpage(to) ? { devices: 'Device', policies: 'Policy' }[key] : null;
  const label = page || (NAV_GROUPS.flatMap(g => g[1]).find(([k]) => k === key) || [])[1] || 'Overview';
  $('.back-to', b).textContent = label;
  b.title = `Back to ${label}`; b.setAttribute('aria-label', b.title);
}
async function goBack() {
  if (edited && !await confirmDialog('Leave without saving?', 'Your changes on this page will be lost.', 'Leave page', true)) return;
  const t = backTarget();
  if (t.steps) history.go(t.steps); else go(t.hash);
}
// Policies, access plans and users are edited in place, so ask before leaving a changed form.
document.addEventListener('input', e => { if (/^#\/(policies|access)\/./.test(location.hash) && e.target.closest('#view')) edited = true; });

// ---------- router ----------
const routes = [];
const on = (pattern, fn) => routes.push([new RegExp('^' + pattern + '$'), fn]);
/**
 * Every page gets its own container. The old page stays visible until the new one draws, but cannot be used,
 * and a slow page that answers late writes into its own detached container, never over the page now on screen.
 * Click handlers of an old page also go away with it.
 */
function freshView() {
  const old = $('#view'), view = old.cloneNode(false), stale = document.createElement('div');
  stale.className = 'stale'; stale.inert = true;
  stale.append(...old.childNodes); view.append(stale); old.replaceWith(view);
  return view;
}
function loadFailed(view, message) {
  view.innerHTML = `<div class="panel empty"><h2>This page could not be loaded</h2><p>${esc(message)}</p><button class="primary" id="page-retry">Try again</button></div>`;
  $('#page-retry', view).addEventListener('click', route);
}
async function route() {
  if (location.hash.startsWith('#/reset?')) { stopLive(); state.me = null; renderLogin(); return; }
  if (!state.me || !$('#back-btn')) return; // the start-up opens the page once the frame is there
  clearInterval(state.refreshTimer);
  state.liveRefresh = null; state.liveFilter = null;
  if (state.cleanup) { try { state.cleanup(); } catch { } state.cleanup = null; }
  const hash = location.hash.replace(/^#/, '') || '/overview';
  const [path, query] = hash.split('?');
  const params = new URLSearchParams(query || '');
  const section = path.split('/')[1];
  $$('.nav a').forEach(a => { const on = a.dataset.nav === section; a.classList.toggle('active', on); if (on) a.setAttribute('aria-current', 'page'); else a.removeAttribute('aria-current'); });
  showActiveNav();
  const tabs = $$('.tabbar a'); tabs.forEach(a => a.classList.toggle('active', a.dataset.tab === section));
  $('#tab-more') && $('#tab-more').classList.toggle('active', !tabs.some(a => a.classList.contains('active')));
  for (const [g, items] of NAV_GROUPS) for (const [k, l] of items) if (k === section) setCrumbs([g], l);
  trackPage(hash);
  const view = freshView();
  if (!navVisible(section)) { view.innerHTML = '<div class="panel empty">You do not have access to this page. Ask an admin if you need it.</div>'; return; }
  for (const [re, fn] of routes) {
    const m = path.match(re);
    if (m) {
      try { await fn(view, params, ...m.slice(1)); }
      catch (e) {
        if (!view.isConnected || e.message === 'Signed out') return;
        clearInterval(state.refreshTimer); state.liveRefresh = null;
        if (e instanceof TypeError) console.error(e);
        loadFailed(view, e instanceof TypeError ? 'Something on this page did not work. Please try again, or tell your IT team if it stays.' : e.message);
      }
      if (!view.isConnected) return;
      window.scrollTo(0, 0);
      return;
    }
  }
  view.innerHTML = '<div class="empty">Page not found.</div>';
}
window.addEventListener('hashchange', route);
// A saved PDF is named after the page.
let screenTitle = null;
window.addEventListener('beforeprint', () => {
  // A map keeps its screen size on paper, so shift it to keep the middle in view (A4 leaves about 690 px).
  $$('.leaflet-container').forEach(m => m.style.setProperty('--print-shift', `${Math.round((690 - m.clientWidth) / 2)}px`));
  const h = $('#view h1'); if (h && screenTitle === null) { screenTitle = document.title; document.title = `${h.textContent.trim()} - ${brandName()}`; }
});
window.addEventListener('afterprint', () => { if (screenTitle !== null) { document.title = screenTitle; screenTitle = null; } });
const go = h => { location.hash = h; };

// For phone card-tables: copy each header's text onto its column's cells as data-label.
function labelCardTables() {
  document.querySelectorAll('table.cardtable').forEach(tbl => {
    const heads = [...tbl.querySelectorAll('thead th')].map(th => th.textContent.trim());
    if (!heads.length) return;
    tbl.querySelectorAll('tbody tr').forEach(tr => {
      [...tr.children].forEach((td, i) => {
        if (heads[i] && td.getAttribute('data-label') !== heads[i]) td.setAttribute('data-label', heads[i]);
      });
    });
  });
}
let _labelScheduled = false;
const _labelObserver = new MutationObserver(() => {
  if (_labelScheduled) return;
  _labelScheduled = true;
  requestAnimationFrame(() => { _labelScheduled = false; labelCardTables(); });
});
function startLabelObserver() {
  const app = document.getElementById('app');
  if (app) { _labelObserver.observe(app, { childList: true, subtree: true }); labelCardTables(); }
  else document.addEventListener('DOMContentLoaded', startLabelObserver, { once: true });
}
startLabelObserver();
/** Re-draws the page when a live event arrives (optionally filtered), with a slow polling fallback. */
function autoRefresh(fn, ms = 60000, filter = null) {
  state.liveRefresh = fn; state.liveFilter = filter;
  clearInterval(state.refreshTimer);
  state.refreshTimer = setInterval(() => { if (!document.hidden && !isBusy()) fn().catch(() => { }); }, ms);
}

const sevBadge = s => `<span class="badge ${{ critical: 'bad', warning: 'warn', info: 'info' }[s] || ''}">${esc(s)}</span>`;

// ---------- support (admin only): ADB enrollment guide ----------
on('/support', async view => {
  if (!isAdmin()) { view.innerHTML = '<div class="panel empty">Support is available to admins only.</div>'; return; }
  const settings = await api('/api/settings').catch(() => ({}));
  const comp = (settings.agent && settings.agent.adminComponent) || 'com.webapp.mdmagent/.AdminReceiver';
  const server = location.origin;
  view.innerHTML = `<div class="page-head"><div><h1>Support</h1><div class="sub">How to enroll company phones by cable</div></div></div>
    <div class="notice info">The Windows tool installs the phone app, makes it the manager of the phone and enrolls it. There is nothing to type, and one file works for many phones.</div>

    <div class="panel" style="margin-bottom:16px">
      <h2>Enroll phones with the Windows tool</h2>
      <p class="muted">You need a Windows 10 or 11 PC with internet, and a USB cable that carries data.</p>
      <ol class="steps">
        <li><b>Download the tool.</b> Go to <a href="#/enrollment">Enrollment</a> and press <b>Download Windows tool</b>. Choose the policy, the group and how many phones it may enroll.</li>
        <li><b>Prepare the phone.</b> Factory reset it. <b>Do not sign in to any Google account</b>, connect it to Wi-Fi, and finish setup.</li>
        <li><b>Turn on USB debugging.</b> Settings, About phone: tap <b>Build number</b> 7 times. Then Settings, System, Developer options: turn on <b>USB debugging</b>.</li>
        <li><b>Double-click "Enroll phones.cmd"</b> and plug in the phone. Tap <b>Allow</b> on the phone, and press Enter in the window when it shows your phone. If the browser or Windows warns about the file, choose Keep and Run.
          <div class="sub">The first time, it gets Google's phone connection tool (adb, about 8 MB) by itself.</div></li>
        <li><b>Wait for "is enrolled".</b> The phone is then in the list under <a href="#/devices">Devices</a>. Plug in the next one, or close the window.</li>
      </ol>
    </div>

    <div class="panel" style="margin-bottom:16px">
      <h2>If something fails</h2>
      <dl class="kv">
        <dt>No authorized device</dt><dd>Check the cable, set the phone's USB mode to <b>File transfer</b>, and tap <b>Allow</b> on the USB-debugging prompt. On Windows you may need the OEM USB driver (e.g. Motorola). Then re-run.</dd>
        <dt>Accounts present</dt><dd>A device owner needs zero accounts. Remove every account (Settings → Passwords &amp; accounts), or factory reset without signing in, then re-run.</dd>
        <dt>Token invalid or expired</dt><dd>A token stops working when it expires, reaches its device limit or is revoked. Download the tool again from <a href="#/enrollment">Enrollment</a>.</dd>
        <dt>The phone refuses the app</dt><dd>On some phones, such as Xiaomi, turn on <b>Install via USB</b> in Developer options and accept the question on the phone.</dd>
        <dt>"Already managed by another app"</dt><dd>Factory reset the phone and try again.</dd>
      </dl>
    </div>

    <div class="panel">
      <h2>Other way: PowerShell script</h2>
      <ol class="steps">
        <li>Download <b>Android platform-tools (adb)</b> from <a href="https://developer.android.com/tools/releases/platform-tools" target="_blank" rel="noopener">developer.android.com</a>, unzip it, and put the phone app (<a href="/agent/agent.apk" download="mdm-agent.apk">mdm-agent.apk</a>) in the same folder.</li>
        <li>Get the script:<pre class="code">Invoke-WebRequest -Uri "https://raw.githubusercontent.com/ryaan-race/WebApp/claude/project-thread-5dggm7/deploy/enroll-device.ps1" -OutFile "enroll-device.ps1"</pre></li>
        <li>Create a token on <a href="#/enrollment">Enrollment</a>, then run:<pre class="code">powershell -ExecutionPolicy Bypass -File .\\enroll-device.ps1 -Token "&lt;TOKEN&gt;"</pre></li>
      </ol>
      <h2 style="margin-top:22px">Manual method (macOS or Linux)</h2>
      <p class="muted">For macOS or Linux, or if the script can't run. Run these from the platform-tools folder with the phone connected and no accounts on it.</p>
      <ol class="steps">
        <li>Confirm the phone is connected — it should list one device as <code>device</code>:<pre class="code">adb devices</pre></li>
        <li>Install the agent and confirm it is present:<pre class="code">adb install -r mdm-agent.apk
adb shell pm list packages | findstr webapp</pre></li>
        <li>Set the device owner:<pre class="code">adb shell dpm set-device-owner ${esc(comp)}</pre>
          If it fails with "Invalid component…" because setup is already complete, clear the flags, set the owner, then restore them:<pre class="code">adb shell settings put global device_provisioned 0
adb shell settings put secure user_setup_complete 0
adb shell dpm set-device-owner ${esc(comp)}
adb shell settings put global device_provisioned 1
adb shell settings put secure user_setup_complete 1</pre></li>
        <li>Open the <b>Device Management</b> app on the phone, enter the server URL <code>${esc(server)}</code> and the enrollment code, and tap <b>Enroll</b>.</li>
      </ol>
    </div>`;
});

// ---------- device-use policy (admin only): staff policy reference, printable ----------
on('/devicepolicy', async view => {
  if (!isAdmin()) { view.innerHTML = '<div class="panel empty">The device-use policy is available to admins only.</div>'; return; }
  const it = (await api('/api/settings')).itContact || {};
  const contact = [it.name, it.phone, it.email].filter(Boolean).map(esc).join(', ');
  view.innerHTML = `<div class="page-head"><div><h1>Device-use policy</h1><div class="sub no-print">Company device-use policy for staff — print or save as PDF to hand out</div><div class="sub print-only">Prime Fixel · Printed on ${new Date().toLocaleDateString([], { day: 'numeric', month: 'long', year: 'numeric' })}</div></div>
      <button class="primary" id="printpol">Print / Save as PDF</button></div>
    <div class="panel doc">
      <p>This policy applies to every company-owned Android phone that <b>Prime Fixel</b> issues for work and manages with the Prime Shield console. By using a company device you agree to it; it does not apply to your personal phone. These devices are provided for work — reasonable personal use is allowed unless your manager says otherwise, but the device, its contents and its activity remain company property.</p>

      <h2>What the company manages and can see</h2>
      <p>To keep devices secure and supported, IT can:</p>
      <ul>
        <li>See device details: model, serial/IMEI, Android and security-patch level, battery and storage, network, and whether encryption and a screen lock are on.</li>
        <li>See the list of installed apps, and how much time apps are used (foreground time only).</li>
        <li>See how much mobile and Wi-Fi data the phone uses each day (totals only, not which sites or apps).</li>
        <li>Add shared work contacts to the phone's address book.</li>
        <li>Receive the help requests and SOS alerts you send from the phone. An SOS includes the phone's location.</li>
        <li>See the device's location, and get an alert if it leaves an assigned area.</li>
        <li>Enforce security rules: require a screen lock, control Wi-Fi, block or install specific apps, and run the device in single-app (kiosk) mode where needed.</li>
        <li>Act remotely when needed: lock, ring, send a message, reboot, reset the passcode, or wipe the device.</li>
        <li>View the screen for remote support — only with your on-screen consent, and the device shows a visible indicator the whole time.</li>
      </ul>

      <h2>What the company does not access</h2>
      <p>Prime Shield is a management tool, not surveillance. The company does <b>not</b>:</p>
      <ul>
        <li>Read the content of your messages — WhatsApp, SMS, email, or any chat or social app.</li>
        <li>Read or copy your own contacts.</li>
        <li>Listen to or record calls, or read your call history.</li>
        <li>Take photos, video or audio from the device.</li>
        <li>Take hidden screenshots, or watch your screen without the on-screen consent and indicator described above.</li>
      </ul>
      <p>If any of these ever became necessary for a specific, lawful reason, you would be told first.</p>

      <h2>Your responsibilities</h2>
      <ul>
        <li>Keep a screen lock (PIN, pattern or biometric) on at all times.</li>
        <li>Install updates when prompted; do not root, jailbreak, or try to remove the management profile.</li>
        <li>Use the device lawfully and in line with company conduct rules; do not install apps IT has blocked.</li>
        <li>Keep the device physically safe, and do not lend it to anyone outside the company.</li>
        <li>Do not store illegal content or use the device to harass others.</li>
        <li>Keep any personal data backed up elsewhere — a remote wipe removes everything on the device.</li>
      </ul>

      <h2>Lost or stolen device</h2>
      <p>Report a lost or stolen device to <b>${contact || 'your IT team'}</b> <b>immediately</b>.${contact ? '' : ' <a class="no-print" href="#/settings?s=company">Add the IT contact</a>'} The sooner it is reported, the sooner it can be protected.</p>
      <p>IT may lock the device, put it in lost mode with an on-screen message and location tracking, or wipe it to protect company data. A wipe erases everything on the device, including anything personal, so keep personal data backed up elsewhere.</p>

      <h2>Leaving the company or returning a device</h2>
      <p>When you leave Prime Fixel, change roles, or are asked to return a device, hand it back in working order with its charger and accessories. Before returning it, remove your personal accounts and back up any personal data. IT will wipe the device and remove it from management.</p>

      <div class="keep-together"><h2>Acknowledgement</h2>
      <p>I have read and understood the Prime Fixel Company Device-Use Policy. I understand what the company manages and can see on this device, what it does not access, and my responsibilities — including that the device may be locked or wiped to protect company data.</p>
      <div class="sign"><span>Name</span><i></i><span>Signature</span><i></i><span>Date</span><i></i><span>Device model / serial</span><i></i></div></div>
    </div>`;
  $('#printpol')?.addEventListener('click', () => window.print());
});

// ---------- approvals (admin only): second-admin sign-off on risky actions ----------
on('/approvals', async view => {
  if (!isAdmin()) { view.innerHTML = '<div class="panel empty">Approvals are available to admins only.</div>'; return; }
  const me = state.me.username;
  const draw = async () => {
    const rows = await api('/api/approvals');
    refreshApprovalCount();
    if (location.hash !== '#/approvals') return;
    view.querySelector('#ap-list').innerHTML = rows.length ? rows.map(a => {
      const mine = a.requestedBy === me;
      const label = a.kind === 'broadcast' ? 'Broadcast a message' : (COMMAND_LABELS[a.commandType] || a.commandType || 'Action').replace(/ sent$/, '');
      return `<div class="list-row top">
        <span class="ic ${/wipe|erase/i.test(label) ? 'bad' : 'warn'}">${ICONS.alerts}</span>
        <span class="lr-main"><b>${esc(label)} · ${esc(a.target || '')}</b>
          <small>${a.reason ? esc(a.reason) + ' · ' : ''}Requested by ${esc(a.requestedBy)} · ${dt(a.requestedAt)}</small></span>
        <span style="display:flex;gap:8px;align-items:center;margin-left:auto">${mine
          ? `<span class="badge warn">Waiting for another admin</span><button class="ghost" data-cancel="${a.id}">Cancel</button>`
          : `<button class="ghost" data-decline="${a.id}">Decline</button><button class="primary" data-approve="${a.id}">Approve</button>`}</span>
      </div>`;
    }).join('') : '<p class="empty">Nothing is waiting for approval.</p>';
  };
  view.innerHTML = `<div class="page-head"><div><h1>Approvals</h1><div class="sub">Risky actions wait here until a second admin approves them</div></div></div>
    <div class="notice info">When second-admin approval is on, an erase, a remove-management, or a broadcast is held here until a different admin approves it. You can't approve your own request. Turn this on or off in <a href="#/settings?s=security">Settings → Security</a>.</div>
    <div class="panel list" id="ap-list"></div>`;
  state.liveRefresh = draw;
  await draw();
  view.addEventListener('click', async e => {
    const ap = e.target.closest('[data-approve]'), dc = e.target.closest('[data-decline]'), cn = e.target.closest('[data-cancel]');
    try {
      if (ap) { await api(`/api/approvals/${ap.dataset.approve}/approve`, { method: 'POST' }); toast('Approved and sent'); }
      else if (dc) {
        const ok = await modal({ title: 'Decline this request', body: `<label class="field"><span>Reason (optional)</span><input id="dcr" placeholder="Why you're declining"></label>`,
          actions: [{ label: 'Keep it' }, { label: 'Decline', cls: 'danger', handler: m => api(`/api/approvals/${dc.dataset.decline}/decline`, { method: 'POST', body: { reason: $('#dcr', m).value } }) }] });
        if (!ok) return; toast('Declined');
      }
      else if (cn) { await api(`/api/approvals/${cn.dataset.cancel}/cancel`, { method: 'POST' }); toast('Cancelled'); }
      else return;
      await draw();
    } catch (err) { toast(err.message || 'Could not do that', true); }
  });
});

// ---------- Feature 6: staff help requests ----------
on('/help', async view => {
  if (!can('alerts.view')) { view.innerHTML = '<div class="panel empty">You don\'t have access to help requests.</div>'; return; }
  let showAll = false;
  const draw = async () => {
    const rows = await api(`/api/help-requests${showAll ? '?all=true' : ''}`);
    refreshHelpCount();
    if (!location.hash.startsWith('#/help')) return;
    const list = view.querySelector('#help-list');
    if (!list) return;
    list.innerHTML = rows.length ? rows.map(h => {
      const done = !!h.resolvedAt;
      const who = h.ownerName || h.deviceName || 'A device';
      return `<div class="list-row top">
        <span class="ic ${done ? 'ok' : 'warn'}">${ICONS.support}</span>
        <span class="lr-main"><b>${esc(h.category)}${done ? '' : ''}</b>
          <small>${esc(who)}${h.deviceName && h.ownerName ? ' · ' + esc(h.deviceName) : ''} · ${dt(h.createdAt)}${done ? ` · resolved by ${esc(h.resolvedBy || '')} ${ago(h.resolvedAt).toLowerCase()}` : ''}</small>
          ${h.message ? `<div class="help-msg">${esc(h.message)}</div>` : ''}</span>
        <span style="display:flex;gap:8px;align-items:center;margin-left:auto">
          <a class="ghost small" href="#/devices/${h.deviceId}">Open device</a>
          ${can('alerts.ack') ? (done
            ? `<button class="ghost small" data-reopen="${h.id}">Reopen</button>`
            : `<button class="primary small" data-resolve="${h.id}">Mark done</button>`) : ''}</span>
      </div>`;
    }).join('') : `<p class="empty">${showAll ? 'No help requests yet.' : 'No open help requests. Staff can ask for help from the agent app on their phone.'}</p>`;
  };
  view.innerHTML = `${pageHead('Help requests', 'Requests staff raised from the agent app on their phones', `<label class="switch-inline"><input type="checkbox" id="help-all"> <span>Show resolved</span></label>`)}
    <div class="panel list" id="help-list"></div>`;
  $('#help-all').addEventListener('change', e => { showAll = e.target.checked; draw().catch(fail); });
  state.liveRefresh = draw;
  await draw();
  view.addEventListener('click', async e => {
    const rs = e.target.closest('[data-resolve]'), ro = e.target.closest('[data-reopen]');
    try {
      if (rs) { await api(`/api/help-requests/${rs.dataset.resolve}/resolve`, { method: 'POST' }); toast('Marked done'); }
      else if (ro) { await api(`/api/help-requests/${ro.dataset.reopen}/reopen`, { method: 'POST' }); toast('Reopened'); }
      else return;
      await draw();
    } catch (err) { toast(err.message || 'Could not do that', true); }
  });
});

// ---------- Feature 12: shared work contacts ----------
on('/contacts', async view => {
  if (!isAdmin()) { view.innerHTML = '<div class="panel empty">Work contacts are managed by admins only.</div>'; return; }
  const form = async (c) => {
    const edit = !!c;
    const ok = await modal({
      title: edit ? 'Edit contact' : 'Add work contact',
      body: `<label class="field"><span>Name</span><input id="wc-name" value="${edit ? esc(c.name) : ''}" placeholder="e.g. IT Help Desk"></label>
        <label class="field"><span>Phone</span><input id="wc-phone" value="${edit ? esc(c.phone) : ''}" placeholder="e.g. +91 98765 43210"></label>
        <label class="field"><span>Title / role (optional)</span><input id="wc-title" value="${edit && c.title ? esc(c.title) : ''}" placeholder="e.g. Support"></label>
        <label class="field"><span>Email (optional)</span><input id="wc-email" type="email" value="${edit && c.email ? esc(c.email) : ''}" placeholder="e.g. help@primefixel.com"></label>`,
      actions: [{ label: 'Cancel' }, {
        label: edit ? 'Save' : 'Add', cls: 'primary', keepOpen: true, handler: async (m) => {
          const body = { name: $('#wc-name', m).value.trim(), phone: $('#wc-phone', m).value.trim(), title: $('#wc-title', m).value.trim(), email: $('#wc-email', m).value.trim() };
          if (!body.name || !body.phone) { toast('Name and phone are required', true); return false; }
          await api(edit ? `/api/work-contacts/${c.id}` : '/api/work-contacts', { method: edit ? 'PUT' : 'POST', body });
          return true;
        }
      }]
    });
    if (ok) { toast(edit ? 'Saved' : 'Added'); draw(); }
  };
  const draw = async () => {
    const rows = await api('/api/work-contacts');
    const list = view.querySelector('#wc-list');
    if (!list) return;
    list.innerHTML = rows.length ? `<table class="cardtable"><thead><tr><th>Name</th><th>Phone</th><th>Email</th><th></th></tr></thead><tbody>
      ${rows.map(c => `<tr><td><b>${esc(c.name)}</b>${c.title ? `<div class="sub">${esc(c.title)}</div>` : ''}</td>
        <td class="mono">${esc(c.phone)}</td><td>${c.email ? esc(c.email) : '<span class="muted">—</span>'}</td>
        <td style="text-align:right;white-space:nowrap"><button class="ghost small" data-edit="${c.id}">Edit</button> <button class="ghost small" data-del="${c.id}">Remove</button></td></tr>`).join('')}
      </tbody></table>` : '<p class="empty">No work contacts yet. Add the numbers your staff should have — IT, their manager, support — and they appear in every managed phone\'s address book.</p>';
  };
  view.innerHTML = `${pageHead('Work contacts', 'Shared contacts pushed to every managed phone\'s address book', '<button class="primary" id="wc-add">Add contact</button>')}
    <div class="notice info">These contacts are added to each phone automatically on its next check-in. Removing one here removes it from the phones too. The agent never reads staff members' own contacts.</div>
    <div class="panel flush" id="wc-list"></div>`;
  $('#wc-add').addEventListener('click', () => form(null));
  await draw();
  view.addEventListener('click', async e => {
    const ed = e.target.closest('[data-edit]'), dl = e.target.closest('[data-del]');
    if (ed) { const rows = await api('/api/work-contacts'); form(rows.find(c => c.id == ed.dataset.edit)); }
    else if (dl) {
      if (!await confirmDialog('Remove contact', 'Remove this contact from every managed phone?', 'Remove')) return;
      try { await api(`/api/work-contacts/${dl.dataset.del}`, { method: 'DELETE' }); toast('Removed'); draw(); } catch (err) { fail(err); }
    }
  });
});

// ---------- overview ----------
// The checks behind the "Needs attention" list. Devices uses the same keys as ?status= filters.
const ATTENTION = [
  ['lost', 'Lost mode is on', 'bad', 'geofence', d => d.lostMode],
  ['rooted', 'Rooted or tampered', 'bad', 'root', d => d.isRooted],
  ['noncompliant', 'Not compliant', 'warn', 'compliance', d => !d.compliant],
  ['lowbattery', 'Low battery, under 20%', 'warn', 'battery', d => d.batteryLevel != null && d.batteryLevel < 20 && !d.charging],
  ['lowstorage', 'Low storage, under 10% free', 'warn', 'storage', d => d.storageTotal > 0 && d.storageFree * 10 < d.storageTotal]
];
const ALERT_TONE = { critical: 'bad', warning: 'warn', info: '' };
const alertIcon = a => /root|tamper/i.test(a.title) ? ICONS.root : /^(entered|left) |lost|locat/i.test(a.title) ? ICONS.geofence : /enroll/i.test(a.title) ? ICONS.devices
  : /\bsim\b/i.test(a.title) ? ICONS.sim : /compliant|patch|passcode|encrypt/i.test(a.title) ? ICONS.compliance : ICONS.alerts;

// ---------- overview charts (plain HTML, coloured by the theme tokens) ----------
/** The fleet as steps from left to right. Each step counts only phones that passed the one before. */
function fleetFlow(f) {
  const steps = [['managed', 'Managed', 'devices', 'Phones in the console', '#/devices', ''], ['seen', 'In touch', 'sync', 'Checked in within 24 hours', '#/devices?status=offline', 'not in touch'],
    ['policy', 'Rules applied', 'policies', 'Have the newest policy', '#/devices', 'waiting for rules'], ['compliant', 'Compliant', 'compliance', 'Break no rule', '#/devices?status=noncompliant', 'not compliant'],
    ['clear', 'All clear', 'check', 'Need no attention', '#/devices', 'to look at']];
  const share = k => f.managed ? f[k] / f.managed : 0, pct = k => Math.round(share(k) * 100);
  const drops = steps.map(([k], i) => i ? f[steps[i - 1][0]] - f[k] : 0), worst = drops.indexOf(Math.max(...drops));
  // One piece of the band per step: it starts as wide as the step before and narrows to its own share. Amber marks what falls away.
  const piece = (k, i, down) => {
    const w = n => Math.max(1.5, n * 46), from = w(i ? share(steps[i - 1][0]) : share(k)), to = w(share(k)), at = (x, y) => down ? `${50 + y} ${x}` : `${x} ${50 + y}`;
    const side = (h0, h1) => `M${at(0, -h0)} C${at(22, -h0)} ${at(22, -h1)} ${at(44, -h1)} L${at(100.5, -h1)} L${at(100.5, h1)} L${at(44, h1)} C${at(22, h1)} ${at(22, h0)} ${at(0, h0)} Z`, id = `hf${down ? 'v' : 'h'}${i}`;
    const grad = (n, c) => `<linearGradient id="${id}${n}" x1="0" y1="0" ${down ? 'x2="0" y2="1"' : 'x2="1" y2="0"'}>${c}</linearGradient>`;
    return `<svg class="${down ? 'hf-v' : 'hf-h'}" viewBox="0 0 100 100" preserveAspectRatio="none" aria-hidden="true"><defs>${grad('a', `<stop offset="0" class="hf-c${i}"/><stop offset="1" class="hf-c${i + 1}"/>`)}${grad('b', '<stop offset="0" class="hf-lost"/><stop offset=".8" class="hf-lost" stop-opacity="0"/>')}</defs>
      ${drops[i] ? `<path fill="url(#${id}b)" d="${side(from, from)}"/>` : ''}<path fill="url(#${id}a)" d="${side(from, to)}"/></svg>`;
  };
  const note = !drops[worst] ? 'No phone falls out on the way' : `Biggest drop: ${drops[worst]} ${steps[worst][5]}`;
  return `<div class="panel flow-panel"><div class="panel-head"><div><h2>Fleet health flow</h2><small class="muted">${f.clear === f.managed ? 'Every phone is all clear' : `${f.clear} of ${f.managed} phones are all clear`}</small></div>
      <span class="badge ${drops[worst] ? 'warn' : 'ok'}">${note}</span></div>
    <ol class="hf">${steps.map(([k, label, ic, hint, href, lost], i) => `<li><a href="${href}">
      <span class="hf-top"><span class="ic">${ICONS[ic]}</span><strong>${label}</strong><small>${hint}</small></span><b class="hf-num">${f[k]}</b>
      <span class="hf-band">${piece(k, i)}${piece(k, i, true)}<em>${pct(k)}%</em></span>
      <span class="hf-out ${drops[i] ? 'has' : ''}">${!i ? 'Start' : drops[i] ? `${drops[i]} ${lost}` : `${ICONS.check}All passed`}</span></a></li>`).join('')}</ol></div>`;
}
/** Stacked columns, one per day. `series` is [key, label, colour class], drawn from the bottom up. */
function columnChart(title, sub, days, series, empty) {
  const sum = d => series.reduce((n, [k]) => n + d[k], 0), top = Math.max(...days.map(sum)), total = days.reduce((n, d) => n + sum(d), 0);
  // A round number above the tallest column, with a whole number halfway.
  const max = [2, 4, 6, 10, 20, 30, 40, 60, 80, 100, 200, 300, 400, 600, 800, 1000].find(n => n >= top) || Math.ceil(top / 1000) * 1000;
  const name = (d, long) => new Date(d.day + 'T12:00:00').toLocaleDateString([], long ? { weekday: 'short', day: 'numeric', month: 'short' } : { day: 'numeric', month: 'short' });
  return `<div class="panel chart"><div class="panel-head"><div><h2>${title}</h2><small class="muted">${sub}</small></div><span class="chart-total"><b>${total}</b> total</span></div>
    ${total ? `<div class="chart-legend">${series.map(([, l, c]) => `<span><i class="${c}"></i>${l}</span>`).join('')}</div>
    <div class="cols" aria-hidden="true"><div class="cols-axis"><span>${max}</span><span>${max / 2}</span><span>0</span></div>
      <div class="cols-plot">${days.map((d, i) => `<div class="col ${i > days.length - 5 ? 'end' : i < 4 ? 'start' : ''}"><div class="col-stack" style="height:${sum(d) * 100 / max}%">${[...series].reverse().filter(([k]) => d[k]).map(([k, , c]) => `<i class="${c}" style="flex:${d[k]}"></i>`).join('')}</div>
        <div class="col-tip"><b>${name(d, true)}</b>${series.map(([k, l, c]) => `<span><i class="${c}"></i>${l}<em>${d[k]}</em></span>`).join('')}</div></div>`).join('')}</div>
      <div class="cols-days">${days.map((d, i) => `<span>${(days.length - 1 - i) % 4 ? '' : i === days.length - 1 ? 'Today' : name(d)}</span>`).join('')}</div></div>
    <details class="chart-table"><summary>Show as a table</summary><div class="table-wrap"><table><thead><tr><th>Day</th>${series.map(([, l]) => `<th>${l}</th>`).join('')}</tr></thead><tbody>${[...days].reverse().map(d => `<tr><td>${name(d, true)}</td>${series.map(([k]) => `<td>${d[k]}</td>`).join('')}</tr>`).join('')}</tbody></table></div></details>`
    : `<p class="empty">${empty}</p>`}</div>`;
}
function teamChart(devices) {
  const by = {}; devices.forEach(d => { const g = by[d.group || 'No group'] ||= { on: 0, off: 0 }; d.online ? g.on++ : g.off++; });
  const all = Object.entries(by).sort((a, b) => b[1].on + b[1].off - a[1].on - a[1].off), rows = all.slice(0, 6), rest = all.slice(6);
  if (rest.length) rows.push([`${rest.length} other groups`, rest.reduce((s, [, g]) => ({ on: s.on + g.on, off: s.off + g.off }), { on: 0, off: 0 })]);
  const max = Math.max(1, ...rows.map(([, g]) => g.on + g.off));
  return `<div class="panel chart"><div class="panel-head"><div><h2>Phones by group</h2><small class="muted">Online and offline now</small></div></div>
    <div class="chart-legend"><span><i class="c-ok"></i>Online</span><span><i class="c-rest"></i>Offline</span></div>
    <div class="hbars">${rows.map(([n, g]) => `<div class="hbar"><span class="hb-name" title="${esc(n)}">${esc(n)}</span><div class="hb-track"><div style="width:${(g.on + g.off) * 100 / max}%">${g.on ? `<i class="c-ok" style="flex:${g.on}"></i>` : ''}${g.off ? `<i class="c-rest" style="flex:${g.off}"></i>` : ''}</div></div><span class="hb-val">${g.on} of ${g.on + g.off} online</span></div>`).join('')}</div></div>`;
}
function batteryChart(devices) {
  const known = devices.filter(d => d.batteryLevel != null), bands = [['80 to 100%', 80, 101], ['60 to 79%', 60, 80], ['40 to 59%', 40, 60], ['20 to 39%', 20, 40], ['Under 20%', 0, 20]].map(([l, a, b]) => [l, known.filter(d => d.batteryLevel >= a && d.batteryLevel < b)]);
  const max = Math.max(1, ...bands.map(([, d]) => d.length));
  return `<div class="panel chart"><div class="panel-head"><div><h2>Battery levels</h2><small class="muted">${known.length ? `Average ${Math.round(known.reduce((n, d) => n + d.batteryLevel, 0) / known.length)}%, last report from each phone` : 'No reports yet'}</small></div></div>
    <div class="hbars">${bands.map(([l, d]) => `<div class="hbar"><span class="hb-name">${l}</span><div class="hb-track"><div style="width:${d.length * 100 / max}%">${d.length ? '<i class="c-info" style="flex:1"></i>' : ''}</div></div><span class="hb-val">${d.length} phone${d.length === 1 ? '' : 's'}</span></div>`).join('')}</div></div>`;
}

on('/overview', async view => {
  const draw = async () => {
    const [s, devices, t] = await Promise.all([api('/api/dashboard/summary'), api('/api/devices'), api(`/api/dashboard/trends?offset=${-new Date().getTimezoneOffset()}`)]);
    const bars = (rows, key, prefix = '') => {
      const max = Math.max(1, ...rows.map(r => r.count));
      return rows.length ? rows.map(r => `<div class="bar-row"><span title="${esc(r[key])}">${/^\d/.test(r[key]) ? prefix : ''}${esc(r[key])}</span><div class="track"><i style="width:${r.count * 100 / max}%"></i></div><span>${r.count}</span></div>`).join('')
        : '<p class="muted">No devices yet.</p>';
    };
    const total = s.total, pct = total ? Math.round(s.online * 100 / total) : 0;
    const issues = ATTENTION.map(([key, title, tone, ic, test]) => ({ key, title, tone, ic, hits: devices.filter(test) })).filter(x => x.hits.length);
    const names = hits => hits.length === 1 ? hits[0].name : hits.length === 2 ? `${hits[0].name} and ${hits[1].name}` : `${hits[0].name} and ${hits.length - 1} more`;
    const headline = !total ? 'No devices yet' : pct === 100 ? 'Every device is online' : pct >= 75 ? 'Most of the fleet is online' : pct ? `${s.offline} of ${total} devices are offline` : 'Every device is offline';
    const detail = !total ? 'Enroll your first phone to see its health here.'
      : `${s.online} of ${total} phone${total === 1 ? ' is' : 's are'} online. ${issues.length ? `${issues.length} kind${issues.length === 1 ? '' : 's'} of problem need${issues.length === 1 ? 's' : ''} your attention.` : 'Nothing needs your attention.'}`;
    view.innerHTML = `
      ${pageHead('Overview', `${esc(state.org)} fleet status, right now`, `<button id="take-tour">Take a tour</button>${allow('enrollment.manage', '<a class="btn primary" href="#/enrollment">+ Enroll a device</a>')}`)}
      <div class="hero">
        <div class="ring" style="background:conic-gradient(#39d79b 0 ${pct}%, rgba(255,255,255,.16) ${pct}% 100%)"><div class="in"><b>${total ? pct + '%' : '—'}</b><small>online</small></div></div>
        <div class="hero-txt"><h2>${headline}</h2><p>${detail}</p></div>
        <div class="hero-comp">
          <div class="comp-bar">${s.online ? `<span style="flex:${s.online};background:#39d79b"></span>` : ''}${s.offline ? `<span style="flex:${s.offline};background:#7484a3"></span>` : ''}</div>
          <div class="comp-legend"><span class="cl"><i style="background:#39d79b"></i>Online <b>${s.online}</b></span><span class="cl"><i style="background:#7484a3"></i>Offline <b>${s.offline}</b></span>
            <span class="cl">Instant push <b>${s.pushEnabled}/${total}</b></span><span class="cl">Kiosk <b>${s.kiosk}</b></span></div>
        </div>
      </div>
      <div class="kpis">
        ${kpi({ icon: ICONS.devices, value: total, label: `Managed devices${s.enrolledLast24h ? `, ${s.enrolledLast24h} new today` : ''}`, href: '#/devices' })}
        ${kpi({ icon: ICONS.compliance, tone: s.nonCompliant ? 'warn' : 'ok', value: total - s.nonCompliant, of: total, label: 'Compliant', href: s.nonCompliant || !can('compliance.view') ? '#/devices?status=noncompliant' : '#/compliance' })}
        ${allow('alerts.view', kpi({ icon: ICONS.alerts, tone: s.openAlerts ? 'warn' : 'ok', value: s.openAlerts, label: 'Open alerts', href: '#/alerts' }))}
        ${kpi({ icon: ICONS.sync, value: s.pendingCommands, label: 'Pending commands' })}
      </div>
      ${total ? fleetFlow(t.flow) + `<div class="grid ${can('alerts.view') ? 'cols-2' : ''}">
        ${can('alerts.view') ? columnChart('Alerts', 'Last 14 days', t.days, [['info', 'Info', 'c-info'], ['warning', 'Warning', 'c-warn'], ['critical', 'Critical', 'c-bad']], 'No alerts in the last 14 days.') : ''}
        ${columnChart('Actions sent to phones', 'Last 14 days', t.days, [['done', 'Done', 'c-info'], ['waiting', 'Waiting', 'c-rest'], ['failed', 'Failed', 'c-bad']], 'No actions in the last 14 days.')}
      </div>
      <div class="grid cols-2">${teamChart(devices)}${batteryChart(devices)}</div>` : ''}
      <div class="grid ${can('alerts.view') ? 'cols-main' : ''}">
        <div class="panel list"><div class="panel-head"><h2>Needs attention</h2><a href="#/devices">View devices</a></div>
          ${issues.map(x => listRow({ icon: ICONS[x.ic], tone: x.tone, title: x.title, sub: esc(names(x.hits)),
            right: `<span class="lr-num">${x.hits.length}</span>${ICONS.right}`, href: x.hits.length === 1 ? `#/devices/${x.hits[0].id}` : `#/devices?status=${x.key}` })).join('')
            || `<p class="empty">${total ? 'All clear. No device needs attention.' : 'Nothing to show until a phone is enrolled.'}</p>`}</div>
        ${can('alerts.view') ? `<div class="panel list"><div class="panel-head"><h2>Recent alerts</h2><a href="#/alerts">All alerts</a></div>
          ${s.recentAlerts.slice(0, 5).map(a => { const d = devices.find(x => x.id === a.deviceId); return listRow({ icon: alertIcon(a), tone: ALERT_TONE[a.severity] || '', title: esc(a.title), sub: esc(d ? d.name : a.severity),
            right: `<time>${ago(a.at)}</time>`, href: d ? `#/devices/${d.id}` : '#/alerts' }); }).join('') || '<p class="empty">No alerts.</p>'}</div>` : ''}
      </div>
      <div class="grid ${s.recentActivity.length ? 'cols-3' : 'cols-2'}">
        <div class="panel"><h2>Android versions</h2><div class="bars">${bars(s.byAndroidVersion, 'version', 'Android ')}</div></div>
        <div class="panel"><h2>Models</h2><div class="bars">${bars(s.byModel, 'model')}</div></div>
        ${s.recentActivity.length ? `<div class="panel list"><div class="panel-head"><h2>Admin activity</h2><a href="#/audit">Audit log</a></div>
          ${s.recentActivity.slice(0, 4).map(a => `<div class="list-row"><span class="lr-main"><b>${esc(a.action)}</b><small>${esc(a.actor)}${a.target ? ` · ${esc(a.target)}` : ''}</small></span><time>${ago(a.at)}</time></div>`).join('')}</div>` : ''}
      </div>`;
    $('#take-tour').addEventListener('click', () => startTour());
  };
  await draw();
  autoRefresh(draw);
});

// ---------- demo access: logins for the client demo ----------
const DEMO_TIMES = [[1, '1 hour'], [4, '4 hours'], [24, '1 day'], [72, '3 days'], [168, '7 days'], [336, '14 days'], [720, '30 days']];
const demoTimeSelect = (id, chosen) => `<select id="${id}">${DEMO_TIMES.map(([h, l]) => `<option value="${h}" ${h === chosen ? 'selected' : ''}>${l}</option>`).join('')}</select>`;
function timeLeft(iso) {
  const m = Math.round((new Date(iso) - Date.now()) / 6e4); if (m <= 0) return 'Ended';
  return m < 60 ? `${m} min left` : m < 2880 ? `${Math.round(m / 60)} h left` : `${Math.round(m / 1440)} days left`;
}
on('/demo-access', async view => {
  if (!isAdmin()) { view.innerHTML = '<div class="panel empty">Demo access is managed by admins only.</div>'; return; }
  const link = location.origin + '/demo';
  let rows = [];
  // The password is stored scrambled, so this is the only moment it can be shown.
  const showLogin = (d, password) => {
    const text = `Prime Shield demo\n${link}\nUsername: ${d.username}\nPassword: ${password}\nWorks until: ${dt(d.expiresAt)}`;
    return modal({ title: `Login for ${d.name}`, body: `<div class="notice warn">Copy this now. The password cannot be shown again.</div>
      <dl class="kv demo-kv"><dt>Link</dt><dd>${esc(link)}</dd><dt>Username</dt><dd><code>${esc(d.username)}</code></dd><dt>Password</dt><dd><code>${esc(password)}</code></dd><dt>Works until</dt><dd>${dt(d.expiresAt)}</dd></dl>`,
      actions: [{ label: 'Close' }, { label: 'Copy message for the client', cls: 'primary', keepOpen: true, handler: async () => { try { await navigator.clipboard.writeText(text); toast('Copied. Paste it in WhatsApp or email.'); } catch { toast('Could not copy. Select the text instead.', true); } return false; } }] });
  };
  const draw = async () => {
    rows = await api('/api/demo-access');
    const list = view.querySelector('#da-list'); if (!list) return;
    const badge = { active: '<span class="badge ok">Active</span>', expired: '<span class="badge">Ended</span>', stopped: '<span class="badge bad">Stopped</span>' };
    list.innerHTML = rows.length ? `<table class="cardtable"><thead><tr><th>Client</th><th>Status</th><th>Time</th><th>Last sign-in</th><th></th></tr></thead><tbody>${rows.map(d => `<tr>
      <td><b>${esc(d.name)}</b><div class="sub mono">${esc(d.username)}</div></td><td>${badge[d.status]}</td>
      <td>${d.status === 'active' ? timeLeft(d.expiresAt) : '—'}<div class="sub">${d.status === 'expired' ? 'Ended' : 'Until'} ${dt(d.expiresAt)}</div></td>
      <td>${d.lastLoginAt ? ago(d.lastLoginAt) : 'Never'}<div class="sub">${d.loginCount} sign-in${d.loginCount === 1 ? '' : 's'}</div></td>
      <td class="btn-row"><button class="small" data-more="${d.id}">Give more time</button><button class="small" data-pass="${d.id}">New password</button>${d.status === 'active' ? `<button class="small danger" data-stop="${d.id}">Stop</button>` : `<button class="small danger" data-del="${d.id}">Delete</button>`}</td></tr>`).join('')}</tbody></table>`
      : '<p class="empty">No demo logins yet. Create one for each client who wants to try Prime Shield.</p>';
  };
  view.innerHTML = `${pageHead('Demo access', 'Let a client try Prime Shield for a limited time', `<a class="btn" href="/demo" target="_blank" rel="noopener">Open the demo</a><button class="primary" id="da-new">+ New demo login</button>`)}
    <div class="notice info">A demo login opens only the demo at <b>${esc(link)}</b>, which shows a made-up company. It can never open this console or reach your phones. When the time ends, the demo closes by itself.</div>
    <div class="panel flush" id="da-list"></div>`;
  $('#da-new').addEventListener('click', async () => {
    let made = null;
    const p = modal({ title: 'New demo login', body: `<label class="field"><span>Client name</span><input id="da-name" maxlength="80" placeholder="e.g. Sunrise Traders"></label>
      <label class="field"><span>Username</span><input id="da-user" maxlength="40" autocapitalize="none" autocomplete="off" spellcheck="false" placeholder="e.g. sunrise"></label>
      <label class="field"><span>Password (optional)</span><input id="da-pass" autocomplete="off" spellcheck="false" placeholder="Leave empty to create a strong one"></label>
      <label class="field"><span>Works for</span>${demoTimeSelect('da-hours', 24)}</label>`,
      actions: [{ label: 'Cancel' }, { label: 'Create login', cls: 'primary', keepOpen: true, handler: async m => {
        made = await api('/api/demo-access', { method: 'POST', body: { name: $('#da-name', m).value, username: $('#da-user', m).value, password: $('#da-pass', m).value, hours: +$('#da-hours', m).value } }); return true;
      } }] });
    let typed = false;
    $('#da-user').addEventListener('input', () => { typed = true; });
    $('#da-name').addEventListener('input', e => { if (!typed) $('#da-user').value = e.target.value.toLowerCase().normalize('NFKD').replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '').slice(0, 24); });
    await p; if (made) { await draw(); showLogin(made.login, made.password); }
  });
  view.addEventListener('click', async e => {
    const b = e.target.closest('button'); if (!b) return;
    const { more, pass, stop, del } = b.dataset, d = rows.find(x => x.id === +(more || pass || stop || del)); if (!d) return;
    try {
      if (more) { if (!await modal({ title: `More time for ${d.name}`, body: `<label class="field"><span>Add</span>${demoTimeSelect('da-add', 24)}</label><p class="muted">${d.status === 'active' ? 'The time is added to what is left.' : 'The login starts working again now, with the same password.'}</p>`, actions: [{ label: 'Cancel' }, { label: 'Add time', cls: 'primary', handler: m => api(`/api/demo-access/${d.id}/extend`, { method: 'POST', body: { hours: +$('#da-add', m).value } }) }] })) return; toast('Time added'); }
      else if (pass) { if (!await confirmDialog('New password', `Create a new password for ${esc(d.name)}? The old one stops working at once.`, 'Create', false)) return; const r = await api(`/api/demo-access/${d.id}/password`, { method: 'POST' }); await draw(); return showLogin(r.login, r.password); }
      else if (stop) { if (!await confirmDialog('Stop demo access', `Close the demo for ${esc(d.name)} now?`, 'Stop', true)) return; await api(`/api/demo-access/${d.id}/stop`, { method: 'POST' }); toast('Stopped'); }
      else { if (!await confirmDialog('Delete demo login', `Delete the login for ${esc(d.name)}?`, 'Delete', true)) return; await api(`/api/demo-access/${d.id}`, { method: 'DELETE' }); toast('Deleted'); }
      await draw();
    } catch (err) { fail(err); }
  });
  await draw();
});

// ---------- devices ----------
on('/devices', async (view, params) => {
  const [groups, policies, tags] = await Promise.all([api('/api/devices/groups'), can('policies.assign') ? api('/api/policies') : [], api('/api/devices/tags')]);
  let status = params.get('status') || '';
  const FILTERS = [['', 'All', () => true], ['online', 'Online', d => d.online], ['offline', 'Offline', d => !d.online],
    ...ATTENTION.map(([k, , , , test]) => [k, { lost: 'Lost mode', rooted: 'Rooted', noncompliant: 'Not compliant', lowbattery: 'Low battery', lowstorage: 'Low storage' }[k], test])];
  view.innerHTML = `
    ${pageHead('Devices', '<span id="dev-count">Loading…</span>', `${adminOnly('<button class="ghost" id="clear-demo" hidden>Remove demo devices</button><button id="add-demo" title="Add a realistic sample device to explore the console">+ Demo device</button>')}${allow('enrollment.manage', '<a class="btn primary" href="#/enrollment">+ Enroll a device</a>')}`)}
    <div class="panel flush">
      <div class="tabs in-panel" id="status" role="group" aria-label="Filter by status"></div>
      <div class="toolbar">
        <input type="search" id="q" aria-label="Search devices" placeholder="Search name, serial, IMEI, model…" value="${esc(params.get('search') || '')}">
        <select id="group" aria-label="Group"><option value="">All groups</option>${groups.map(g => `<option>${esc(g)}</option>`).join('')}</select>
        ${tags.length ? `<select id="tag" aria-label="Tag"><option value="">All tags</option>${tags.map(t => `<option>${esc(t)}</option>`).join('')}</select>` : ''}
      </div>
      <div class="bulkbar" id="bulk" hidden></div>
      <div class="table-wrap"><table class="cardtable devtable"><thead><tr>${bulkOnly('<th style="width:30px"><input type="checkbox" id="all" aria-label="Select all devices"></th>')}<th>Device</th><th>Status</th><th>Battery</th><th class="c-storage">Storage</th><th class="c-policy">Policy</th><th class="c-android">Android</th><th>Last seen</th></tr></thead>
      <tbody id="rows">${skelRows(bulkOnly('x') ? 8 : 7, 6)}</tbody></table></div>
    </div>`;
  const selected = new Set();
  let devices = [];
  const load = async () => {
    // Statuses are filtered here rather than on the server, so every tab can show its count.
    const qs = new URLSearchParams({ search: $('#q').value, status: status === 'retired' ? 'retired' : '', group: $('#group').value, tag: ($('#tag') ? $('#tag').value : '') });
    const found = await api('/api/devices?' + qs);
    if (!$('#rows')) return;
    const retired = status === 'retired', filter = FILTERS.find(f => f[0] === status) || FILTERS[0];
    devices = retired ? found : found.filter(filter[2]);
    // Rare states get a tab only while a device is in them (or while selected).
    const shown = FILTERS.map(([k, l, test]) => [k, l, retired ? null : found.filter(test).length]).filter(([k, , c]) => ['', 'online', 'offline', 'noncompliant'].includes(k) || c || k === status);
    $('#status').innerHTML = [...shown, ['retired', 'Retired', retired ? found.length : null]].map(([k, l, c]) =>
      `<button type="button" data-status="${k}" class="${k === status ? 'active' : ''}" aria-pressed="${k === status}">${l}${c != null ? `<span>${c}</span>` : ''}</button>`).join('');
    $('#dev-count').textContent = `${devices.length} device${devices.length === 1 ? '' : 's'}`;
    $('#rows').innerHTML = devices.map(d => `<tr class="click" data-id="${d.id}">
      ${bulkOnly(`<td class="selcell"><input type="checkbox" class="sel" value="${d.id}" aria-label="Select ${esc(d.name)}" ${selected.has(d.id) ? 'checked' : ''}></td>`)}
      <td class="primary"><div class="dev"><span class="ic">${ICONS.devices}</span><div><b>${esc(d.name)}</b> ${d.isDemo ? '<span class="badge" title="Sample device, not a real phone">Demo</span>' : ''}<div class="sub">${esc([d.manufacturer, d.model].filter(Boolean).join(' '))}${d.group ? ' · ' + esc(d.group) : ''}${d.ownerName ? ' · ' + esc(d.ownerName) : ''}</div>${tagChips(d.tags)}</div></div></td>
      <td><div class="badges">${onlineBadge(d)} ${d.status === 'Active' && !d.compliant ? '<span class="badge warn">Not compliant</span>' : ''} ${d.kioskPackage ? '<span class="badge info">Kiosk</span>' : ''} ${riskBadges(d)}</div></td>
      <td>${battery(d)}</td><td class="c-storage">${storage(d)}</td><td class="c-policy">${esc(d.policyName || '—')}</td>
      <td class="c-android">${esc(d.androidVersion || '—')}</td><td>${ago(d.lastSeenAt)}</td></tr>`).join('')
      || `<tr><td colspan="8" class="empty">No devices match. ${allow('enrollment.manage', '<a href="#/enrollment">Enroll your first device</a>.')}</td></tr>`;
    $$('#rows tr.click').forEach(tr => tr.addEventListener('click', e => { if (!e.target.classList.contains('sel')) go('/devices/' + tr.dataset.id); }));
    $$('#rows .sel').forEach(cb => cb.addEventListener('change', () => { cb.checked ? selected.add(cb.value) : selected.delete(cb.value); drawBulk(); }));
    const clr = $('#clear-demo'); if (clr) clr.hidden = !devices.some(d => d.isDemo);
  };
  if ($('#add-demo')) $('#add-demo').addEventListener('click', async () => {
    const b = $('#add-demo'); b.disabled = true;
    try { const d = await api('/api/devices/demo', { method: 'POST' }); toast(`Added demo device: ${d.name}`); await load(); }
    catch (e) { fail(e); } finally { b.disabled = false; }
  });
  if ($('#clear-demo')) $('#clear-demo').addEventListener('click', async () => {
    if (!await confirmDialog('Remove demo devices', 'Delete every sample/demo device? Real enrolled devices are not affected.', 'Remove', true)) return;
    try { const r = await api('/api/devices/demo', { method: 'DELETE' }); toast(`Removed ${r.removed} demo device${r.removed === 1 ? '' : 's'}`); await load(); }
    catch (e) { fail(e); }
  });
  const drawBulk = () => {
    const bar = $('#bulk');
    bar.hidden = selected.size === 0;
    bar.innerHTML = `<b>${selected.size} selected</b>
      ${[['SYNC', 'Sync'], ['LOCK', 'Lock'], ['RING', 'Ring'], ['LOCATE', 'Locate'], ['MESSAGE', 'Message…'], ['REBOOT', 'Reboot'], ['INSTALL_APP', 'Install app…']]
        .filter(([c]) => can('broadcast.send') && maySend(c)).map(([c, l]) => `<button class="small" data-c="${c}">${l}</button>`).join('')}
      ${allow('policies.assign', '<button class="small" data-c="POLICY">Assign policy…</button>')}
      <button class="small ghost" data-c="CLEAR">Clear</button>`;
    $$('button', bar).forEach(b => b.addEventListener('click', () => bulk(b.dataset.c)));
  };
  const bulk = async type => {
    const ids = [...selected];
    if (type === 'CLEAR') { selected.clear(); drawBulk(); return load(); }
    if (type === 'POLICY') {
      const ok = await modal({
        title: `Assign policy to ${ids.length} devices`,
        body: `<label class="field"><span>Policy</span><select id="pol">${policies.map(p => `<option value="${p.id}">${esc(p.name)}</option>`).join('')}</select></label>`,
        actions: [{ label: 'Cancel' }, { label: 'Assign', cls: 'primary', handler: async m => {
          const policyId = +$('#pol', m).value;
          for (const id of ids) await api(`/api/devices/${id}`, { method: 'PATCH', body: { policyId } });
        } }]
      });
      if (ok) { toast('Policy assigned'); load(); }
      return;
    }
    const payload = await commandPayload(type);
    if (payload === null) return;
    if (type === 'REBOOT' && !await confirmDialog('Reboot devices', `Reboot ${ids.length} devices now?`, 'Reboot')) return;
    const r = await api('/api/commands/bulk', { method: 'POST', body: { deviceIds: ids, type, payload } });
    toast(`Queued for ${r.queued} devices`);
  };
  $('#all') && $('#all').addEventListener('change', e => { devices.forEach(d => e.target.checked ? selected.add(d.id) : selected.delete(d.id)); drawBulk(); load(); });
  let t; $('#q').addEventListener('input', () => { clearTimeout(t); t = setTimeout(load, 250); });
  $('#status').addEventListener('click', e => {
    const b = e.target.closest('[data-status]'); if (!b) return;
    status = b.dataset.status;
    history.replaceState(history.state, '', '#/devices' + (status ? '?status=' + status : ''));
    load().catch(fail);
  });
  $('#group').addEventListener('change', load);
  $('#tag') && $('#tag').addEventListener('change', load);
  await load();
  autoRefresh(load);
});

// ---------- fleet map ----------
// One live map of every device that has a recent location, colour-coded by status.
// Status priority (most urgent first): lost → not compliant → offline → online.
function fleetStatus(d) {
  if (d.lost) return { key: 'lost', label: 'Lost mode', css: 'bad' };
  if (!d.compliant) return { key: 'noncompliant', label: 'Not compliant', css: 'warn' };
  if (!d.online) return { key: 'offline', label: 'Offline', css: 'faint' };
  return { key: 'online', label: 'Online', css: 'ok' };
}
on('/map', async view => {
  const cvar = n => getComputedStyle(document.documentElement).getPropertyValue(n).trim() || n;
  const legend = [['online', 'Online'], ['noncompliant', 'Not compliant'], ['offline', 'Offline'], ['lost', 'Lost mode']];
  view.innerHTML = `
    <div class="page-head"><div><h1>Fleet map</h1><div class="sub" id="fleet-sub">Loading…</div></div></div>
    <div class="panel flush">
      <div class="map-legend" id="fleet-legend"></div>
      <div class="map tall" id="fleet-map"></div>
    </div>
    <p class="muted" id="fleet-empty" hidden style="padding:16px 2px">No devices have reported a location yet. Once a managed phone checks in with location enabled, it will appear here. You can also send a “Locate” command from a device page.</p>`;
  let map = null, layer = null, fitted = false;
  if (typeof L !== 'undefined') {
    map = L.map($('#fleet-map'), { zoomControl: true }).setView([20, 78], 4);
    L.tileLayer('https://{s}.tile.openstreetmap.org/{z}/{x}/{y}.png', { maxZoom: 19, attribution: '© OpenStreetMap' }).addTo(map);
    setTimeout(() => map && map.invalidateSize(), 50);
  } else {
    $('#fleet-map').innerHTML = '<p class="muted" style="padding:16px">Map library did not load.</p>';
  }
  const draw = async () => {
    const devices = await api('/api/devices/map');
    if (!$('#fleet-map')) return;
    const c = { lost: cvar('--bad'), noncompliant: cvar('--warn'), offline: cvar('--faint'), online: cvar('--ok') };
    const counts = { lost: 0, noncompliant: 0, offline: 0, online: 0 };
    devices.forEach(d => counts[fleetStatus(d).key]++);
    $('#fleet-sub').textContent = `${devices.length} device${devices.length === 1 ? '' : 's'} with a known location · ${state.org}`;
    $('#fleet-legend').innerHTML = legend.map(([k, l]) => `<span class="lg"><i style="background:${c[k]}"></i>${l} <b>${counts[k]}</b></span>`).join('');
    $('#fleet-empty').hidden = devices.length > 0;
    if (!map) return;
    if (layer) map.removeLayer(layer);
    layer = L.layerGroup().addTo(map);
    const pts = [];
    devices.forEach(d => {
      const st = fleetStatus(d), latlng = [d.lat, d.lng];
      pts.push(latlng);
      L.circleMarker(latlng, { radius: 8, color: '#fff', weight: 2, fillColor: c[st.key], fillOpacity: 0.95 })
        .addTo(layer)
        .bindPopup(`<b>${esc(d.name)}</b><br><span style="color:${c[st.key]}">●</span> ${st.label}<br>${esc([d.manufacturer, d.model].filter(Boolean).join(' ') || '—')}${d.group ? '<br>Group: ' + esc(d.group) : ''}${d.battery != null ? '<br>Battery: ' + d.battery + '%' : ''}${d.locationAt ? '<br><small>Seen ' + ago(d.locationAt) + '</small>' : ''}<br><a href="#/devices/${d.id}">Open device →</a>`);
    });
    if (pts.length && !fitted) { map.fitBounds(L.latLngBounds(pts).pad(0.25), { maxZoom: 15, animate: false }); fitted = true; }
  };
  await draw();
  autoRefresh(draw);
  state.cleanup = () => { if (map) { map.remove(); map = null; } };
});

/** Asks for the extra input some commands need. Returns the payload, or null if cancelled. */
async function commandPayload(type, device) {
  if (type === 'MESSAGE') {
    return modal({
      title: 'Send a message', body: `<label class="field"><span>Title</span><input id="mt" value="Message from IT"></label>
        <label class="field"><span>Message</span><textarea id="mx" rows="3" required></textarea></label>
        <label class="check"><input type="checkbox" id="mack"><span>Require acknowledgment<small>The message stays until the user taps "Acknowledge"; you'll see when they do.</small></span></label>`,
      actions: [{ label: 'Cancel' }, { label: 'Send', cls: 'primary', handler: m => {
        if (!$('#mx', m).value.trim()) { toast('Write a message', true); return false; }
        return { title: $('#mt', m).value, text: $('#mx', m).value, requireAck: $('#mack', m).checked };
      } }]
    });
  }
  if (type === 'RESET_PASSWORD') {
    return modal({
      title: 'Reset device passcode',
      body: `<p class="muted">Sets a new screen-lock PIN or password on the device. Leave empty to remove the passcode (only if the policy allows no passcode).</p>
        <label class="field"><span>New passcode</span><input id="pw" type="text" autocomplete="off"></label>
        <label class="check"><input type="checkbox" id="lk" checked><span>Lock the device right after</span></label>`,
      actions: [{ label: 'Cancel' }, { label: 'Reset passcode', cls: 'primary', handler: m => ({ password: $('#pw', m).value, lock: $('#lk', m).checked }) }]
    });
  }
  if (type === 'INSTALL_APP') {
    const apps = await api('/api/apps');
    if (!apps.length) { toast('Upload an APK on the Apps page first', true); return null; }
    return modal({
      title: 'Install an app', body: `<label class="field"><span>App from your catalog</span><select id="ap">${apps.map(a =>
        `<option value="${a.id}">${esc(a.name)} ${a.versionName ? esc(a.versionName) : ''} (${esc(a.packageName)})</option>`).join('')}</select>
        <small>Installed silently. Users cannot cancel it.</small></label>`,
      actions: [{ label: 'Cancel' }, { label: 'Install', cls: 'primary', handler: m => ({ appId: +$('#ap', m).value }) }]
    });
  }
  if (type === 'KIOSK_ON') {
    const apps = (device && device.installedApps || []).filter(a => !a.system || a.packageName.includes('chrome'));
    return modal({
      title: 'Turn on kiosk mode',
      body: `<p class="muted">Locks the device to the chosen app(s). Home, recents and notifications are blocked until kiosk mode is turned off. The primary app is the home screen; add more to let the user switch between them.</p>
        <label class="field"><span>Primary app</span>${apps.length ? `<select id="kp">${apps.map(a => `<option value="${esc(a.packageName)}">${esc(a.label || a.packageName)}</option>`).join('')}</select>`
          : '<input id="kp" placeholder="com.company.app">'}</label>
        <label class="field"><span>Additional apps (optional)</span><textarea id="kpx" rows="2" placeholder="com.android.chrome&#10;com.company.scanner"></textarea><small>One package name per line.</small></label>`,
      actions: [{ label: 'Cancel' }, { label: 'Start kiosk', cls: 'primary', handler: m => {
        const primary = $('#kp', m).value.trim();
        const extra = ($('#kpx', m).value || '').split(/\s+/).map(x => x.trim()).filter(Boolean);
        const packages = [primary, ...extra].filter(Boolean);
        return { packageName: primary, packages };
      } }]
    });
  }
  if (type === 'LOST_MODE_ON') {
    return modal({
      title: 'Turn on lost mode',
      body: `<p class="muted">Locks the phone to a full-screen message, keeps it from being used, and reports its location every minute until you turn lost mode off.</p>
        <label class="field"><span>Message on screen</span><textarea id="lm" rows="3">This device is lost. Please call the number below to return it.</textarea></label>
        <label class="field"><span>Contact phone number</span><input id="lp" placeholder="+91 …"></label>`,
      actions: [{ label: 'Cancel' }, { label: 'Turn on lost mode', cls: 'danger solid', handler: m => ({ message: $('#lm', m).value.trim(), phone: $('#lp', m).value.trim() }) }]
    });
  }
  if (type === 'RING') return { seconds: 30 };
  return {};
}

// ---------- device detail ----------
const COMMAND_LABELS = {
  SYNC: 'Sync now', LOCK: 'Lock screen', RING: 'Ring', LOCATE: 'Locate', MESSAGE: 'Send message', RESET_PASSWORD: 'Reset passcode',
  REBOOT: 'Reboot', INSTALL_APP: 'Install app', LOST_MODE_ON: 'Lost mode on', LOST_MODE_OFF: 'Lost mode off', UNINSTALL_APP: 'Uninstall app', HIDE_APP: 'Hide app', UNHIDE_APP: 'Unhide app',
  CLEAR_APP_DATA: 'Clear app data', KIOSK_ON: 'Kiosk on', KIOSK_OFF: 'Kiosk off', WIPE: 'Factory reset', RETIRE: 'Remove management', PUSH_FILE: 'Push file'
};
const statusBadge = s => `<span class="badge ${{ Succeeded: 'ok', Failed: 'bad', Pending: 'info', Sent: 'info' }[s] || ''}">${esc(s)}</span>`;

on('/devices/([0-9a-f-]+)', async (view, params, id) => {
  const tab = deviceTabOpen(params.get('tab')) ? params.get('tab') : 'overview';
  const policies = can('policies.assign') ? await api('/api/policies') : [];
  const draw = async () => {
    const d = await api('/api/devices/' + id);
    const active = d.status === 'Active';
    setCrumbs(['Devices', '#/devices'], d.name);
    const cmd = (c, ic, label, cls = '') => maySend(c) ? `<button class="${cls}" data-cmd="${c}">${ICONS[ic]}<span>${label}</span></button>` : '';
    const more = `${cmd('MESSAGE', 'message', 'Send message', 'mid-only')}${cmd('INSTALL_APP', 'apps', 'Install app', 'mid-only')}${cmd('RESET_PASSWORD', 'key', 'Reset passcode')}${cmd('REBOOT', 'sync', 'Reboot')}
      ${(d.kioskPackage ? cmd('KIOSK_OFF', 'system', 'Exit kiosk') : cmd('KIOSK_ON', 'system', 'Kiosk mode…'))}
      ${d.lostMode ? '' : cmd('LOST_MODE_ON', 'geofence', 'Lost mode…', 'danger sm-only')}${(`${cmd('RETIRE', 'close', 'Remove management', 'danger sm-only')}${cmd('WIPE', 'root', 'Factory reset', 'danger sm-only')}`)}`;
    view.innerHTML = `
      <div class="panel dev-head">
        <div class="dev-id"><span class="dev-ic">${ICONS.devices}</span>
          <div class="dev-name"><h1>${esc(d.name)} ${d.isDemo ? '<span class="badge" title="Sample device, not a real phone">Demo</span>' : ''}</h1>
            <div class="sub">${esc([[d.manufacturer, d.model].filter(Boolean).join(' '), d.group, `last seen ${ago(d.lastSeenAt).toLowerCase()}`].filter(Boolean).join(' · '))}</div>
            <div class="badges">${onlineBadge(d)}${active ? complianceBadge(d) : ''}${d.kioskPackage ? `<span class="badge info">Kiosk: ${esc(d.kioskPackage)}</span>` : ''}${riskBadges(d)}${d.pushEnabled ? '<span class="badge info" title="Commands arrive within seconds">Instant push</span>' : ''}</div></div>
          <div class="btn-row dev-tools">${popMenu(`<button data-pop aria-expanded="false">Diagnostics${ICONS.down}</button>`, `<button type="button" id="diagview">${ICONS.search}<span>View diagnostics</span></button><a href="/api/devices/${id}/diagnostics.json" download title="Download a full support snapshot">${ICONS.report}<span>Download file</span></a>`)}
            ${allowAny(['devices.edit', 'policies.assign'], '<button id="rename">Edit</button>')}</div></div>
        ${active && SENDABLE.some(maySend) ? `<div class="dev-acts">${cmd('SYNC', 'sync', 'Sync', 'primary')}${cmd('LOCK', 'lock', 'Lock')}${cmd('RING', 'alerts', 'Ring')}${cmd('LOCATE', 'geofence', 'Locate')}${cmd('MESSAGE', 'message', 'Message', 'wide-only')}${cmd('INSTALL_APP', 'apps', 'Install app', 'wide-only')}
          ${more.includes('<button') ? popMenu(`<button data-pop aria-expanded="false">${ICONS.more}<span>More</span></button>`, more, more.includes('class=""') ? '' : more.includes('mid-only') ? 'mid-only' : 'sm-only') : ''}
          <span class="spacer"></span>
          ${d.lostMode ? '' : cmd('LOST_MODE_ON', 'geofence', 'Lost mode', 'danger lg-only')}
          ${allow('cmd.wipe', popMenu(`<button class="danger" data-pop aria-expanded="false">Remove or reset${ICONS.down}</button>`, `${cmd('RETIRE', 'close', 'Remove management', 'danger')}${cmd('WIPE', 'root', 'Factory reset', 'danger')}`, 'lg-only end'))}
        </div>` : ''}
      </div>
      ${d.lostMode ? `<div class="notice bad"><b>Lost mode is on</b> since ${dt(d.lostModeSince)}. ${esc(d.lostModeMessage || '')}${d.lostModePhone ? ` · ${esc(d.lostModePhone)}` : ''}
        The phone reports its location every minute; see the Location tab. ${maySend('LOST_MODE_OFF') ? '<button class="small" data-cmd="LOST_MODE_OFF">Turn off lost mode</button>' : ''}</div>` : ''}
      ${d.simChanged ? `<div class="notice">The SIM card changed. Now: ${esc(d.simInfo || 'no SIM')}. ${allow('devices.edit', '<button class="small" id="accept-sim">Accept this SIM</button>')}</div>` : ''}
      ${d.isDemo && can('devices.delete') ? `<div class="notice">This is a <b>demo</b> device — sample data, not a real phone. <button class="small danger" id="delete">Delete demo device</button></div>` : ''}
      ${!d.isDemo && !active && can('devices.delete') ? `<div class="notice">This device is ${esc(d.status.toLowerCase())} and no longer checks in. <button class="small danger" id="delete">Delete record</button></div>` : ''}
      ${d.policyError ? `<div class="notice">The device reported a policy problem: ${esc(d.policyError)}</div>` : ''}
      <div class="tabs">${[['overview', 'Overview'], ['apps', `Apps${d.installedApps ? `<span>${d.installedApps.filter(a => !a.system).length}</span>` : ''}`], ['usage', 'Usage'], ['data', 'Data'], ['history', 'App history'], ['timeline', 'Timeline'], ['commands', 'Commands'], ['location', 'Location'], ['screen', 'Screen']].filter(([k]) => deviceTabOpen(k))
        .map(([k, l]) => `<a href="#/devices/${id}?tab=${k}" class="${k === tab ? 'active' : ''}">${l}</a>`).join('')}</div>
      <div id="tab"></div>`;
    $$('[data-cmd]', view).forEach(b => b.addEventListener('click', () => sendCommand(d, b.dataset.cmd, draw)));
    $('#diagview') && $('#diagview').addEventListener('click', () => viewDiagnostics(id));
    $('#rename') && $('#rename').addEventListener('click', () => editDevice(d, policies, draw));
    $('#accept-sim') && $('#accept-sim').addEventListener('click', async () => {
      try { await api(`/api/devices/${id}/accept-sim`, { method: 'POST' }); toast('SIM accepted'); draw(); } catch (e) { fail(e); }
    });
    $('#delete') && $('#delete').addEventListener('click', async () => {
      if (!await confirmDialog('Delete record', `Delete ${esc(d.name)} and its history from the console?`, 'Delete', true)) return;
      await api('/api/devices/' + id, { method: 'DELETE' }); toast('Deleted'); go('/devices');
    });
    showActiveTab(view);
    await TABS[tab]($('#tab'), d, draw);
  };
  await draw();
  autoRefresh(draw, 60000, (t, data) => t === 'policy' || data.id === id || data.deviceId === id);
});

async function sendCommand(d, type, after, payloadOverride) {
  try {
    if (type === 'WIPE') {
      const ok = await modal({
        title: 'Factory reset device',
        body: `<div class="notice">This erases <b>everything</b> on ${esc(d.name)} and cannot be undone. The device leaves management.</div>
          <label class="check"><input type="checkbox" id="frp"><span>Also erase SD card / external storage</span></label>
          <label class="field"><span>Type the device name to confirm</span><input id="cn" placeholder="${esc(d.name)}"></label>`,
        actions: [{ label: 'Cancel' }, { label: 'Factory reset', cls: 'danger solid', handler: m => {
          if ($('#cn', m).value.trim() !== d.name) { toast('The name does not match', true); return false; }
          return { wipeExternal: $('#frp', m).checked };
        } }]
      });
      if (!ok) return;
      payloadOverride = ok;
    }
    if (type === 'RETIRE' && !await confirmDialog('Remove management',
      `The agent removes all restrictions and gives up Device Owner on ${esc(d.name)}. Apps and data stay. To manage it again you must factory reset it and re-enroll.`, 'Remove management', true)) return;
    if (type === 'REBOOT' && !await confirmDialog('Reboot', `Reboot ${esc(d.name)} now?`, 'Reboot')) return;
    const payload = payloadOverride ?? await commandPayload(type, d);
    if (payload === null) return;
    const res = await api(`/api/devices/${d.id}/commands`, { method: 'POST', body: { type, payload } });
    if (res && res.pending) toast(`Sent for approval. Another admin must approve this ${(COMMAND_LABELS[type] || type).toLowerCase()} before it runs.`);
    else toast(`${COMMAND_LABELS[type] || type} sent. ${d.pushEnabled ? 'The device was woken by push.' : d.online ? 'The device should act within a minute.' : 'It runs when the device next checks in.'}`);
    after && after();
  } catch (e) { fail(e); }
}

async function editDevice(d, policies, after) {
  const edit = can('devices.edit'), assign = can('policies.assign');
  const ok = await modal({
    title: 'Edit device',
    body: `${edit ? `<label class="field"><span>Name</span><input id="n" value="${esc(d.name)}"></label>
      <label class="field"><span>Group</span><input id="g" value="${esc(d.group || '')}" placeholder="e.g. Warehouse, Sales"></label>
      <div class="grid cols-2">
        <label class="field"><span>Owner</span><input id="on" value="${esc(d.ownerName || '')}" placeholder="Person's name"></label>
        <label class="field"><span>Owner email</span><input id="oe" type="email" value="${esc(d.ownerEmail || '')}" placeholder="name@company.com"></label>
      </div>
      <label class="field"><span>Tags</span><input id="tg" value="${esc(d.tags || '')}" placeholder="Comma-separated, e.g. VIP, warehouse, loaner"></label>
` : ''}
      ${assign ? `<label class="field"><span>Policy</span><select id="p">${policies.map(p => `<option value="${p.id}" ${p.id === d.policyId ? 'selected' : ''}>${esc(p.name)}</option>`).join('')}</select></label>` : ''}
      ${edit ? `<label class="field"><span>Notes</span><textarea id="no" rows="3">${esc(d.notes || '')}</textarea></label>` : ''}`,
    actions: [{ label: 'Cancel' }, { label: 'Save', cls: 'primary', handler: m => api('/api/devices/' + d.id, {
      method: 'PATCH', body: { ...(assign ? { policyId: +$('#p', m).value } : {}), ...(edit ? { name: $('#n', m).value, group: $('#g', m).value, notes: $('#no', m).value,
        ownerName: $('#on', m).value, ownerEmail: $('#oe', m).value, tags: $('#tg', m).value } : {}) }
    }) }]
  });
  if (ok) { toast(ok.codeRevoked ? 'Saved. The self-service code was cancelled because the owner changed.' : 'Saved'); after(); }
}

async function loadHandovers(d) {
  const el = $('#handovers'); if (!el) return;
  try {
    const rows = await api(`/api/devices/${d.id}/handovers`);
    if (!$('#handovers')) return;
    el.innerHTML = `<div class="panel-head"><h2>Handover history</h2></div>${rows.length ? rows.map(h => listRow({
      icon: ICONS.user, tone: h.type === 'Issued' ? 'ok' : 'none',
      title: `${h.type === 'Issued' ? 'Issued to' : 'Returned by'} ${esc(h.person)}`,
      sub: [h.condition ? `“${esc(h.condition)}”` : '', esc(h.note || ''), h.by ? `by ${esc(h.by)}` : ''].filter(Boolean).join(' · '),
      right: `<time>${dtDate(h.at)}</time>`
    })).join('') : '<p class="muted" style="padding:0 20px 16px">No handovers recorded yet.</p>'}`;
  } catch { if ($('#handovers')) el.innerHTML = '<div class="panel-head"><h2>Handover history</h2></div><p class="muted" style="padding:0 20px 16px">Could not load.</p>'; }
}

async function editAsset(d, after) {
  const ok = await modal({
    title: 'Asset details',
    body: `<div class="grid cols-2">
        <label class="field"><span>Asset tag</span><input id="at" value="${esc(d.assetTag || '')}" placeholder="e.g. PF-0042"></label>
        <label class="field"><span>Price paid</span><input id="pp" value="${esc(d.purchasePrice || '')}" placeholder="e.g. ₹13,499"></label>
        <label class="field"><span>Purchase date</span><input id="pd" type="date" value="${isoDate(d.purchaseDate)}"></label>
        <label class="field"><span>Warranty until</span><input id="wu" type="date" value="${isoDate(d.warrantyUntil)}"></label>
      </div>
      <label class="field"><span>Condition at issue</span><input id="ic" value="${esc(d.issueCondition || '')}" placeholder="e.g. New, no marks"></label>`,
    actions: [{ label: 'Cancel' }, { label: 'Save', cls: 'primary', handler: m => api('/api/devices/' + d.id, {
      method: 'PATCH', body: { assetTag: $('#at', m).value, purchasePrice: $('#pp', m).value, purchaseDate: $('#pd', m).value, warrantyUntil: $('#wu', m).value, issueCondition: $('#ic', m).value }
    }) }]
  });
  if (ok) { toast('Saved'); after(); }
}

async function handoverModal(d, after) {
  const assigned = !!d.ownerName;
  const ok = await modal({
    title: 'Hand over or return',
    body: `${assigned ? `<p class="muted">Currently with <b>${esc(d.ownerName)}</b>.</p>` : ''}
      <label class="field"><span>Action</span><select id="ht">
        <option value="Issued">Issue to a person</option>
        <option value="Returned" ${assigned ? '' : 'disabled'}>Return from ${assigned ? esc(d.ownerName) : 'nobody'}</option>
      </select></label>
      <div id="hpwrap"><label class="field"><span>Person</span><input id="hp" placeholder="Staff member's name"></label></div>
      <label class="field"><span>Condition</span><input id="hc" placeholder="e.g. New, no marks" value="${esc(d.issueCondition || '')}"></label>
      <label class="field"><span>Note (optional)</span><input id="hn" placeholder="Anything worth recording"></label>`,
    onOpen: m => {
      const sync = () => { const ret = $('#ht', m).value === 'Returned'; $('#hpwrap', m).hidden = ret; if (ret) $('#hp', m).value = d.ownerName || ''; };
      $('#ht', m).addEventListener('change', sync); sync();
    },
    actions: [{ label: 'Cancel' }, { label: 'Save', cls: 'primary', handler: async m => {
      const type = $('#ht', m).value;
      const person = type === 'Returned' ? (d.ownerName || $('#hp', m).value) : $('#hp', m).value.trim();
      if (!person) { toast('Enter the person', true); return false; }
      await api(`/api/devices/${d.id}/handover`, { method: 'POST', body: { type, person, condition: $('#hc', m).value, note: $('#hn', m).value } });
      return true;
    } }]
  });
  if (ok) { toast('Recorded'); after(); }
}

/**
 * Leaflet map over free OpenStreetMap tiles (no API key). Returns a small controller so a live
 * view can keep moving the marker. Tracks are drawn newest-first (index 0 is the latest point).
 */
function makeMap(el, points, { follow = false } = {}) {
  if (typeof L === 'undefined') { el.innerHTML = '<p class="muted" style="padding:16px">Map library did not load.</p>'; return null; }
  const map = L.map(el, { zoomControl: true, attributionControl: true });
  L.tileLayer('https://{s}.tile.openstreetmap.org/{z}/{x}/{y}.png', {
    maxZoom: 19, attribution: '© OpenStreetMap'
  }).addTo(map);
  let marker = null, accuracy = null, trail = null;
  const api = {
    update(pts) {
      if (!pts || !pts.length) { map.setView([20, 0], 2); return; }
      const latest = pts[0];
      const latlng = [latest.latitude, latest.longitude];
      if (!marker) {
        marker = L.marker(latlng).addTo(map);
        map.setView(latlng, 16, { animate: false });
      } else {
        marker.setLatLng(latlng);
        if (follow) map.panTo(latlng);
      }
      marker.bindPopup(`${dt(latest.at)}<br>±${Math.round(latest.accuracy || 0)} m`);
      if (accuracy) map.removeLayer(accuracy);
      if (latest.accuracy) accuracy = L.circle(latlng, { radius: latest.accuracy, color: '#2563eb', weight: 1, fillOpacity: 0.08 }).addTo(map);
      if (trail) map.removeLayer(trail);
      if (pts.length > 1) trail = L.polyline(pts.map(p => [p.latitude, p.longitude]), { color: '#2563eb', weight: 2, opacity: 0.6 }).addTo(map);
    },
    fit(pts) {
      if (pts && pts.length > 1) map.fitBounds(L.latLngBounds(pts.map(p => [p.latitude, p.longitude])).pad(0.2), { animate: false });
    },
    destroy() { map.remove(); }
  };
  api.update(points);
  setTimeout(() => map._mapPane && map.invalidateSize(), 50);
  return api;
}
const APP_EVENT_LABEL = { INSTALLED: ['Installed', 'ok'], UNINSTALLED: ['Uninstalled', 'bad'], UPDATED: ['Updated', 'info'] };

function renderSelfService(d) {
  const el = $('#selfservice'); if (!el) return;
  const portalUrl = location.origin + '/portal';
  const code = d.portalCode;
  el.innerHTML = `<h2>Self-service portal</h2>
    <p class="muted">Give the device holder an access code so they can see this phone on a map, ring it, lock it, mark it lost or turn lost mode off from <a href="${esc(portalUrl)}" target="_blank" rel="noopener">${esc(portalUrl)}</a> — no login, and it can never erase the phone. Anyone with the code can do this, so share it only with the holder. The code is cancelled when the phone is erased, enrolled again or given a new owner.</p>
    ${code
      ? `<div class="kv-inline"><span class="muted">Access code</span> <code class="ss-code">${esc(code)}</code></div>
         <div class="btn-row"><button class="small" id="ss-copy">Copy link + code</button><button class="small" id="ss-regen">Regenerate</button><button class="small danger" id="ss-off">Turn off</button></div>`
      : `<div class="btn-row"><button id="ss-on">Create access code</button></div>`}`;
  const gen = async () => { try { const r = await api(`/api/devices/${d.id}/portal-code`, { method: 'POST' }); d.portalCode = r.portalCode; toast('Access code created'); renderSelfService(d); } catch (e) { fail(e); } };
  $('#ss-on') && $('#ss-on').addEventListener('click', gen);
  $('#ss-regen') && $('#ss-regen').addEventListener('click', async () => {
    if (!await confirmDialog('Regenerate code', 'The current code will stop working immediately.', 'Regenerate')) return; gen();
  });
  $('#ss-off') && $('#ss-off').addEventListener('click', async () => {
    if (!await confirmDialog('Turn off self-service', 'The access code will stop working.', 'Turn off', true)) return;
    try { await api(`/api/devices/${d.id}/portal-code`, { method: 'DELETE' }); d.portalCode = null; toast('Self-service turned off'); renderSelfService(d); } catch (e) { fail(e); }
  });
  $('#ss-copy') && $('#ss-copy').addEventListener('click', () => {
    navigator.clipboard?.writeText(`${portalUrl}  —  code: ${code}`).then(() => toast('Copied'), () => toast('Copy failed'));
  });
}

const TABS = {
  async overview(el, d, after) {
    const usedPct = d.storageTotal ? Math.round((d.storageTotal - d.storageFree) * 100 / d.storageTotal) : null;
    const patchDays = d.securityPatch ? Math.floor((Date.now() - new Date(d.securityPatch).getTime()) / 864e5) : null;
    const check = (ic, label, state3, sub) => listRow({ icon: ICONS[ic], tone: state3 == null ? 'none' : state3 ? 'ok' : 'bad', title: label, sub });
    const applied = d.policyId && d.policyApplied;
    el.innerHTML = `<div class="kpis">
        ${kpi({ icon: ICONS.battery, tone: d.batteryLevel == null ? '' : d.batteryLevel < 15 ? 'bad' : d.batteryLevel < 30 ? 'warn' : 'ok', value: d.batteryLevel == null ? '—' : d.batteryLevel + '%', label: d.charging ? 'Battery, charging' : 'Battery' })}
        ${kpi({ icon: ICONS.storage, tone: usedPct > 90 ? 'bad' : usedPct > 80 ? 'warn' : '', value: usedPct == null ? '—' : usedPct + '%', label: d.storageTotal ? `Storage used, ${bytes(d.storageFree)} free` : 'Storage used' })}
        ${kpi({ icon: ICONS.wifi, value: esc({ WIFI: 'Wi-Fi', MOBILE: 'Mobile' }[d.networkType] || d.networkType || '—'), label: esc(d.wifiSsid || 'Network') })}
        ${kpi({ icon: ICONS.policies, tone: applied ? 'ok' : 'warn', value: d.policyId ? `v${d.appliedPolicyVersion ?? 0}` : 'None', label: d.policyId ? (applied ? 'Policy applied' : `Policy v${d.policyVersion} pending`) : 'Policy' })}
      </div>
      <div class="grid ${can('location.view') ? 'cols-main' : ''}">
      ${can('location.view') ? `<div class="panel"><div class="panel-head"><h2>Last known location</h2>${d.latitude != null ? `<a href="#/devices/${d.id}?tab=location">Live tracking</a>` : ''}</div>${d.latitude != null
        ? `<div class="map" id="ov-map"></div><p class="muted">${d.latitude.toFixed(5)}, ${d.longitude.toFixed(5)} · ±${Math.round(d.locationAccuracy || 0)} m · ${ago(d.locationAt).toLowerCase()}
          · <a target="_blank" rel="noopener" href="https://www.google.com/maps?q=${d.latitude},${d.longitude}">Open in Google Maps</a></p>`
        : '<p class="muted">No location reported yet. Use Locate, or turn on location tracking in the policy.</p>'}</div>` : ''}
      <div class="panel list"><div class="panel-head"><h2>Security checks</h2>${complianceBadge(d)}</div>
        ${check('lock', 'Screen lock', d.isDeviceSecure, d.isDeviceSecure == null ? 'Not reported' : d.isDeviceSecure ? 'Set' : 'Not set')}
        ${check('key', 'Storage encryption', d.isEncrypted, d.isEncrypted == null ? 'Not reported' : d.isEncrypted ? 'Encrypted' : 'Not encrypted')}
        ${check('root', 'Root check', d.isRooted == null ? null : !d.isRooted, d.isRooted == null ? 'Not reported' : d.isRooted ? `Rooted. ${esc(d.rootReason || '')}` : 'Passed')}
        ${check('policies', 'Security patch', null, d.securityPatch ? `${esc(d.securityPatch)}${patchDays > 0 ? `, ${patchDays} days old` : ''}` : 'Not reported')}
        ${check('sim', 'SIM card', d.simInfo || d.simChanged ? !d.simChanged : null, esc(d.simInfo || 'No SIM reported') + (d.simChanged ? '. Changed since enrollment' : ''))}
      </div></div>
      ${allow('compliance.view', '<div class="panel" id="violations"><h2>Compliance rules</h2><p class="muted">Loading…</p></div>')}
      <div class="grid cols-2">
      <div class="panel"><h2>Device</h2><dl class="kv">
        <dt>Manufacturer</dt><dd>${esc(d.manufacturer || '—')}</dd><dt>Model</dt><dd>${esc(d.model || '—')}</dd>
        <dt>Serial number</dt><dd class="mono">${esc(d.serial || '—')}</dd><dt>IMEI</dt><dd class="mono">${esc(d.imei || '—')}</dd>
        <dt>Android</dt><dd>${esc(d.androidVersion || '—')} (API ${d.sdkInt || '?'})</dd>
        <dt>Memory</dt><dd>${bytes(d.ramTotal)}</dd><dt>Storage</dt><dd>${storage(d)} of ${bytes(d.storageTotal)}</dd>
        <dt>Battery</dt><dd>${battery(d)}${batteryHealthBadge(d)}</dd>
        <dt>IP address</dt><dd class="mono">${esc(d.ipAddress || '—')}</dd>
      </dl></div>
      <div class="panel"><h2>Management</h2><dl class="kv">
        <dt>Policy</dt><dd>${d.policyId ? `${can('policies.view') ? `<a href="#/policies/${d.policyId}">${esc(d.policyName)}</a>` : esc(d.policyName)} · v${d.appliedPolicyVersion} of v${d.policyVersion} applied` : '—'}</dd>
        <dt>Group</dt><dd>${esc(d.group || '—')}</dd>
        <dt>Owner</dt><dd>${d.ownerName || d.ownerEmail ? esc(d.ownerName || '') + (d.ownerEmail ? ` <a href="mailto:${esc(d.ownerEmail)}">${esc(d.ownerEmail)}</a>` : '') : '—'}</dd>
        <dt>Tags</dt><dd>${d.tags ? tagChips(d.tags) : '—'}</dd>
        ${d.notes ? `<dt>Notes</dt><dd>${esc(d.notes)}</dd>` : ''}
        <dt>Mode</dt><dd>${esc(d.managementMode || '—')}</dd><dt>Agent version</dt><dd>${esc(d.agentVersion || '—')}</dd>
        <dt>Enrolled</dt><dd>${dt(d.enrolledAt)}</dd>
        <dt>Check-in</dt><dd>Every ${d.checkInIntervalSeconds}s · last ${dt(d.lastSeenAt)}</dd>
        <dt>Push</dt><dd>${d.pushEnabled ? `<span class="badge ok">Registered</span> ${ago(d.fcmTokenAt)} ${isAdmin() ? `<button class="small" id="testpush" data-id="${d.id}">Send test push</button>` : ''}` : '<span class="badge">Not registered</span>'}</dd>
      </dl></div></div>
      <div class="grid cols-2">
      <div class="panel"><div class="panel-head"><h2>Ownership &amp; asset</h2>${allow('devices.edit', '<button class="small" id="edit-asset">Edit</button>')}</div>
        <dl class="kv">
          <dt>Assigned to</dt><dd>${d.ownerName ? esc(d.ownerName) + (d.assignedSince ? ` <span class="muted">· since ${dtDate(d.assignedSince)}</span>` : '') : '<span class="muted">Not assigned</span>'}</dd>
          <dt>Asset tag</dt><dd>${d.assetTag ? esc(d.assetTag) : '—'}</dd>
          <dt>Purchased</dt><dd>${d.purchaseDate ? dtDate(d.purchaseDate) : '—'}${d.purchasePrice ? ` · ${esc(d.purchasePrice)}` : ''}</dd>
          <dt>Warranty until</dt><dd>${d.warrantyUntil ? `${dtDate(d.warrantyUntil)} ${warrantyBadge(d.warrantyUntil)}` : '—'}</dd>
          <dt>Condition at issue</dt><dd>${d.issueCondition ? esc(d.issueCondition) : '—'}</dd>
        </dl>
        ${allow('devices.edit', `<div class="btn-row"><button class="small primary" id="handover">${ICONS.user}<span>Hand over / return</span></button></div>`)}
      </div>
      <div class="panel list" id="handovers"><div class="panel-head"><h2>Handover history</h2></div><p class="muted" style="padding:0 20px 16px">Loading…</p></div>
      </div>
      <div class="grid ${can('portal.manage') ? 'cols-2' : ''}">
      <div class="panel" id="battery-trend"><h2>Battery health</h2><p class="muted">Loading…</p></div>
      ${can('portal.manage') ? '<div class="panel" id="selfservice"><h2>Self-service portal</h2><p class="muted">Loading…</p></div>' : ''}</div>`;
    if (d.latitude != null && $('#ov-map')) makeMap($('#ov-map'), [{ latitude: d.latitude, longitude: d.longitude, accuracy: d.locationAccuracy, at: d.locationAt }]);
    $('#edit-asset') && $('#edit-asset').addEventListener('click', () => editAsset(d, after));
    $('#handover') && $('#handover').addEventListener('click', () => handoverModal(d, after));
    loadHandovers(d);
    loadBatteryTrend(d);
    if (can('portal.manage') && $('#selfservice')) renderSelfService(d);
    const tp = $('#testpush');
    if (tp) tp.addEventListener('click', async () => {
      tp.disabled = true; tp.textContent = 'Sending…';
      try { await api('/api/settings/firebase/test/' + tp.dataset.id, { method: 'POST' }); toast('Test push sent — the device should check in within seconds.'); }
      catch (e) { fail(e); } finally { tp.disabled = false; tp.textContent = 'Send test push'; }
    });
    if (!can('compliance.view')) return;
    const vs = await api(`/api/devices/${d.id}/violations`);
    const openV = vs.filter(v => !v.resolvedAt);
    $('#violations').innerHTML = `<h2>Compliance rules</h2>
      ${!d.policyApplied ? `<p><span class="badge warn">Policy</span> ${d.policyError ? esc(d.policyError) : 'The latest policy version has not been applied yet.'}</p>` : ''}
      ${openV.length ? `<table><thead><tr><th>Rule</th><th>Problem</th><th>Since</th><th>Action</th></tr></thead><tbody>${openV.map(v =>
        `<tr><td><b>${esc(v.ruleName)}</b></td><td>${esc(v.details)}</td><td>${ago(v.detectedAt)}</td><td>${v.actionTakenAt ? `Taken ${ago(v.actionTakenAt)}` : 'Pending'}</td></tr>`).join('')}</tbody></table>`
        : d.policyApplied ? '<p class="muted">No problems. The device meets every compliance rule.</p>' : ''}
      ${vs.length > openV.length ? `<p class="muted">${vs.length - openV.length} resolved issue(s) in history.</p>` : ''}`;
  },

  async apps(el, d, after) {
    const apps = d.installedApps || [];
    let showSystem = false;
    const draw = () => {
      const list = apps.filter(a => showSystem || !a.system);
      el.innerHTML = `<div class="panel flush"><div class="toolbar"><input type="search" id="aq" placeholder="Search apps">
        <label class="check"><input type="checkbox" id="sys" ${showSystem ? 'checked' : ''}><span>Show system apps</span></label>
        <span class="muted">${list.length} apps</span></div>
        <table><thead><tr><th>App</th><th>Version</th><th>State</th>${allowAny(['cmd.apps', 'cmd.kiosk'], '<th></th>')}</tr></thead><tbody>
        ${list.map(a => `<tr data-p="${esc(a.packageName)}" data-l="${esc((a.label || '').toLowerCase())}"><td><b>${esc(a.label || a.packageName)}</b><div class="sub mono">${esc(a.packageName)}</div></td>
          <td>${esc(a.versionName || '')} <span class="sub">(${a.versionCode})</span></td>
          <td>${a.hidden ? '<span class="badge warn">Hidden</span>' : ''} ${a.system ? '<span class="badge">System</span>' : ''}</td>
          ${allowAny(['cmd.apps', 'cmd.kiosk'], `<td class="btn-row" style="justify-content:flex-end">${a.packageName === 'com.webapp.mdmagent' ? '<span class="badge info">MDM agent</span>' : `
            ${allow('cmd.apps', `<button class="small" data-a="${a.hidden ? 'UNHIDE_APP' : 'HIDE_APP'}">${a.hidden ? 'Unhide' : 'Hide'}</button>`)}
            ${allow('cmd.apps', '<button class="small" data-a="CLEAR_APP_DATA">Clear data</button>')}
            ${allow('cmd.kiosk', '<button class="small" data-a="KIOSK_ON">Kiosk</button>')}
            ${a.system || !can('cmd.apps') ? '' : '<button class="small danger" data-a="UNINSTALL_APP">Uninstall</button>'}`}</td>`)}
          </tr>`).join('') || `<tr><td colspan="4" class="empty">${d.installedApps ? 'No apps.' : 'The device has not reported its apps yet.'}</td></tr>`}
        </tbody></table></div>`;
      $('#sys').addEventListener('change', e => { showSystem = e.target.checked; draw(); });
      $('#aq').addEventListener('input', e => $$('tbody tr[data-p]', el).forEach(tr =>
        tr.hidden = !(tr.dataset.p.includes(e.target.value.toLowerCase()) || tr.dataset.l.includes(e.target.value.toLowerCase()))));
      $$('[data-a]', el).forEach(b => b.addEventListener('click', async () => {
        const pkg = b.closest('tr').dataset.p, type = b.dataset.a;
        if (type === 'UNINSTALL_APP' && !await confirmDialog('Uninstall app', `Uninstall ${esc(pkg)} from ${esc(d.name)}?`, 'Uninstall', true)) return;
        if (type === 'CLEAR_APP_DATA' && !await confirmDialog('Clear app data', `Erase all data of ${esc(pkg)}?`, 'Clear data', true)) return;
        sendCommand(d, type, after, { packageName: pkg });
      }));
    };
    draw();
  },

  async commands(el, d, after) {
    const cmds = await api(`/api/devices/${d.id}/commands`);
    el.innerHTML = `<div class="panel flush"><table class="cardtable"><thead><tr><th>Command</th><th>Status</th><th>Result</th><th>By</th><th>Created</th><th>Completed</th><th></th></tr></thead><tbody>
      ${cmds.map(c => `<tr><td><b>${esc(COMMAND_LABELS[c.type] || c.type)}</b>${c.payload && c.payload.packageName ? `<div class="sub mono">${esc(c.payload.packageName)}</div>` : ''}${c.payload && c.payload.text ? `<div class="sub">${esc(c.payload.text)}</div>` : ''}</td>
        <td>${statusBadge(c.status)}</td><td class="sub">${esc(c.result || '')}${c.payload && c.payload.requireAck ? (c.acknowledgedAt ? ` <span class="badge ok" title="${dt(c.acknowledgedAt)}">Acknowledged ${esc(ago(c.acknowledgedAt))}</span>` : ' <span class="badge info">Awaiting acknowledgment</span>') : ''}</td><td>${esc(c.createdBy || '')}</td>
        <td>${dt(c.createdAt)}</td><td>${dt(c.completedAt)}</td>
        <td>${maySend(c.type) && (c.status === 'Pending' || c.status === 'Sent') ? `<button class="small" data-cancel="${c.id}">Cancel</button>` : ''}</td></tr>`).join('')
        || '<tr><td colspan="7" class="empty">No commands sent yet.</td></tr>'}</tbody></table></div>`;
    $$('[data-cancel]', el).forEach(b => b.addEventListener('click', async () => {
      try { await api(`/api/commands/${b.dataset.cancel}/cancel`, { method: 'POST' }); toast('Cancelled'); after(); } catch (e) { fail(e); }
    }));
  },

  async location(el, d, after) {
    let hours = 24, live = false, mapCtl = null, timer = null;
    el.innerHTML = `<div class="panel flush">
        <div class="toolbar">
          <select id="hours">${[[6, 'Last 6 hours'], [24, 'Last 24 hours'], [72, 'Last 3 days'], [168, 'Last week']].map(([v, l]) => `<option value="${v}" ${v === hours ? 'selected' : ''}>${l}</option>`).join('')}</select>
          ${maySend('LOCATE') ? '<button class="small" id="locate">Locate now</button>' : ''}
          <label class="check" style="padding:0"><input type="checkbox" id="livechk"><span>Live tracking</span></label>
          <span class="muted" id="locinfo"></span>
        </div>
        <div class="map tall" id="loc-map"></div>
      </div>
      <div class="panel flush"><table class="cardtable"><thead><tr><th>Time</th><th>Coordinates</th><th>Accuracy</th><th></th></tr></thead><tbody id="locrows"></tbody></table></div>`;
    const load = async (fit) => {
      const pts = await api(`/api/devices/${d.id}/locations?hours=${hours}`);
      if (!$('#loc-map')) return;
      if (!mapCtl) mapCtl = makeMap($('#loc-map'), pts, { follow: live });
      else mapCtl.update(pts);
      if (fit) mapCtl.fit(pts);
      $('#locinfo').textContent = pts.length ? `${pts.length} points · latest ${ago(pts[0].at)}` : 'No location history in this period.';
      $('#locrows').innerHTML = pts.map(p => `<tr><td>${dt(p.at)}</td><td class="mono">${p.latitude.toFixed(5)}, ${p.longitude.toFixed(5)}</td><td>±${Math.round(p.accuracy || 0)} m</td>
        <td><a target="_blank" rel="noopener" href="https://www.google.com/maps?q=${p.latitude},${p.longitude}">Map</a></td></tr>`).join('')
        || '<tr><td colspan="4" class="empty">No location history in this period.</td></tr>';
    };
    await load(true);
    $('#hours').addEventListener('change', e => { hours = +e.target.value; load(true); });
    $('#locate') && $('#locate').addEventListener('click', () => sendCommand(d, 'LOCATE', () => setTimeout(() => load(false), 2000)));
    $('#livechk').addEventListener('change', e => {
      live = e.target.checked;
      clearInterval(timer);
      // Stop the page's own 60 s redraw so it doesn't tear down the live map.
      if (live) { clearInterval(state.refreshTimer); state.liveRefresh = null; }
      // Live mode asks the phone to report its location every 20 s.
      if (live) {
        if (maySend('LOCATE')) api(`/api/devices/${d.id}/commands`, { method: 'POST', body: { type: 'LOCATE' } }).catch(() => {});
        timer = setInterval(() => {
          if (maySend('LOCATE')) api(`/api/devices/${d.id}/commands`, { method: 'POST', body: { type: 'LOCATE' } }).catch(() => {});
          load(false);
        }, 20000);
        toast('Live tracking on. The phone reports its location every 20 seconds.');
      }
    });
    state.cleanup = () => { clearInterval(timer); mapCtl && mapCtl.destroy(); };
  },

  async timeline(el, d) {
    const items = await api(`/api/devices/${d.id}/timeline`);
    const TONE = { ok: 'ok', bad: 'bad', warn: 'warn', info: '', muted: '' };
    const ICON = { command: 'bolt', alert: 'alerts', app: 'activity', geofence: 'geofence', compliance: 'alerts', handover: 'user' };
    el.innerHTML = `<div class="panel list">
      <div class="toolbar"><input type="search" id="tlq" placeholder="Filter the timeline…">
        <select id="tlf"><option value="">All events</option><option value="command">Commands</option><option value="alert">Alerts</option><option value="app">Apps</option><option value="handover">Handovers</option></select></div>
      <div id="tl-rows">${items.length ? items.map(it => `<div class="list-row top" data-kind="${it.kind}" data-text="${esc((it.title + ' ' + (it.sub || '')).toLowerCase())}">
        <span class="ic ${TONE[it.tone] || ''}">${ICONS[ICON[it.kind] || 'activity']}</span>
        <span class="lr-main"><b>${esc(it.title)}</b>${it.sub ? `<small>${esc(it.sub)}</small>` : ''}</span><time>${dt(it.at)}</time></div>`).join('')
        : '<p class="empty">Nothing has happened on this phone yet.</p>'}</div></div>`;
    const apply = () => { const q = $('#tlq').value.toLowerCase(), f = $('#tlf').value;
      $$('#tl-rows .list-row').forEach(r => r.hidden = (f && r.dataset.kind !== f) || (q && !r.dataset.text.includes(q))); };
    $('#tlq').addEventListener('input', apply); $('#tlf').addEventListener('change', apply);
  },

  async history(el, d) {
    const events = await api(`/api/devices/${d.id}/app-events`);
    el.innerHTML = `<div class="panel flush"><table class="cardtable"><thead><tr><th>When</th><th>Change</th><th>App</th><th>Version</th></tr></thead><tbody>
      ${events.map(e => { const [l, c] = APP_EVENT_LABEL[e.type] || [e.type, '']; return `<tr><td>${dt(e.at)}</td><td><span class="badge ${c}">${l}</span></td>
        <td><b>${esc(e.label || e.packageName)}</b><div class="sub mono">${esc(e.packageName)}</div>${e.system ? '<span class="badge">System</span>' : ''}</td><td>${esc(e.versionName || '')}</td></tr>`; }).join('')
        || '<tr><td colspan="4" class="empty">No app changes recorded yet. Changes are logged from the device\'s second check-in onward.</td></tr>'}</tbody></table></div>`;
  },

  async usage(el, d) {
    let days = 7;
    const render = async () => {
      const u = await api(`/api/devices/${d.id}/usage?days=${days}`);
      if (!$('#usage-body')) return;
      const max = u.apps.reduce((m, a) => Math.max(m, a.seconds), 0) || 1;
      const dmax = u.perDay.reduce((m, p) => Math.max(m, p.seconds), 0) || 1;
      const dayLbl = s => new Date(s + 'T00:00:00').toLocaleDateString(undefined, { weekday: 'short', day: 'numeric' });
      $('#usage-body').innerHTML = u.apps.length ? `
        <div class="tiles">
          <div class="tile"><div class="label">Screen time (${u.days}d)</div><div class="value">${dur(u.totalSeconds)}</div></div>
          <div class="tile"><div class="label">Apps used</div><div class="value">${u.apps.length}</div></div>
          <div class="tile"><div class="label">Daily average</div><div class="value">${dur(Math.round(u.totalSeconds / u.days))}</div></div>
        </div>
        <div class="panel"><h2>Per day</h2><div class="usage-days">${u.perDay.map(p => `<div class="uday"><div class="ubar" style="height:${Math.max(4, p.seconds * 100 / dmax)}%" title="${dur(p.seconds)}"></div><span>${dayLbl(p.day)}</span></div>`).join('')}</div></div>
        <div class="panel"><h2>Top apps</h2><div class="bars usage-bars">${u.apps.map(a => `<div class="bar-row"><span title="${esc(a.packageName)}">${esc(a.label)}</span><div class="track"><i style="width:${a.seconds * 100 / max}%"></i></div><span>${dur(a.seconds)}</span></div>`).join('')}</div></div>`
        : `<div class="panel"><div class="empty">No usage recorded yet. The device reports app usage on its next check-ins once <b>usage access</b> is granted to the agent (Settings → Special app access → Usage access on the phone, or during provisioning).</div></div>`;
    };
    el.innerHTML = `<div class="panel flush"><div class="toolbar">
        <select id="usage-days">${[[1, 'Today'], [7, 'Last 7 days'], [30, 'Last 30 days']].map(([v, l]) => `<option value="${v}" ${v === days ? 'selected' : ''}>${l}</option>`).join('')}</select>
        <span class="muted">Foreground time per app. No message content is collected.</span>
      </div></div>
      <div id="usage-body" class="tab-body"></div>`;
    $('#usage-days').addEventListener('change', e => { days = +e.target.value; render(); });
    await render();
  },

  // Feature 3: mobile vs Wi-Fi data totals per day. Byte counts only — never which sites or any content.
  async data(el, d) {
    let days = 14;
    const render = async () => {
      const u = await api(`/api/devices/${d.id}/data-usage?days=${days}`);
      if (!$('#data-body')) return;
      const total = r => (r.mobileBytes || 0) + (r.wifiBytes || 0);
      const dmax = u.perDay.reduce((m, p) => Math.max(m, total(p)), 0) || 1;
      const dayLbl = s => new Date(s + 'T00:00:00').toLocaleDateString(undefined, { weekday: 'short', day: 'numeric' });
      $('#data-body').innerHTML = u.perDay.length ? `
        <div class="tiles">
          <div class="tile"><div class="label">Mobile data (${u.days}d)</div><div class="value">${bytes(u.mobileBytes)}</div></div>
          <div class="tile"><div class="label">Wi-Fi data (${u.days}d)</div><div class="value">${bytes(u.wifiBytes)}</div></div>
          <div class="tile"><div class="label">Mobile daily average</div><div class="value">${bytes(Math.round(u.mobileBytes / u.days))}</div></div>
        </div>
        <div class="panel"><h2>Per day</h2>
          <div class="usage-days">${u.perDay.map(p => {
            const h = Math.max(4, total(p) * 100 / dmax), mobShare = total(p) ? (p.mobileBytes * 100 / total(p)) : 0;
            return `<div class="uday"><div class="ubar data-bar" style="height:${h}%" title="${dayLbl(p.day)} · Mobile ${bytes(p.mobileBytes)}, Wi-Fi ${bytes(p.wifiBytes)}"><i class="mob" style="height:${mobShare}%"></i></div><span>${dayLbl(p.day)}</span></div>`;
          }).join('')}</div>
          <p class="legend"><span class="key mob"></span> Mobile <span class="key wifi"></span> Wi-Fi</p>
        </div>`
        : `<div class="panel"><div class="empty">No data usage recorded yet. The phone reports mobile and Wi-Fi totals on its next check-ins once <b>usage access</b> is granted to the agent.</div></div>`;
    };
    el.innerHTML = `<div class="panel flush"><div class="toolbar">
        <select id="data-days">${[[7, 'Last 7 days'], [14, 'Last 14 days'], [30, 'Last 30 days']].map(([v, l]) => `<option value="${v}" ${v === days ? 'selected' : ''}>${l}</option>`).join('')}</select>
        <span class="muted">How much data this phone used. Totals only — no sites or content.</span>
      </div></div>
      <div id="data-body" class="tab-body"></div>`;
    $('#data-days').addEventListener('change', e => { days = +e.target.value; render(); });
    await render();
  },

  async screen(el, d) {
    if (!maySend('REMOTE_VIEW_ON')) { el.innerHTML = '<div class="panel"><div class="empty">You are not allowed to view device screens.</div></div>'; return; }
    let on = false, timer = null, lastUrl = null, misses = 0;
    el.innerHTML = `<div class="panel">
        <div class="notice"><b>Remote screen view is transparent.</b> When you start a session the phone asks its user to allow screen sharing, and Android shows a recording indicator the whole time. Nothing is captured silently, and no video is stored — this is a live view only.</div>
        <div class="toolbar">
          <button class="small primary" id="rv-start">Request screen view</button>
          <button class="small danger" id="rv-stop" style="display:none">Stop viewing</button>
          <span class="muted" id="rv-info">Not connected.</span>
        </div>
        <div class="screen-stage" id="rv-stage"><div class="screen-hint" id="rv-hint">Press <b>Request screen view</b>. The phone's user must approve the prompt before the screen appears.</div><img id="rv-img" alt="Device screen" style="display:none"></div>
      </div>`;
    const img = $('#rv-img'), hint = $('#rv-hint'), info = $('#rv-info');
    const setInfo = t => info.textContent = t;
    const poll = async () => {
      try {
        const r = await fetch(`/api/devices/${d.id}/screen`, { headers: { 'Accept': 'image/jpeg' }, cache: 'no-store' });
        if (r.status === 200) {
          const blob = await r.blob();
          const url = URL.createObjectURL(blob);
          img.src = url; img.style.display = ''; hint.style.display = 'none';
          if (lastUrl) URL.revokeObjectURL(lastUrl);
          lastUrl = url; misses = 0;
          setInfo('Live · updated ' + new Date().toLocaleTimeString());
        } else {
          misses++;
          if (misses > 2) { img.style.display = 'none'; hint.style.display = ''; hint.innerHTML = on ? 'Waiting for the phone. If it has been a while, the user may not have approved the prompt yet, or has stopped sharing.' : 'Not connected.'; setInfo(on ? 'Waiting for the phone…' : 'Not connected.'); }
        }
      } catch { setInfo('Connection problem.'); }
    };
    const start = () => { timer = setInterval(poll, 1500); poll(); };
    const stop = () => { clearInterval(timer); timer = null; };
    $('#rv-start').addEventListener('click', async () => {
      try {
        await api(`/api/devices/${d.id}/commands`, { method: 'POST', body: { type: 'REMOTE_VIEW_ON' } });
        on = true; misses = 0;
        // Stop the page's 60 s redraw so it doesn't tear down the live view while watching.
        clearInterval(state.refreshTimer); state.liveRefresh = null;
        $('#rv-start').style.display = 'none'; $('#rv-stop').style.display = '';
        hint.innerHTML = 'Request sent. Waiting for the phone\'s user to approve screen sharing…'; setInfo('Waiting for the phone…');
        if (!timer) start();
        toast('Screen view requested. The phone\'s user must approve it.');
      } catch (e) { fail(e); }
    });
    $('#rv-stop').addEventListener('click', async () => {
      on = false; stop();
      $('#rv-stop').style.display = 'none'; $('#rv-start').style.display = '';
      img.style.display = 'none'; hint.style.display = ''; hint.innerHTML = 'Stopped.'; setInfo('Stopped.');
      try { await api(`/api/devices/${d.id}/commands`, { method: 'POST', body: { type: 'REMOTE_VIEW_OFF' } }); } catch {}
    });
    // Stop the agent capturing when the admin navigates away.
    state.cleanup = () => { stop(); if (lastUrl) URL.revokeObjectURL(lastUrl); if (on) api(`/api/devices/${d.id}/commands`, { method: 'POST', body: { type: 'REMOTE_VIEW_OFF' } }).catch(() => {}); };
  }
};

// ---------- policies ----------
on('/policies', async view => {
  const list = await api('/api/policies');
  view.innerHTML = `<div class="page-head"><div><h1>Policies</h1><div class="sub">Rules every device on a policy must follow. Changes reach devices at their next check-in.</div></div>
    ${allow('policies.manage', '<a class="btn primary" href="#/policies/new">+ New policy</a>')}</div>
    <div class="panel flush"><table class="cardtable"><thead><tr><th>Name</th><th>Devices</th><th>Version</th><th>Highlights</th><th>Updated</th></tr></thead><tbody>
    ${list.map(p => {
      const s = p.settings, h = [];
      if (s.passwordComplexity !== 'none') h.push(`Passcode: ${s.passwordComplexity}`);
      if (s.cameraDisabled) h.push('No camera');
      { const kn = (s.kioskPackages && s.kioskPackages.length) || (s.kioskPackage ? 1 : 0); if (kn) h.push(kn > 1 ? `Kiosk (${kn} apps)` : 'Kiosk'); }
      if (s.factoryResetDisabled) h.push('No factory reset');
      if (s.requiredAppIds.length) h.push(`${s.requiredAppIds.length} required apps`);
      return `<tr class="click" data-id="${p.id}"><td><b>${esc(p.name)}</b> ${p.isDefault ? '<span class="badge info">Default</span>' : ''}<div class="sub">${esc(p.description || '')}</div></td>
        <td>${p.deviceCount}</td><td>v${p.version}</td><td class="sub">${esc(h.join(' · ') || 'No restrictions')}</td><td>${ago(p.updatedAt)}</td></tr>`;
    }).join('')}</tbody></table></div>`;
  $$('tr.click', view).forEach(tr => tr.addEventListener('click', () => go('/policies/' + tr.dataset.id)));
});

const RESTRICTION_GROUPS = [
  ['Device security', [
    ['factoryResetDisabled', 'Block factory reset from Settings', 'Recommended, so users cannot remove management.'],
    ['safeBootDisabled', 'Block safe mode boot', 'Safe mode would bypass the agent.'],
    ['debuggingDisabled', 'Block developer options and USB debugging', ''],
    ['addUserDisabled', 'Block adding users', ''],
    ['modifyAccountsDisabled', 'Block adding or removing accounts', ''],
    ['statusBarDisabled', 'Disable the status bar and notification shade', 'Common for kiosk devices.']]],
  ['Data protection', [
    ['cameraDisabled', 'Block camera', 'Disables all cameras.'],
    ['screenCaptureDisabled', 'Block screenshots and screen recording', ''],
    ['usbFileTransferDisabled', 'Block USB file transfer', 'Charging still works.'],
    ['mountPhysicalMediaDisabled', 'Block SD cards and USB storage', '']]],
  ['Apps', [
    ['installUnknownSourcesDisabled', 'Block installing apps from unknown sources', ''],
    ['uninstallAppsDisabled', 'Block uninstalling apps', ''],
    ['appsControlDisabled', 'Block changing app settings', 'Force stop and clear data.']]],
  ['Connectivity and calls', [
    ['configWifiDisabled', 'Block changing Wi-Fi settings', ''],
    ['bluetoothDisabled', 'Block Bluetooth', ''],
    ['outgoingCallsDisabled', 'Block outgoing calls', ''],
    ['smsDisabled', 'Block SMS', '']]]
];
const RESTRICTIONS = RESTRICTION_GROUPS.flatMap(g => g[1]);

on('/policies/(new|\\d+)', async (view, params, id) => {
  const isNew = id === 'new';
  const [policy, apps] = await Promise.all([
    isNew ? api('/api/policies/defaults').then(settings => ({ name: '', description: '', isDefault: false, settings })) : api('/api/policies/' + id),
    can('library.view') ? api('/api/apps') : []
  ]);
  const s = policy.settings, ro = can('policies.manage') ? '' : 'disabled';
  const num = (k, label, help, min, max) => `<label class="field"><span>${label}</span><input type="number" name="${k}" value="${s[k]}" min="${min}" max="${max}" ${ro}>${help ? `<small>${help}</small>` : ''}</label>`;
  const title = isNew ? 'New policy' : policy.name;
  setCrumbs(['Policies', '#/policies'], title);
  view.innerHTML = `
    ${pageHead(esc(title), isNew ? 'Name it, choose the rules, then save.' : `Version ${policy.version} · ${policy.deviceCount} device${policy.deviceCount === 1 ? '' : 's'}`, isNew ? '' : allow('policies.manage', `<button id="dup">Duplicate</button>${policy.isDefault ? '' : '<button class="danger" id="del">Delete</button>'}`))}
    <form id="pf" class="split">
    <div class="sec-nav" role="group" aria-label="Policy sections"></div>
    <div class="sec-body">
        <div class="panel" data-sec="general"><h2>General</h2>
          <label class="field"><span>Name</span><input name="name" value="${esc(policy.name)}" required ${ro}></label>
          <label class="field"><span>Description</span><input name="description" value="${esc(policy.description || '')}" ${ro}></label>
          <label class="check"><input type="checkbox" name="isDefault" ${policy.isDefault ? 'checked' : ''} ${ro}><span>Default policy<small>Used for devices enrolled without a specific policy.</small></span></label>
          <label class="field"><span>Lock screen message</span><input name="lockScreenMessage" value="${esc(s.lockScreenMessage || '')}" placeholder="Property of ${esc(state.org)}. If found call …" ${ro}></label>
        </div>
        <div class="panel" data-sec="passcode"><h2>Passcode</h2>
          <label class="field"><span>Required screen lock</span><select name="passwordComplexity" ${ro}>
            ${[['none', 'Not required'], ['low', 'Low: pattern or simple PIN'], ['medium', 'Medium: PIN without repeats (4+), or password'], ['high', 'High: PIN 8+ or password 6+']]
              .map(([v, l]) => `<option value="${v}" ${s.passwordComplexity === v ? 'selected' : ''}>${l}</option>`).join('')}</select></label>
          ${num('minPasswordLength', 'Minimum length', 'Applies on Android 11 and older; newer versions use the complexity level.', 0, 16)}
          ${num('maxFailedPasswordsForWipe', 'Wrong attempts before factory reset', '0 means never wipe.', 0, 100)}
          ${num('screenLockTimeoutSeconds', 'Auto-lock after (seconds)', '0 lets the user choose.', 0, 86400)}
          <label class="field"><span>Agent app open PIN</span><input name="agentPasscode" value="${esc(s.agentPasscode || '')}" placeholder="Leave blank for no lock" ${ro}><small>If set, the holder must enter this PIN to open the Device Management app's screen. The app stays visible and managed; this just protects its controls.</small></label>
        </div>
        <div class="panel" data-sec="apps"><h2>Apps and kiosk</h2>
          <label class="field"><span>Required apps</span>
            ${apps.length ? apps.map(a => `<label class="check"><input type="checkbox" name="req" value="${a.id}" ${s.requiredAppIds.includes(a.id) ? 'checked' : ''} ${ro}><span>${esc(a.name)} <small class="mono">${esc(a.packageName)}</small></span></label>`).join('')
              : '<small>Upload APKs on the <a href="#/apps">Apps</a> page to require them here.</small>'}
            <small>Installed silently and reinstalled if removed.</small></label>
          <label class="field"><span>Blocked apps</span><textarea name="blockedPackages" rows="3" placeholder="com.facebook.katana" ${ro}>${esc(s.blockedPackages.join('\n'))}</textarea><small>One package name per line. These apps are hidden.</small></label>
          <label class="field"><span>Kiosk apps</span><textarea name="kioskPackages" rows="3" placeholder="com.example.pos&#10;com.android.chrome" ${ro}>${esc((s.kioskPackages && s.kioskPackages.length ? s.kioskPackages : (s.kioskPackage ? [s.kioskPackage] : [])).join('\n'))}</textarea><small>One package name per line. The device is locked to these apps — the first is the primary (home) app. Leave empty for normal use.</small></label>
        </div>
        <div class="grid cols-2" data-sec="restrictions">${RESTRICTION_GROUPS.map(([g, items]) => `<div class="panel"><h2>${g}</h2>${items.map(([k, l, h]) =>
          `<label class="switch-row"><span><b>${l}</b>${h ? `<small>${h}</small>` : ''}</span><input type="checkbox" class="switch" name="${k}" ${s[k] ? 'checked' : ''} ${ro}></label>`).join('')}</div>`).join('')}</div>
        <div class="panel" data-sec="updates"><h2>System updates</h2>
          <label class="field"><span>OS update policy</span><select name="systemUpdatePolicy" ${ro}>
            ${[['default', 'Device default'], ['automatic', 'Install automatically'], ['windowed', 'Install during a maintenance window'], ['postpone', 'Postpone for 30 days']]
              .map(([v, l]) => `<option value="${v}" ${s.systemUpdatePolicy === v ? 'selected' : ''}>${l}</option>`).join('')}</select></label>
          <div class="grid cols-2">${num('systemUpdateWindowStartMinutes', 'Window start (minutes after midnight)', '', 0, 1439)}${num('systemUpdateWindowEndMinutes', 'Window end', '', 0, 1439)}</div>
        </div>
        <div class="panel" data-sec="reporting"><h2>Reporting</h2>
          ${num('checkInIntervalSeconds', 'Check-in every (seconds)', 'How fast commands reach the device. 60 is a good balance with battery.', 15, 3600)}
          <label class="check"><input type="checkbox" name="locationTracking" ${s.locationTracking ? 'checked' : ''} ${ro}><span>Track location<small>The device reports its location and Location is forced on.</small></span></label>
          ${num('locationIntervalMinutes', 'Location every (minutes)', '', 1, 1440)}
          <label class="check"><input type="checkbox" name="workingHoursEnabled" ${s.workingHoursEnabled ? 'checked' : ''} ${ro}><span>Only track location during working hours<small>Outside these hours the phone stops reporting its location, so staff aren't tracked on their own time. On-demand Locate and lost mode still work.</small></span></label>
          <div class="grid cols-2">
            <label class="field"><span>Work starts</span><input type="time" name="workStart" value="${minToHHMM(s.workingHoursStart ?? 540)}" ${ro}></label>
            <label class="field"><span>Work ends</span><input type="time" name="workEnd" value="${minToHHMM(s.workingHoursEnd ?? 1080)}" ${ro}></label>
          </div>
          <label class="field"><span>Working days</span><div class="day-row">${['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat'].map((d, i) =>
            `<label class="daychk"><input type="checkbox" name="wday" value="${i}" ${(s.workingDays || [1, 2, 3, 4, 5]).includes(i) ? 'checked' : ''} ${ro}>${d}</label>`).join('')}</div></label>
        </div>
        <div class="panel" data-sec="theft"><h2>Theft protection</h2>
          <label class="switch-row"><span><b>Auto-protect if the SIM is swapped</b><small>A swapped SIM is a strong sign a phone was taken. When this is on, the phone is automatically locked, put in lost mode and asked for its location, and IT gets a critical alert — instead of only a warning.</small></span><input type="checkbox" class="switch" name="theftProtection" ${s.theftProtection ? 'checked' : ''} ${ro}></label>
        </div>
        <div class="panel" data-sec="wifi"><h2>Wi-Fi networks</h2>
          <div id="wifi"></div>${allow('policies.manage', '<button type="button" class="small" id="addwifi">+ Add network</button>')}
        </div>
        <div class="panel" data-sec="certs"><h2>Certificates and VPN</h2>
          <label class="field"><span>Trusted CA certificates</span><small>Paste PEM certificates to install as trusted roots on the device.</small></label>
          <div id="certs"></div>${allow('policies.manage', '<button type="button" class="small" id="addcert">+ Add certificate</button>')}
          <div class="grid cols-2" style="margin-top:14px">
            <label class="field"><span>Always-on VPN app</span><input name="alwaysOnVpnPackage" value="${esc(s.alwaysOnVpnPackage || '')}" placeholder="com.vendor.vpn" ${ro}><small>Package name of a VPN app already installed on the device. Leave blank for none.</small></label>
            <label class="check" style="align-self:center"><input type="checkbox" name="alwaysOnVpnLockdown" ${s.alwaysOnVpnLockdown ? 'checked' : ''} ${ro}><span>Lockdown<small>Block all traffic when the VPN is disconnected.</small></span></label>
          </div>
        </div>
        <div class="panel" data-sec="web"><h2>Web filtering</h2>
          <label class="field"><span>Mode</span><select name="webFilterMode" ${ro}>
            ${[['off', 'Off — no filtering'], ['allowlist', 'Allowlist — only these URLs load'], ['blocklist', 'Blocklist — these URLs are blocked']]
              .map(([v, l]) => `<option value="${v}" ${(s.webFilterMode || 'off') === v ? 'selected' : ''}>${l}</option>`).join('')}</select>
            <small>Applied to Chrome on the device via managed configuration.</small></label>
          <label class="field"><span>URLs</span><textarea name="webFilterUrls" rows="4" placeholder="example.com&#10;https://*.company.com" ${ro}>${esc((s.webFilterUrls || []).join('\n'))}</textarea><small>One per line. Supports Chrome's allowlist/blocklist patterns (e.g. <code>example.com</code>, <code>https://*</code>).</small></label>
        </div>
        ${isNew ? '' : `<div class="panel list" data-sec="history" id="pol-history"><div class="panel-head"><h2>Change history</h2></div><p class="muted" style="padding:0 20px 16px">Loading…</p></div>`}
        ${allow('policies.manage', `<div class="save-bar" id="savebar" ${isNew ? '' : 'hidden'}><span><b id="dirty">${isNew ? 'New policy' : ''}</b><span class="lg-only"> · reaches devices at their next check-in</span></span>
          <div class="btn-row"><button type="button" id="discard">${isNew ? 'Cancel' : 'Discard'}</button><button type="button" class="primary" id="save">Save policy</button></div></div>`)}
    </div></form>`;
  const sections = sectionNav(view, [['general', 'General', ICONS.settings], ['passcode', 'Passcode', ICONS.lock], ['restrictions', 'Restrictions', ICONS.policies], ['apps', 'Apps and kiosk', ICONS.apps],
    ['updates', 'System updates', ICONS.sync], ['reporting', 'Reporting', ICONS.geofence], ['theft', 'Theft protection', ICONS.alerts], ['wifi', 'Wi-Fi networks', ICONS.wifi], ['certs', 'Certificates and VPN', ICONS.key], ['web', 'Web filtering', ICONS.globe],
    ...(isNew ? [] : [['history', 'Change history', ICONS.schedule]])],
    params.get('s') || 'general', '/policies/' + id);
  const wifi = s.wifiNetworks.map(w => ({ ...w }));
  const drawWifi = () => {
    $('#wifi').innerHTML = wifi.map((w, i) => `<div class="btn-row" style="margin-bottom:8px">
      <input data-i="${i}" data-k="ssid" placeholder="SSID" value="${esc(w.ssid)}" style="flex:2" ${ro}>
      <select data-i="${i}" data-k="security" style="flex:1" ${ro}>${['WPA', 'WEP', 'NONE'].map(v => `<option ${w.security === v ? 'selected' : ''}>${v}</option>`).join('')}</select>
      <input data-i="${i}" data-k="password" type="password" placeholder="Password" value="${esc(w.password || '')}" style="flex:2" ${ro}>
      ${allow('policies.manage', `<button type="button" class="small ghost" data-rm="${i}">✕</button>`)}</div>`).join('') || '<p class="muted">No networks pushed.</p>';
    $$('#wifi [data-k]').forEach(inp => inp.addEventListener('input', () => { wifi[+inp.dataset.i][inp.dataset.k] = inp.value; checkDirty(); }));
    $$('#wifi [data-rm]').forEach(b => b.addEventListener('click', () => { wifi.splice(+b.dataset.rm, 1); drawWifi(); checkDirty(); }));
  };
  drawWifi();
  $('#addwifi') && $('#addwifi').addEventListener('click', () => { wifi.push({ ssid: '', security: 'WPA', password: '', hidden: false }); drawWifi(); checkDirty(); });

  const certs = (s.caCertificates || []).map(c => ({ ...c }));
  const drawCerts = () => {
    $('#certs').innerHTML = certs.map((c, i) => `<div style="margin-bottom:10px">
      <div class="btn-row"><input data-i="${i}" data-k="name" placeholder="Name (e.g. Corp Root CA)" value="${esc(c.name)}" style="flex:1" ${ro}>
      ${allow('policies.manage', `<button type="button" class="small ghost" data-crm="${i}">✕</button>`)}</div>
      <textarea data-i="${i}" data-k="pem" rows="3" placeholder="-----BEGIN CERTIFICATE-----" style="width:100%;margin-top:6px;font-family:monospace;font-size:12px" ${ro}>${esc(c.pem)}</textarea></div>`).join('') || '<p class="muted">No certificates pushed.</p>';
    $$('#certs [data-k]').forEach(inp => inp.addEventListener('input', () => { certs[+inp.dataset.i][inp.dataset.k] = inp.value; checkDirty(); }));
    $$('#certs [data-crm]').forEach(b => b.addEventListener('click', () => { certs.splice(+b.dataset.crm, 1); drawCerts(); checkDirty(); }));
  };
  drawCerts();
  $('#addcert') && $('#addcert').addEventListener('click', () => { certs.push({ name: '', pem: '' }); drawCerts(); checkDirty(); });

  // Unsaved changes: compare every field with how the page loaded.
  const snapshot = () => [...$$('#pf [name]').map(el => el.type === 'checkbox' ? el.checked : el.value), JSON.stringify(wifi), JSON.stringify(certs)];
  const saved0 = snapshot();
  function checkDirty() {
    const n = snapshot().filter((v, i) => v !== saved0[i]).length;
    sections.setBadge('restrictions', `${RESTRICTIONS.filter(([k]) => $('#pf').elements[k].checked).length || 'None'} on`);
    if (!isNew && $('#savebar')) { $('#savebar').hidden = !n; $('#dirty').textContent = `${n} unsaved change${n === 1 ? '' : 's'}`; }
  }
  checkDirty();
  $('#pf').addEventListener('input', checkDirty);
  $('#pf').addEventListener('submit', e => e.preventDefault());
  $('#discard') && $('#discard').addEventListener('click', () => isNew ? go('/policies') : route());

  $('#save') && $('#save').addEventListener('click', async () => {
    if (!$('#pf').elements.name.value.trim()) { sections.show('general'); $('#pf').elements.name.focus(); toast('Give the policy a name', true); return; }
    const f = $('#pf'), val = n => f.elements[n].value, chk = n => f.elements[n].checked;
    const settings = { ...s };
    RESTRICTIONS.forEach(([k]) => settings[k] = chk(k));
    ['minPasswordLength', 'maxFailedPasswordsForWipe', 'screenLockTimeoutSeconds', 'systemUpdateWindowStartMinutes', 'systemUpdateWindowEndMinutes',
      'checkInIntervalSeconds', 'locationIntervalMinutes'].forEach(k => settings[k] = +val(k) || 0);
    settings.passwordComplexity = val('passwordComplexity');
    settings.agentPasscode = val('agentPasscode').trim() || null;
    settings.systemUpdatePolicy = val('systemUpdatePolicy');
    settings.locationTracking = chk('locationTracking');
    settings.workingHoursEnabled = chk('workingHoursEnabled');
    settings.workingHoursStart = hhmmToMin(val('workStart'));
    settings.workingHoursEnd = hhmmToMin(val('workEnd'));
    settings.workingDays = $$('input[name=wday]:checked', f).map(c => +c.value);
    settings.theftProtection = chk('theftProtection');
    settings.lockScreenMessage = val('lockScreenMessage') || null;
    settings.kioskPackages = val('kioskPackages').split(/\s+/).map(x => x.trim()).filter(Boolean);
    settings.kioskPackage = settings.kioskPackages[0] || null;
    settings.blockedPackages = val('blockedPackages').split(/\s+/).map(x => x.trim()).filter(Boolean);
    settings.requiredAppIds = $$('input[name=req]:checked', f).map(c => +c.value);
    settings.wifiNetworks = wifi.filter(w => w.ssid.trim());
    settings.caCertificates = certs.filter(c => c.pem.trim()).map(c => ({ name: c.name.trim() || 'Certificate', pem: c.pem.trim() }));
    settings.alwaysOnVpnPackage = val('alwaysOnVpnPackage').trim() || null;
    settings.alwaysOnVpnLockdown = chk('alwaysOnVpnLockdown');
    settings.webFilterMode = val('webFilterMode');
    settings.webFilterUrls = val('webFilterUrls').split(/\r?\n/).map(x => x.trim()).filter(Boolean);
    try {
      const saved = await api(isNew ? '/api/policies' : '/api/policies/' + id, {
        method: isNew ? 'POST' : 'PUT', body: { name: val('name'), description: val('description'), isDefault: chk('isDefault'), settings }
      });
      toast('Policy saved. Devices pick it up at their next check-in.');
      if (isNew) go('/policies/' + saved.id); else route();
    } catch (e) { fail(e); }
  });
  $('#del') && $('#del').addEventListener('click', async () => {
    if (!await confirmDialog('Delete policy', `Delete ${esc(policy.name)}?`, 'Delete', true)) return;
    try { await api('/api/policies/' + id, { method: 'DELETE' }); go('/policies'); } catch (e) { fail(e); }
  });
  $('#dup') && $('#dup').addEventListener('click', async () => {
    if (!await confirmDialog('Duplicate policy', `Make a copy of ${esc(policy.name)}? The copy has no devices and is not the default. You can edit it right away.`, 'Duplicate')) return;
    try { const copy = await api('/api/policies/' + id + '/duplicate', { method: 'POST' }); toast('Copy created'); go('/policies/' + copy.id); } catch (e) { fail(e); }
  });

  if (!isNew) (async () => {
    const host = $('#pol-history'); if (!host) return;
    try {
      const vers = await api('/api/policies/' + id + '/versions');
      if (!$('#pol-history')) return;
      host.innerHTML = `<div class="panel-head"><h2>Change history</h2></div>${vers.length ? vers.map(v => `<div class="list-row top">
        <span class="ic">${ICONS.schedule}</span>
        <span class="lr-main"><b>v${v.version} — ${esc(v.summary || 'Updated')}</b><small>${v.changedBy ? esc(v.changedBy) + ' · ' : ''}${dt(v.at)}</small></span>
        ${can('policies.manage') && v.version !== policy.version ? `<button class="small" data-restore="${v.version}">Restore</button>` : (v.version === policy.version ? '<span class="badge info">Current</span>' : '')}</div>`).join('')
        : '<p class="muted" style="padding:0 20px 16px">No history yet.</p>'}`;
      $$('#pol-history [data-restore]').forEach(b => b.addEventListener('click', async () => {
        if (!await confirmDialog('Restore version', `Restore version ${b.dataset.restore}? This becomes the new current version (v${policy.version + 1}) and reaches devices at their next check-in. Nothing is lost — the current settings stay in the history.`, 'Restore')) return;
        try { await api(`/api/policies/${id}/restore/${b.dataset.restore}`, { method: 'POST' }); toast('Restored'); route(); } catch (e) { fail(e); }
      }));
    } catch { if ($('#pol-history')) host.innerHTML = '<div class="panel-head"><h2>Change history</h2></div><p class="muted" style="padding:0 20px 16px">Could not load.</p>'; }
  })();
});

// ---------- apps ----------
on('/apps', async view => {
  const apps = await api('/api/apps');
  view.innerHTML = `<div class="page-head"><div><h1>Apps</h1><div class="sub">Your private app catalog. Install apps silently on devices, or require them in a policy.</div></div>
    ${allow('library.manage', '<button class="primary" id="up">Upload APK</button>')}</div>
    <div class="panel flush"><table class="cardtable"><thead><tr><th>App</th><th>Version</th><th>Size</th><th>Uploaded</th>${'<th></th>'}</tr></thead><tbody>
    ${apps.map(a => `<tr data-id="${a.id}"><td><b>${esc(a.name)}</b><div class="sub mono">${esc(a.packageName)}</div></td>
      <td>${esc(a.versionName || '—')}${a.versionCode ? ` <span class="sub">(${a.versionCode})</span>` : ''}</td><td>${bytes(a.sizeBytes)}</td><td>${dt(a.uploadedAt)}</td>
      ${(`<td class="btn-row" style="justify-content:flex-end">${can('cmd.apps') && can('broadcast.send') ? '<button class="small" data-act="install">Install on…</button>' : ''}<a class="btn small" href="/api/apps/${a.id}/download">Download</a>${allow('library.manage', '<button class="small danger" data-act="del">Delete</button>')}</td>`)}</tr>`).join('')
      || '<tr><td colspan="5" class="empty">No apps uploaded yet.</td></tr>'}</tbody></table></div>`;
  $('#up') && $('#up').addEventListener('click', async () => {
    const ok = await modal({
      title: 'Upload an APK',
      body: `<form id="uf"><label class="field"><span>APK file</span><input type="file" name="file" accept=".apk" required></label>
        <label class="field"><span>App name</span><input name="name" required></label>
        <label class="field"><span>Package name</span><input name="packageName" required placeholder="com.company.app"><small>Find it in the app's Play Store URL (id=…) or with <code>aapt dump badging app.apk</code>.</small></label>
        <div class="grid cols-2"><label class="field"><span>Version name</span><input name="versionName" placeholder="1.0.0"></label>
        <label class="field"><span>Version code</span><input name="versionCode" type="number"></label></div></form>`,
      actions: [{ label: 'Cancel' }, { label: 'Upload', cls: 'primary', handler: m => api('/api/apps', { method: 'POST', body: new FormData($('#uf', m)) }) }]
    });
    if (ok) { toast('Uploaded'); route(); }
  });
  $$('[data-act]', view).forEach(b => b.addEventListener('click', async () => {
    const id = +b.closest('tr').dataset.id, app = apps.find(a => a.id === id);
    if (b.dataset.act === 'del') {
      if (!await confirmDialog('Delete app', `Remove ${esc(app.name)} from the catalog? Installed copies stay on devices.`, 'Delete', true)) return;
      try { await api('/api/apps/' + id, { method: 'DELETE' }); route(); } catch (e) { fail(e); }
    } else {
      const devices = await api('/api/devices');
      const ok = await modal({
        title: `Install ${app.name}`,
        body: devices.length ? `<label class="check"><input type="checkbox" id="selall"><span><b>All devices</b></span></label>
          ${devices.map(d => `<label class="check"><input type="checkbox" class="dv" value="${d.id}"><span>${esc(d.name)} <small>${esc(d.model || '')}</small></span></label>`).join('')}` : '<p class="muted">No devices enrolled.</p>',
        onOpen: m => $('#selall', m) && $('#selall', m).addEventListener('change', e => $$('.dv', m).forEach(c => c.checked = e.target.checked)),
        actions: [{ label: 'Cancel' }, { label: 'Install', cls: 'primary', handler: async m => {
          const ids = $$('.dv:checked', m).map(c => c.value);
          if (!ids.length) { toast('Pick at least one device', true); return false; }
          return api('/api/commands/bulk', { method: 'POST', body: { deviceIds: ids, type: 'INSTALL_APP', payload: { appId: id } } });
        } }]
      });
      if (ok) toast(`Install queued on ${ok.queued} devices`);
    }
  }));
});

// ---------- content library ----------
on('/content', async view => {
  const files = await api('/api/content');
  view.innerHTML = `<div class="page-head"><div><h1>Content</h1><div class="sub">Push documents, PDFs and images to devices. Each file is saved to the device's Downloads and the user is notified — nothing is delivered silently.</div></div>
    ${allow('library.manage', '<button class="primary" id="up">Upload file</button>')}</div>
    <div class="panel flush"><table class="cardtable"><thead><tr><th>File</th><th>Type</th><th>Size</th><th>Uploaded</th>${'<th></th>'}</tr></thead><tbody>
    ${files.map(f => `<tr data-id="${f.id}"><td><b>${esc(f.name)}</b>${f.description ? `<div class="sub">${esc(f.description)}</div>` : ''}<div class="sub mono">${esc(f.fileName)}</div></td>
      <td class="sub">${esc(f.contentType)}</td><td>${bytes(f.sizeBytes)}</td><td>${dt(f.uploadedAt)}</td>
      ${(`<td class="btn-row" style="justify-content:flex-end">${can('cmd.apps') && can('broadcast.send') ? '<button class="small" data-act="push">Push to…</button>' : ''}<a class="btn small" href="/api/content/${f.id}/download">Download</a>${allow('library.manage', '<button class="small danger" data-act="del">Delete</button>')}</td>`)}</tr>`).join('')
      || '<tr><td colspan="5" class="empty">No files uploaded yet.</td></tr>'}</tbody></table></div>`;
  $('#up') && $('#up').addEventListener('click', async () => {
    const ok = await modal({
      title: 'Upload a file',
      body: `<form id="cff"><label class="field"><span>File</span><input type="file" name="file" required><small>Up to 100 MB. Any type — PDF, image, document, etc.</small></label>
        <label class="field"><span>Name</span><input name="name" placeholder="Leave blank to use the file name"></label>
        <label class="field"><span>Description (optional)</span><input name="description" placeholder="What is this file?"></label></form>`,
      actions: [{ label: 'Cancel' }, { label: 'Upload', cls: 'primary', handler: m => api('/api/content', { method: 'POST', body: new FormData($('#cff', m)) }) }]
    });
    if (ok) { toast('Uploaded'); route(); }
  });
  $$('[data-act]', view).forEach(b => b.addEventListener('click', async () => {
    const id = +b.closest('tr').dataset.id, file = files.find(f => f.id === id);
    if (b.dataset.act === 'del') {
      if (!await confirmDialog('Delete file', `Remove ${esc(file.name)} from the library? Copies already delivered to devices stay there.`, 'Delete', true)) return;
      try { await api('/api/content/' + id, { method: 'DELETE' }); route(); } catch (e) { fail(e); }
    } else {
      const devices = await api('/api/devices');
      const ok = await modal({
        title: `Push ${file.name}`,
        body: devices.length ? `<p class="muted">The file is saved to each device's Downloads and the user is shown a notification.</p>
          <label class="check"><input type="checkbox" id="selall"><span><b>All devices</b></span></label>
          ${devices.map(d => `<label class="check"><input type="checkbox" class="dv" value="${d.id}"><span>${esc(d.name)} <small>${esc(d.model || '')}</small></span></label>`).join('')}` : '<p class="muted">No devices enrolled.</p>',
        onOpen: m => $('#selall', m) && $('#selall', m).addEventListener('change', e => $$('.dv', m).forEach(c => c.checked = e.target.checked)),
        actions: [{ label: 'Cancel' }, { label: 'Push file', cls: 'primary', handler: async m => {
          const ids = $$('.dv:checked', m).map(c => c.value);
          if (!ids.length) { toast('Pick at least one device', true); return false; }
          return api('/api/commands/bulk', { method: 'POST', body: { deviceIds: ids, type: 'PUSH_FILE', payload: { fileId: id } } });
        } }]
      });
      if (ok) toast(`Push queued on ${ok.queued} devices`);
    }
  }));
});

// ---------- enrollment ----------
on('/enrollment', async view => {
  const [tokens, policies, settings] = await Promise.all([api('/api/enrollment/tokens'), can('policies.view') ? api('/api/policies') : [], api('/api/settings')]);
  const pName = id => (policies.find(p => p.id === id) || {}).name || (id && !policies.length ? 'Assigned policy' : 'Default policy');
  // The script targets this server unless told otherwise, so only add -Server when the address differs.
  const base = settings.effectiveBaseUrl || location.origin;
  const command = token => `powershell -ExecutionPolicy Bypass -File .\\enroll-device.ps1 -Token "${token}"${base.replace(/\/$/, '') === 'https://mdm.primefixel.com' ? '' : ` -Server ${base}`}`;
  const canTool = can('enrollment.manage') && settings.agent.uploaded;
  view.innerHTML = `${pageHead('Enrollment', `Add company phones to ${esc(brandName())}`, allow('enrollment.manage', '<button class="primary" id="new">+ New token</button>'))}
    ${settings.agent.uploaded ? '' : `<div class="notice">Upload the agent APK in <a href="#/settings?s=agent">Settings</a> before enrolling with a QR code. The code tells the phone where to download it.</div>`}
    <div class="grid cols-main">
      <div class="panel"><div class="panel-head"><h2>Enroll a phone by cable</h2><span class="badge ok">Recommended</span></div>
        <ol class="stepper">
          <li><b>Download the Windows tool</b><small>It gets everything it needs and has your enrollment code inside. One file works for many phones.</small>
            ${canTool ? '<button class="primary" id="tool" style="margin-top:9px">' + ICONS.download + '<span>Download Windows tool</span></button>' : '<small>Use <b>Windows tool</b> on a code in the list.</small>'}</li>
          <li><b>Factory reset the phone</b><small>Skip the Google sign-in, and connect it to Wi-Fi.</small></li>
          <li><b>Turn on USB debugging</b><small>Settings, About phone, tap Build number 7 times. Then Developer options, USB debugging.</small></li>
          <li><b>Double-click the file and plug in the phone</b><small>Tap Allow on the phone, then follow the window. If the browser or Windows warns about the file, choose Keep and Run.</small></li>
          <li><b>Check that the phone appears in <a href="#/devices">Devices</a></b><small>The window also tells you when it has arrived. Then plug in the next phone.</small></li>
        </ol>
        <details class="more"><summary>Use PowerShell commands instead</summary><p class="muted">Run this in the platform-tools folder. Copy the command with its code from the list${adminOnly('. Setup steps are in <a href="#/support">Support</a>')}.</p><pre class="code">${esc(command('<TOKEN>'))}</pre></details>
        <details class="more"><summary>Enroll with a QR code instead</summary><ol class="steps">
          <li>Factory reset the phone (or take a new one out of the box). Android 9 or newer.</li>
          <li>On the first <b>Welcome</b> screen, tap the same spot 6 times. A QR scanner opens.</li>
          <li>Choose <b>Show QR</b> on a token and scan it. The phone downloads the agent and makes it the device owner.</li>
          <li>Finish setup. Some newer phones, including Android 15, block this method. Use the cable for those.</li></ol></details></div>
      <div class="panel list"><div class="panel-head"><h2>Tokens</h2></div>
        ${tokens.map(t => `<div class="list-row top" data-id="${t.id}"><span class="ic ${t.usable ? 'ok' : 'none'}">${ICONS.key}</span><span class="lr-main"><b>${esc(t.name)}</b> ${t.usable ? '<span class="badge ok">Active</span>' : t.revoked ? '<span class="badge bad">Revoked</span>' : '<span class="badge">Expired</span>'}
          <small class="mono">${esc(t.token)}</small><small>${esc(pName(t.policyId))}${t.group ? ` · ${esc(t.group)}` : ''} · ${t.uses}${t.maxUses ? ` of ${t.maxUses}` : ''} used · ${t.expiresAt ? `${t.usable ? 'expires' : 'expired'} ${new Date(t.expiresAt).toLocaleDateString()}` : 'never expires'}</small>
          <span class="btn-row">${t.usable ? '<button class="small" data-act="tool">Windows tool</button><button class="small" data-act="copy">Copy command</button><button class="small" data-act="qr">Show QR</button>' : ''}${allow('enrollment.manage', t.usable ? '<button class="small danger" data-act="revoke">Revoke</button>' : '<button class="small danger" data-act="del">Delete</button>')}</span></span></div>`).join('')
          || '<p class="empty">No enrollment tokens yet.</p>'}</div>
    </div>`;

  const getTool = async t => {
    const code = await api(`/api/enrollment/tokens/${t.id}/windows-tool`);
    const a = document.createElement('a'), url = URL.createObjectURL(new Blob([code], { type: 'application/octet-stream' }));
    a.href = url; a.download = 'Enroll phones.cmd'; a.click(); setTimeout(() => URL.revokeObjectURL(url), 10000);
    toast('Downloaded. Open "Enroll phones.cmd" on a Windows PC.');
  };
  $('#tool') && $('#tool').addEventListener('click', async () => {
    const t = await modal({
      title: 'Download Windows tool',
      body: `<form id="wf"><label class="field"><span>Policy</span><select name="policyId">${policies.map(p => `<option value="${p.id}" ${p.isDefault ? 'selected' : ''}>${esc(p.name)}</option>`).join('')}</select></label>
        <label class="field"><span>Group</span><input name="group" placeholder="Optional"></label>
        <div class="grid cols-2"><label class="field"><span>Number of phones</span><input name="maxUses" type="number" min="1" max="1000" value="10" required></label>
        <label class="field"><span>Works for (days)</span><input name="expiresInDays" type="number" min="1" max="90" value="7" required></label></div></form>
        <p class="notice" style="margin-bottom:0">The file holds an enrollment code. Keep it to yourself. If it gets lost, revoke the code in the list.</p>`,
      actions: [{ label: 'Cancel' }, { label: 'Download', cls: 'primary', handler: m => {
        if (!$('#wf', m).reportValidity()) return false;
        const f = Object.fromEntries(new FormData($('#wf', m)));
        return api('/api/enrollment/tokens', { method: 'POST', body: {
          name: `Windows tool${f.group.trim() ? `, ${f.group.trim()}` : ''}`, group: f.group, policyId: +f.policyId || null, maxUses: +f.maxUses, expiresInDays: +f.expiresInDays
        } });
      } }]
    });
    if (!t || !t.id) return;
    try { await getTool(t); } catch (e) { fail(e); }
    route();
  });
  $('#new') && $('#new').addEventListener('click', async () => {
    const ok = await modal({
      title: 'New enrollment token',
      body: `<form id="tf"><label class="field"><span>Name</span><input name="name" required placeholder="Warehouse phones"></label>
        <label class="field"><span>Policy</span><select name="policyId">${policies.map(p => `<option value="${p.id}" ${p.isDefault ? 'selected' : ''}>${esc(p.name)}</option>`).join('')}</select></label>
        <label class="field"><span>Group</span><input name="group" placeholder="Optional"></label>
        <div class="grid cols-2"><label class="field"><span>Max devices</span><input name="maxUses" type="number" min="0" placeholder="Unlimited"></label>
        <label class="field"><span>Expires in (days)</span><input name="expiresInDays" type="number" min="0" value="30"></label></div>
        <h3>Wi-Fi for setup (optional)</h3>
        <div class="grid cols-2"><label class="field"><span>SSID</span><input name="wifiSsid"></label>
        <label class="field"><span>Security</span><select name="wifiSecurity"><option>WPA</option><option>WEP</option><option>NONE</option></select></label></div>
        <label class="field"><span>Wi-Fi password</span><input name="wifiPassword" type="password" autocomplete="off"><small>Stored in the QR code so the phone can connect during setup.</small></label></form>`,
      actions: [{ label: 'Cancel' }, { label: 'Create', cls: 'primary', handler: m => {
        const f = Object.fromEntries(new FormData($('#tf', m)));
        return api('/api/enrollment/tokens', { method: 'POST', body: {
          ...f, policyId: +f.policyId || null, maxUses: +f.maxUses || null, expiresInDays: +f.expiresInDays || null
        } });
      } }]
    });
    if (ok) { toast('Token created'); route(); }
  });
  $$('[data-act]', view).forEach(b => b.addEventListener('click', async () => {
    const id = +b.closest('[data-id]').dataset.id, t = tokens.find(x => x.id === id);
    try {
      if (b.dataset.act === 'tool') return await getTool(t);
      if (b.dataset.act === 'copy') { await navigator.clipboard.writeText(command(t.token)); return toast('Command copied. Paste it in PowerShell.'); }
      if (b.dataset.act === 'qr') return showQr(t, settings);
      if (b.dataset.act === 'revoke') { if (await confirmDialog('Revoke', `Stop new phones from enrolling with "${esc(t.name)}"? Enrolled phones are not affected.`, 'Revoke', true)) { await api(`/api/enrollment/tokens/${id}/revoke`, { method: 'POST' }); route(); } }
      if (b.dataset.act === 'del') { await api(`/api/enrollment/tokens/${id}`, { method: 'DELETE' }); route(); }
    } catch (e) { fail(e); }
  }));
});

/** Prints one sheet with a picture that is already on screen, instead of the page behind it. */
function printSheet(top, img, bottom) {
  const el = document.createElement('div'); el.className = 'print-sheet';
  el.innerHTML = top + bottom; $('h1', el).nextElementSibling.after(img.cloneNode());
  document.body.append(el);
  window.addEventListener('afterprint', () => el.remove(), { once: true });
  $('img', el).decode().catch(() => { }).then(() => window.print());
}
async function showQr(t, settings) {
  if (!settings.agent.uploaded) return toast('Upload the agent APK in Settings first', true);
  let json = '';
  try { json = await api(`/api/enrollment/tokens/${t.id}/provisioning`); } catch (e) { return fail(e); }
  const local = /localhost|127\.0\.0\.1/.test(settings.effectiveBaseUrl);
  modal({
    title: `Enroll with "${t.name}"`, wide: true,
    body: `${local ? '<div class="notice">The server address is localhost, which a phone cannot reach. Set the public URL in Settings.</div>' : ''}
      <img class="qr" src="/api/enrollment/tokens/${t.id}/qr.png?v=${Date.now()}" alt="Enrollment QR code">
      <p class="muted" style="text-align:center">Tap the Welcome screen 6 times on a factory-reset phone, then scan.<br>Manual enrollment code: <code>${esc(t.token)}</code> · Server: <code>${esc(settings.effectiveBaseUrl)}</code></p>
      <details><summary class="muted">Provisioning JSON</summary><pre class="code">${esc(typeof json === 'string' ? json : JSON.stringify(json, null, 2))}</pre></details>`,
    actions: [{ label: 'Print', handler: m => { printSheet(`<h1>Enroll with "${esc(t.name)}"</h1><p>Tap the Welcome screen 6 times on a factory-reset phone, then scan.</p>`, $('img', m), `<p>Enrollment code: <b>${esc(t.token)}</b><br>Server: ${esc(settings.effectiveBaseUrl)}</p>`); return false; } }, { label: 'Done', cls: 'primary' }]
  });
}

// ---------- audit ----------
on('/audit', async (view, params) => {
  const page = +(params.get('page') || 1), search = params.get('search') || '';
  const r = await api(`/api/audit?page=${page}&search=${encodeURIComponent(search)}`);
  const pages = Math.max(1, Math.ceil(r.total / 50));
  view.innerHTML = `<div class="page-head"><div><h1>Audit log</h1><div class="sub">Every admin action, sign-in and enrollment. ${r.total} entries.</div></div></div>
    <div class="panel flush"><div class="toolbar"><input type="search" id="as" placeholder="Search action, user or target" value="${esc(search)}">
      <span style="flex:1"></span><span class="muted">Page ${page} of ${pages}</span>
      <button class="small" id="prev" ${page <= 1 ? 'disabled' : ''}>‹ Newer</button><button class="small" id="next" ${page >= pages ? 'disabled' : ''}>Older ›</button></div>
    <table class="cardtable"><thead><tr><th>Time</th><th>Who</th><th>Action</th><th>Target</th><th>Details</th><th>IP</th></tr></thead><tbody>
    ${r.items.map(a => `<tr><td>${dt(a.at)}</td><td>${esc(a.actor)}</td><td><code>${esc(a.action)}</code></td><td>${esc(a.target || '')}</td><td class="sub">${esc(a.details || '')}</td><td class="sub mono">${esc(a.ip || '')}</td></tr>`).join('')
      || '<tr><td colspan="6" class="empty">Nothing found.</td></tr>'}</tbody></table></div>`;
  const nav = (p, s = search) => go(`/audit?page=${p}&search=${encodeURIComponent(s)}`);
  $('#prev').addEventListener('click', () => nav(page - 1));
  $('#next').addEventListener('click', () => nav(page + 1));
  $('#as').addEventListener('change', e => nav(1, e.target.value));
});

// ---------- alerts ----------
on('/alerts', async (view, params) => {
  let tab = params.get('all') === '1' ? 'ack' : 'open';
  const dayName = iso => {
    const d = new Date(iso), today = new Date(), yest = new Date(); yest.setDate(yest.getDate() - 1);
    return d.toDateString() === today.toDateString() ? 'Today' : d.toDateString() === yest.toDateString() ? 'Yesterday'
      : d.toLocaleDateString(undefined, { weekday: 'long', day: 'numeric', month: 'long', year: d.getFullYear() === today.getFullYear() ? undefined : 'numeric' });
  };
  const draw = async () => {
    const [open, all] = await Promise.all([api('/api/alerts'), tab === 'ack' ? api('/api/alerts?all=true') : Promise.resolve([])]);
    const n = sev => open.filter(a => a.severity === sev).length;
    const tabs = [['open', 'Open', open.length], ['critical', 'Critical', n('critical')], ['warning', 'Warning', n('warning')], ['info', 'Info', n('info')], ['ack', 'Acknowledged']];
    const list = tab === 'ack' ? all.filter(a => a.acknowledged) : tab === 'open' ? open : open.filter(a => a.severity === tab);
    let day = '';
    view.innerHTML = `${pageHead('Alerts', `Compliance problems, automatic actions and enrollments. ${adminOnly('Forward them to Teams or Slack in <a href="#/settings?s=notify">Settings</a>.')}`,
        `${adminOnly('<button id="battery">Low-battery alert</button>')}${adminOnly('<button id="digest">Daily digest</button>')}${allow('alerts.ack', open.length ? '<button class="primary" id="ackall">Acknowledge all</button>' : '')}`)}
      <div class="panel list">
        <div class="tabs in-panel" role="group" aria-label="Filter alerts">${tabs.map(([k, l, c]) => `<button type="button" data-tab="${k}" class="${k === tab ? 'active' : ''}" aria-pressed="${k === tab}">${l}${c != null ? `<span>${c}</span>` : ''}</button>`).join('')}</div>
        ${list.map(a => { const g = dayName(a.at), head = g !== day ? `<div class="list-day">${g}</div>` : ''; day = g;
          return `${head}<div class="list-row top"><span class="ic ${ALERT_TONE[a.severity] || ''}">${alertIcon(a)}</span>
            <span class="lr-main"><b>${esc(a.title)}</b> ${sevBadge(a.severity)}${a.details ? `<small>${esc(a.details)}</small>` : ''}
              <small>${a.deviceId ? `<a href="#/devices/${a.deviceId}">${esc(a.deviceName || 'Device')}</a> · ` : ''}<span title="${dt(a.at)}">${ago(a.at)}</span></small></span>
            ${a.acknowledged ? `<small class="muted">By ${esc(a.acknowledgedBy || 'unknown')}</small>` : allow('alerts.ack', `<button class="small" data-ack="${a.id}">Acknowledge</button>`)}</div>`; }).join('')
          || `<p class="empty">${tab === 'ack' ? 'Nothing acknowledged yet.' : tab === 'open' ? 'No open alerts.' : `No open ${tab} alerts.`}</p>`}
      </div>`;
    const ack = async ids => { try { await api('/api/alerts/ack', { method: 'POST', body: ids }); refreshAlertCount(); draw(); } catch (e) { fail(e); } };
    $$('[data-tab]', view).forEach(b => b.addEventListener('click', () => { tab = b.dataset.tab; draw().catch(fail); }));
    $$('[data-ack]', view).forEach(b => b.addEventListener('click', () => ack([+b.dataset.ack])));
    $('#ackall') && $('#ackall').addEventListener('click', () => ack(open.map(a => a.id)));
    $('#digest') && $('#digest').addEventListener('click', () => editDigest().catch(fail));
    $('#battery') && $('#battery').addEventListener('click', () => editBatteryAlert().catch(fail));
  };
  await draw();
  autoRefresh(draw, 60000, () => false);
  state.liveRefresh = draw; state.liveFilter = () => false; // alert events still refresh via kick(true)
});

async function editBatteryAlert() {
  const fs = await api('/api/feature-settings');
  const ok = await modal({
    title: 'Low-battery alert',
    body: `<p class="muted" style="margin-top:0">Raise a warning alert when a device's battery falls to or below a level while it isn't charging. At most one such alert per device per day, so it won't spam you.</p>
      <form id="baf">
        <label class="check"><input type="checkbox" name="on" ${fs.lowBatteryEnabled ? 'checked' : ''}><span>Alert me about low batteries</span></label>
        <label class="field"><span>Warn at or below</span>
          <select name="th">${[5, 10, 15, 20, 25, 30].map(v => `<option value="${v}" ${v === fs.lowBatteryThreshold ? 'selected' : ''}>${v}%</option>`).join('')}</select></label>
      </form>`,
    actions: [{ label: 'Cancel' }, { label: 'Save', cls: 'primary', handler: m => api('/api/feature-settings', {
      method: 'POST', body: { lowBatteryEnabled: $('[name=on]', m).checked, lowBatteryThreshold: +$('[name=th]', m).value } }) }]
  });
  if (ok) toast('Saved');
}

// Feature 7: staged agent rollout panel in Settings > Android agent.
async function renderRollout() {
  const box = $('#ota-rollout'); if (!box) return;
  let r;
  try { r = await api('/api/agent/rollout'); } catch { if ($('#ota-rollout')) box.innerHTML = '<span class="muted">Could not load rollout.</span>'; return; }
  if (!$('#ota-rollout')) return;
  const staged = r.stage === 'staged';
  const pct = r.total ? Math.round((r.onTarget / r.total) * 100) : 0;
  const rows = r.breakdown.map(b => `<tr><td>${esc(b.version)} ${b.isTarget ? '<span class="badge ok">latest</span>' : '<span class="badge info">updating</span>'}</td><td style="text-align:right">${b.count}</td></tr>`).join('');
  const testRows = r.testDevices.map(d => `<tr><td><a href="#/devices/${d.id}">${esc(d.name)}</a></td><td>${esc(d.version || '—')}</td>
      <td style="text-align:right">${d.onTarget ? '<span class="badge ok">updated</span>' : '<span class="badge warn">waiting…</span>'}</td></tr>`).join('');
  const allTestOnTarget = r.testDevices.length > 0 && r.testOnTarget === r.testDevices.length;
  box.innerHTML = `<div class="ota-head"><strong>Agent rollout</strong>
      <span class="badge ${staged ? 'warn' : 'ok'}">${staged ? 'Staged — test devices only' : 'Released to all'}</span></div>
    ${staged ? `<p class="muted" style="margin:8px 0">The uploaded build ${r.stagedVersion ? `(<b>${esc(r.stagedVersion)}</b>) ` : ''}goes only to the test devices below. Check they work, then release it to everyone.</p>
      ${r.testDevices.length ? `<table class="ota-table"><thead><tr><th>Test device</th><th>Version</th><th style="text-align:right">Status</th></tr></thead><tbody>${testRows}</tbody></table>`
        : '<p class="muted">No test devices chosen yet — pick at least one to try the new build on.</p>'}
      ${allTestOnTarget ? '<div class="notice ok" style="margin:10px 0">All test devices are on the new build. Looks good? Release it to every device.</div>' : ''}
      <div class="btn-row" style="margin-top:10px"><button class="small" id="pick-test">${r.testDevices.length ? 'Change test devices' : 'Pick test devices'}</button>
        <button class="small primary" id="release-all" ${r.testDevices.length ? '' : 'disabled'}>Release to all devices</button></div>`
    : `<div class="ota-head" style="border:0;padding-top:4px"><span class="muted">${r.onTarget} of ${r.total} on ${r.target ? esc(r.target) : 'latest'} (${pct}%)</span></div>
      <div class="ota-bar"><i style="width:${pct}%"></i></div>
      ${rows ? `<table class="ota-table"><thead><tr><th>Agent version</th><th style="text-align:right">Devices</th></tr></thead><tbody>${rows}</tbody></table>` : '<p class="muted">No managed devices are reporting an agent version yet.</p>'}
      <p class="muted" style="margin:6px 0 0">${r.behind ? `${r.behind === 1 ? '1 phone still has' : `${r.behind} phones still have`} an older version. A phone updates about a minute after it is next online.` : 'Every phone is up to date.'}</p>
      <div class="btn-row" style="margin-top:10px">${r.behind ? '<button class="small primary" id="update-now">Update now</button>' : ''}<button class="small" id="hold-rollout">Pause rollout</button></div>`}`;
  $('#update-now') && $('#update-now').addEventListener('click', async e => {
    e.target.disabled = true;
    try {
      const { sent } = await api('/api/agent/rollout/update-now', { method: 'POST' });
      toast(sent ? `Update sent to ${sent} phone${sent === 1 ? '' : 's'}` : 'Already asked. Waiting for the phone to come online.'); renderRollout();
    } catch (err) { fail(err); e.target.disabled = false; }
  });
  $('#pick-test') && $('#pick-test').addEventListener('click', () => pickTestDevices(r.testDevices.map(d => d.id)));
  $('#release-all') && $('#release-all').addEventListener('click', async () => {
    if (!await confirmDialog('Release to all devices', 'Send this agent build to every managed phone? Each updates about a minute after it is next online. You can pause it afterward, but phones that already updated stay on the new build (it never downgrades).', 'Release to all')) return;
    try { await api('/api/agent/rollout/release', { method: 'POST' }); toast('Update sent to all devices'); renderRollout(); } catch (e) { fail(e); }
  });
  $('#hold-rollout') && $('#hold-rollout').addEventListener('click', async () => {
    if (!await confirmDialog('Pause rollout', 'Hold the update at the test devices again? Phones that already updated keep the new build; the rest stop receiving it until you release again.', 'Pause')) return;
    try { await api('/api/agent/rollout/hold', { method: 'POST' }); toast('Rollout paused'); renderRollout(); } catch (e) { fail(e); }
  });
}

async function pickTestDevices(current) {
  const devices = (await api('/api/devices')).filter(d => d.status === 'Active' && !d.isDemo);
  if (!devices.length) { toast('No active devices to test on', true); return; }
  const sel = new Set(current);
  const ok = await modal({
    title: 'Pick test devices',
    body: `<p class="muted" style="margin-top:0">These phones get the new agent build first. Choose one or two you can check in person — the Motorola is a good choice.</p>
      <div class="list" style="max-height:340px;overflow:auto">${devices.map(d => `<label class="check"><input type="checkbox" value="${d.id}" ${sel.has(d.id) ? 'checked' : ''}>
        <span>${esc(d.name)}<small>${esc([d.manufacturer, d.model].filter(Boolean).join(' '))}${d.agentVersion ? ` · agent ${esc(d.agentVersion)}` : ''}</small></span></label>`).join('')}</div>`,
    actions: [{ label: 'Cancel' }, { label: 'Save test devices', cls: 'primary', handler: m =>
      api('/api/agent/rollout/test', { method: 'POST', body: { deviceIds: $$('.body input:checked', m).map(c => c.value) } }) }]
  });
  if (ok) { toast('Test devices saved. The update is on its way to them.'); renderRollout(); }
}

async function editDigest() {
  const ad = await api('/api/alerts/digest');
  const save = m => { const f = $('#adf', m); return api('/api/alerts/digest', { method: 'PUT', body: { enabled: f.enabled.checked, to: f.to.value, hour: +f.hour.value, minSeverity: f.minSeverity.value, skipEmpty: f.skipEmpty.checked } }); };
  const ok = await modal({
    title: 'Daily alert digest',
    body: `<p class="muted" style="margin-top:0">Email a summary of the open alerts once a day. Uses the SMTP settings in <a href="#/settings?s=email">Settings</a>.${ad.smtpConfigured ? '' : ' <span class="badge warn">Set up SMTP first</span>'}${ad.lastSentAt ? ` Last sent ${ago(ad.lastSentAt)}.` : ''}</p>
      <form id="adf">
        <label class="check"><input type="checkbox" name="enabled" ${ad.enabled ? 'checked' : ''}><span>Email a daily alert digest</span></label>
        <label class="field"><span>Send to</span><input name="to" value="${esc(ad.to || '')}" placeholder="ops@yourcompany.com"></label>
        <div class="grid cols-2">
          <label class="field"><span>Hour (UTC)</span><select name="hour">${Array.from({ length: 24 }, (_, i) => `<option value="${i}" ${i === ad.hour ? 'selected' : ''}>${String(i).padStart(2, '0')}:00</option>`).join('')}</select></label>
          <label class="field"><span>Include</span><select name="minSeverity">${[['info', 'All alerts'], ['warning', 'Warning and critical'], ['critical', 'Critical only']].map(([v, l]) => `<option value="${v}" ${v === ad.minSeverity ? 'selected' : ''}>${l}</option>`).join('')}</select></label>
        </div>
        <label class="check"><input type="checkbox" name="skipEmpty" ${ad.skipEmpty ? 'checked' : ''}><span>Don't send on days with no open alerts</span></label>
      </form>`,
    onOpen: m => {
      $('#adf', m).addEventListener('submit', e => { e.preventDefault(); $('footer .primary', m).click(); });
      $('.body a', m).addEventListener('click', () => { $('#modal-root').innerHTML = ''; });
    },
    actions: [{ label: 'Cancel' }, { label: 'Send now', handler: async m => { await save(m); await api('/api/alerts/digest/test', { method: 'POST' }); toast('Digest emailed'); return false; } },
      { label: 'Save', cls: 'primary', handler: save }]
  });
  if (ok) toast('Saved');
}

// ---------- compliance ----------
const CONDITIONS = {
  NO_PASSCODE: ['No screen lock', null], NOT_ENCRYPTED: ['Storage not encrypted', null],
  PATCH_OLD: ['Security patch older than', 'days'], OFFLINE_HOURS: ['Offline for more than', 'hours'],
  ROOTED: ['Rooted or tampered', null], SIM_CHANGED: ['SIM card changed', null],
  POLICY_FAILED: ['Policy could not be applied', null], LOW_STORAGE: ['Free storage below', '%']
};
const ACTIONS = { ALERT: 'Alert only', MESSAGE: 'Message the user', LOCK: 'Lock the screen', LOST_MODE: 'Turn on lost mode', WIPE: 'Factory reset (wipe)' };
const condText = r => { const [l, u] = CONDITIONS[r.condition] || [r.condition]; return u ? `${l} ${r.threshold} ${u}` : l; };

on('/compliance', async view => {
  const draw = async () => {
    const [rules, open, groups] = await Promise.all([api('/api/compliance/rules'), api('/api/compliance/violations'), api('/api/devices/groups')]);
    view.innerHTML = `<div class="page-head"><div><h1>Compliance</h1><div class="sub">Rules every device is checked against on each check-in and every 5 minutes. A rule can act on its own after a grace period.</div></div>
      ${allow('compliance.manage', '<button class="primary" id="newrule">+ New rule</button>')}</div>
      <div class="panel flush"><table class="cardtable"><thead><tr><th>Rule</th><th>Condition</th><th>Then</th><th>Applies to</th><th>Failing now</th>${allow('compliance.manage', '<th></th>')}</tr></thead><tbody>
      ${rules.map(r => `<tr><td><b>${esc(r.name)}</b> ${r.enabled ? '' : '<span class="badge">Off</span>'}</td><td>${esc(condText(r))}</td>
        <td>${esc(ACTIONS[r.action])}${r.action !== 'ALERT' ? `<div class="sub">after ${r.graceMinutes} min</div>` : ''}</td><td>${esc(r.group || 'All devices')}</td>
        <td>${r.openViolations ? `<span class="badge warn">${r.openViolations}</span>` : '<span class="badge ok">0</span>'}</td>
        ${allow('compliance.manage', `<td class="btn-row" style="justify-content:flex-end"><button class="small" data-edit="${r.id}">Edit</button><button class="small danger" data-del="${r.id}">Delete</button></td>`)}</tr>`).join('')
        || '<tr><td colspan="6" class="empty">No rules.</td></tr>'}</tbody></table></div>
      <h3>Devices failing right now</h3>
      <div class="panel flush"><table class="cardtable"><thead><tr><th>Device</th><th>Rule</th><th>Problem</th><th>Since</th><th>Automatic action</th></tr></thead><tbody>
      ${open.map(v => `<tr class="click" data-dev="${v.deviceId}"><td><b>${esc(v.deviceName)}</b></td><td>${esc(v.ruleName)}</td><td class="sub">${esc(v.details)}</td><td>${ago(v.detectedAt)}</td>
        <td>${v.action === 'ALERT' ? '—' : v.actionTakenAt ? `${esc(ACTIONS[v.action])} sent ${ago(v.actionTakenAt)}` : `${esc(ACTIONS[v.action])} ${graceLeft(v)}`}</td></tr>`).join('')
        || '<tr><td colspan="5" class="empty">Every device is compliant.</td></tr>'}</tbody></table></div>`;
    $$('tr[data-dev]', view).forEach(tr => tr.addEventListener('click', () => go('/devices/' + tr.dataset.dev)));
    $('#newrule') && $('#newrule').addEventListener('click', () => editRule(null, groups, draw));
    $$('[data-edit]', view).forEach(b => b.addEventListener('click', () => editRule(rules.find(r => r.id === +b.dataset.edit), groups, draw)));
    $$('[data-del]', view).forEach(b => b.addEventListener('click', async () => {
      const r = rules.find(x => x.id === +b.dataset.del);
      if (!await confirmDialog('Delete rule', `Delete "${esc(r.name)}"?`, 'Delete', true)) return;
      try { await api('/api/compliance/rules/' + r.id, { method: 'DELETE' }); draw(); } catch (e) { fail(e); }
    }));
  };
  await draw();
  autoRefresh(draw);
});
function graceLeft(v) {
  const left = Math.ceil((new Date(v.detectedAt).getTime() + v.graceMinutes * 60000 - Date.now()) / 60000);
  return left > 0 ? `in ${left} min` : 'due now';
}

async function editRule(r, groups, after) {
  r = r || { name: '', enabled: true, condition: 'NO_PASSCODE', threshold: 0, graceMinutes: 60, action: 'ALERT', actionMessage: '', group: '' };
  const ok = await modal({
    title: r.id ? 'Edit rule' : 'New compliance rule',
    body: `<form id="rf"><label class="field"><span>Name</span><input name="name" value="${esc(r.name)}" required></label>
      <div class="grid cols-2"><label class="field"><span>When</span><select name="condition">${Object.entries(CONDITIONS).map(([k, [l]]) => `<option value="${k}" ${k === r.condition ? 'selected' : ''}>${l}</option>`).join('')}</select></label>
      <label class="field" id="thr"><span>Threshold</span><input name="threshold" type="number" min="0" value="${r.threshold}"><small id="thru"></small></label></div>
      <div class="grid cols-2"><label class="field"><span>Then</span><select name="action">${Object.entries(ACTIONS).filter(([k]) => k === 'ALERT' || k === r.action || maySend(k === 'LOST_MODE' ? 'LOST_MODE_ON' : k)).map(([k, l]) => `<option value="${k}" ${k === r.action ? 'selected' : ''}>${l}</option>`).join('')}</select></label>
      <label class="field"><span>After (minutes)</span><input name="graceMinutes" type="number" min="0" value="${r.graceMinutes}"><small>Time the user has to fix it first.</small></label></div>
      <label class="field" id="msgf"><span>Message shown on the device</span><input name="actionMessage" value="${esc(r.actionMessage || '')}"></label>
      <label class="field"><span>Applies to group</span><select name="group"><option value="">All devices</option>${groups.map(g => `<option ${g === r.group ? 'selected' : ''}>${esc(g)}</option>`).join('')}</select></label>
      <label class="check"><input type="checkbox" name="enabled" ${r.enabled ? 'checked' : ''}><span>Rule is on</span></label>
      <div class="notice" id="wipewarn" hidden>Automatic wipe erases devices without anyone confirming. Use a long grace period.</div></form>`,
    onOpen: m => {
      const f = $('#rf', m);
      const sync = () => {
        const unit = CONDITIONS[f.condition.value][1];
        $('#thr', m).hidden = !unit; $('#thru', m).textContent = unit || '';
        $('#msgf', m).hidden = !['MESSAGE', 'LOST_MODE'].includes(f.action.value);
        $('#wipewarn', m).hidden = f.action.value !== 'WIPE';
      };
      f.condition.addEventListener('change', sync); f.action.addEventListener('change', sync); sync();
    },
    actions: [{ label: 'Cancel' }, { label: 'Save rule', cls: 'primary', handler: m => {
      const f = $('#rf', m);
      const body = { name: f.name.value, enabled: f.enabled.checked, condition: f.condition.value, threshold: +f.threshold.value || 0,
        graceMinutes: +f.graceMinutes.value || 0, action: f.action.value, actionMessage: f.actionMessage.value, group: f.group.value || null };
      return api(r.id ? '/api/compliance/rules/' + r.id : '/api/compliance/rules', { method: r.id ? 'PUT' : 'POST', body });
    } }]
  });
  if (ok) { toast('Rule saved and checked against all devices'); after(); }
}

// ---------- geofences (location zones with enter/leave alerts) ----------
const GEO_COLOR = { info: '#2563eb', warning: '#d97706', critical: '#dc2626' };

function renderGeofenceMap(el, fences, devices) {
  if (typeof L === 'undefined') { el.innerHTML = '<p class="muted" style="padding:16px">Map library did not load.</p>'; return; }
  const map = L.map(el, { zoomControl: true });
  L.tileLayer('https://{s}.tile.openstreetmap.org/{z}/{x}/{y}.png', { maxZoom: 19, attribution: '© OpenStreetMap' }).addTo(map);
  const bounds = [];
  fences.forEach(f => {
    const color = GEO_COLOR[f.severity] || GEO_COLOR.warning;
    const c = L.circle([f.latitude, f.longitude], {
      radius: f.radiusMeters, color, weight: 2, fillOpacity: f.enabled ? 0.12 : 0.04,
      dashArray: f.enabled ? null : '5,6'
    }).addTo(map);
    c.bindPopup(`<b>${esc(f.name)}</b><br>${f.radiusMeters} m · ${f.group || 'All devices'}${f.enabled ? '' : '<br><i>Disabled</i>'}`);
    bounds.push([f.latitude, f.longitude]);
  });
  devices.forEach(d => {
    L.circleMarker([d.latitude, d.longitude], { radius: 6, color: '#111827', weight: 2, fillColor: '#32d583', fillOpacity: 1 })
      .addTo(map).bindPopup(`<b>${esc(d.name)}</b><br>${esc(d.group || '')}`);
    bounds.push([d.latitude, d.longitude]);
  });
  if (bounds.length) map.fitBounds(L.latLngBounds(bounds).pad(0.3), { maxZoom: 15, animate: false });
  else map.setView([20, 0], 2);
  setTimeout(() => map._mapPane && map.invalidateSize(), 60);
  return map;
}

on('/geofences', async view => {
  const draw = async () => {
    const [fences, events, groups, devices] = await Promise.all([
      api('/api/geofences'), api('/api/geofences/events?limit=60'), api('/api/devices/groups'), api('/api/devices')]);
    const devs = devices.filter(d => d.latitude != null && d.longitude != null);
    view.innerHTML = `<div class="page-head"><div><h1>Geofences</h1><div class="sub">Circular zones that raise an alert when a device enters or leaves. Checked on every location update.</div></div>
      ${allow('geofences.manage', '<button class="primary" id="newgeo">+ New geofence</button>')}</div>
      <div class="panel flush"><div id="gmap" class="map tall"></div></div>
      <div class="panel flush"><table class="cardtable"><thead><tr><th>Zone</th><th>Radius</th><th>Applies to</th><th>Alerts</th><th>Status</th>${allow('geofences.manage', '<th></th>')}</tr></thead><tbody>
      ${fences.map(f => `<tr><td><b>${esc(f.name)}</b> <span class="dotsev" style="background:${GEO_COLOR[f.severity] || GEO_COLOR.warning}"></span></td>
        <td>${f.radiusMeters >= 1000 ? (f.radiusMeters / 1000).toFixed(f.radiusMeters % 1000 ? 1 : 0) + ' km' : f.radiusMeters + ' m'}</td>
        <td>${esc(f.group || 'All devices')}</td>
        <td class="sub">${[f.alertOnEnter ? 'Enter' : '', f.alertOnExit ? 'Leave' : ''].filter(Boolean).join(' + ') || 'None'}</td>
        <td>${f.enabled ? '<span class="badge ok">On</span>' : '<span class="badge">Off</span>'}</td>
        ${allow('geofences.manage', `<td class="btn-row" style="justify-content:flex-end"><button class="small" data-edit="${f.id}">Edit</button><button class="small danger" data-del="${f.id}">Delete</button></td>`)}</tr>`).join('')
        || `<tr><td colspan="6" class="empty">No geofences yet.${can('geofences.manage') ? ' Create one to start tracking enter/leave.' : ''}</td></tr>`}</tbody></table></div>
      <h3>Recent activity</h3>
      <div class="panel flush"><table class="cardtable"><thead><tr><th>Device</th><th>Zone</th><th>Event</th><th>When</th></tr></thead><tbody>
      ${events.map(e => `<tr class="click" data-dev="${e.deviceId}"><td><b>${esc(e.deviceName)}</b></td><td>${esc(e.geofenceName)}</td>
        <td>${e.type === 'ENTER' ? '<span class="badge ok">Entered</span>' : '<span class="badge warn">Left</span>'}</td><td>${ago(e.at)}</td></tr>`).join('')
        || '<tr><td colspan="4" class="empty">No enter/leave events yet.</td></tr>'}</tbody></table></div>`;

    renderGeofenceMap($('#gmap', view), fences, devs);
    const center = fences[0] ? [fences[0].latitude, fences[0].longitude] : (devs[0] ? [devs[0].latitude, devs[0].longitude] : [20, 0]);
    $('#newgeo') && $('#newgeo').addEventListener('click', () => editGeofence(null, groups, center, draw));
    $$('[data-edit]', view).forEach(b => b.addEventListener('click', () => editGeofence(fences.find(f => f.id === +b.dataset.edit), groups, center, draw)));
    $$('[data-del]', view).forEach(b => b.addEventListener('click', async () => {
      const f = fences.find(x => x.id === +b.dataset.del);
      if (!await confirmDialog('Delete geofence', `Delete "${esc(f.name)}" and its history?`, 'Delete', true)) return;
      try { await api('/api/geofences/' + f.id, { method: 'DELETE' }); draw(); } catch (e) { fail(e); }
    }));
    $$('tr[data-dev]', view).forEach(tr => tr.addEventListener('click', () => go('/devices/' + tr.dataset.dev)));
  };
  await draw();
  autoRefresh(draw);
});

async function editGeofence(f, groups, center, after) {
  const isNew = !f;
  f = f || { name: '', latitude: center[0], longitude: center[1], radiusMeters: 200, enabled: true, alertOnEnter: true, alertOnExit: true, group: '', severity: 'warning' };
  const ok = await modal({
    title: isNew ? 'New geofence' : 'Edit geofence', wide: true,
    body: `<form id="gf">
      <p class="muted" style="margin-top:0">Tap the map to place the centre, then set the radius.</p>
      <div id="gedit" class="map" style="height:300px;margin-bottom:14px"></div>
      <label class="field"><span>Name</span><input name="name" value="${esc(f.name)}" placeholder="e.g. Head office" required></label>
      <label class="field"><span>Radius: <b id="rv">${f.radiusMeters}</b> m</span>
        <input name="radius" type="range" min="25" max="5000" step="25" value="${Math.min(f.radiusMeters, 5000)}"></label>
      <div class="grid cols-2">
        <label class="field"><span>Applies to group</span><select name="group"><option value="">All devices</option>${groups.map(g => `<option ${g === f.group ? 'selected' : ''}>${esc(g)}</option>`).join('')}</select></label>
        <label class="field"><span>Alert severity</span><select name="severity">${['info', 'warning', 'critical'].map(s => `<option value="${s}" ${s === f.severity ? 'selected' : ''}>${s[0].toUpperCase() + s.slice(1)}</option>`).join('')}</select></label>
      </div>
      <label class="check"><input type="checkbox" name="alertOnEnter" ${f.alertOnEnter ? 'checked' : ''}><span>Alert when a device enters</span></label>
      <label class="check"><input type="checkbox" name="alertOnExit" ${f.alertOnExit ? 'checked' : ''}><span>Alert when a device leaves</span></label>
      <label class="check"><input type="checkbox" name="enabled" ${f.enabled ? 'checked' : ''}><span>Zone is active</span></label>
      <input type="hidden" name="lat" value="${f.latitude}"><input type="hidden" name="lng" value="${f.longitude}">
    </form>`,
    onOpen: m => {
      const form = $('#gf', m);
      let latlng = [f.latitude, f.longitude];
      if (typeof L === 'undefined') { $('#gedit', m).innerHTML = '<p class="muted" style="padding:12px">Map library did not load — enter coordinates is unavailable.</p>'; return; }
      const map = L.map($('#gedit', m), { zoomControl: true }).setView(latlng, isNew ? 13 : 15);
      L.tileLayer('https://{s}.tile.openstreetmap.org/{z}/{x}/{y}.png', { maxZoom: 19, attribution: '© OpenStreetMap' }).addTo(map);
      const sev = () => GEO_COLOR[form.severity.value] || GEO_COLOR.warning;
      const marker = L.marker(latlng, { draggable: true }).addTo(map);
      let circle = L.circle(latlng, { radius: +form.radius.value, color: sev(), weight: 2, fillOpacity: 0.12 }).addTo(map);
      const setLL = ll => { latlng = [ll.lat, ll.lng]; form.lat.value = ll.lat; form.lng.value = ll.lng; marker.setLatLng(latlng); circle.setLatLng(latlng); };
      map.on('click', e => setLL(e.latlng));
      marker.on('dragend', () => setLL(marker.getLatLng()));
      form.radius.addEventListener('input', () => { $('#rv', m).textContent = form.radius.value; circle.setRadius(+form.radius.value); });
      form.severity.addEventListener('change', () => circle.setStyle({ color: sev() }));
      setTimeout(() => map._mapPane && map.invalidateSize(), 80);
    },
    actions: [{ label: 'Cancel' }, { label: 'Save geofence', cls: 'primary', handler: m => {
      const form = $('#gf', m);
      if (!form.name.value.trim()) { toast('Name is required', true); return false; }
      const body = {
        name: form.name.value.trim(), latitude: +form.lat.value, longitude: +form.lng.value, radiusMeters: +form.radius.value,
        enabled: form.enabled.checked, alertOnEnter: form.alertOnEnter.checked, alertOnExit: form.alertOnExit.checked,
        group: form.group.value || null, severity: form.severity.value
      };
      return api(isNew ? '/api/geofences' : '/api/geofences/' + f.id, { method: isNew ? 'POST' : 'PUT', body });
    } }]
  });
  if (ok) { toast('Geofence saved'); after(); }
}

// ---------- remote diagnostics bundle ----------
async function viewDiagnostics(id) {
  let b;
  try { b = await api('/api/devices/' + id + '/diagnostics'); } catch (e) { return fail(e); }
  const d = b.device;
  const yn = v => v == null ? '—' : (v ? 'Yes' : 'No');
  const openV = b.violations.filter(v => v.open);
  const counts = [['Commands', b.commands.length], ['Open issues', openV.length], ['Alerts', b.alerts.length],
    ['Geofence events', b.geofenceEvents.length], ['Battery samples', b.battery.length], ['App events', b.appEvents.length], ['Locations', b.locations.length]];
  await modal({
    title: `Diagnostics — ${d.name}`, wide: true,
    body: `<p class="muted" style="margin-top:0">Snapshot generated ${dt(b.generatedAt)}${b.generatedBy ? ' by ' + esc(b.generatedBy) : ''}. Everything the server knows about this device.</p>
      <div class="sg-rules" style="margin-bottom:14px">${counts.map(([k, n]) => `<span class="chip">${k}: <b>${n}</b></span>`).join('')}</div>
      <div class="grid cols-2">
        <div class="panel"><h3 style="margin-top:0">State</h3><dl class="kv">
          <dt>Status</dt><dd>${esc(d.status)} · ${d.online ? 'online' : 'offline'}</dd>
          <dt>Compliant</dt><dd>${yn(d.compliant)}${d.policyError ? ' · <span class="badge warn">policy error</span>' : ''}</dd>
          <dt>Policy</dt><dd>${b.policy ? `${esc(b.policy.name)} v${b.policy.version} (applied v${b.policy.appliedVersion})` : 'None'}</dd>
          <dt>OS</dt><dd>Android ${esc(d.androidVersion || '—')} · patch ${esc(d.securityPatch || '—')}</dd>
          <dt>Battery</dt><dd>${d.batteryLevel != null ? d.batteryLevel + '%' : '—'}${d.batteryHealth ? ' · ' + esc(d.batteryHealth) : ''}</dd>
          <dt>Storage</dt><dd>${d.storageFree != null && d.storageTotal != null ? bytes(d.storageFree) + ' free / ' + bytes(d.storageTotal) : '—'}</dd>
          <dt>Encrypted</dt><dd>${yn(d.isEncrypted)}</dd>
          <dt>Rooted</dt><dd>${d.isRooted ? '<span class="badge bad">Yes</span>' + (d.rootReason ? ' · ' + esc(d.rootReason) : '') : 'No'}</dd>
          <dt>Agent</dt><dd>${esc(d.agentVersion || '—')}</dd>
        </dl></div>
        <div class="panel"><h3 style="margin-top:0">Recent commands</h3>
          <table><tbody>${b.commands.slice(0, 7).map(c => `<tr><td>${esc(c.type)}</td><td><span class="badge ${/succ|complet/i.test(c.status) ? 'ok' : c.status === 'Failed' ? 'bad' : ''}">${esc(c.status)}</span></td><td class="sub">${ago(c.createdAt)}</td></tr>`).join('') || '<tr><td class="empty">None</td></tr>'}</tbody></table>
          ${openV.length ? `<h3>Open issues</h3><ul class="dr-steps">${openV.slice(0, 6).map(v => `<li>${esc(v.rule)} — ${esc(v.details)}</li>`).join('')}</ul>` : ''}
        </div>
      </div>`,
    actions: [{ label: 'Close' }, { label: 'Download full JSON', cls: 'primary', value: 'dl' }]
  }).then(v => { if (v === 'dl') window.location.href = `/api/devices/${id}/diagnostics.json`; });
}

// ---------- broadcast a command to a group ----------
const BROADCAST_CMDS = ['SYNC', 'LOCATE', 'MESSAGE', 'LOCK', 'RING', 'REBOOT'];
on('/broadcast', async view => {
  if (!can('broadcast.send')) { view.innerHTML = '<div class="panel empty">You are not allowed to broadcast.</div>'; return; }
  const [groups, smart] = await Promise.all([api('/api/devices/groups'), api('/api/smart-groups').catch(() => [])]);
  const cmds = BROADCAST_CMDS.filter(maySend);
  view.innerHTML = `<div class="page-head"><div><h1>Broadcast</h1><div class="sub">Send one command to every device in a group at once. Devices pick it up at their next check-in (instantly where push is on).</div></div></div>
    <div class="grid cols-2"><div class="panel"><form id="bcf">
      <label class="field"><span>Send to</span><select name="targetType">
        <option value="all">All devices</option>
        ${groups.length ? `<option value="group">A device group…</option>` : ''}
        ${smart.length ? `<option value="smart">A smart group…</option>` : ''}
      </select></label>
      <label class="field" id="grpwrap" hidden><span>Group</span><select name="group">${groups.map(g => `<option>${esc(g)}</option>`).join('')}</select></label>
      <label class="field" id="smartwrap" hidden><span>Smart group</span><select name="smart">${smart.map(g => `<option value="${g.id}">${esc(g.name)} (${g.memberCount})</option>`).join('')}</select></label>
      <label class="field"><span>Command</span><select name="cmd">${cmds.map(c => `<option value="${c}">${COMMAND_LABELS[c]}</option>`).join('')}</select></label>
      <label class="field" id="msgwrap" hidden><span>Message to show</span><textarea name="text" rows="3" placeholder="Text shown on every device"></textarea></label>
      <div class="sg-preview" id="bcprev">—</div>
      <div class="btn-row" style="margin-top:14px"><button class="primary" id="bcsend">Send broadcast</button></div>
    </form></div>
    <div class="panel"><h2>How it works</h2>
      <ul class="dr-steps">
        <li><b>All devices</b> reaches every active device you can see.</li>
        <li><b>Device group</b> targets a group you assign devices to.</li>
        <li><b>Smart group</b> targets a live rule-based group — only devices matching right now.</li>
        <li>Wipe and remove-management can't be broadcast — send those one device at a time.</li>
      </ul>
      <p class="muted">Every broadcast is recorded in the audit log.</p>
    </div></div>`;

  const f = $('#bcf', view);
  const sync = () => {
    $('#grpwrap', view).hidden = f.targetType.value !== 'group';
    $('#smartwrap', view).hidden = f.targetType.value !== 'smart';
    $('#msgwrap', view).hidden = f.cmd.value !== 'MESSAGE';
  };
  const target = () => ({ targetType: f.targetType.value, targetValue: f.targetType.value === 'group' ? f.group.value : f.targetType.value === 'smart' ? f.smart.value : null });
  let t;
  const preview = () => {
    clearTimeout(t);
    t = setTimeout(async () => {
      try {
        const r = await api('/api/commands/broadcast/preview', { method: 'POST', body: { ...target(), type: f.cmd.value } });
        if (!$('#bcprev', view)) return; // the page was left meanwhile
        $('#bcprev', view).textContent = `${r.count} device${r.count === 1 ? '' : 's'} will receive this`;
        $('#bcprev', view).classList.toggle('bad', r.count === 0);
      } catch (e) { if (!$('#bcprev', view)) return; $('#bcprev', view).textContent = (e && e.message) || 'Pick a target'; $('#bcprev', view).classList.add('bad'); }
    }, 200);
  };
  ['change', 'input'].forEach(ev => f.addEventListener(ev, () => { sync(); preview(); }));
  sync(); preview();

  $('#bcsend', view).addEventListener('click', async e => {
    e.preventDefault();
    const payload = f.cmd.value === 'MESSAGE' ? { text: f.text.value.trim() } : undefined;
    if (f.cmd.value === 'MESSAGE' && !payload.text) { toast('Enter a message', true); return; }
    let count = 0; try { count = (await api('/api/commands/broadcast/preview', { method: 'POST', body: { ...target(), type: f.cmd.value } })).count; } catch { }
    const label = f.targetType.value === 'all' ? 'all devices' : f.targetType.value === 'group' ? `group "${f.group.value}"` : `smart group "${f.smart.selectedOptions[0].text}"`;
    if (!await confirmDialog('Send broadcast', `Send ${COMMAND_LABELS[f.cmd.value]} to ${count} device${count === 1 ? '' : 's'} in ${label}?`, 'Send', false)) return;
    try { const r = await api('/api/commands/broadcast', { method: 'POST', body: { ...target(), type: f.cmd.value, payload } }); toast(`Queued for ${r.queued} device${r.queued === 1 ? '' : 's'}`); }
    catch (err) { fail(err); }
  });
});

// ---------- smart (dynamic) device groups ----------
const SG_OPS = {
  text: { eq: 'is', neq: 'is not', contains: 'contains' },
  select: { eq: 'is', neq: 'is not' },
  number: { eq: '=', lt: '<', gt: '>' },
  bool: { isTrue: 'is yes', isFalse: 'is no' }
};
let SG_FIELDS = null;
const sgType = key => (SG_FIELDS.find(f => f.key === key) || SG_FIELDS[0]).type;

on('/smart-groups', async view => {
  const draw = async () => {
    if (!SG_FIELDS) SG_FIELDS = (await api('/api/smart-groups/fields')).fields;
    const [groups, devGroups] = await Promise.all([api('/api/smart-groups'), api('/api/devices/groups')]);
    view.innerHTML = `<div class="page-head"><div><h1>Smart groups</h1><div class="sub">Groups whose members are worked out live from device state — no manual assignment. Membership updates as devices check in.</div></div>
      ${allow('groups.manage', '<button class="primary" id="newsg">+ New smart group</button>')}</div>
      <div class="cards">
      ${groups.map(g => `<div class="panel sg-card"><div class="sg-top"><div><h2 style="margin:0">${esc(g.name)}</h2>
        ${g.description ? `<div class="sub">${esc(g.description)}</div>` : ''}</div>
        <div class="sg-count" title="Devices matching now">${g.memberCount}</div></div>
        <div class="sg-rules">${g.rules.map(r => `<span class="chip">${sgRuleText(r)}</span>`).join(g.match === 'any' ? '<span class="sg-join">or</span>' : '<span class="sg-join">and</span>') || '<span class="muted">No rules</span>'}</div>
        <div class="btn-row" style="margin-top:12px"><button class="small" data-view="${g.id}">View ${g.memberCount} device${g.memberCount === 1 ? '' : 's'}</button>
          ${allow('groups.manage', `<button class="small" data-edit="${g.id}">Edit</button><button class="small danger" data-del="${g.id}">Delete</button>`)}</div></div>`).join('')
        || `<div class="panel empty">No smart groups yet.${can('groups.manage') ? ' Create one to auto-group devices by OS, battery, compliance and more.' : ''}</div>`}
      </div>`;
    $('#newsg') && $('#newsg').addEventListener('click', () => editSmartGroup(null, devGroups, draw));
    $$('[data-edit]', view).forEach(b => b.addEventListener('click', () => editSmartGroup(groups.find(g => g.id === +b.dataset.edit), devGroups, draw)));
    $$('[data-view]', view).forEach(b => b.addEventListener('click', () => viewSmartGroup(+b.dataset.view)));
    $$('[data-del]', view).forEach(b => b.addEventListener('click', async () => {
      const g = groups.find(x => x.id === +b.dataset.del);
      if (!await confirmDialog('Delete smart group', `Delete "${esc(g.name)}"? Devices are not affected — only the group definition is removed.`, 'Delete', true)) return;
      try { await api('/api/smart-groups/' + g.id, { method: 'DELETE' }); draw(); } catch (e) { fail(e); }
    }));
  };
  await draw();
  autoRefresh(draw);
});

function sgRuleText(r) {
  const f = SG_FIELDS.find(x => x.key === r.field);
  const label = f ? f.label : r.field;
  const opl = (SG_OPS[f ? f.type : 'text'] || {})[r.op] || r.op;
  return (f && f.type === 'bool') ? `${esc(label)} ${esc(opl)}` : `${esc(label)} ${esc(opl)} ${esc(r.value || '')}`;
}

async function viewSmartGroup(id) {
  let g;
  try { g = await api('/api/smart-groups/' + id); } catch (e) { return fail(e); }
  await modal({
    title: g.name, wide: true,
    body: `${g.description ? `<p class="muted" style="margin-top:0">${esc(g.description)}</p>` : ''}
      <div class="sg-rules" style="margin-bottom:14px">${g.rules.map(r => `<span class="chip">${sgRuleText(r)}</span>`).join(g.match === 'any' ? '<span class="sg-join">or</span>' : '<span class="sg-join">and</span>')}</div>
      <div class="panel flush" style="max-height:52vh;overflow:auto"><table><thead><tr><th>Device</th><th>Model</th><th>Android</th><th>Battery</th><th>Status</th></tr></thead><tbody>
      ${g.members.map(d => `<tr class="click" data-dev="${d.id}"><td><b>${esc(d.name)}</b>${d.group ? `<div class="sub">${esc(d.group)}</div>` : ''}</td>
        <td class="sub">${esc([d.manufacturer, d.model].filter(Boolean).join(' ') || '—')}</td><td>${esc(d.androidVersion || '—')}</td>
        <td>${d.batteryLevel != null ? d.batteryLevel + '%' : '—'}</td>
        <td>${d.online ? '<span class="badge ok">Online</span>' : '<span class="badge">Offline</span>'} ${d.compliant ? '' : '<span class="badge warn">Non-compliant</span>'}</td></tr>`).join('')
        || '<tr><td colspan="5" class="empty">No devices match right now.</td></tr>'}</tbody></table></div>`,
    onOpen: m => $$('tr[data-dev]', m).forEach(tr => tr.addEventListener('click', () => { $('#modal-root').innerHTML = ''; go('/devices/' + tr.dataset.dev); })),
    actions: [{ label: 'Close', cls: 'primary' }]
  });
}

async function editSmartGroup(g, devGroups, after) {
  const isNew = !g;
  const rules = (g && g.rules ? g.rules.map(r => ({ ...r })) : [{ field: 'androidApi', op: 'lt', value: '29' }]);
  let match = (g && g.match) || 'all';

  const valueControl = r => {
    const t = sgType(r.field);
    if (t === 'bool') return '';
    if (t === 'select') return `<select class="sg-val"><option value="">—</option>${devGroups.map(x => `<option ${x === r.value ? 'selected' : ''}>${esc(x)}</option>`).join('')}</select>`;
    return `<input class="sg-val" type="${t === 'number' ? 'number' : 'text'}" value="${esc(r.value || '')}" placeholder="${t === 'number' ? 'value' : 'text'}">`;
  };
  const opControl = r => {
    const ops = SG_OPS[sgType(r.field)];
    return `<select class="sg-op">${Object.entries(ops).map(([v, l]) => `<option value="${v}" ${v === r.op ? 'selected' : ''}>${esc(l)}</option>`).join('')}</select>`;
  };
  const rowHtml = (r, i) => `<div class="sg-row" data-i="${i}">
    <select class="sg-field">${SG_FIELDS.map(f => `<option value="${f.key}" ${f.key === r.field ? 'selected' : ''}>${esc(f.label)}</option>`).join('')}</select>
    ${opControl(r)}${valueControl(r)}
    <button type="button" class="icon-btn-sm sg-rm" title="Remove">✕</button></div>`;

  const ok = await modal({
    title: isNew ? 'New smart group' : 'Edit smart group', wide: true,
    body: `<form id="sgf">
      <label class="field"><span>Name</span><input name="name" value="${esc(g ? g.name : '')}" placeholder="e.g. Needs OS update" required></label>
      <label class="field"><span>Description (optional)</span><input name="description" value="${esc(g ? g.description || '' : '')}" placeholder="What this group is for"></label>
      <label class="field"><span>Match</span><select name="match"><option value="all" ${match === 'all' ? 'selected' : ''}>All rules (AND)</option><option value="any" ${match === 'any' ? 'selected' : ''}>Any rule (OR)</option></select></label>
      <div class="sg-head"><span>Rules</span><button type="button" class="small" id="sgadd">+ Add rule</button></div>
      <div id="sgrules"></div>
      <div class="sg-preview" id="sgprev">—</div>
    </form>`,
    onOpen: m => {
      const form = $('#sgf', m), host = $('#sgrules', m);
      const render = () => { host.innerHTML = rules.map(rowHtml).join(''); wire(); preview(); };
      const readRow = (el, i) => {
        rules[i].field = $('.sg-field', el).value;
        // keep op/value valid for the (possibly new) field type
        const ops = Object.keys(SG_OPS[sgType(rules[i].field)]);
        const opSel = $('.sg-op', el); if (opSel && ops.includes(opSel.value)) rules[i].op = opSel.value; else rules[i].op = ops[0];
        const valEl = $('.sg-val', el); rules[i].value = valEl ? valEl.value : '';
      };
      const wire = () => $$('.sg-row', host).forEach(el => {
        const i = +el.dataset.i;
        $('.sg-field', el).addEventListener('change', () => { readRow(el, i); render(); });
        const op = $('.sg-op', el); op && op.addEventListener('change', () => { rules[i].op = op.value; preview(); });
        const val = $('.sg-val', el); val && val.addEventListener('input', () => { rules[i].value = val.value; preview(); });
        $('.sg-rm', el).addEventListener('click', () => { rules.splice(i, 1); if (!rules.length) rules.push({ field: 'androidApi', op: 'lt', value: '29' }); render(); });
      });
      let pvTimer;
      const preview = () => {
        clearTimeout(pvTimer);
        pvTimer = setTimeout(async () => {
          try {
            const r = await api('/api/smart-groups/preview', { method: 'POST', body: { match: form.match.value, rules } });
            $('#sgprev', m).textContent = `Matches ${r.memberCount} device${r.memberCount === 1 ? '' : 's'} right now`;
            $('#sgprev', m).classList.remove('bad');
          } catch (e) { $('#sgprev', m).textContent = (e && e.message) || 'Check the rules'; $('#sgprev', m).classList.add('bad'); }
        }, 250);
      };
      form.match.addEventListener('change', preview);
      $('#sgadd', m).addEventListener('click', () => { rules.push({ field: 'batteryLevel', op: 'lt', value: '20' }); render(); });
      render();
    },
    actions: [{ label: 'Cancel' }, { label: isNew ? 'Create group' : 'Save', cls: 'primary', handler: m => {
      const form = $('#sgf', m);
      if (!form.name.value.trim()) { toast('Name is required', true); return false; }
      const body = { name: form.name.value.trim(), description: form.description.value.trim() || null, match: form.match.value, rules };
      return api(isNew ? '/api/smart-groups' : '/api/smart-groups/' + g.id, { method: isNew ? 'POST' : 'PUT', body });
    } }]
  });
  if (ok) { toast('Smart group saved'); after(); }
}

// ---------- disaster recovery (backups + restore) ----------
on('/dr', async view => {
  if (!isAdmin()) { view.innerHTML = '<div class="panel empty">Disaster recovery is available to admins only.</div>'; return; }
  const draw = async () => {
    const [s, rt] = await Promise.all([api('/api/dr/status'), api('/api/dr/retention')]);
    const latest = s.backups[0];
    view.innerHTML = `<div class="page-head"><div><h1>Disaster recovery</h1><div class="sub">Back up the whole console into a portable package, and redeploy it on another server if you ever need to.</div></div></div>
      <div class="tiles">
        <div class="tile"><div class="label">Database</div><div class="value">${s.databaseBytes ? bytes(s.databaseBytes) : s.provider}</div></div>
        <div class="tile"><div class="label">Devices</div><div class="value">${s.counts.devices}</div></div>
        <div class="tile ${s.autoEnabled ? 'ok' : ''}"><div class="label">Automatic backups</div><div class="value">${s.autoEnabled ? 'On' : 'Off'}</div></div>
        <div class="tile"><div class="label">Last automatic</div><div class="value" style="font-size:16px">${s.lastAutoAt ? ago(s.lastAutoAt) : '—'}</div></div>
      </div>
      <div class="grid cols-2"><div>
        <div class="panel"><h2>Back up now</h2>
          <p class="muted" style="margin-top:0">A package holds a database snapshot, all uploaded files (agent APK, Firebase keys), the server config, <b>and the deploy scripts + guide</b> — everything needed to rebuild the console on another server. Safe to run while live.</p>
          <div class="btn-row"><button class="primary" id="bknow">Create backup now</button>
            <button class="btn" id="bkfull" title="Also bundles the app binary so it deploys with no internet to GitHub">Complete deployable package</button>
            ${latest ? `<a class="btn ghost" href="/api/dr/backup/${encodeURIComponent(latest.name)}" download>Download latest</a>` : ''}</div>
          <p class="muted" style="margin:10px 0 0">The <b>Complete deployable package</b> also bundles the app itself, so it can be deployed on a fresh server with no access to GitHub (larger file).</p>
          <p class="notice" style="margin-bottom:0">A package holds your database and secrets. Keep it private, and download a copy off this server.</p>
        </div>
        <div class="panel"><h2>Automatic backups</h2><form id="drf">
          <label class="check"><input type="checkbox" name="enabled" ${s.autoEnabled ? 'checked' : ''}><span>Take backups automatically</span></label>
          <div class="grid cols-2">
            <label class="field"><span>Every</span><select name="intervalHours">${[[6, 'Every 6 hours'], [12, 'Every 12 hours'], [24, 'Every day'], [72, 'Every 3 days'], [168, 'Every week']].map(([v, l]) => `<option value="${v}" ${v === s.intervalHours ? 'selected' : ''}>${l}</option>`).join('')}</select></label>
            <label class="field"><span>Keep the newest</span><select name="retention">${[3, 5, 7, 14, 30].map(v => `<option value="${v}" ${v === s.retention ? 'selected' : ''}>${v} backups</option>`).join('')}</select></label>
          </div>
          <label class="check" style="margin-top:12px"><input type="checkbox" name="fullEnabled" ${s.fullEnabled ? 'checked' : ''}><span>Also build a <b>complete deployable package</b> on a schedule</span></label>
          <div class="grid cols-2">
            <label class="field"><span>Every</span><select name="fullIntervalDays">${[[1, 'Every day'], [3, 'Every 3 days'], [7, 'Every week'], [14, 'Every 2 weeks'], [30, 'Every month']].map(([v, l]) => `<option value="${v}" ${v === s.fullIntervalDays ? 'selected' : ''}>${l}</option>`).join('')}</select></label>
            <label class="field"><span>Keep the newest</span><select name="fullKeep">${[2, 4, 8, 12].map(v => `<option value="${v}" ${v === s.fullKeep ? 'selected' : ''}>${v} packages</option>`).join('')}</select></label>
          </div>
          <div class="btn-row"><button class="primary">Save</button></div>
          <p class="muted" style="margin-bottom:0">Stored in <code>/opt/mdm/data/backups/</code>. Full packages bundle the app and are kept separately from regular backups. If off-site backup is on, full packages are copied to the <code>full/</code> folder in your cloud storage automatically.${s.fullLastAt ? ` Last full package ${ago(s.fullLastAt)}.` : ''}</p>
        </form></div>
      </div>
      <div>
        <div class="panel"><h2>Deploy on another server</h2>
          <p class="muted" style="margin-top:0">One command, straight from the package — no repo needed:</p>
          <ol class="dr-steps">
            <li>Create a fresh Ubuntu server; open ports 80 + 443; point your domain's DNS at its IP.</li>
            <li>Copy the package across and unzip: <code>unzip mdm-backup-*.zip -d pkg &amp;&amp; cd pkg</code>.</li>
            <li>Run the one-shot deploy: <code>sudo bash deploy/deploy-from-backup.sh &lt;domain&gt; &lt;email&gt;</code>.</li>
            <li>Sign in and confirm — enrolled phones keep working, no re-enrollment.</li>
          </ol>
          <p class="muted">Every package now bundles the scripts and a <code>DEPLOY.md</code> + <code>RESTORE.md</code> guide. Full reference: <a href="https://github.com/ryaan-race/WebApp/blob/${esc(DR_BRANCH)}/docs/DISASTER-RECOVERY.md" target="_blank" rel="noopener">docs/DISASTER-RECOVERY.md</a>.</p>
        </div>
        <div class="panel"><h2>Data retention</h2><form id="rtf">
          <p class="muted" style="margin-top:0">Automatically trims old history so the database doesn't grow forever. Only prunes <b>location, battery, app-activity, app-usage and geofence history, and finished command records</b> — never devices, policies, users, alerts or the audit log.</p>
          <label class="check"><input type="checkbox" name="enabled" ${rt.enabled ? 'checked' : ''}><span>Prune old history automatically</span></label>
          <label class="field"><span>Keep history for (days)</span><input type="number" name="days" min="7" max="3650" step="1" value="${rt.days || 90}"><small>Records older than this many days are removed (7–3650). Runs about once a day.${rt.lastRunAt ? ` Last run ${ago(rt.lastRunAt)}.` : ''}</small></label>
          <div class="btn-row"><button class="primary">Save</button><button type="button" id="rt-run">Prune now</button></div>
        </form></div>
      </div></div>
      <div class="panel flush"><table class="cardtable"><thead><tr><th>Backup</th><th>Size</th><th>Created</th><th></th></tr></thead><tbody>
        ${s.backups.map(b => `<tr><td class="mono">${esc(b.name)}</td><td>${bytes(b.bytes)}</td><td>${dt(b.createdAt)}</td>
          <td class="btn-row" style="justify-content:flex-end"><a class="small btn" href="/api/dr/backup/${encodeURIComponent(b.name)}" download>Download</a><button class="small danger" data-del="${esc(b.name)}">Delete</button></td></tr>`).join('')
          || '<tr><td colspan="4" class="empty">No backups yet. Create one above.</td></tr>'}</tbody></table></div>`;

    $('#bknow').addEventListener('click', async e => {
      e.target.disabled = true; e.target.textContent = 'Creating…';
      try { const r = await api('/api/dr/backup', { method: 'POST' }); toast('Backup created: ' + r.name); draw(); }
      catch (err) { fail(err); e.target.disabled = false; e.target.textContent = 'Create backup now'; }
    });
    $('#bkfull').addEventListener('click', async e => {
      e.target.disabled = true; e.target.textContent = 'Building (bundling app)…';
      try { const r = await api('/api/dr/backup?full=true', { method: 'POST' }); toast('Complete package created: ' + r.name); draw(); }
      catch (err) { fail(err); e.target.disabled = false; e.target.textContent = 'Complete deployable package'; }
    });
    $('#drf').addEventListener('submit', async e => {
      e.preventDefault(); const f = e.target;
      try { await api('/api/dr/settings', { method: 'PUT', body: { enabled: f.enabled.checked, intervalHours: +f.intervalHours.value, retention: +f.retention.value, fullEnabled: f.fullEnabled.checked, fullIntervalDays: +f.fullIntervalDays.value, fullKeep: +f.fullKeep.value } }); toast('Saved'); draw(); }
      catch (err) { fail(err); }
    });
    $('#rtf').addEventListener('submit', async e => {
      e.preventDefault(); const f = e.target;
      try { await api('/api/dr/retention', { method: 'PUT', body: { enabled: f.enabled.checked, days: +f.days.value } }); toast('Saved'); draw(); }
      catch (err) { fail(err); }
    });
    $('#rt-run').addEventListener('click', async e => {
      if (!await confirmDialog('Prune old history', `Remove location, battery, app-activity, app-usage and geofence history, and finished command records older than ${$('input[name=days]', view).value} days? This cannot be undone.`, 'Prune now', true)) return;
      e.target.disabled = true; e.target.textContent = 'Pruning…';
      try { const r = await api('/api/dr/retention/run', { method: 'POST' }); toast(`Pruned ${r.total} old rows`); draw(); }
      catch (err) { fail(err); e.target.disabled = false; e.target.textContent = 'Prune now'; }
    });
    $$('[data-del]', view).forEach(b => b.addEventListener('click', async () => {
      if (!await confirmDialog('Delete backup', `Delete "${esc(b.dataset.del)}"? This cannot be undone.`, 'Delete', true)) return;
      try { await api('/api/dr/backup/' + encodeURIComponent(b.dataset.del), { method: 'DELETE' }); draw(); } catch (e) { fail(e); }
    }));
  };
  await draw();
});
const DR_BRANCH = 'claude/project-thread-5dggm7';

// ---------- scheduled tasks (recurring commands) ----------
const SCHED_CMD = { SYNC: 'Sync now', LOCATE: 'Get location', LOCK: 'Lock screen', REBOOT: 'Reboot', RING: 'Ring / play sound', MESSAGE: 'Show message' };
const pad2 = n => String(n).padStart(2, '0');
function utcMinutesToLocal(mins) { const d = new Date(); d.setUTCHours(Math.floor(mins / 60), mins % 60, 0, 0); return `${pad2(d.getHours())}:${pad2(d.getMinutes())}`; }
function localTimeToUtcMinutes(hhmm) { const [h, m] = hhmm.split(':').map(Number); const d = new Date(); d.setHours(h || 0, m || 0, 0, 0); return d.getUTCHours() * 60 + d.getUTCMinutes(); }
function cadenceText(t) {
  if (t.intervalMinutes > 0) {
    const m = t.intervalMinutes;
    return m % 60 === 0 ? `Every ${m / 60} h` : `Every ${m} min`;
  }
  return t.dailyAtMinutes != null ? `Daily at ${utcMinutesToLocal(t.dailyAtMinutes)}` : '—';
}

on('/schedules', async view => {
  const draw = async () => {
    const [tasks, groups] = await Promise.all([api('/api/schedules'), api('/api/devices/groups')]);
    view.innerHTML = `<div class="page-head"><div><h1>Scheduled tasks</h1><div class="sub">Run a command automatically on a schedule — e.g. a nightly sync, a reboot every morning, or a reminder message.</div></div>
      ${allow('schedules.manage', '<button class="primary" id="newtask">+ New task</button>')}</div>
      <div class="panel flush"><table class="cardtable"><thead><tr><th>Task</th><th>Action</th><th>Runs on</th><th>Schedule</th><th>Next run</th><th>Last run</th><th>Status</th>${allow('schedules.manage', '<th></th>')}</tr></thead><tbody>
      ${tasks.map(t => `<tr><td><b>${esc(t.name)}</b></td><td>${esc(SCHED_CMD[t.commandType] || t.commandType)}</td>
        <td>${esc(t.group || 'All devices')}</td><td>${esc(cadenceText(t))}</td>
        <td>${t.enabled ? (t.nextRunAt ? dt(t.nextRunAt) : '—') : '<span class="sub">paused</span>'}</td>
        <td>${t.lastRunAt ? `${ago(t.lastRunAt)} <span class="sub">(${t.lastRunCount})</span>` : '<span class="sub">never</span>'}</td>
        <td>${t.enabled ? '<span class="badge ok">On</span>' : '<span class="badge">Off</span>'}</td>
        ${allow('schedules.manage', `<td class="btn-row" style="justify-content:flex-end"><button class="small" data-run="${t.id}">Run now</button><button class="small" data-edit="${t.id}">Edit</button><button class="small danger" data-del="${t.id}">Delete</button></td>`)}</tr>`).join('')
        || `<tr><td colspan="8" class="empty">No scheduled tasks yet.</td></tr>`}</tbody></table></div>`;
    $('#newtask') && $('#newtask').addEventListener('click', () => editSchedule(null, groups, draw));
    $$('[data-edit]', view).forEach(b => b.addEventListener('click', () => editSchedule(tasks.find(t => t.id === +b.dataset.edit), groups, draw)));
    $$('[data-del]', view).forEach(b => b.addEventListener('click', async () => {
      const t = tasks.find(x => x.id === +b.dataset.del);
      if (!await confirmDialog('Delete task', `Delete "${esc(t.name)}"?`, 'Delete', true)) return;
      try { await api('/api/schedules/' + t.id, { method: 'DELETE' }); draw(); } catch (e) { fail(e); }
    }));
    $$('[data-run]', view).forEach(b => b.addEventListener('click', async () => {
      b.disabled = true;
      try { const r = await api('/api/schedules/' + b.dataset.run + '/run', { method: 'POST' }); toast(`Queued on ${r.queued} device(s)`); draw(); }
      catch (e) { fail(e); b.disabled = false; }
    }));
  };
  await draw();
  autoRefresh(draw);
});

async function editSchedule(t, groups, after) {
  const isNew = !t;
  t = t || { name: '', enabled: true, commandType: 'SYNC', messageText: '', group: '', intervalMinutes: 1440, dailyAtMinutes: null };
  const mode = t.intervalMinutes > 0 ? 'interval' : 'daily';
  const ok = await modal({
    title: isNew ? 'New scheduled task' : 'Edit scheduled task',
    body: `<form id="sf">
      <label class="field"><span>Name</span><input name="name" value="${esc(t.name)}" placeholder="e.g. Nightly sync" required></label>
      <div class="grid cols-2">
        <label class="field"><span>Action</span><select name="commandType">${Object.entries(SCHED_CMD).filter(([k]) => k === t.commandType || maySend(k)).map(([k, l]) => `<option value="${k}" ${k === t.commandType ? 'selected' : ''}>${l}</option>`).join('')}</select></label>
        <label class="field"><span>Runs on</span><select name="group"><option value="">All devices</option>${groups.map(g => `<option ${g === t.group ? 'selected' : ''}>${esc(g)}</option>`).join('')}</select></label>
      </div>
      <label class="field" id="msgf" ${t.commandType === 'MESSAGE' ? '' : 'hidden'}><span>Message to show</span><input name="messageText" value="${esc(t.messageText || '')}"></label>
      <label class="field"><span>How often</span><select name="mode"><option value="interval" ${mode === 'interval' ? 'selected' : ''}>Every…</option><option value="daily" ${mode === 'daily' ? 'selected' : ''}>Once a day</option></select></label>
      <div class="grid cols-2">
        <label class="field" id="intf"><span>Interval</span><select name="interval">
          ${[['15', 'Every 15 minutes'], ['30', 'Every 30 minutes'], ['60', 'Every hour'], ['180', 'Every 3 hours'], ['360', 'Every 6 hours'], ['720', 'Every 12 hours'], ['1440', 'Every day']].map(([v, l]) => `<option value="${v}" ${+v === t.intervalMinutes ? 'selected' : ''}>${l}</option>`).join('')}
        </select></label>
        <label class="field" id="dailyf"><span>At (your local time)</span><input name="daily" type="time" value="${t.dailyAtMinutes != null ? utcMinutesToLocal(t.dailyAtMinutes) : '09:00'}"></label>
      </div>
      <label class="check"><input type="checkbox" name="enabled" ${t.enabled ? 'checked' : ''}><span>Task is on</span></label>
    </form>`,
    onOpen: m => {
      const f = $('#sf', m);
      const sync = () => {
        $('#msgf', m).hidden = f.commandType.value !== 'MESSAGE';
        const daily = f.mode.value === 'daily';
        $('#intf', m).hidden = daily; $('#dailyf', m).hidden = !daily;
      };
      f.commandType.addEventListener('change', sync); f.mode.addEventListener('change', sync); sync();
    },
    actions: [{ label: 'Cancel' }, { label: 'Save task', cls: 'primary', handler: m => {
      const f = $('#sf', m);
      if (!f.name.value.trim()) { toast('Name is required', true); return false; }
      const daily = f.mode.value === 'daily';
      const body = {
        name: f.name.value.trim(), enabled: f.enabled.checked, commandType: f.commandType.value,
        messageText: f.messageText.value, group: f.group.value || null,
        intervalMinutes: daily ? 0 : +f.interval.value,
        dailyAtMinutes: daily ? localTimeToUtcMinutes(f.daily.value) : null
      };
      return api(isNew ? '/api/schedules' : '/api/schedules/' + t.id, { method: isNew ? 'POST' : 'PUT', body });
    } }]
  });
  if (ok) { toast('Task saved'); after(); }
}

// ---------- reports & export ----------
on('/reports', async view => {
  const draw = async () => {
    const [s, re] = await Promise.all([api('/api/reports/summary'), isAdmin() ? api('/api/reports/email') : Promise.resolve(null)]);
    const DOW = ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'];
    view.innerHTML = `<div class="page-head"><div><h1>Reports</h1><div class="sub">Fleet summary and data export. Generated ${dt(s.generatedAt)}.</div></div>
      <button class="btn" id="print">Print / Save as PDF</button></div>
      <div id="report-body" style="margin-bottom:16px">
      <div class="tiles">
        <div class="tile"><div class="label">Managed devices</div><div class="value">${s.total}</div></div>
        <div class="tile ok"><div class="label">Online</div><div class="value">${s.online}</div></div>
        <div class="tile ok"><div class="label">Compliant</div><div class="value">${s.compliant}</div></div>
        <div class="tile ${s.nonCompliant ? 'warn' : ''}"><div class="label">Not compliant</div><div class="value">${s.nonCompliant}</div></div>
        <div class="tile ${s.rooted ? 'bad' : ''}"><div class="label">Rooted</div><div class="value">${s.rooted}</div></div>
        <div class="tile ${s.lost ? 'bad' : ''}"><div class="label">Lost mode</div><div class="value">${s.lost}</div></div>
        <div class="tile ${s.openAlerts ? 'warn' : ''}"><div class="label">Open alerts</div><div class="value">${s.openAlerts}</div></div>
      </div>
      <div class="grid cols-2">
        <div class="panel"><h2>Devices by group</h2>${breakdown(s.groups, 'group', s.total)}</div>
        <div class="panel"><h2>Android versions</h2>${breakdown(s.androidVersions, 'version', s.total)}</div>
      </div>
      </div>
      <div class="panel no-print"><h2>Export data (CSV)</h2>
        <p class="muted" style="margin-top:0">Download spreadsheet-ready exports. CSV opens in Excel, Google Sheets or Numbers.</p>
        <div class="btn-row" style="flex-wrap:wrap;gap:8px">
          <a class="btn" href="/api/reports/devices.csv">Device inventory</a>
          ${allow('compliance.view', '<a class="btn" href="/api/reports/compliance.csv">Compliance</a>')}
          ${allow('alerts.view', '<a class="btn" href="/api/reports/alerts.csv">Alerts history</a>')}
          ${allow('activity.view', '<a class="btn" href="/api/reports/apps.csv">App inventory</a>')}
          ${isAdmin() ? '<a class="btn" href="/api/reports/audit.csv">Audit log</a>' : ''}
        </div>
        <p class="muted" style="margin-bottom:0">For a PDF, use <b>Print / Save as PDF</b> above and choose “Save as PDF” as the printer.</p>
      </div>
      ${re ? `<div class="panel no-print"><h2>Scheduled email report</h2>
        <p class="muted" style="margin-top:0">Email this fleet summary on a schedule, with the full device list attached as a CSV. Uses the SMTP settings in Settings → Email alerts.${re.smtpConfigured ? '' : ' <span class="badge warn">Set up SMTP first</span>'}${re.lastSentAt ? `<br><small>Last sent ${ago(re.lastSentAt)}.</small>` : ''}</p>
        <form id="ref">
          <label class="check"><input type="checkbox" name="enabled" ${re.enabled ? 'checked' : ''}><span>Email the fleet report on a schedule</span></label>
          <label class="field"><span>Send to</span><input name="to" value="${esc(re.to || '')}" placeholder="ops@yourcompany.com"></label>
          <div class="grid cols-3">
            <label class="field"><span>How often</span><select name="frequency">${[['daily', 'Every day'], ['weekly', 'Every week']].map(([v, l]) => `<option value="${v}" ${v === re.frequency ? 'selected' : ''}>${l}</option>`).join('')}</select></label>
            <label class="field" id="ref-dow-wrap"><span>Day</span><select name="dow">${DOW.map((l, i) => `<option value="${i}" ${i === re.dow ? 'selected' : ''}>${l}</option>`).join('')}</select></label>
            <label class="field"><span>Hour (UTC)</span><select name="hour">${Array.from({ length: 24 }, (_, i) => `<option value="${i}" ${i === re.hour ? 'selected' : ''}>${String(i).padStart(2, '0')}:00</option>`).join('')}</select></label>
          </div>
          <div class="btn-row"><button class="primary">Save</button><button type="button" id="re-test">Send now</button></div>
        </form></div>` : ''}`;
    $('#print').addEventListener('click', () => window.print());
    const ref = $('#ref');
    if (ref) {
      const syncDow = () => { $('#ref-dow-wrap').hidden = ref.frequency.value !== 'weekly'; };
      syncDow(); ref.frequency.addEventListener('change', syncDow);
      const body = () => ({ enabled: ref.enabled.checked, to: ref.to.value, frequency: ref.frequency.value, hour: +ref.hour.value, dow: +ref.dow.value });
      ref.addEventListener('submit', async e => { e.preventDefault(); try { await api('/api/reports/email', { method: 'PUT', body: body() }); toast('Saved'); draw(); } catch (err) { fail(err); } });
      $('#re-test').addEventListener('click', async e => {
        try { await api('/api/reports/email', { method: 'PUT', body: body() }); await api('/api/reports/email/test', { method: 'POST' }); toast('Report emailed'); }
        catch (err) { fail(err); }
      });
    }
  };
  await draw();
  autoRefresh(draw, 120000);
});
function breakdown(rows, key, total) {
  if (!rows || !rows.length) return '<p class="muted">No data yet.</p>';
  const max = Math.max(...rows.map(r => r.count), 1);
  return `<div class="bars">${rows.slice(0, 10).map(r => `<div class="bar-row"><span>${esc(r[key] || '—')}</span><div class="track"><i style="width:${Math.round(r.count / max * 100)}%"></i></div><span>${r.count}</span></div>`).join('')}</div>`;
}

// ---------- app activity (fleet-wide install/uninstall feed) ----------
on('/app-events', async (view, params) => {
  const draw = async () => {
    const type = $('#aetype') ? $('#aetype').value : (params.get('type') || '');
    const search = $('#aeq') ? $('#aeq').value : '';
    const events = await api('/api/app-events?' + new URLSearchParams({ type, search }));
    const body = events.map(e => { const [l, c] = APP_EVENT_LABEL[e.type] || [e.type, '']; return `<tr class="click" data-dev="${e.deviceId}"><td>${dt(e.at)}</td><td><span class="badge ${c}">${l}</span></td>
      <td><b>${esc(e.label || e.packageName)}</b><div class="sub mono">${esc(e.packageName)}</div></td><td>${esc(e.deviceName || '')}</td><td>${esc(e.versionName || '')}</td></tr>`; }).join('')
      || '<tr><td colspan="5" class="empty">No app changes recorded yet.</td></tr>';
    if ($('#aerows')) { $('#aerows').innerHTML = body; $$('#aerows tr.click').forEach(tr => tr.addEventListener('click', () => go('/devices/' + tr.dataset.dev))); return; }
    view.innerHTML = `<div class="page-head"><div><h1>App activity</h1><div class="sub">Every app installed, updated or removed across your devices.</div></div></div>
      <div class="panel flush"><div class="toolbar"><input type="search" id="aeq" placeholder="Search app or package" value="${esc(search)}">
        <select id="aetype"><option value="">All changes</option><option value="INSTALLED">Installed</option><option value="UNINSTALLED">Uninstalled</option><option value="UPDATED">Updated</option></select></div>
        <table class="cardtable"><thead><tr><th>When</th><th>Change</th><th>App</th><th>Device</th><th>Version</th></tr></thead><tbody id="aerows">${body}</tbody></table></div>`;
    $$('#aerows tr.click', view).forEach(tr => tr.addEventListener('click', () => go('/devices/' + tr.dataset.dev)));
    let t; $('#aeq').addEventListener('input', () => { clearTimeout(t); t = setTimeout(draw, 250); });
    $('#aetype').addEventListener('change', draw);
  };
  await draw();
  autoRefresh(draw, 60000, t => t === 'device');
});

// ---------- settings ----------
on('/settings', async (view, params) => {
  if (params.get('s') === 'users') return location.replace('#/access');
  const [s, he, apiKeys] = await Promise.all([api('/api/settings'), isAdmin() ? api('/api/health-report/settings') : Promise.resolve(null), isAdmin() ? api('/api/api-keys') : Promise.resolve(null)]);
  const ro = isAdmin() ? '' : 'disabled';
  const fb = s.firebase;
  const themeCard = (key, label, ic) => `<button type="button" class="theme-card" data-theme-set="${key}"><i class="pv ${key}"><i></i><i></i></i><span>${ic}${label}</span></button>`;
  view.innerHTML = `${pageHead('Settings', 'Console, notifications and access')}
    <div class="split"><div class="sec-nav" role="group" aria-label="Settings sections"></div><div class="sec-body">
      <div class="panel" data-sec="appearance"><h2>Theme</h2><p class="muted" style="margin-top:0">Applies to this browser. The switch in the top bar changes between light and dark at any time.</p>
        <div class="theme-cards">${themeCard('light', 'Light', ICONS.sun)}${themeCard('dark', 'Dark', ICONS.moon)}${themeCard('system', 'System', ICONS.system)}</div></div>
      <div class="panel" data-sec="${isAdmin() ? 'appearance org notify email' : 'org'}"><form id="sf">
        <div data-sec="org"><h2>Organization</h2>
        <label class="field"><span>Organization name</span><input name="organizationName" value="${esc(s.organizationName || '')}" ${ro}><small>Shown on devices as "Managed by …".</small></label>
        <label class="field"><span>Public server URL</span><input name="publicBaseUrl" value="${esc(s.publicBaseUrl || '')}" placeholder="https://mdm.yourcompany.com" ${ro}>
          <small>The address phones use to reach this server. Must be HTTPS with a valid certificate for QR enrollment. Now: <code>${esc(s.effectiveBaseUrl)}</code></small></label>
        </div>
        ${adminOnly(`<div data-sec="appearance"><h2>Branding</h2><p class="muted" style="margin-top:0">Shown in the sidebar, on the sign-in page and in emails. The logo is under <a href="#/settings?s=company">Company</a>.</p>
        <div class="grid cols-2">
          <label class="field"><span>Console name</span><input name="brandName" value="${esc(s.brandName || '')}" placeholder="Prime Shield"><small>Shown in the sidebar and on the sign-in page.</small></label>
          <label class="field"><span>Accent colour</span><input name="brandAccent" type="color" value="${esc(s.brandAccent || '#2563eb')}"><small>Buttons, links and highlights.</small></label>
        </div></div>`)}
        ${adminOnly(`<div data-sec="notify"><h2>Notifications</h2>
        <label class="field"><span>Webhook URL</span><input name="webhookUrl" value="${esc(s.webhookUrl || '')}" placeholder="https://… Slack or Teams incoming webhook">
          <small>An incoming webhook for Slack or Microsoft Teams, or any HTTPS endpoint.</small></label>
        <div class="grid cols-2">
          <label class="field"><span>Webhook format</span><select name="webhookType">${[['generic', 'Generic JSON'], ['slack', 'Slack'], ['teams', 'Microsoft Teams']].map(([v, l]) => `<option value="${v}" ${v === s.webhookType ? 'selected' : ''}>${l}</option>`).join('')}</select></label>
          <label class="field"><span>Notify for</span><select name="alertMinSeverity">${[['info', 'Info and above'], ['warning', 'Warning and above'], ['critical', 'Critical only']].map(([v, l]) => `<option value="${v}" ${v === s.alertMinSeverity ? 'selected' : ''}>${l}</option>`).join('')}</select></label>
        </div>
        <h3>Audit forwarding (SIEM)</h3>
        <label class="field"><span>SIEM endpoint URL</span><input name="siemWebhookUrl" value="${esc(s.siemWebhookUrl || '')}" placeholder="https://… collector that accepts NDJSON">
          <small>Audit-log events are POSTed here as newline-delimited JSON (one event per line) within ~30 s, for Splunk HEC, Elastic, Datadog or any HTTPS collector. Leave blank to turn off.</small></label>
        </div>
        <div data-sec="email"><h2>Email and SMTP</h2><p class="muted" style="margin-top:0">Used for alerts, digests, health emails and reports.</p>
        <div class="grid cols-2">
          <label class="field"><span>SMTP host</span><input name="smtpHost" value="${esc(s.smtp && s.smtp.host || '')}" placeholder="smtp.gmail.com"></label>
          <label class="field"><span>Port</span><input name="smtpPort" value="${esc(s.smtp && s.smtp.port || '')}" placeholder="587"></label>
        </div>
        <div class="grid cols-2">
          <label class="field"><span>Username</span><input name="smtpUser" value="${esc(s.smtp && s.smtp.user || '')}" autocomplete="off"></label>
          <label class="field"><span>Password</span><input type="password" name="smtpPassword" placeholder="${s.smtp && s.smtp.hasPassword ? '•••••• (saved — blank keeps it)' : ''}" autocomplete="new-password"></label>
        </div>
        <div class="grid cols-2">
          <label class="field"><span>From address</span><input name="smtpFrom" value="${esc(s.smtp && s.smtp.from || '')}" placeholder="mdm@yourcompany.com"></label>
          <label class="field"><span>Send alerts to</span><input name="smtpTo" value="${esc(s.smtp && s.smtp.to || '')}" placeholder="it@yourcompany.com, ops@…"></label>
        </div>
        <label class="check"><input type="checkbox" name="smtpUseSsl" ${s.smtp && s.smtp.useSsl ? 'checked' : ''}><span>Force TLS (ports 587 and 465 already use TLS automatically — only tick this for a non-standard port)</span></label>
        <small class="muted">For Gmail: host <code>smtp.gmail.com</code>, port <code>587</code>, username your Gmail address, and a <b>Google App Password</b> (not your normal password).</small>
        </div>
        <div class="btn-row"><button class="primary">Save</button><button type="button" id="testhook" data-sec="notify">Test webhook</button><button type="button" id="testsiem" data-sec="notify">Test SIEM</button><button type="button" id="testemail" data-sec="email">Test email</button></div>`)}</form></div>
      <div class="panel" data-sec="push"><h2>Instant push (Firebase Cloud Messaging)</h2>
        <p>${fb.clientConfigured && fb.canSend ? `<span class="badge ok">On</span> Project <code>${esc(fb.projectId)}</code>. Commands reach phones within seconds.`
          : '<span class="badge">Off</span> Phones pick up commands at their next check-in (default every 60 s).'}</p>
        <dl class="kv"><dt>App config</dt><dd>${fb.clientConfigured ? '<span class="badge ok">google-services.json uploaded</span>' : 'Not uploaded'}</dd>
          <dt>Server key</dt><dd>${fb.canSend ? '<span class="badge ok">Service account uploaded</span>' : 'Not uploaded'}</dd></dl>
        ${adminOnly(`<form id="fbf" style="margin-top:12px">
          <label class="field"><span>google-services.json</span><input type="file" name="googleServices" accept=".json"><small>Firebase console → Project settings → Add Android app with package <code>com.webapp.mdmagent</code> → download.</small></label>
          <label class="field"><span>Service account key (.json)</span><input type="file" name="serviceAccount" accept=".json"><small>Project settings → Service accounts → Generate new private key. Stored only on this server.</small></label>
          <div class="btn-row"><button class="primary">Upload</button>${fb.clientConfigured || fb.canSend ? '<button type="button" class="danger" id="fbdel">Turn off push</button>' : ''}</div></form>`)}
      </div>
      <div class="panel" data-sec="agent"><h2>Android agent</h2>
        ${s.agent.uploaded ? `<dl class="kv"><dt>Status</dt><dd><span class="badge ok">Uploaded</span></dd><dt>Version</dt><dd>${esc(s.agent.version || '—')}</dd>
          <dt>Uploaded</dt><dd>${dt(s.agent.uploadedAt)}</dd><dt>Checksum</dt><dd class="mono" style="font-size:12px;overflow-wrap:anywhere">${esc(s.agent.sha256)}</dd>
          <dt>Download</dt><dd><a href="/agent/agent.apk">agent.apk</a></dd></dl>` : '<div class="notice">No agent uploaded yet. Enrollment needs it.</div>'}
        ${s.agent.uploaded ? adminOnly('<div id="ota-rollout" class="ota-box"><span class="muted">Loading agent rollout…</span></div>') : ''}
        <p class="muted">A new APK is uploaded <strong>staged</strong>: it goes only to the test devices you pick (above), so a bad build can't reach the whole fleet. Check them, then release it to everyone — each phone self-updates over the air and never downgrades. Package <code>${esc(s.agent.packageName)}</code>. Get the signed APK from the GitHub Actions build of the <code>android</code> folder.</p>
        ${adminOnly(`<form id="af"><div class="btn-row apk-row"><input type="file" name="file" accept=".apk" required style="flex:2"><input name="version" placeholder="Version, e.g. 1.0.0" style="flex:1"><button class="primary">Upload</button></div>
          <label class="check" style="margin-top:8px"><input type="checkbox" name="stageall"><span>Release to all devices immediately<small>Skip testing and send to every phone at once — only for a build you've already verified.</small></span></label></form>`)}
      </div>
      ${adminOnly(`<div class="panel" data-sec="company"><h2>Company</h2>
        <p class="muted" style="margin-top:0">Your company details and logo. The logo appears in the sidebar, on the sign-in page and at the top of health emails.</p>
        <form id="cf">
          <label class="field"><span>Company name</span><input name="name" value="${esc((s.company && s.company.name) || '')}" placeholder="Prime Fixel"><small>Shown as the brand name on email templates.</small></label>
          <label class="field"><span>Address</span><textarea name="address" rows="2" placeholder="Street, city, state, PIN">${esc((s.company && s.company.address) || '')}</textarea></label>
          <div class="grid cols-2">
            <label class="field"><span>Phone</span><input name="phone" value="${esc((s.company && s.company.phone) || '')}" placeholder="+91 …"></label>
            <label class="field"><span>Email</span><input name="email" type="email" value="${esc((s.company && s.company.email) || '')}" placeholder="hello@primefixel.com"></label>
          </div>
          <label class="field"><span>Website</span><input name="website" value="${esc((s.company && s.company.website) || '')}" placeholder="https://primefixel.com"></label>
          <button class="primary">Save company details</button>
        </form>
        <h3>IT contact for staff</h3>
        <p class="muted" style="margin-top:0">Shown on the <a href="#/devicepolicy">Device-use policy</a> as the person to call when a phone is lost or stolen.</p>
        <form id="itf">
          <div class="grid cols-2">
            <label class="field"><span>Contact name</span><input name="contact" value="${esc((s.itContact && s.itContact.name) || '')}" placeholder="Full name"></label>
            <label class="field"><span>Phone</span><input name="phone" type="tel" value="${esc((s.itContact && s.itContact.phone) || '')}" placeholder="+91 …"></label>
          </div>
          <label class="field"><span>Email</span><input name="email" value="${esc((s.itContact && s.itContact.email) || '')}" placeholder="support@yourcompany.com"><small>For more than one address, separate them with commas.</small></label>
          <button class="primary">Save IT contact</button>
        </form>
        <h3>Company logo</h3>
        <p class="muted" style="margin-top:0">PNG, JPG or SVG, under 2 MB. Square works best.</p>
        ${s.brandHasLogo ? `<div class="logo-preview"><img src="/brand/logo?v=${Date.now()}" alt="Current logo"></div>` : ''}
        <form id="logof" class="btn-row"><input type="file" name="file" accept="image/*" required style="flex:2"><button class="primary">Upload</button>${s.brandHasLogo ? '<button type="button" class="danger" id="logodel">Remove</button>' : ''}</form>
      </div>`)}
      ${he ? `<div class="panel" data-sec="health"><h2>System health email</h2>
        <p class="muted" style="margin-top:0">A scheduled status report (app, server, storage, database, backups, certificate) sent by email. Uses the <a href="#/settings?s=email">SMTP settings</a> to send.${he.smtpConfigured ? '' : ' <span class="badge warn">Set up SMTP first</span>'} ${he.lastSentAt ? `<br><small>Last sent ${ago(he.lastSentAt)}.</small>` : ''}</p>
        <form id="hef">
          <label class="check"><input type="checkbox" name="enabled" ${he.enabled ? 'checked' : ''}><span>Send the health report automatically</span></label>
          <div class="grid cols-2">
            <label class="field"><span>Send to</span><input name="to" value="${esc(he.to || '')}" placeholder="primefixel@gmail.com"></label>
            <label class="field"><span>How often</span><select name="intervalHours">${[[6, 'Every 6 hours (4/day)'], [12, 'Every 12 hours (2/day)'], [24, 'Once a day'], [8, 'Every 8 hours (3/day)']].map(([v, l]) => `<option value="${v}" ${v === he.intervalHours ? 'selected' : ''}>${l}</option>`).join('')}</select></label>
          </div>
          <h3>Email template</h3>
          <label class="field"><span>Subject</span><input name="subject" value="${esc(he.subject || '')}" placeholder="${esc(he.defaults.subject)}"><small>Placeholders: <code>{status}</code> <code>{org}</code> <code>{time}</code>.</small></label>
          <div class="grid cols-2">
            <label class="field"><span>Heading</span><input name="title" value="${esc(he.title || '')}" placeholder="${esc(he.defaults.title)}"></label>
            <label class="field"><span>Accent colour</span><input name="accent" type="color" value="${esc(he.accent || '#2563eb')}"></label>
          </div>
          <label class="field"><span>Theme</span><select name="style">${[['light', 'Light'], ['dark', 'Dark']].map(([v, l]) => `<option value="${v}" ${v === (he.style === 'dark' ? 'dark' : 'light') ? 'selected' : ''}>${l}</option>`).join('')}</select><small>Light or dark colours for the one professional design. Applies to all notification emails (health, alerts, fleet report).</small></label>
          <label class="field"><span>Intro text</span><textarea name="intro" rows="2" placeholder="${esc(he.defaults.intro)}">${esc(he.intro || '')}</textarea></label>
          <label class="field"><span>Footer</span><textarea name="footer" rows="2" placeholder="${esc(he.defaults.footer)}">${esc(he.footer || '')}</textarea></label>
          <p class="muted"><small>Email clients don't run JavaScript, so the message is rich HTML with inline styling (which is what mail supports). Preview shows exactly what recipients see.</small></p>
          <div class="btn-row"><button class="primary">Save</button><button type="button" id="he-preview">Preview</button><button type="button" id="he-test">Send test now</button></div>
        </form>
      </div>` : ''}
      <div class="panel" data-sec="account"><h2>Your account</h2>
        <dl class="kv"><dt>Signed in as</dt><dd>${esc(state.me.username)} (${esc(state.me.planName)})</dd>
          <dt>Two-factor sign-in</dt><dd>${state.me.twoFactor ? '<span class="badge ok">On</span> <button class="small" id="tfa-off">Turn off</button>' : '<span class="badge warn">Off</span> <button class="small primary" id="tfa-on">Set up</button>'}</dd></dl>
        ${window.IS_DEMO ? "" : adminOnly(`<p class="${s.passwordResetMissing ? 'notice' : 'muted'}">${{ email: 'Password reset by email is off. Set up the <a href="#/settings?s=email">email server</a> first.', url: 'Password reset by email is off. Fill in the Public server URL under <a href="#/settings?s=org">Organization</a> first.' }[s.passwordResetMissing] || (state.me.email ? 'Password reset links go to <b>' + esc(state.me.email) + '</b>.' : 'Your account has no email address, so you cannot get a password reset link. Add one in <a href="#/access">Users and access</a>.')}</p>`)}
        <h3>Change password</h3><form id="pwf">
        <label class="field"><span>Current password</span><input type="password" name="currentPassword" autocomplete="current-password" required></label>
        <label class="field"><span>New password</span><input type="password" name="newPassword" autocomplete="new-password" minlength="10" required></label>
        <button class="primary">Change password</button></form>
        <h3>Signed-in devices</h3>
        <p class="muted" style="margin-top:0">Every browser and device you're signed in on. Sign out any you don't recognise.</p>
        <div class="list" id="sessions"><p class="muted">Loading…</p></div>
        <p><button class="small" id="signout-others">Sign out all other devices</button></p></div>
      ${adminOnly(`<div class="panel" data-sec="security"><h2>Security</h2>
        <label class="switch-row"><span><b>Second-admin approval for risky actions</b><small>When on, a factory reset, remove-management, or broadcast waits in <a href="#/approvals">Approvals</a> until a different admin approves it. The person who requests it can't approve their own.</small></span><input type="checkbox" class="switch" id="approvals-toggle"></label></div>`)}
      ${adminOnly(`<div class="panel" data-sec="sso"><h2>Single sign-on</h2>
        <p>${s.sso.enabled ? `<span class="badge ok">On</span> Microsoft Entra ID tenant <code>${esc(s.sso.tenantId)}</code>. ${s.sso.autoProvisionRole ? `New users get the ${esc(s.sso.autoProvisionRole)} role.` : 'Only people added in <a href="#/access">Users and access</a> (matched by email) can sign in.'}`
          : '<span class="badge">Off</span> Set <code>Mdm:EntraId</code> in appsettings.json to let staff sign in with their Microsoft work account. See docs/DEPLOY-IIS.md.'}</p></div>`)}
      ${apiKeys ? `<div class="panel" data-sec="api"><h2>API keys</h2>
        <p class="muted" style="margin-top:0">Read-only keys so other systems can pull device and alert data over HTTP (<code>GET /api/v1/devices</code>, <code>/alerts</code>, <code>/summary</code>). Send the key as an <code>Authorization: Bearer …</code> or <code>X-Api-Key</code> header. Keys can read but never change anything.</p>
        <table class="cardtable"><thead><tr><th>Name</th><th>Key</th><th>Last used</th><th>Created</th><th></th></tr></thead><tbody id="apikey-rows">
        ${apiKeys.map(k => `<tr${k.revoked ? ' class="muted"' : ''}><td><b>${esc(k.name)}</b>${k.revoked ? ' <span class="badge">Revoked</span>' : ''}</td>
          <td class="mono">${esc(k.prefix)}…</td><td>${k.lastUsedAt ? ago(k.lastUsedAt) : '<span class="sub">never</span>'}</td><td>${dt(k.createdAt)}</td>
          <td class="btn-row" style="justify-content:flex-end">${k.revoked ? '' : `<button class="small danger" data-revoke="${k.id}">Revoke</button>`}</td></tr>`).join('')
          || '<tr><td colspan="5" class="empty">No API keys yet.</td></tr>'}</tbody></table>
        <p><button class="small" id="addkey">+ Create API key</button></p></div>` : ''}
    </div></div>`;
  sectionNav(view, settingsSections(), params.get('s') || 'appearance', '/settings');
  applyTheme();

  $('#sf').addEventListener('submit', async e => {
    e.preventDefault();
    const f = e.target;
    const body = { organizationName: f.organizationName.value, publicBaseUrl: f.publicBaseUrl.value };
    if (isAdmin()) Object.assign(body, {
      webhookUrl: f.webhookUrl.value, webhookType: f.webhookType.value, alertMinSeverity: f.alertMinSeverity.value,
      smtpHost: f.smtpHost.value, smtpPort: f.smtpPort.value, smtpUser: f.smtpUser.value, smtpPassword: f.smtpPassword.value,
      smtpFrom: f.smtpFrom.value, smtpTo: f.smtpTo.value, smtpUseSsl: f.smtpUseSsl.checked,
      siemWebhookUrl: f.siemWebhookUrl.value,
      brandName: f.brandName.value, brandAccent: f.brandAccent.value
    });
    try { await api('/api/settings', { method: 'PUT', body }); toast('Saved'); const me = await api('/api/auth/me'); state.org = me.organizationName; await loadBranding(); renderShell(); route(); } catch (err) { fail(err); }
  });
  $('#testhook') && $('#testhook').addEventListener('click', async () => { try { await api('/api/settings/test-webhook', { method: 'POST' }); toast('Test sent to the webhook'); } catch (e) { fail(e); } });
  $('#testemail') && $('#testemail').addEventListener('click', async () => {
    try { const r = await api('/api/settings/test-email', { method: 'POST', body: {} }); toast('Test email sent to ' + r.sent); } catch (e) { fail(e); }
  });
  $('#testsiem') && $('#testsiem').addEventListener('click', async () => {
    try { await api('/api/settings/test-siem', { method: 'POST' }); toast('Test event sent to the SIEM endpoint'); } catch (e) { fail(e); }
  });
  const heBody = () => { const f = $('#hef'); return {
    enabled: f.enabled.checked, to: f.to.value, intervalHours: parseInt(f.intervalHours.value, 10),
    subject: f.subject.value, title: f.title.value, intro: f.intro.value, footer: f.footer.value, accent: f.accent.value, style: f.style.value };
  };
  const heSave = async () => { await api('/api/health-report/settings', { method: 'PUT', body: heBody() }); };
  $('#hef') && $('#hef').addEventListener('submit', async e => {
    e.preventDefault();
    try { await heSave(); toast('Health email settings saved'); } catch (err) { fail(err); }
  });
  $('#he-preview') && $('#he-preview').addEventListener('click', async () => {
    try {
      await heSave();
      const res = await fetch('/api/health-report/preview', { credentials: 'same-origin' });
      const html = await res.text();
      modal({ title: 'Health email preview', wide: true,
        body: `<iframe srcdoc="${esc(html)}" style="width:100%;height:60vh;border:1px solid var(--border);border-radius:8px;background:#f5f6f8"></iframe>`,
        actions: [{ label: 'Close' }] });
    } catch (e) { fail(e); }
  });
  $('#he-test') && $('#he-test').addEventListener('click', async () => {
    try { await heSave(); await api('/api/health-report/test', { method: 'POST' }); toast('Test health email sent'); }
    catch (e) { fail(e); }
  });
  $('#cf') && $('#cf').addEventListener('submit', async e => {
    e.preventDefault();
    const f = e.target;
    const body = { name: f.name.value, address: f.address.value, phone: f.phone.value, email: f.email.value, website: f.website.value };
    try { await api('/api/settings/company', { method: 'PUT', body }); toast('Company details saved'); } catch (err) { fail(err); }
  });
  $('#itf') && $('#itf').addEventListener('submit', async e => {
    e.preventDefault();
    const f = e.target;
    const body = { name: f.contact.value, phone: f.phone.value, email: f.email.value };
    try { await api('/api/settings/it-contact', { method: 'PUT', body }); toast('IT contact saved'); } catch (err) { fail(err); }
  });
  $('#fbf') && $('#fbf').addEventListener('submit', async e => {
    e.preventDefault();
    try { await api('/api/settings/firebase', { method: 'POST', body: new FormData(e.target) }); toast('Firebase settings saved. Phones register at their next check-in.'); route(); } catch (err) { fail(err); }
  });
  $('#fbdel') && $('#fbdel').addEventListener('click', async () => {
    if (!await confirmDialog('Turn off push', 'Remove the Firebase files? Phones go back to checking in on their timer.', 'Turn off', true)) return;
    try { await api('/api/settings/firebase', { method: 'DELETE' }); route(); } catch (e) { fail(e); }
  });
  // The build names its file after its version, so there is nothing to type.
  $('#af') && $('#af').file.addEventListener('change', e => {
    const v = /\d+(?:\.\d+)+/.exec((e.target.files[0] || {}).name || '');
    if (v) $('#af').version.value = v[0];
  });
  $('#af') && $('#af').addEventListener('submit', async e => {
    e.preventDefault();
    const btn = $('button', e.target); btn.disabled = true; btn.textContent = 'Uploading…';
    const fd = new FormData(e.target); fd.set('stage', e.target.stageall.checked ? 'all' : 'staged');
    try { await api('/api/settings/agent-apk', { method: 'POST', body: fd }); toast(e.target.stageall.checked ? 'Agent uploaded — releasing to all' : 'Agent uploaded — staged for your test devices'); route(); } catch (err) { fail(err); btn.disabled = false; btn.textContent = 'Upload'; }
  });
  if ($('#ota-rollout')) renderRollout();
  $('#logof') && $('#logof').addEventListener('submit', async e => {
    e.preventDefault();
    const btn = $('button.primary', e.target); btn.disabled = true; btn.textContent = 'Uploading…';
    try { await api('/api/settings/branding-logo', { method: 'POST', body: new FormData(e.target) }); toast('Logo updated'); await loadBranding(); renderShell(); route(); }
    catch (err) { fail(err); btn.disabled = false; btn.textContent = 'Upload'; }
  });
  $('#logodel') && $('#logodel').addEventListener('click', async () => {
    if (!await confirmDialog('Remove logo', 'Go back to the default icon?', 'Remove', true)) return;
    try { await api('/api/settings/branding-logo', { method: 'DELETE' }); toast('Logo removed'); await loadBranding(); renderShell(); route(); } catch (e) { fail(e); }
  });
  $('#pwf').addEventListener('submit', async e => {
    e.preventDefault();
    try { await api('/api/auth/password', { method: 'POST', body: Object.fromEntries(new FormData(e.target)) }); toast('Password changed'); e.target.reset(); } catch (err) { fail(err); }
  });
  const loadSessions = async () => {
    const host = $('#sessions'); if (!host) return;
    try {
      const rows = await api('/api/account/sessions');
      if (!$('#sessions')) return;
      host.innerHTML = rows.map(sn => `<div class="list-row top"><span class="ic ${sn.current ? 'ok' : ''}">${ICONS.devices}</span>
        <span class="lr-main"><b>${esc(sn.browser)}${sn.current ? ' <span class="badge ok">This device</span>' : ''}</b>
          <small>${sn.ip ? esc(sn.ip) + ' · ' : ''}signed in ${dt(sn.createdAt)} · last active ${ago(sn.lastSeenAt)}</small></span>
        ${sn.current ? '' : `<button class="small" data-signout="${sn.id}">Sign out</button>`}</div>`).join('') || '<p class="muted">No other sessions.</p>';
      $$('#sessions [data-signout]').forEach(b => b.addEventListener('click', async () => {
        try { await api(`/api/account/sessions/${b.dataset.signout}/signout`, { method: 'POST' }); toast('Signed out'); loadSessions(); } catch (e) { fail(e); }
      }));
    } catch { if ($('#sessions')) host.innerHTML = '<p class="muted">Could not load.</p>'; }
  };
  loadSessions();
  $('#signout-others') && $('#signout-others').addEventListener('click', async () => {
    if (!await confirmDialog('Sign out other devices', 'Sign out everywhere except this device? You\'ll stay signed in here.', 'Sign out others')) return;
    try { await api('/api/account/sessions/signout-others', { method: 'POST' }); toast('Other devices signed out'); loadSessions(); } catch (e) { fail(e); }
  });
  if ($('#approvals-toggle')) {
    api('/api/feature-settings').then(fs => { const t = $('#approvals-toggle'); if (t) t.checked = fs.approvalsEnabled; }).catch(() => {});
    $('#approvals-toggle').addEventListener('change', async e => {
      try { await api('/api/feature-settings', { method: 'POST', body: { approvalsEnabled: e.target.checked } }); toast(e.target.checked ? 'Second-admin approval is on' : 'Second-admin approval is off'); }
      catch (err) { e.target.checked = !e.target.checked; fail(err); }
    });
  }
  $('#tfa-on') && $('#tfa-on').addEventListener('click', async () => {
    try {
      const setup = await api('/api/auth/2fa/setup', { method: 'POST' });
      const ok = await modal({
        title: 'Set up two-factor sign-in',
        body: `<ol class="steps"><li>Open Microsoft Authenticator, Google Authenticator or a similar app.</li><li>Scan this code (or type the key).</li><li>Enter the 6-digit code it shows.</li></ol>
          <img class="qr" style="width:220px;margin:14px auto" src="${setup.qr}" alt="Authenticator QR code"><p class="muted" style="text-align:center">Key: <code>${esc(setup.secret)}</code></p>
          <label class="field"><span>Code</span><input id="tc" inputmode="numeric" maxlength="8" autocomplete="one-time-code"></label>`,
        actions: [{ label: 'Cancel' }, { label: 'Turn on', cls: 'primary', handler: m => api('/api/auth/2fa/enable', { method: 'POST', body: { code: $('#tc', m).value } }) }]
      });
      if (ok) { state.me.twoFactor = true; toast('Two-factor sign-in is on'); route(); }
    } catch (e) { fail(e); }
  });
  $('#tfa-off') && $('#tfa-off').addEventListener('click', async () => {
    const ok = await modal({
      title: 'Turn off two-factor sign-in', body: '<label class="field"><span>Your password</span><input id="pw" type="password"></label>',
      actions: [{ label: 'Cancel' }, { label: 'Turn off', cls: 'danger solid', handler: m => api('/api/auth/2fa/disable', { method: 'POST', body: { password: $('#pw', m).value } }) }]
    });
    if (ok) { state.me.twoFactor = false; route(); }
  });
  $('#addkey') && $('#addkey').addEventListener('click', async () => {
    const name = await modal({
      title: 'Create API key',
      body: `<label class="field"><span>Name</span><input id="kn" placeholder="e.g. Reporting dashboard"></label>
        <p class="muted">The key is read-only — it can fetch device and alert data but can never make changes.</p>`,
      actions: [{ label: 'Cancel' }, { label: 'Create', cls: 'primary', handler: m => $('#kn', m).value.trim() || false }]
    });
    if (!name) return;
    try {
      const r = await api('/api/api-keys', { method: 'POST', body: { name } });
      await modal({
        title: 'API key created',
        body: `<p>Copy this key now — for security it is shown only once and cannot be retrieved later.</p>
          <div class="ss-code" style="word-break:break-all;user-select:all">${esc(r.secret)}</div>
          <p class="muted">Use it as a header: <code>Authorization: Bearer ${esc(r.secret.slice(0, 12))}…</code> or <code>X-Api-Key: …</code></p>`,
        actions: [{ label: 'Copy key', handler: () => { navigator.clipboard?.writeText(r.secret).then(() => toast('Copied'), () => {}); return false; } }, { label: 'Done', cls: 'primary' }]
      });
      route();
    } catch (e) { fail(e); }
  });
  $$('[data-revoke]', view).forEach(b => b.addEventListener('click', async () => {
    if (!await confirmDialog('Revoke API key', 'Any system using this key will stop working immediately. This cannot be undone.', 'Revoke', true)) return;
    try { await api('/api/api-keys/' + b.dataset.revoke, { method: 'DELETE' }); toast('Key revoked'); route(); } catch (e) { fail(e); }
  }));
});

// ---------- users and access ----------
// The final answer for one user. Mirrors Permissions.Effective on the server, so the editor can show the result before saving.
function effectiveAccess(cat, planPerms, allowed, blocked, scoped) {
  const byKey = Object.fromEntries(cat.map(p => [p.key, p]));
  const set = new Set([...planPerms, ...allowed, ...allowed.flatMap(k => byKey[k].needs)]);
  blocked.forEach(k => set.delete(k));
  if (scoped) cat.forEach(p => { if (p.fleetWide) set.delete(p.key); });
  [...set].forEach(k => { if (byKey[k].needs.some(n => !set.has(n))) set.delete(k); });
  return set;
}
const permGroups = cat => [...new Set(cat.map(p => p.group))].map(g => [g, cat.filter(p => p.group === g)]);
const planOf = (acc, u) => u.accessPlanId ? acc.plans.find(p => p.id === u.accessPlanId) : acc.builtIn.find(p => p.role === u.role);
const plural = (n, word) => `${n} ${word}${n === 1 ? '' : 's'}`;

const initials = name => esc((name || '?').trim().split(/\s+/).slice(0, 2).map(w => w[0]).join('').toUpperCase());
/** How much of each permission group is allowed: one short bar per group, always in the same order. */
const permMeters = (cat, has) => `<div class="meters">${permGroups(cat).map(([g, items]) => { const n = items.filter(p => has(p.key)).length;
  return `<div><span>${esc(g)}</span><div class="plan-meter"><i style="width:${n * 100 / items.length}%"></i></div><b>${n}/${items.length}</b></div>`; }).join('')}</div>`;
/** A numbered part of a form, so the order to fill it in is clear. */
const formStep = (n, title, sub, body, cls = '') => `<section class="panel form-step ${cls}"><div class="step-head"><span class="step-no">${n}</span><div><h2>${title}</h2><p class="muted">${sub}</p></div></div>${body}</section>`;

on('/access', async (view, params) => {
  const [acc, users] = await Promise.all([api('/api/access'), api('/api/users')]);
  const tab = params.get('s') === 'plans' ? 'plans' : 'users', on = users.filter(u => !u.disabled);
  const planCard = p => { const copy = p.role === 'Admin' ? '' : `<a class="btn small" href="#/access/plan/new?from=${p.role || p.id}">Copy</a>`;
    return `<div class="panel plan-card"><div class="plan-top"><h2>${esc(p.name)}</h2><span class="badge ${p.role ? '' : 'info'}">${p.role ? 'Built in' : 'Custom'}</span></div>
      <p class="muted">${esc(p.description || 'No description.')}</p>${permMeters(acc.permissions, k => p.permissions.includes(k))}
      <div class="plan-foot"><span>${ICONS.users}${plural(p.userCount, 'user')}</span><span class="btn-row">${copy}<a class="btn small" href="#/access/plan/${p.role || p.id}">${p.role ? 'View' : 'Edit'}</a></span></div></div>`; };
  view.innerHTML = `${pageHead('Users and access', 'Who can sign in to this console, and what each person can see and do',
      tab === 'plans' ? '<a class="btn primary" href="#/access/plan/new">+ New plan</a>' : '<a class="btn primary" href="#/access/user/new">+ Add user</a>')}
    <div class="tabs" role="group" aria-label="Users or plans"><a href="#/access" class="${tab === 'users' ? 'active' : ''}">Users<span>${users.length}</span></a><a href="#/access?s=plans" class="${tab === 'plans' ? 'active' : ''}">Access plans<span>${acc.builtIn.length + acc.plans.length}</span></a></div>
    ${tab === 'plans' ? `<div class="cards plan-cards">${[...acc.builtIn, ...acc.plans].map(planCard).join('')}</div>` : `
    <div class="kpis">
      ${kpi({ icon: ICONS.users, value: users.length, label: 'Console users' })}
      ${kpi({ icon: ICONS.key, value: on.filter(u => u.role === 'Admin' && !u.accessPlanId).length, label: 'Admins' })}
      ${kpi({ icon: ICONS.lock, tone: on.every(u => u.twoFactor) ? 'ok' : 'warn', value: on.filter(u => u.twoFactor).length, of: on.length, label: 'Two-factor on' })}
      ${kpi({ icon: ICONS.close, value: users.length - on.length, label: 'Sign-in off' })}</div>
    <div class="panel flush"><table class="cardtable usertable"><thead><tr><th>User</th><th>Access plan</th><th>Devices</th><th>Two-factor</th><th>Sign-in</th><th>Last sign-in</th><th></th></tr></thead><tbody>
      ${users.map(u => { const p = planOf(acc, u), extra = [u.allow.length && `${u.allow.length} allowed`, u.block.length && `${u.block.length} blocked`].filter(Boolean).join(', ');
        return `<tr class="click" data-id="${u.id}"><td class="primary"><div class="dev"><span class="avatar">${initials(u.displayName)}</span><div><b>${esc(u.displayName)}</b>${u.username === state.me.username ? ' <span class="badge info">You</span>' : ''}<div class="sub">${esc(u.username)}</div></div></div></td>
        <td>${esc(p ? p.name : 'No plan')}${extra ? `<div class="sub">${extra}</div>` : ''}</td><td>${esc((u.allowedGroups || 'All devices').replace(/,\s*/g, ', '))}</td>
        <td>${u.twoFactor ? '<span class="badge ok">On</span>' : '<span class="badge">Off</span>'}</td><td>${u.disabled ? '<span class="badge bad">Turned off</span>' : '<span class="badge ok">Allowed</span>'}</td>
        <td>${ago(u.lastLoginAt)}</td><td class="btn-row" style="justify-content:flex-end"><a class="btn small" href="#/access/user/${u.id}">Edit</a></td></tr>`; }).join('')}</tbody></table></div>`}`;
  $$('tr.click', view).forEach(tr => tr.addEventListener('click', e => { if (!e.target.closest('a')) go('/access/user/' + tr.dataset.id); }));
});

on('/access/plan/(new|\\d+|Admin|Helpdesk|Viewer)', async (view, params, id) => {
  const acc = await api('/api/access'), cat = acc.permissions, isNew = id === 'new';
  const find = k => acc.plans.find(p => String(p.id) === k) || acc.builtIn.find(p => p.role === k);
  const from = isNew ? find(params.get('from') || '') : null;
  const plan = isNew ? { name: from ? `${from.name} copy` : '', description: '', permissions: from ? from.permissions : [] } : find(id);
  if (!plan) { view.innerHTML = '<div class="panel empty">That plan no longer exists.</div>'; return; }
  const ro = plan.role ? 'disabled' : '', chosen = new Set(plan.permissions);
  setCrumbs(['Users and access', '#/access?s=plans'], isNew ? 'New plan' : plan.name);
  view.innerHTML = `${pageHead(esc(isNew ? 'New access plan' : plan.name), ro ? 'A built-in plan cannot be changed. Make a copy to adjust it.' : isNew ? 'Name it, tick what it allows, then save.' : `${plural(plan.userCount, 'user')} on this plan. Changes reach them at once.`,
      plan.role && plan.role !== 'Admin' ? `<a class="btn primary" href="#/access/plan/new?from=${plan.role}">Make a copy</a>` : !isNew && !ro ? '<button class="danger" id="del">Delete</button>' : '')}
    <form id="planf">
      ${formStep(1, 'Plan details', 'A clear name helps you pick the right plan later.', `<div class="grid cols-2">
        <label class="field"><span>Plan name</span><input name="name" required maxlength="60" value="${esc(plan.name)}" placeholder="e.g. Store manager" ${ro}></label>
        <label class="field"><span>Description</span><input name="description" value="${esc(plan.description || '')}" placeholder="Who is this plan for?" ${ro}></label></div>`)}
      ${formStep(2, 'Permissions', ro ? 'What this plan allows.' : 'Tick what people on this plan can see and do.', `<div class="perm-cols">${permGroups(cat).map(([g, items]) => `<div class="perm-col">
        <div class="perm-col-head"><b>${esc(g)}</b><span class="badge" data-n="${esc(g)}"></span>${ro ? '' : `<button type="button" class="small ghost" data-all="${esc(g)}"></button>`}</div>
        ${items.map(p => `<label class="perm-row"><input type="checkbox" value="${p.key}" ${ro}><span class="lr-main"><b>${esc(p.label)}</b><small>${esc(p.hint)}${p.needs.length ? `. Includes: ${esc(p.needs.map(n => cat.find(x => x.key === n).label.toLowerCase()).join(', '))}` : ''}</small></span></label>`).join('')}</div>`).join('')}</div>`, 'flush-body')}
      <p class="muted">Settings, users, access plans, API keys and disaster recovery always stay with Admins.</p>
      ${ro ? '' : `<div class="save-bar"><span><b id="count"></b></span><div class="btn-row"><a class="btn" href="#/access?s=plans">Cancel</a><button class="primary">Save plan</button></div></div>`}</form>`;
  const sync = () => {
    $$('.perm-row input', view).forEach(i => { i.checked = chosen.has(i.value); });
    $$('[data-n]', view).forEach(b => { const items = cat.filter(p => p.group === b.dataset.n); b.textContent = `${items.filter(p => chosen.has(p.key)).length} of ${items.length}`; });
    if (ro) return;
    $('#count').textContent = `${chosen.size} of ${cat.length} permissions`;
    $$('[data-all]', view).forEach(b => { b.textContent = cat.filter(p => p.group === b.dataset.all).every(p => chosen.has(p.key)) ? 'Clear all' : 'Select all'; });
  };
  const set = (p, onOff) => {
    if (onOff) { chosen.add(p.key); p.needs.forEach(n => chosen.add(n)); }
    else { chosen.delete(p.key); cat.filter(x => x.needs.includes(p.key)).forEach(x => chosen.delete(x.key)); }
  };
  sync();
  $$('.perm-row input', view).forEach(i => i.addEventListener('change', () => { set(cat.find(p => p.key === i.value), i.checked); sync(); }));
  $$('[data-all]', view).forEach(b => b.addEventListener('click', () => {
    const items = cat.filter(p => p.group === b.dataset.all), onOff = !items.every(p => chosen.has(p.key));
    items.forEach(p => set(p, onOff)); sync();
  }));
  $('#planf').addEventListener('submit', async e => {
    e.preventDefault();
    if (ro) return;
    const body = { name: e.target.elements.name.value, description: e.target.elements.description.value, permissions: [...chosen] };
    try { await api('/api/access/plans' + (isNew ? '' : '/' + id), { method: isNew ? 'POST' : 'PUT', body }); toast('Plan saved'); go('/access?s=plans'); } catch (err) { fail(err); }
  });
  $('#del') && $('#del').addEventListener('click', async () => {
    if (!await confirmDialog('Delete plan', `Delete the plan ${esc(plan.name)}?`, 'Delete', true)) return;
    try { await api('/api/access/plans/' + id, { method: 'DELETE' }); toast('Plan deleted'); go('/access?s=plans'); } catch (e) { fail(e); }
  });
});

on('/access/user/(new|\\d+)', async (view, params, id) => {
  const [acc, users, groups] = await Promise.all([api('/api/access'), api('/api/users'), api('/api/devices/groups')]);
  const cat = acc.permissions, isNew = id === 'new';
  const u = isNew ? { role: 'Viewer', allow: [], block: [] } : users.find(x => x.id === +id);
  if (!u) { view.innerHTML = '<div class="panel empty">That user no longer exists.</div>'; return; }
  const me = u.username === state.me.username;
  // rule[key]: 'allow', 'block', or nothing to follow the plan.
  const rule = Object.fromEntries([...u.allow.map(k => [k, 'allow']), ...u.block.map(k => [k, 'block'])]);
  const keys = v => cat.map(p => p.key).filter(k => rule[k] === v);
  const planValue = u.accessPlanId ? String(u.accessPlanId) : u.role;
  setCrumbs(['Users and access', '#/access'], isNew ? 'New user' : u.displayName);
  view.innerHTML = `${pageHead(esc(isNew ? 'New user' : u.displayName), isNew ? 'Create the account, then choose what this person can do.' : `${esc(u.username)} · last sign-in ${ago(u.lastLoginAt).toLowerCase()}`, isNew || me ? '' : '<button class="danger" id="del">Remove user</button>')}
    <form id="userf" class="user-form"><div class="user-steps">
      ${formStep(1, 'Account', isNew ? 'The name and password this person signs in with.' : 'Name, email and password.', `<div class="grid ${isNew ? 'cols-2' : 'cols-3'}">
        ${isNew ? '<label class="field"><span>Username</span><input name="username" required minlength="3" autocomplete="off"><small>At least 3 characters.</small></label>' : ''}
        <label class="field"><span>Display name</span><input name="displayName" value="${esc(u.displayName || '')}"><small>Shown in the console and the audit log.</small></label>
        <label class="field"><span>Work email</span><input name="email" type="email" value="${esc(u.email || '')}"><small>Password reset links go here. Also used to match Microsoft sign-in.</small></label>
        <label class="field"><span>${isNew ? 'Temporary password' : 'New password'}</span><input name="password" type="text" minlength="10" ${isNew ? 'required' : 'placeholder="Leave empty to keep"'} autocomplete="off"><small>At least 10 characters.</small></label></div>`)}
      ${formStep(2, 'Access plan', me ? 'You cannot change your own access. Another admin can.' : 'Choose the plan closest to this person’s job.', `<div class="plan-pick" role="radiogroup" aria-label="Access plan">${[...acc.builtIn, ...acc.plans].map(p =>
        `<label><input type="radio" name="plan" value="${p.role || p.id}" ${me ? 'disabled' : ''}><span class="pick"><b>${esc(p.name)}</b><small>${esc(p.description || 'No description.')}</small><em>${p.permissions.length} of ${cat.length} permissions</em></span></label>`).join('')}</div>`)}
      ${formStep(3, 'Devices and sign-in', 'Which phones this person can reach, and whether the account is on.', `<div class="grid cols-2">
        <label class="field"><span>Device groups</span><input name="allowedGroups" value="${esc(u.allowedGroups || '')}" placeholder="All devices" list="grouplist" ${me ? 'disabled' : ''}><datalist id="grouplist">${groups.map(g => `<option>${esc(g)}</option>`).join('')}</datalist>
          <small>Separate with commas. Empty means all devices. Limited users cannot change things that affect every device.</small></label>
        <div class="field-checks"><label class="check"><input type="checkbox" name="active" ${u.disabled ? '' : 'checked'} ${me ? 'disabled' : ''}><span>Can sign in<small>Turn off to block the account at once and keep its settings.</small></span></label>
        ${u.twoFactor ? '<label class="check"><input type="checkbox" name="resetTwoFactor"><span>Reset two-factor sign-in<small>Use this when the person lost their phone.</small></span></label>' : ''}</div></div>`)}
      ${formStep(4, 'Fine-tune for this person', 'Follow the plan, or allow or block a single permission. Block always wins.', '<div id="perms"></div>', 'flush-body')}</div>
      <aside class="panel user-sum"><div class="sum-top"><span class="avatar">${isNew ? ICONS.user : initials(u.displayName)}</span><div><b id="sum-name"></b><small id="sum-plan"></small></div></div>
        <div id="sum-body"></div>
        <button class="primary">${isNew ? 'Add user' : 'Save user'}</button><a class="btn" href="#/access">Cancel</a></aside>
      <div class="save-bar"><span><b id="count"></b></span><div class="btn-row"><a class="btn" href="#/access">Cancel</a><button class="primary">${isNew ? 'Add user' : 'Save user'}</button></div></div></form>`;
  const f = $('#userf').elements;
  f.plan.value = planValue;
  const current = () => acc.plans.find(p => String(p.id) === f.plan.value) || acc.builtIn.find(p => p.role === f.plan.value) || { permissions: [] };
  const seg = (p, base) => `<span class="seg" role="radiogroup" aria-label="${esc(p.label)}">${[['', `Plan (${base ? 'on' : 'off'})`], ['allow', 'Allow'], ['block', 'Block']].map(([v, l]) =>
    `<label class="${v || 'plan'}"><input type="radio" name="r-${p.key}" data-key="${p.key}" value="${v}" ${(rule[p.key] || '') === v ? 'checked' : ''}><span>${l}</span></label>`).join('')}</span>`;
  let group = permGroups(cat)[0][0];
  const summary = (plan, has, count) => {
    $('#count').textContent = count;
    $('#sum-name').textContent = f.displayName.value.trim() || (isNew ? 'New user' : u.username);
    $('#sum-plan').textContent = plan.name || 'No plan';
    $('#sum-body').innerHTML = `${permMeters(cat, has)}<dl><dt>Devices</dt><dd>${esc(f.allowedGroups.value.trim() || 'All devices')}</dd><dt>Sign-in</dt><dd>${f.active.checked ? 'Allowed' : 'Turned off'}</dd>
      <dt>Personal rules</dt><dd>${plan.role === 'Admin' ? 'None' : [keys('allow').length && `${keys('allow').length} allowed`, keys('block').length && `${keys('block').length} blocked`].filter(Boolean).join(', ') || 'None'}</dd></dl>`;
  };
  const draw = () => {
    const plan = current(), admin = plan.role === 'Admin';
    if (admin) {
      $('#perms').innerHTML = '<p class="muted perm-note">Admins can do everything. Choose another plan to allow or block single permissions.</p>';
      summary(plan, () => true, 'Full access');
      return;
    }
    const base = new Set(plan.permissions), scoped = !!f.allowedGroups.value.trim(), eff = effectiveAccess(cat, plan.permissions, keys('allow'), keys('block'), scoped);
    const why = p => {
      const yes = eff.has(p.key);
      if (rule[p.key] === 'block') return 'Blocked for this user';
      if (yes) return rule[p.key] === 'allow' && !base.has(p.key) ? 'Added for this user' : base.has(p.key) ? 'From the plan' : 'Needed by another permission';
      if (!base.has(p.key) && rule[p.key] !== 'allow') return 'Not in the plan';
      if (scoped && p.fleetWide) return 'Off, because this user is limited to device groups';
      return `Off, because it needs: ${p.needs.filter(n => !eff.has(n)).map(n => cat.find(x => x.key === n).label.toLowerCase()).join(', ')}`;
    };
    const items = cat.filter(p => p.group === group);
    $('#perms').innerHTML = `<div class="tabs in-panel" role="group" aria-label="Permission groups">${permGroups(cat).map(([g, all]) => `<button type="button" data-g="${esc(g)}" class="${g === group ? 'active' : ''}" aria-pressed="${g === group}">${esc(g)}<span>${all.filter(p => eff.has(p.key)).length}/${all.length}</span></button>`).join('')}</div>
      <div class="perm-heads"><span>Permission</span><span>Rule for this person</span></div>
      ${items.map(p => `<div class="perm-row user"><span class="perm-dot ${eff.has(p.key) ? 'yes' : 'no'}" title="${eff.has(p.key) ? 'Can use' : 'Cannot use'}">${eff.has(p.key) ? ICONS.check : ICONS.close}</span><span class="lr-main"><b>${esc(p.label)}</b><small>${esc(why(p))}</small></span>${seg(p, base.has(p.key))}</div>`).join('')}`;
    summary(plan, k => eff.has(k), `Can use ${eff.size} of ${cat.length} permissions`);
  };
  draw();
  $$('[name=plan]', view).forEach(r => r.addEventListener('change', draw));
  [f.allowedGroups, f.displayName].forEach(el => el.addEventListener('input', draw));
  f.active.addEventListener('change', draw);
  $('#perms').addEventListener('click', e => { const b = e.target.closest('[data-g]'); if (b) { group = b.dataset.g; draw(); $(`[data-g="${group}"]`, view).focus({ preventScroll: true }); } });
  $('#perms').addEventListener('change', e => {
    const { key } = e.target.dataset, v = e.target.value; if (!key) return;
    if (v) rule[key] = v; else delete rule[key];
    draw();
    const again = $(`input[data-key="${key}"][value="${v}"]`, view); if (again) again.focus({ preventScroll: true }); // keep the keyboard position
  });
  $('#userf').addEventListener('submit', async e => {
    e.preventDefault();
    const plan = current(), pw = f.password.value;
    const body = { displayName: f.displayName.value, email: f.email.value, role: plan.role || null, accessPlanId: plan.role ? null : plan.id, allow: keys('allow'), block: keys('block'),
      allowedGroups: f.allowedGroups.value, disabled: !f.active.checked, ...(isNew ? { username: f.username.value, password: pw } : { newPassword: pw || null, resetTwoFactor: !!(f.resetTwoFactor && f.resetTwoFactor.checked) }) };
    try { await api('/api/users' + (isNew ? '' : '/' + id), { method: isNew ? 'POST' : 'PUT', body }); toast(isNew ? 'User added' : 'User saved'); go('/access'); } catch (err) { fail(err); }
  });
  $('#del') && $('#del').addEventListener('click', async () => {
    if (!await confirmDialog('Remove user', `Remove ${esc(u.displayName)} from the console?`, 'Remove', true)) return;
    try { await api('/api/users/' + id, { method: 'DELETE' }); toast('User removed'); go('/access'); } catch (e) { fail(e); }
  });
});

// ---------- guided tour ----------
const TOUR_STEPS = [
  { title: 'Welcome to Prime Shield', text: 'A quick one-minute tour of what you can do here. You can replay it anytime from your account menu, or “Take a tour” on the Overview.' },
  { nav: 'overview', title: 'Overview', text: 'Fleet health at a glance — device counts, alerts and recent activity. Tap any tile to drill in.' },
  { nav: 'devices', title: 'Devices', text: 'Every enrolled phone. Open one for live details, location and installed apps, and to send commands — lock, wipe, ring, message and more. Assign an owner and tags to each device, then filter the list by tag. Each device can also issue a self-service code so its holder can locate, ring, lock or report it lost from a public page, with no login.' },
  { nav: 'map', title: 'Fleet map', text: 'See every device that has reported a location on one live map, colour-coded by status — online, offline, not compliant or lost. Tap a pin to open that device.' },
  { nav: 'alerts', title: 'Alerts', text: 'Everything needing attention: rooted devices, SIM swaps, geofence breaches, offline devices and more. Admins can turn on a daily email digest that summarizes the open alerts.' },
  { nav: 'compliance', title: 'Compliance', text: 'Rules every device is checked against, with automatic actions after a grace period.' },
  { nav: 'geofences', title: 'Geofences', text: 'Draw map zones that raise an alert when a device enters or leaves.' },
  { nav: 'policies', title: 'Policies', text: 'Passcode rules, restrictions, kiosk mode, blocked apps, Wi-Fi, OS updates and web filtering (allow or block URLs in Chrome) — applied to groups of devices.' },
  { nav: 'content', title: 'Content', text: 'Upload files — PDFs, images, documents — and push them to devices. Each one is saved to the device’s Downloads and the user is notified; nothing is delivered silently.' },
  { nav: 'smart-groups', title: 'Smart groups', text: 'Auto-group devices by live rules — OS version, battery, compliance, root status and more. Membership updates itself.' },
  { nav: 'broadcast', title: 'Broadcast', text: 'Send one command — sync, lock, locate, a message — to every device in a group at once.' },
  { nav: 'schedules', title: 'Scheduled tasks', text: 'Run commands automatically — a nightly sync, a morning reboot, or reminder messages.' },
  { nav: 'enrollment', title: 'Enrollment', text: 'Generate a QR code to enroll a new phone as a fully-managed device.' },
  { nav: 'reports', title: 'Reports', text: 'Fleet summaries, breakdowns, and CSV / PDF export — including a full audit-log download. You can also email the fleet report automatically on a daily or weekly schedule.' },
  { nav: 'dr', title: 'Disaster recovery', text: 'Back up the whole console into a portable package and redeploy it on another server. Turn on automatic backups — and data retention, which trims old history so the database stays lean — here.' },
  { nav: 'access', title: 'Users and access', text: 'Add console users and choose what each one can see and do. Give a ready-made or custom access plan, then allow or block single permissions for one person.' },
  { nav: 'settings', title: 'Settings', text: 'Notifications (email, Slack, Teams), audit forwarding to your SIEM, instant push, the agent APK, and read-only API keys for other systems to pull device and alert data.' },
  { sel: '#theme-btn', title: 'Light and dark theme', text: 'One tap switches between light and dark. To follow your computer’s setting, choose System in Settings, Appearance.' },
  { sel: '#search-btn', title: 'Search', text: 'Find a device, page, setting, policy, app or contact. Press Ctrl+K or / anywhere to open it.' },
  { title: "You're all set", text: 'That’s the tour. Explore freely — and replay it anytime from “Take a tour”.' }
];

function startTour(steps = TOUR_STEPS) {
  steps = steps.filter(s => (!s.nav || $(`.nav a[data-nav="${s.nav}"]`)) && (!s.sel || ($(s.sel) && $(s.sel).offsetWidth)));
  if (!steps.length) return;
  let i = 0;
  const mobile = window.innerWidth <= 960;
  // The tour points at menu items, so a hidden sidebar is shown until it ends.
  const wasHidden = !mobile && document.body.classList.contains('side-hidden');
  if (wasHidden) document.body.classList.remove('side-hidden');
  const root = document.createElement('div');
  root.className = 'tour';
  root.innerHTML = `<div class="tour-scrim"></div><div class="tour-ring" hidden></div><div class="tour-pop"></div>`;
  document.body.appendChild(root);
  const ring = $('.tour-ring', root), pop = $('.tour-pop', root), scrim = $('.tour-scrim', root);
  const onKey = e => { if (e.key === 'Escape') end(); if (e.key === 'ArrowRight') next(); };
  const end = () => { root.remove(); if (wasHidden) document.body.classList.add('side-hidden'); if (mobile) document.body.classList.remove('drawer-open'); window.removeEventListener('keydown', onKey); try { localStorage.setItem('mdm.tourDone', '1'); } catch { } };
  const next = () => { if (i >= steps.length - 1) end(); else { i++; show(); } };
  const show = () => {
    const s = steps[i];
    const target = s.nav ? $(`.nav a[data-nav="${s.nav}"]`) : s.sel ? $(s.sel) : null;
    if (mobile) document.body.classList.toggle('drawer-open', !!s.nav); // menu items live in the drawer on phones
    if (target) { target.scrollIntoView({ block: 'nearest' }); const r = target.getBoundingClientRect(); ring.hidden = false; scrim.hidden = true; Object.assign(ring.style, { top: r.top - 4 + 'px', left: r.left - 4 + 'px', width: r.width + 8 + 'px', height: r.height + 8 + 'px' }); }
    else { ring.hidden = true; scrim.hidden = false; }
    pop.innerHTML = `<h3>${esc(s.title)}</h3><p>${esc(s.text)}</p>
      <div class="tour-foot"><span class="tour-count">${i + 1} / ${steps.length}</span>
      <span class="btn-row">${i > 0 ? '<button class="small" data-t="back">Back</button>' : ''}<button class="small" data-t="skip">Skip</button><button class="small primary" data-t="next">${i === steps.length - 1 ? 'Done' : 'Next'}</button></span></div>`;
    const pw = Math.min(300, window.innerWidth - 24);
    pop.style.width = pw + 'px';
    const ph = pop.offsetHeight, vh = window.innerHeight, r = target && target.getBoundingClientRect();
    if (r && !mobile) {
      pop.style.left = Math.min(r.right + 16, window.innerWidth - pw - 12) + 'px';
      // A target at the right edge has no room beside it, so the card goes below.
      pop.style.top = Math.max(12, Math.min(r.right + 16 + pw + 12 > window.innerWidth ? r.bottom + 14 : r.top - 8, vh - ph - 12)) + 'px';
    } else {
      pop.style.left = Math.max(12, (window.innerWidth - pw) / 2) + 'px';
      pop.style.top = (!mobile ? (vh - ph) / 2 : r && r.top > vh / 2 ? 16 : vh - ph - 16) + 'px';
    }
    $('[data-t=next]', pop).onclick = next;
    const back = $('[data-t=back]', pop); if (back) back.onclick = () => { i--; show(); };
    $('[data-t=skip]', pop).onclick = end;
  };
  show();
  window.addEventListener('keydown', onKey);
}
function maybeAutoTour() {
  let done = true; try { done = localStorage.getItem('mdm.tourDone') === '1'; } catch { }
  if (!done) setTimeout(() => { if (state.me && $('.nav a')) startTour(); }, 800);
}

boot();
