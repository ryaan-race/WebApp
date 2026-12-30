// Staff self-service portal (/portal).
// Kept as its own file (not inline) because the Content-Security-Policy blocks inline scripts.
const icon = p => `<svg class="i" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${p}</svg>`;
const ICONS = {
  phone: icon('<rect x="6" y="2" width="12" height="20" rx="2.5"/><path d="M10 18h4"/>'),
  ring: icon('<path d="M18 8a6 6 0 0 0-12 0c0 7-3 9-3 9h18s-3-2-3-9"/><path d="M13.7 21a2 2 0 0 1-3.4 0"/>'),
  pin: icon('<path d="M12 21s-7-6-7-11a7 7 0 0 1 14 0c0 5-7 11-7 11z"/><circle cx="12" cy="10" r="2.5"/>'),
  lock: icon('<rect x="5" y="11" width="14" height="10" rx="2"/><path d="M8 11V7a4 4 0 0 1 8 0v4"/>'),
  lost: icon('<path d="M10.3 3.3 1.8 18a2 2 0 0 0 1.7 3h17a2 2 0 0 0 1.7-3L13.7 3.3a2 2 0 0 0-3.4 0z"/><path d="M12 9v4M12 17h.01"/>'),
  check: icon('<path d="m5 12 5 5 9-10" stroke-width="3"/>'),
  cross: icon('<path d="M6 6l12 12M18 6 6 18" stroke-width="3"/>'),
  next: icon('<path d="m9 6 6 6-6 6"/>'),
  clock: icon('<circle cx="12" cy="12" r="9"/><path d="M12 7v5l3 2"/>'),
  moon: icon('<path d="M20 14A8 8 0 1 1 10 4a6.5 6.5 0 0 0 10 10z"/>'),
  sun: icon('<circle cx="12" cy="12" r="4"/><path d="M12 2v2M12 20v2M2 12h2M20 12h2M5 5l1.4 1.4M17.6 17.6 19 19M5 19l1.4-1.4M17.6 6.4 19 5"/>'),
  out: icon('<path d="M9 4H5v16h4M15 8l4 4-4 4M19 12H9"/>'),
  call: icon('<path d="M5 3h4l2 5-2.5 1.5a11 11 0 0 0 6 6L16 13l5 2v4a2 2 0 0 1-2 2A16 16 0 0 1 3 5a2 2 0 0 1 2-2z"/>'),
  mail: icon('<rect x="3" y="5" width="18" height="14" rx="2"/><path d="m3 7 9 6 9-6"/>')
};
// In the order to try them. "I found my phone" comes first when the phone is marked as lost.
const ACTIONS = {
  LOST_MODE_OFF: { icon: 'check', title: 'I found my phone', desc: 'Turns off lost mode', done: 'Lost mode is off', good: true },
  RING: { icon: 'ring', title: 'Play a sound', desc: 'If it is nearby, even on silent', done: 'The phone rang' },
  LOCATE: { icon: 'pin', title: 'Update location', desc: 'If you do not know where it is', done: 'Location updated' },
  LOCK: { icon: 'lock', title: 'Lock the phone', desc: 'If someone else could use it', done: 'The phone is locked' },
  LOST_MODE_ON: { icon: 'lost', title: 'Mark as lost', desc: 'If you cannot find it', done: 'The phone is marked as lost', warn: true }
};
const CODE_LENGTH = 8;
const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const $ = (s, el = document) => el.querySelector(s);
const view = $('#view'), dialog = $('#dialog');
let code = '', device = null, map = null, timer = null, watchUntil = 0, session = 0;

// Writes only when something changed, so refreshing never steals focus or restarts an animation.
function put(el, html) {
  if (el.shown === html) return false;
  el.shown = html;
  el.innerHTML = html;
  return true;
}

async function post(path, body) {
  let r;
  try {
    r = await fetch(path, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify(body) });
  } catch { throw new Error('No connection. Check your internet and try again.'); }
  if (r.status === 429) throw Object.assign(new Error('Too many tries. Wait a minute and try again.'), { status: 429 });
  const data = await r.json().catch(() => null);
  if (!r.ok || !data) throw Object.assign(new Error(data?.error || 'Something went wrong. Please try again.'), { status: r.status });
  return data;
}

function ago(iso) {
  if (!iso) return 'never';
  const s = Math.max(0, (Date.now() - new Date(iso).getTime()) / 1000);
  const n = (v, unit) => `${v} ${unit}${v === 1 ? '' : 's'} ago`;
  if (s < 60) return 'just now';
  if (s < 3600) return `${Math.floor(s / 60)} min ago`;
  return s < 86400 ? n(Math.floor(s / 3600), 'hour') : n(Math.floor(s / 86400), 'day');
}
const clock = iso => iso ? new Date(iso).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }) : '';

// ---- Header ----
function drawTheme() {
  $('#theme').innerHTML = document.documentElement.dataset.theme === 'dark' ? ICONS.sun : ICONS.moon;
}
$('#theme').addEventListener('click', () => {
  const t = document.documentElement.dataset.theme === 'dark' ? 'light' : 'dark';
  if (t === 'dark') document.documentElement.dataset.theme = 'dark'; else delete document.documentElement.dataset.theme;
  try { localStorage.setItem('mdm.theme', t); } catch { }
  drawTheme();
});
$('#signout').innerHTML = `${ICONS.out}<span>Sign out</span>`;
$('#signout').setAttribute('aria-label', 'Sign out');
$('#signout').addEventListener('click', () => { code = ''; showLogin(); });

async function loadBrand() {
  let b = {};
  try { b = await (await fetch('/api/branding')).json(); } catch { }
  if (/^#[0-9a-fA-F]{6}$/.test(b.accent || '')) {
    document.documentElement.style.setProperty('--accent', b.accent);
    document.documentElement.style.setProperty('--accent-soft', b.accent + '1f');
  }
  const mark = b.hasLogo ? `<img class="p-mark" src="/brand/logo?v=${encodeURIComponent(b.logoVersion || '')}" alt="">` : `<span class="p-mark">${ICONS.phone}</span>`;
  $('#brand').innerHTML = `${mark}<div><b>${esc(b.name?.trim() || b.organizationName || 'Prime Shield')}</b><small>Find my phone</small></div>`;
}

// ---- Enter the code ----
function showLogin(error) {
  session++;
  clearTimeout(timer);
  if (dialog.open) dialog.close();
  map?.remove();
  map = device = null;
  $('#signout').hidden = true;
  view.innerHTML = `
    <div class="p-login"><form class="p-card" id="login">
      <h1>Find your phone</h1>
      <p class="lead">Ring it, see it on a map, or lock it.</p>
      <label for="code">Access code</label>
      <div class="p-code">
        <input id="code" type="text" autocomplete="off" autocapitalize="characters" autocorrect="off" spellcheck="false" aria-describedby="hint">
        <div class="p-boxes" aria-hidden="true">${'<span></span>'.repeat(CODE_LENGTH)}</div>
      </div>
      <p class="hint" id="hint">8 letters and numbers. You can also paste it.</p>
      <div role="alert">${error ? `<p class="p-err">${esc(error)}</p>` : ''}</div>
      <button class="primary" id="go">Find my phone</button>
      <p class="no-code"><b>Don't have a code?</b>Ask your IT team for one. They can give it to you by phone.</p>
    </form></div>`;
  const input = $('#code'), boxes = [...view.querySelectorAll('.p-boxes span')];
  const draw = () => {
    code = input.value.toUpperCase().replace(/[^A-Z0-9]/g, '').slice(0, CODE_LENGTH);
    if (input.value !== code) input.value = code;
    // The drawn boxes have no visible caret, so typing always continues at the end.
    boxes.forEach((b, i) => { b.textContent = code[i] || ''; b.classList.toggle('cur', i === Math.min(code.length, CODE_LENGTH - 1)); });
  };
  const toEnd = () => input.setSelectionRange(input.value.length, input.value.length);
  input.value = code;
  draw();
  input.addEventListener('input', draw);
  input.addEventListener('click', toEnd);
  input.addEventListener('focus', toEnd);
  input.focus();
  $('#login').addEventListener('submit', async e => {
    e.preventDefault();
    if (code.length < CODE_LENGTH) return showLogin('Enter all 8 letters and numbers of your code.');
    const go = $('#go'), mine = session;
    go.disabled = input.disabled = true;
    go.textContent = 'Finding your phone…';
    try {
      const d = await post('/api/portal/device', { code });
      if (mine === session) showDevice(d);
    } catch (err) { if (mine === session) showLogin(err.message); }
  });
}

// ---- The phone ----
function showDevice(d) {
  session++;
  $('#signout').hidden = false;
  view.innerHTML = `
    <div id="notes"></div>
    <section class="p-card p-dev">
      <span class="p-dev-ico">${ICONS.phone}</span>
      <div class="p-dev-name"><h1 id="name" tabindex="-1"></h1><p id="seen"></p></div>
      <span class="p-pill" id="pill"></span>
      <div class="p-facts" id="facts"></div>
    </section>
    <section class="p-card p-progress" id="steps" aria-live="polite" hidden></section>
    <div class="p-grid">
      <section class="p-card p-acts" id="acts"></section>
      <section class="p-card p-mapcard" id="mapcard"><div class="p-map" id="map"></div><div class="p-where" id="where"></div></section>
    </div>
    <section class="p-card p-help" id="help" hidden></section>`;
  $('#acts').addEventListener('click', e => {
    const b = e.target.closest('[data-act]');
    if (b) choose(b.dataset.act);
  });
  mapSize.disconnect();
  mapSize.observe($('#map'));
  update(d);
  $('#name').focus({ preventScroll: true });
  schedule();
}

function update(d) {
  device = d;
  $('#name').textContent = d.name || 'Your phone';
  $('#seen').textContent = `Last seen ${ago(d.lastSeenAt)}`;
  $('#pill').textContent = d.lostMode ? 'Lost' : d.online ? 'Online' : 'Offline';
  $('#pill').className = 'p-pill ' + (d.lostMode ? 'lost' : d.online ? 'on' : '');
  const bat = d.batteryLevel;
  put($('#facts'), `
    <div><span>Battery${d.charging ? ', charging' : ''}</span><b>${bat == null ? 'Unknown' : `${bat}%<i class="p-bat ${bat <= 20 ? 'low' : ''}"><i style="width:${Math.min(100, Math.max(0, bat))}%"></i></i>`}</b></div>
    <div><span>Screen lock</span><b>${d.screenLock == null ? 'Unknown' : d.screenLock ? 'Set' : 'Not set'}</b></div>`);
  put($('#notes'),
    (d.active ? '' : `<div class="p-note off">${ICONS.lost}<div><b>This phone is no longer managed</b>Actions are not available for it.</div></div>`)
    + (d.lostMode ? `<div class="p-note lost">${ICONS.lost}<div><b>This phone is marked as lost</b>It is locked and shows a message to whoever finds it.</div></div>` : '')
    + (d.active && !d.online ? `<div class="p-note off">${ICONS.clock}<div><b>This phone is not connected right now</b>You can still send an action. It runs as soon as the phone is back online.</div></div>` : ''));
  $('#acts').hidden = !d.actions.length;
  put($('#acts'), '<h2>What do you want to do?</h2>' + Object.keys(ACTIONS).filter(t => d.actions.includes(t)).map(t => {
    const a = ACTIONS[t];
    return `<button type="button" class="p-act ${a.warn ? 'warn' : a.good ? 'good' : ''}" data-act="${t}"><span class="ic">${ICONS[a.icon]}</span><span class="tx"><b>${a.title}</b><small>${a.desc}</small></span>${ICONS.next}</button>`;
  }).join(''));
  drawSteps(d);
  $('#mapcard').hidden = !d.active;
  if (d.active) drawMap(d.location);
  const it = d.itContact || {}, tel = (it.phone || '').replace(/[^\d+]/g, '');
  $('#help').hidden = !tel && !it.email;
  put($('#help'), `<div><h2>Need help?</h2><p>${it.name ? `Contact ${esc(it.name)}` : 'Contact your IT team'}</p></div><div class="btn-row">
    ${tel ? `<a class="btn" href="tel:${esc(tel)}">${ICONS.call}Call</a>` : ''}${it.email ? `<a class="btn" href="mailto:${esc(encodeURIComponent(it.email).replace('%40', '@'))}">${ICONS.mail}Email</a>` : ''}</div>`);
}

const isWaiting = a => a && (a.status === 'Pending' || a.status === 'Sent');

function drawSteps(d, error) {
  const el = $('#steps'), a = d.lastAction, info = a && ACTIONS[a.type];
  // Finished actions stay visible for a while, then the card goes away.
  const recent = info && (isWaiting(a) || Date.now() - new Date(a.completedAt || a.createdAt).getTime() < 10 * 60000);
  el.hidden = !recent && !error;
  if (error) { put(el, `<p class="p-err" role="alert">${esc(error)}</p>`); return; }
  if (!recent) return;
  const step = (kind, title, note) => `<li><span class="p-dot ${kind}">${kind === 'wait' ? '' : kind === 'fail' ? ICONS.cross : ICONS.check}</span><div>${esc(title)}${note ? `<small>${esc(note)}</small>` : ''}</div></li>`;
  let html = step('', 'Sent', clock(a.createdAt));
  if (a.status === 'Cancelled') html += step('fail', 'Cancelled', 'Your IT team cancelled this');
  else if (a.status === 'Pending') html += step('wait', 'Waiting for the phone', d.online ? 'Usually takes less than a minute' : 'It runs when the phone is back online');
  else {
    html += step('', 'Phone received it', clock(a.sentAt));
    if (a.status === 'Sent') html += step('wait', 'Waiting for the phone to confirm', 'This can take a minute');
    else if (a.status === 'Succeeded') html += step('', info.done, clock(a.completedAt));
    else html += step('fail', "The phone couldn't do this", a.error || 'Please try again');
  }
  put(el, `<h2>${info.title}</h2><ol class="p-steps">${html}</ol>`);
}

function drawMap(loc) {
  if (!loc) {
    map?.remove();
    map = null;
    put($('#map'), `<div class="p-nomap">${ICONS.pin}<b>No location yet</b>Tap "Update location" to find the phone.</div>`);
    put($('#where'), '');
    return;
  }
  const at = [loc.latitude, loc.longitude], acc = loc.accuracy > 0 ? Math.round(loc.accuracy) : null;
  const link = `https://www.google.com/maps/search/?api=1&query=${encodeURIComponent(at.join(','))}`;
  put($('#where'), `<div><h2>Last known location</h2><p>Updated ${ago(loc.at)}${acc ? `, accurate to about ${acc} m` : ''}</p></div><a class="btn" href="${esc(link)}" target="_blank" rel="noopener noreferrer">Open in Google Maps</a>`);
  if (typeof L === 'undefined') { $('#map').hidden = true; return; }
  if (!map) {
    put($('#map'), '');
    map = L.map($('#map'), { scrollWheelZoom: false, dragging: !L.Browser.mobile }).setView(at, 17);
    map.attributionControl.setPrefix(false);
    L.tileLayer('https://{s}.tile.openstreetmap.org/{z}/{x}/{y}.png', { maxZoom: 19, attribution: '© OpenStreetMap' }).addTo(map);
    const accent = getComputedStyle(document.documentElement).getPropertyValue('--accent').trim() || '#2563eb';
    map.area = L.circle(at, { radius: acc || 1, color: accent, weight: 1.5, fillOpacity: .15 }).addTo(map);
    map.dot = L.circleMarker(at, { radius: 9, color: '#fff', weight: 4, fillColor: accent, fillOpacity: 1 }).addTo(map);
  } else if (map.key !== at.join()) {
    map.area.setLatLng(at);
    map.dot.setLatLng(at);
  } else if (map.acc === acc) return;
  map.area.setRadius(acc || 1);
  map.key = at.join();
  map.acc = acc;
  if (acc > 100) map.fitBounds(map.area.getBounds()); else map.setView(at, Math.max(map.getZoom(), 15));
}
// The map fills the space next to the actions, so tell it whenever that space changes.
const mapSize = new ResizeObserver(() => map?.invalidateSize());

// ---- Keep it fresh: quickly while an action is on its way, slowly otherwise ----
function schedule(delay) {
  clearTimeout(timer);
  const quick = isWaiting(device?.lastAction) && Date.now() < watchUntil;
  timer = setTimeout(refresh, delay || (quick ? 4000 : 20000));
}

async function refresh() {
  if (!device) return;
  if (document.hidden) return schedule();
  const mine = session;
  try {
    const d = await post('/api/portal/device', { code });
    if (mine !== session) return;
    const was = device.lastAction, now = d.lastAction;
    update(d);
    // On a phone the map is further down, so bring the new location into view.
    if (now?.type === 'LOCATE' && now.status === 'Succeeded' && was?.id === now.id && isWaiting(was)) $('#mapcard').scrollIntoView({ block: 'nearest', behavior: 'smooth' });
    schedule();
  } catch (e) {
    if (mine !== session) return;
    if (e.status === 404) return showLogin('This code no longer works. Ask your IT team for a new one.');
    schedule(30000);
  }
}
document.addEventListener('visibilitychange', () => { if (!document.hidden && device) schedule(300); });

// ---- Actions ----
function choose(type) {
  if (type === 'LOST_MODE_ON') {
    ask(`<h2 id="dialog-title">Mark this phone as lost?</h2>
      <p class="lead">It locks and shows this to whoever finds it.</p>
      <label>Message on the phone<textarea name="message" maxlength="200" required>This phone is lost. Please call me to return it.</textarea></label>
      <label>Number to call<input name="phone" type="tel" maxlength="25" autocomplete="tel" placeholder="Another phone you can answer"></label>`,
      'Mark as lost', 'danger solid', type);
  } else if (type === 'LOST_MODE_OFF') {
    ask(`<h2 id="dialog-title">Do you have your phone back?</h2>
      <p class="lead">This turns off lost mode, so the phone can be used normally again.</p>`, 'Yes, turn it off', 'primary', type);
  } else send({ type }).catch(e => { if (device) drawSteps(device, e.message); });
}

function ask(body, label, style, type) {
  dialog.innerHTML = `<form>${body}<div role="alert"></div><div class="two"><button type="button" id="cancel">Cancel</button><button class="${style}">${label}</button></div></form>`;
  const form = $('form', dialog);
  $('#cancel').addEventListener('click', () => dialog.close());
  form.addEventListener('submit', async e => {
    e.preventDefault();
    const ok = $('.two button:last-child', form), mine = session;
    ok.disabled = true;
    try {
      await send({ type, message: form.elements.message?.value, phone: form.elements.phone?.value });
      if (mine === session) dialog.close();
    } catch (err) {
      ok.disabled = false;
      $('[role=alert]', form).innerHTML = `<p class="p-err">${esc(err.message)}</p>`;
    }
  });
  dialog.showModal();
}

async function send(body) {
  const mine = session, buttons = () => view.querySelectorAll('.p-act');
  buttons().forEach(b => b.disabled = true);
  try {
    await post('/api/portal/action', { code, ...body });
    if (mine !== session) return;
    watchUntil = Date.now() + 3 * 60000;
    await refresh();
    if (mine === session) $('#steps').scrollIntoView({ block: 'nearest', behavior: 'smooth' });
  } finally { buttons().forEach(b => b.disabled = false); }
}

drawTheme();
loadBrand();
showLogin();
