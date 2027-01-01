/* Client demo (/demo): the real console, running on made-up data inside this browser tab.
 * It is loaded before app.js and answers every /api call itself, so a visitor can press anything:
 * nothing reaches the real server, no real phone is touched, and a reload starts again from the beginning.
 * Sample data: data.json (a fictional company). Look: demo.css. A demo login is needed: see Api/DemoApi.cs. */
'use strict';
(function () {
  window.IS_DEMO = true;
  const realFetch = window.fetch.bind(window);
  const clone = v => v === undefined ? undefined : JSON.parse(JSON.stringify(v));
  const now = () => new Date().toISOString();
  const h = v => String(v ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  const ME = 'demo';
  let S = null; // all demo data: { devices, per, get, versions }

  // ---------- sample data, moved to "now" ----------
  function shift(data) {
    const ms = Date.now() - new Date(data.recordedAt).getTime(), days = Math.round(ms / 864e5);
    const skip = new Set(['purchaseDate', 'warrantyUntil']);
    const walk = o => {
      for (const k of Object.keys(o)) {
        const v = o[k];
        if (v && typeof v === 'object') walk(v);
        else if (typeof v !== 'string' || skip.has(k)) continue;
        else if (/^\d{4}-\d\d-\d\dT\d\d:/.test(v)) o[k] = new Date(new Date(v).getTime() + ms).toISOString();
        else if (k === 'day' && /^\d{4}-\d\d-\d\d$/.test(v)) o[k] = new Date(new Date(v + 'T00:00:00Z').getTime() + days * 864e5).toISOString().slice(0, 10);
      }
    };
    walk(data);
    return data;
  }
  const ready = realFetch('/demo/data.json').then(r => r.json()).then(d => { S = shift(d); });

  // ---------- live updates ----------
  const streams = new Set();
  class DemoEvents extends EventTarget {
    constructor() { super(); streams.add(this); setTimeout(() => { if (streams.has(this) && this.onopen) this.onopen(); }, 60); }
    close() { streams.delete(this); }
  }
  const emit = (type, data) => streams.forEach(s => s.dispatchEvent(new MessageEvent(type, { data: JSON.stringify(data || {}) })));

  // ---------- small helpers over the data ----------
  const LIST = ['id', 'name', 'group', 'status', 'manufacturer', 'model', 'serial', 'androidVersion', 'batteryLevel', 'charging', 'storageTotal', 'storageFree', 'lastSeenAt', 'enrolledAt', 'policyId', 'policyName', 'kioskPackage', 'agentVersion', 'online', 'compliant', 'latitude', 'longitude', 'lostMode', 'isRooted', 'pushEnabled', 'isDemo', 'tags', 'ownerName', 'ownerEmail'];
  const listed = d => Object.fromEntries(LIST.map(k => [k, d[k]]));
  const active = () => S.devices.filter(d => d.status === 'Active');
  const dev = id => S.devices.find(d => d.id === id);
  const nextId = list => list.reduce((m, x) => Math.max(m, +x.id || 0), 0) + 1;
  const count = (list, key) => Object.entries(list.reduce((m, x) => { const k = key(x); m[k] = (m[k] || 0) + 1; return m; }, {})).sort((a, b) => b[1] - a[1]);
  const tagsOf = d => (d.tags || '').split(',').map(t => t.trim()).filter(Boolean);
  const audit = (action, target, details) => S.get.audit.unshift({ id: nextId(S.get.audit), at: now(), actor: ME, action, target: target || '', details: details || null, ip: '10.0.4.2' });
  const note = (d, kind, title, sub, tone) => S.per[d.id].timeline.unshift({ at: now(), kind, title, sub: sub || '', tone: tone || 'info' });
  function alertNew(d, severity, title, details) {
    const a = { id: nextId(S.get.alerts), at: now(), severity, title, details, deviceId: d.id, deviceName: d.name, acknowledged: false, acknowledgedBy: null };
    S.get.alerts.unshift(a); note(d, 'alert', title, details, severity === 'critical' ? 'bad' : 'warn');
    emit('alert', a);
  }

  // ---------- commands: queued, delivered, done, like a real phone with instant push ----------
  const VERBS = { SYNC: 'Sync', LOCK: 'Lock', RING: 'Ring', LOCATE: 'Locate', MESSAGE: 'Message', REBOOT: 'Reboot', WIPE: 'Erase (factory reset)', RETIRE: 'Remove management', INSTALL_APP: 'App install' };
  const verb = t => VERBS[t] || (t.charAt(0) + t.slice(1).toLowerCase()).replace(/_/g, ' ');
  function command(d, type, payload) {
    const list = S.per[d.id].commands;
    const c = { id: Math.max(1000, ...S.devices.map(x => nextId(S.per[x.id].commands))), deviceId: d.id, type, payload: payload || null, status: 'Pending', result: null, createdBy: ME, createdAt: now(), sentAt: null, completedAt: null, acknowledgedAt: null };
    list.unshift(c); audit('command.' + type.toLowerCase(), d.name);
    const line = { at: now(), kind: 'command', title: `${verb(type)} sent by ${ME}`, sub: 'Pending', tone: 'info' };
    S.per[d.id].timeline.unshift(line); emit('command', { deviceId: d.id });
    if (!d.online) return c; // an offline phone picks it up when it is back, so it stays pending
    setTimeout(() => { if (c.status === 'Pending') { c.status = 'Sent'; c.sentAt = now(); emit('command', { deviceId: d.id }); } }, 700);
    setTimeout(() => {
      if (c.status !== 'Sent') return;
      c.status = 'Succeeded'; c.completedAt = now(); c.result = perform(d, c); d.lastSeenAt = now();
      line.sub = 'Succeeded · ' + c.result; line.tone = 'ok';
      emit('command', { deviceId: d.id }); emit('device', { deviceId: d.id });
      phone.received(d, c);
    }, 1800);
    return c;
  }
  function perform(d, c) {
    const p = c.payload || {};
    switch (c.type) {
      case 'LOCK': return 'Screen locked';
      case 'RING': return 'Ringing';
      case 'LOCATE': d.locationAt = now(); S.per[d.id].locations.unshift({ id: Date.now(), latitude: d.latitude, longitude: d.longitude, accuracy: 8, at: now() }); return 'Location sent';
      case 'MESSAGE': return 'Shown on the phone';
      case 'LOST_MODE_ON': Object.assign(d, { lostMode: true, lostModeMessage: p.message || 'This device is lost.', lostModePhone: p.phone || null, lostModeSince: now() }); return 'Lost mode on';
      case 'LOST_MODE_OFF': Object.assign(d, { lostMode: false, lostModeMessage: null, lostModePhone: null, lostModeSince: null }); return 'Lost mode off';
      case 'KIOSK_ON': d.kioskPackage = p.packageName || (p.packages || [])[0] || null; return 'Kiosk mode on';
      case 'KIOSK_OFF': d.kioskPackage = null; return 'Kiosk mode off';
      case 'INSTALL_APP': {
        const a = S.get.apps.find(x => x.id === +p.appId);
        if (a && !d.installedApps.some(x => x.packageName === a.packageName)) {
          d.installedApps.push({ packageName: a.packageName, label: a.name, versionName: a.versionName, versionCode: a.versionCode, system: false, hidden: false });
          d.installedApps.sort((x, y) => x.label.localeCompare(y.label));
        }
        return 'Installed';
      }
      case 'UNINSTALL_APP': d.installedApps = d.installedApps.filter(x => x.packageName !== p.packageName); return 'Uninstalled';
      case 'HIDE_APP': case 'UNHIDE_APP': { const a = d.installedApps.find(x => x.packageName === p.packageName); if (a) a.hidden = c.type === 'HIDE_APP'; return c.type === 'HIDE_APP' ? 'Hidden' : 'Shown again'; }
      case 'WIPE': d.status = 'Wiped'; d.online = false; return 'Factory reset started';
      case 'RETIRE': d.status = 'Retired'; d.online = false; return 'Management removed';
      case 'REMOTE_VIEW_ON': d._view = true; return 'The user approved screen sharing';
      case 'REMOTE_VIEW_OFF': d._view = false; return 'Screen view stopped';
      default: return 'Done';
    }
  }

  // ---------- the server's answers ----------
  class Refused extends Error { constructor(msg, status) { super(msg); this.status = status || 400; } }
  const off = what => { throw new Refused(`${what} is switched off in the demo. It works in the full product.`); };
  const summary = () => {
    const ds = active(), open = S.get.alerts.filter(a => !a.acknowledged);
    return {
      total: ds.length, online: ds.filter(d => d.online).length, offline: ds.filter(d => !d.online).length, nonCompliant: ds.filter(d => !d.compliant).length,
      lostMode: ds.filter(d => d.lostMode).length, rooted: ds.filter(d => d.isRooted).length, pushEnabled: ds.filter(d => d.pushEnabled).length, openAlerts: open.length,
      lowBattery: ds.filter(d => d.batteryLevel < 20 && !d.charging).length, lowStorage: ds.filter(d => d.storageFree / d.storageTotal < .1).length, kiosk: ds.filter(d => d.kioskPackage).length,
      pendingCommands: ds.reduce((n, d) => n + S.per[d.id].commands.filter(c => c.status === 'Pending' || c.status === 'Sent').length, 0), enrolledLast24h: 0,
      byAndroidVersion: count(ds, d => d.androidVersion).map(([version, count]) => ({ version, count })), byModel: count(ds, d => `${d.manufacturer} ${d.model}`).slice(0, 8).map(([model, count]) => ({ model, count })),
      recentActivity: S.get.audit.slice(0, 10), recentAlerts: open.slice(0, 5)
    };
  };
  const localDay = t => { const d = new Date(t); return [d.getFullYear(), String(d.getMonth() + 1).padStart(2, '0'), String(d.getDate()).padStart(2, '0')].join('-'); };
  /** Two weeks for the charts: made-up earlier days, plus everything the visitor does today. */
  function trends() {
    const wave = [3, 5, 2, 4, 6, 1, 2, 4, 7, 3, 5, 2, 3], cmds = S.devices.flatMap(d => S.per[d.id].commands), today = localDay(Date.now());
    const days = wave.map((n, i) => ({ day: localDay(Date.now() - (13 - i) * 864e5), critical: i % 5 === 1 ? 1 : 0, warning: Math.ceil(n / 2), info: Math.floor(n / 2) + i % 2, done: n * 3 + i % 4, waiting: 0, failed: i % 6 === 4 ? 2 : 0 }));
    const al = S.get.alerts.filter(a => localDay(a.at) === today), cs = cmds.filter(c => localDay(c.createdAt) === today), st = (...s) => cs.filter(c => s.includes(c.status)).length;
    days.push({ day: today, critical: al.filter(a => a.severity === 'critical').length, warning: al.filter(a => a.severity === 'warning').length, info: al.filter(a => a.severity === 'info').length, done: st('Succeeded'), waiting: st('Pending', 'Sent'), failed: st('Failed') });
    const all = active(), seen = all.filter(d => Date.now() - new Date(d.lastSeenAt) < 864e5), pol = seen.filter(d => d.appliedPolicyVersion === d.policyVersion), ok = pol.filter(d => d.compliant);
    return { flow: { managed: all.length, seen: seen.length, policy: pol.length, compliant: ok.length, clear: ok.filter(d => !d.lostMode && !d.isRooted && !(d.batteryLevel < 20 && !d.charging) && d.storageFree / d.storageTotal >= .1).length }, days };
  }
  const report = () => {
    const ds = active();
    return { total: ds.length, online: ds.filter(d => d.online).length, compliant: ds.filter(d => d.compliant).length, nonCompliant: ds.filter(d => !d.compliant).length, rooted: ds.filter(d => d.isRooted).length, lost: ds.filter(d => d.lostMode).length,
      openAlerts: S.get.alerts.filter(a => !a.acknowledged).length, groups: count(ds, d => d.group || 'No group').map(([group, count]) => ({ group, count })), androidVersions: count(ds, d => d.androidVersion).map(([version, count]) => ({ version, count })), generatedAt: now() };
  };
  const field = (d, k) => ({ lowStorage: d.storageFree / d.storageTotal < .1, storageFreePercent: d.storageFree / d.storageTotal * 100, rooted: d.isRooted }[k] ?? d[k]);
  function matches(rules, any, d) {
    const one = r => {
      const v = field(d, r.field), a = String(v ?? '').toLowerCase(), b = String(r.value ?? '').toLowerCase();
      switch (r.op) {
        case 'eq': case 'is': return a === b; case 'neq': return a !== b; case 'contains': return a.includes(b); case 'ncontains': return !a.includes(b);
        case 'lt': return +v < +b; case 'lte': return +v <= +b; case 'gt': return +v > +b; case 'gte': return +v >= +b;
        default: return false;
      }
    };
    return any ? rules.some(one) : rules.every(one);
  }
  const members = g => active().filter(d => (g.rules || []).length && matches(g.rules, g.match === 'any', d));
  const target = b => active().filter(d => b.group ? d.group === b.group : b.smartGroupId ? members(S.get['smart-groups'].find(g => g.id === +b.smartGroupId) || {}).includes(d) : true);
  const violations = id => S.get['compliance/violations'].filter(v => !id || v.deviceId === id);

  // Lists that can be added to, changed and removed in the same way.
  const COLLECTIONS = {
    'work-contacts': 'contact', geofences: 'geofence', schedules: 'schedule', 'smart-groups': 'smartgroup', 'compliance/rules': 'compliance.rule', apps: 'app', content: 'content',
    policies: 'policy', users: 'user', 'enrollment/tokens': 'enrollment.token'
  };
  function collection(key, id, method, body) {
    const list = S.get[key], i = list.findIndex(x => String(x.id) === String(id)), what = COLLECTIONS[key];
    if (id && i < 0) throw new Refused('Not found.', 404);
    if (method === 'GET') return id ? list[i] : list;
    if (method === 'DELETE') { const [x] = list.splice(i, 1); audit(what + '_deleted', x.name || x.username); return {}; }
    if (id) {
      if (body) delete body.password;
      Object.assign(list[i], body, { updatedAt: now() }); audit(what + '_updated', list[i].name || list[i].username);
      if (key === 'policies') bumpPolicy(list[i], 'Settings changed');
      return list[i];
    }
    const x = { id: nextId(list), createdAt: now(), enabled: true, ...body }; delete x.password;
    if (key === 'schedules') Object.assign(x, { nextRunAt: new Date(Date.now() + (x.intervalMinutes || 60) * 6e4).toISOString(), lastRunAt: null, lastRunCount: 0 });
    if (key === 'compliance/rules') x.openViolations = 0;
    if (key === 'enrollment/tokens') Object.assign(x, { token: 'DEMO-' + Math.random().toString(36).slice(2, 8).toUpperCase(), uses: 0, revoked: false, usable: true, hasWifiPassword: false, wifiPassword: undefined, expiresAt: body.expiresInDays ? new Date(Date.now() + body.expiresInDays * 864e5).toISOString() : null });
    if (key === 'users') Object.assign(x, { disabled: false, allow: x.allow || [], block: x.block || [], twoFactor: false, lastLoginAt: null, role: x.role || 'Viewer', displayName: x.displayName || x.username });
    if (key === 'policies') { x.version = 0; S.versions[x.id] = []; bumpPolicy(x, 'Created'); }
    list.push(x); audit(what + '_created', x.name || x.username);
    return x;
  }
  function bumpPolicy(p, summaryText) {
    p.version = (p.version || 0) + 1; p.updatedAt = now();
    if (p.isDefault) S.get.policies.forEach(x => { if (x !== p) x.isDefault = false; });
    (S.versions[p.id] ||= []).unshift({ id: Date.now(), version: p.version, name: p.name, summary: summaryText, changedBy: ME, at: now(), _settings: clone(p.settings) });
    S.devices.filter(d => d.policyId === p.id).forEach(d => {
      d.policyName = p.name; d.policyVersion = p.version; d.policyApplied = false;
      if (d.online) setTimeout(() => { d.appliedPolicyVersion = d.policyVersion; d.policyApplied = true; emit('policy', { deviceId: d.id }); }, 2500);
    });
  }

  function deviceApi(id, rest, method, body, q) {
    const d = dev(id), per = S.per[id];
    if (!d) throw new Refused('Not found.', 404);
    const days = +q.get('days') || 7;
    if (!rest) {
      if (method === 'DELETE') { S.devices.splice(S.devices.indexOf(d), 1); audit('device.deleted', d.name); return {}; }
      if (method === 'PATCH') {
        for (const [k, v] of Object.entries(body)) if (k in d) d[k] = v === '' ? null : v;
        if (body.policyId !== undefined) { const p = S.get.policies.find(x => x.id === +body.policyId); if (p) Object.assign(d, { policyId: p.id, policyName: p.name, policyVersion: p.version, appliedPolicyVersion: p.version, policyApplied: true }); }
        audit('device.updated', d.name); emit('device', { deviceId: id });
      }
      return d;
    }
    switch (rest) {
      case 'commands':
        if (method === 'GET') return per.commands;
        if (S.get['feature-settings'].approvalsEnabled && /^(WIPE|RETIRE)$/.test(body.type)) {
          const a = { id: nextId(S.get.approvals), kind: 'command', commandType: body.type, target: d.name, reason: null, requestedBy: ME, requestedAt: now(), deviceId: id };
          S.get.approvals.push(a); emit('approval'); return { pending: true, approvalId: a.id };
        }
        return command(d, body.type, body.payload);
      case 'timeline': case 'handovers': case 'battery': case 'app-events': return per[rest];
      case 'violations': return violations(id);
      case 'locations': { const from = Date.now() - (+q.get('hours') || 24) * 36e5; return per.locations.filter(l => new Date(l.at) >= from); }
      case 'usage': return days <= 1 ? { ...per.usage, days, totalSeconds: Math.round(per.usage.totalSeconds / 7), apps: per.usage.apps.map(a => ({ ...a, seconds: Math.round(a.seconds / 7) })) } : { ...per.usage, days };
      case 'data-usage': return { ...per['data-usage'], days };
      case 'handover': {
        const x = { id: nextId(per.handovers), type: body.type, person: body.person, condition: body.condition, note: body.note, at: now(), by: ME };
        per.handovers.unshift(x); Object.assign(d, body.type === 'Issued' ? { ownerName: body.person, assignedSince: now(), issueCondition: body.condition } : { ownerName: null, assignedSince: null });
        note(d, 'handover', `${body.type} ${body.type === 'Issued' ? 'to' : 'by'} ${body.person || 'staff'}`, body.condition, 'ok'); audit('device.handover', d.name); return x;
      }
      case 'portal-code': d.portalCode = method === 'DELETE' ? null : String(100000 + Math.floor(Math.random() * 9e5)); return { portalCode: d.portalCode };
      case 'accept-sim': d.simChanged = false; return {};
      case 'diagnostics': return { note: 'Diagnostics are not part of the demo.' };
    }
    throw new Refused('Not found.', 404);
  }

  function answer(method, path, q, body) {
    const p = path.replace(/^\/api\//, '').replace(/\/$/, ''), get = method === 'GET';
    let m;
    if (p === 'auth/logout') { realFetch('/api/demo/logout', { method: 'POST' }).finally(() => location.replace('/demo')); return {}; }
    if (p === 'auth/setup-status') return S.setup;
    if (p === 'auth/me') return { ...S.get['auth/me'], organizationName: S.get.settings.organizationName };
    if (p === 'auth/login') return S.get['auth/me'].user;
    if (/^auth\/(2fa|password)/.test(p)) off('Changing the sign-in');
    if (p === 'dashboard/summary') return summary();
    if (p === 'dashboard/trends') return trends();
    if (p === 'reports/summary') return report();
    if (p === 'devices' && get) {
      const t = (q.get('search') || '').toLowerCase(), g = q.get('group'), st = q.get('status'), tag = q.get('tag');
      return S.devices.filter(d => (!t || [d.name, d.serial, d.imei, d.model, d.manufacturer, d.ownerName, d.ownerEmail, d.assetTag, d.notes].some(v => String(v || '').toLowerCase().includes(t)))
        && (!g || d.group === g) && (!tag || tagsOf(d).includes(tag)) && (!st || d.status === st || (st === 'online' && d.online) || (st === 'offline' && !d.online))).map(listed);
    }
    if (p === 'devices/groups') return [...new Set(S.devices.map(d => d.group).filter(Boolean))].sort();
    if (p === 'devices/tags') return [...new Set(S.devices.flatMap(tagsOf))].sort();
    if (p === 'devices/map') return active().map(d => ({ id: d.id, name: d.name, group: d.group, model: d.model, manufacturer: d.manufacturer, lat: d.latitude, lng: d.longitude, locationAt: d.locationAt, online: d.online, compliant: d.compliant, lost: d.lostMode, battery: d.batteryLevel }));
    if (p === 'devices/demo') off('Adding more sample phones');
    if ((m = p.match(/^devices\/([0-9a-f-]{36})(?:\/(.+))?$/))) return deviceApi(m[1], m[2], method, body, q);

    if (p === 'commands/bulk') { const ds = (body.deviceIds || []).map(dev).filter(Boolean); ds.forEach(d => command(d, body.type, body.payload)); return { queued: ds.length }; }
    if (p === 'commands/broadcast/preview') return { count: target(body).length };
    if (p === 'commands/broadcast') { const ds = target(body); ds.forEach(d => command(d, body.type, body.payload)); audit('command.broadcast', verb(body.type), `${ds.length} devices`); return { queued: ds.length }; }
    if ((m = p.match(/^commands\/(\d+)\/cancel$/))) { for (const x of S.devices) { const c = S.per[x.id].commands.find(c => c.id === +m[1]); if (c) { c.status = 'Cancelled'; c.completedAt = now(); } } return {}; }

    if (p === 'alerts') return q.get('all') === 'true' ? S.get.alerts : S.get.alerts.filter(a => !a.acknowledged);
    if (p === 'alerts/ack') { S.get.alerts.forEach(a => { if (!body || !body.length || body.includes(a.id)) { a.acknowledged = true; a.acknowledgedBy = ME; } }); return {}; }
    if (p === 'help-requests') return q.get('all') === 'true' ? S.get['help-requests'] : S.get['help-requests'].filter(r => !r.resolvedAt);
    if (p === 'help-requests/count') return { open: S.get['help-requests'].filter(r => !r.resolvedAt).length };
    if ((m = p.match(/^help-requests\/(\d+)\/(resolve|reopen)$/))) { const r = S.get['help-requests'].find(x => x.id === +m[1]), done = m[2] === 'resolve'; Object.assign(r, { resolvedAt: done ? now() : null, resolvedBy: done ? ME : null }); return {}; }
    if (p === 'approvals/count') return { pending: S.get.approvals.length };
    if ((m = p.match(/^approvals\/(\d+)\/(approve|decline|cancel)$/))) {
      const i = S.get.approvals.findIndex(x => x.id === +m[1]), [a] = S.get.approvals.splice(i, 1);
      audit('approval.' + m[2], a.target); const d = dev(a.deviceId); if (m[2] === 'approve' && d) command(d, a.commandType); emit('approval'); return {};
    }

    if (p === 'policies/defaults') return S.get[p];
    if ((m = p.match(/^policies\/(\d+)\/(versions|restore|duplicate)(?:\/(\d+))?$/))) {
      const x = S.get.policies.find(y => y.id === +m[1]), vs = S.versions[m[1]] || [];
      if (m[2] === 'versions') return vs.map(({ _settings, ...v }) => v);
      if (m[2] === 'duplicate') return collection('policies', null, 'POST', { name: x.name + ' (copy)', description: x.description, settings: clone(x.settings), isDefault: false });
      const v = vs.find(y => y.version === +m[3]); if (v && v._settings) x.settings = clone(v._settings); bumpPolicy(x, `Restored version ${m[3]}`); return x;
    }
    if (p === 'smart-groups/fields') return S.get[p];
    if (p === 'smart-groups/preview') return { memberCount: members(body).length };
    if (get && p === 'smart-groups') return S.get[p].map(g => ({ ...g, memberCount: members(g).length }));
    if (get && (m = p.match(/^smart-groups\/(\d+)$/))) { const g = collection('smart-groups', m[1], 'GET'); return { ...g, members: members(g).map(listed) }; }
    if (p === 'geofences/events' || p === 'app-events' || p === 'compliance/violations') {
      const t = (q.get('search') || '').toLowerCase(), type = q.get('type');
      return S.get[p].filter(e => (!t || JSON.stringify(e).toLowerCase().includes(t)) && (!type || e.type === type));
    }
    if ((m = p.match(/^schedules\/(\d+)\/run$/))) { const s = S.get.schedules.find(x => x.id === +m[1]), ds = target(s); ds.forEach(d => command(d, s.commandType)); Object.assign(s, { lastRunAt: now(), lastRunCount: ds.length }); return { queued: ds.length }; }
    if ((m = p.match(/^enrollment\/tokens\/(\d+)\/(revoke|provisioning|windows-tool)$/))) { if (m[2] === 'provisioning') off('The enrollment QR code'); if (m[2] === 'windows-tool') off('The Windows tool'); Object.assign(S.get['enrollment/tokens'].find(x => x.id === +m[1]), { revoked: true, usable: false }); return {}; }
    if ((p === 'apps' || p === 'content') && !get) off('Uploading files');
    if ((m = p.match(/^(work-contacts|geofences|schedules|smart-groups|compliance\/rules|apps|content|policies|users|enrollment\/tokens)(?:\/(\d+))?$/))) return collection(m[1], m[2], method, body);
    if (p === 'access/plans' || p.startsWith('access/plans/')) {
      const plans = S.get.access.plans, id = p.split('/')[2], i = plans.findIndex(x => String(x.id) === id);
      if (method === 'DELETE') plans.splice(i, 1); else if (id) Object.assign(plans[i], body); else plans.push({ id: nextId(plans), users: 0, ...body });
      return {};
    }
    if (p === 'audit') { const t = (q.get('search') || '').toLowerCase(), all = S.get.audit.filter(a => !t || JSON.stringify(a).toLowerCase().includes(t)), pg = +q.get('page') || 1; return { total: all.length, items: all.slice((pg - 1) * 50, pg * 50) }; }
    if (p === 'settings' && !get) {
      const s = S.get.settings; for (const k of ['organizationName', 'brandName', 'brandAccent', 'alertMinSeverity', 'webhookType']) if (body[k] !== undefined) s[k] = body[k] || null;
      s.organizationName ||= 'Acme Logistics'; Object.assign(S.get.branding, { name: s.brandName, accent: s.brandAccent, organizationName: s.organizationName }); audit('settings.updated'); return {};
    }
    if (p === 'settings/company') { S.get.settings.company = body; return {}; }
    if (p === 'settings/it-contact') { S.get.settings.itContact = body; return {}; }
    if (/^agent\/rollout\/(update-now|test|release|hold)$/.test(p)) return { count: (body && body.deviceIds || []).length, sent: 0 };
    if (!get && ['feature-settings', 'alerts/digest', 'reports/email', 'health-report/settings', 'dr/settings', 'dr/retention'].includes(p)) { Object.assign(S.get[p === 'dr/settings' ? 'dr/status' : p], body); audit('settings.updated', p); return {}; }
    if (get && S.get[p] !== undefined) return S.get[p];
    if (!get) off(/test|email|digest/.test(p) ? 'Sending email' : /backup/.test(p) ? 'Making a backup' : 'This action');
    throw new Refused('Not found.', 404);
  }

  window.fetch = async function (input, init) {
    const url = new URL(typeof input === 'string' ? input : input.url, location.href);
    if (url.origin !== location.origin || !url.pathname.startsWith('/api/')) return realFetch(input, init);
    await ready; await new Promise(r => setTimeout(r, 40));
    const method = ((init && init.method) || 'GET').toUpperCase(), json = (v, status) => new Response(JSON.stringify(v ?? {}), { status: status || 200, headers: { 'Content-Type': 'application/json' } });
    const scr = url.pathname.match(/^\/api\/devices\/([0-9a-f-]{36})\/screen$/);
    if (scr) { const d = dev(scr[1]); return d && d._view ? new Response(new Blob([phone.picture(d)], { type: 'image/svg+xml' }), { status: 200 }) : new Response(null, { status: 204 }); }
    let body = init && init.body;
    try { body = typeof body === 'string' ? JSON.parse(body) : body instanceof FormData ? {} : undefined; } catch { body = undefined; }
    try { return json(clone(answer(method, decodeURIComponent(url.pathname), url.searchParams, body))); }
    catch (e) { if (!(e instanceof Refused)) console.error('demo', method, url.pathname, e); return json({ error: e.message }, e.status || 500); }
  };
  window.EventSource = DemoEvents;

  // Plain links to files on the real server (exports, downloads, sign-in) have nothing to open here.
  document.addEventListener('click', e => {
    const a = e.target.closest && e.target.closest('a[href^="/api/"], a[href^="/agent/"]');
    if (a) { e.preventDefault(); e.stopPropagation(); say('Downloads are switched off in the demo. They work in the full product.'); }
  }, true);

  // ---------- the demo's own controls ----------
  const ICON = {
    guide: '<path d="M9 18h6M10 21h4M12 3a6 6 0 0 0-3.6 10.8c.6.5 1 1.2 1 2V16h5.2v-.2c0-.8.4-1.5 1-2A6 6 0 0 0 12 3z"/>', phone: '<rect x="6" y="2.5" width="12" height="19" rx="2.5"/><path d="M11 18.5h2"/>', close: '<path d="M6 6l12 12M18 6L6 18"/>', go: '<path d="M9 5l7 7-7 7"/>',
    lock: '<rect x="5" y="11" width="14" height="9" rx="2"/><path d="M8 11V8a4 4 0 0 1 8 0v3"/>', bell: '<path d="M6 16V11a6 6 0 1 1 12 0v5l1.5 2h-15zM10 21h4"/>'
  };
  const svg = n => `<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${ICON[n]}</svg>`;
  let root;
  const el = s => root.querySelector(s);
  function say(text) { if (typeof toast === 'function') toast(text); }
  const wide = () => innerWidth >= 1100;
  const first = name => active().find(d => d.name.startsWith(name)) || active().find(d => d.online);

  /** A made-up phone beside the console: it shows what the staff member sees, and can call for help. */
  const phone = {
    id: null, open: false, view: {},
    state(d) { return this.view[d.id] ||= {}; },
    device() { const d = this.id && dev(this.id); return d && d.status === 'Active' ? d : first('Aarav'); },
    received(d, c) {
      const v = this.state(d), p = c.payload || {};
      if (c.type === 'MESSAGE') v.message = { title: p.title || 'Message from IT', text: p.text || '', ack: p.requireAck, c };
      else if (c.type === 'LOCK') v.locked = true;
      else if (c.type === 'RING') { v.ringing = true; setTimeout(() => { v.ringing = false; this.draw(); }, 8000); }
      else if (c.type === 'REBOOT') { v.reboot = true; setTimeout(() => { v.reboot = false; v.locked = true; this.draw(); }, 3500); }
      else if (!/^(LOST_MODE|KIOSK|INSTALL|WIPE|RETIRE)/.test(c.type)) return;
      if (S.devices.indexOf(d) < 0) return;
      if (/^(WIPE|RETIRE)/.test(c.type)) { if (this.id === d.id) { this.id = null; this.draw(); } return; }
      // Sending to many phones at once must not make the panel jump from phone to phone.
      if (!this.open || this.id === null || Date.now() - (this.moved || 0) > 400) { this.id = d.id; this.moved = Date.now(); }
      if (!this.open && wide()) this.show(true);
      else if (!this.open) el('[data-d=phone]').classList.add('new');
      this.draw();
    },
    show(on) {
      this.open = on; el('.demo-phone').hidden = !on; document.body.classList.toggle('demo-phone-open', on); dispatchEvent(new Event('resize')); el('[data-d=phone]').setAttribute('aria-expanded', on); el('[data-d=phone]').classList.remove('new');
      if (on) { if (!wide()) guide.show(false); this.id = this.device().id; this.draw(); }
    },
    draw() {
      if (!this.open) return;
      const d = this.device(); if (!d) return;
      const v = this.state(d), clock = new Date().toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
      const org = h(S.get.settings.organizationName), label = d.kioskPackage && (d.installedApps.find(a => a.packageName === d.kioskPackage) || {}).label;
      let screen;
      if (v.reboot) screen = '<div class="dp-full"><div class="dp-spin"></div><p>Restarting…</p></div>';
      else if (d.lostMode) screen = `<div class="dp-full lost">${svg('lock')}<h3>Lost phone</h3><p>${h(d.lostModeMessage)}</p>${d.lostModePhone ? `<b class="dp-call">Call ${h(d.lostModePhone)}</b>` : ''}<small>${org}</small></div>`;
      else if (v.ringing) screen = `<div class="dp-full ring">${svg('bell')}<h3>Ringing</h3><p>Your IT team is looking for this phone.</p><button type="button" data-p="stop">Stop</button></div>`;
      else if (v.message) screen = `<div class="dp-full msg"><small>Message from ${org}</small><h3>${h(v.message.title)}</h3><p>${h(v.message.text)}</p><button type="button" data-p="ack">${v.message.ack ? 'I have read this' : 'OK'}</button></div>`;
      else if (v.locked) screen = `<div class="dp-full locked"><b class="dp-clock">${clock}</b>${svg('lock')}<p>Locked by your company</p><button type="button" data-p="unlock">Unlock</button></div>`;
      else if (label || d.kioskPackage) screen = `<div class="dp-full"><h3>${h(label || d.kioskPackage)}</h3><p>Kiosk mode: this phone can only use this app.</p></div>`;
      else screen = `<div class="dp-home"><b class="dp-clock">${clock}</b><small>Managed by ${org}</small>
        <div class="dp-apps">${d.installedApps.filter(a => !a.hidden).slice(0, 8).map((a, i) => `<span><i class="c${i % 6}">${h(a.label[0])}</i>${h(a.label)}</span>`).join('')}</div>
        <button type="button" class="dp-sos" data-p="sos">${v.sos ? 'SOS sent' : 'SOS'}</button><button type="button" data-p="help">${v.help ? 'Request sent' : 'Ask IT for help'}</button></div>`;
      el('.dp-name').textContent = d.name; el('.dp-screen').innerHTML = screen;
    },
    press(what) {
      const d = this.device(), v = this.state(d);
      if (what === 'stop') v.ringing = false;
      if (what === 'unlock') v.locked = false;
      if (what === 'ack') { if (v.message.ack) { v.message.c.acknowledgedAt = now(); note(d, 'command', 'Message read and confirmed', v.message.title, 'ok'); emit('command', { deviceId: d.id }); } v.message = null; }
      if (what === 'sos') { v.sos = true; setTimeout(() => { v.sos = false; this.draw(); }, 5000); alertNew(d, 'critical', 'SOS from a device', `${d.ownerName || d.name} pressed SOS. Last known location: ${d.latitude.toFixed(4)}, ${d.longitude.toFixed(4)}`); }
      if (what === 'help') {
        v.help = true; setTimeout(() => { v.help = false; this.draw(); }, 5000);
        S.get['help-requests'].unshift({ id: nextId(S.get['help-requests']), deviceId: d.id, deviceName: d.name, ownerName: d.ownerName, group: d.group, category: 'An app is not working', message: 'It closes when I open it', createdAt: now(), resolvedAt: null, resolvedBy: null });
        emit('help'); alertNew(d, 'warning', 'Help requested', 'An app is not working');
      }
      this.draw();
    },
    /** What the "screen view" page shows for this phone. */
    picture(d) {
      const apps = d.installedApps.filter(a => !a.hidden).slice(0, 8), colours = ['#2563eb', '#0f9d6b', '#d9482b', '#7c3aed', '#c27803', '#0e7490'];
      return `<svg xmlns="http://www.w3.org/2000/svg" width="360" height="760" viewBox="0 0 360 760"><rect width="360" height="760" fill="#14213d"/><g font-family="sans-serif" fill="#fff" text-anchor="middle"><text x="180" y="150" font-size="58">${new Date().toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }).replace(/[^\d:]/g, '')}</text><text x="180" y="185" font-size="16" opacity=".8">${h(d.name)}</text>${apps.map((a, i) => { const x = 60 + i % 4 * 80, y = 480 + Math.floor(i / 4) * 105; return `<rect x="${x - 26}" y="${y - 26}" width="52" height="52" rx="14" fill="${colours[i % 6]}"/><text x="${x}" y="${y + 9}" font-size="25">${h(a.label[0])}</text><text x="${x}" y="${y + 45}" font-size="11">${h(a.label.slice(0, 12))}</text>`; }).join('')}</g></svg>`;
    }
  };

  const go = to => { location.hash = '#' + to; };
  const STEPS = [
    ['See every phone at a glance', 'Which phones are online, which need attention, and what happened today.', () => go('/overview')],
    ['Find any phone on the map', 'Live positions, travel history and areas that alert you when a phone enters or leaves.', () => go('/map')],
    ['Message a phone and know it was read', 'The message appears on the phone. Tap "I have read this" there and the console records it.', () => { const d = first('Aarav'); go(`/devices/${d.id}?tab=commands`); command(d, 'MESSAGE', { title: 'Safety briefing', text: 'Please read the new loading rules before your next trip.', requireAck: true }); }],
    ['SOS from a staff member', 'One press on the phone sends an urgent alert with the location to the console.', () => { phone.id = first('Aarav').id; go('/alerts'); if (wide()) phone.show(true); setTimeout(() => phone.press('sos'), 900); }],
    ['Help requests from staff', 'Staff ask for help from their phone. Your team answers and closes the request here.', () => go('/help')],
    ['A phone is lost', 'Lock it with a message and a number to call, then find it on the map.', () => { const d = first('Priya'); go(`/devices/${d.id}?tab=overview`); command(d, 'LOST_MODE_ON', { message: 'This phone is lost. Please call us to return it.', phone: '+91 90000 00003' }); }],
    ['One set of rules for a whole team', 'Passcode, camera, Wi-Fi, allowed apps and working hours, applied to every phone in the team.', () => go('/policies/3')],
    ['A second person approves risky actions', 'Erasing a phone waits until another admin agrees. One request is waiting for you.', () => go('/approvals')],
    ['Reports for managers', 'Fleet summary, exports, and a report by email on a schedule.', () => go('/reports')],
    ['Every action is recorded', 'Who did what, and when. Look for the actions you just took.', () => go('/audit')]
  ];
  const done = new Set();
  const guide = {
    show(on) { el('.demo-guide').hidden = !on; el('[data-d=guide]').setAttribute('aria-expanded', on); if (on) { if (!wide()) phone.show(false); this.draw(); } },
    draw() {
      el('.dg-list').innerHTML = STEPS.map(([t, s], i) => `<button type="button" data-step="${i}" class="${done.has(i) ? 'done' : ''}"><i>${done.has(i) ? '✓' : i + 1}</i><span><b>${t}</b><small>${s}</small></span>${svg('go')}</button>`).join('');
    },
    run(i) {
      done.add(i); this.show(false); el('.db-txt').textContent = STEPS[i][0];
      const next = STEPS.findIndex((_, k) => k > i && !done.has(k)), b = el('.db-next');
      b.hidden = next < 0; b.dataset.step = next; b.title = next < 0 ? '' : 'Next: ' + STEPS[next][0];
      STEPS[i][2]();
    }
  };

  function controls() {
    root = document.createElement('div'); root.id = 'demo-root';
    root.innerHTML = `<div class="demo-bar" role="region" aria-label="Demo controls"><span class="db-tag">Demo</span><span class="db-left"></span><span class="db-txt">Sample data. Nothing you do here is saved.</span>
        <button type="button" data-d="guide" aria-expanded="false">${svg('guide')}Guide</button><button type="button" data-d="phone" aria-expanded="false">${svg('phone')}Phone</button><button type="button" class="db-next" data-step="0" hidden>Next${svg('go')}</button></div>
      <section class="demo-guide" aria-label="Demo guide" hidden><header><div><b>What would you like to see?</b><small>Pick any one. The console opens it for you.</small></div><button type="button" class="dx" data-d="guide-x" aria-label="Close guide">${svg('close')}</button></header><div class="dg-list"></div>
        <p class="dg-note">Prime Shield never reads messages, calls or photos, and nobody can watch a screen unless the phone's user agrees.</p></section>
      <section class="demo-phone" aria-label="Sample phone" hidden><header><div><b class="dp-name"></b><small>What the staff member sees</small></div><button type="button" class="dx" data-d="phone-x" aria-label="Close phone">${svg('close')}</button></header><div class="dp-body"><div class="dp-screen"></div></div></section>
      <div class="demo-hello" role="dialog" aria-modal="true" aria-labelledby="dh-t"><div><span class="db-tag">Demo</span><h2 id="dh-t">Welcome to the Prime Shield demo</h2>
        <p>This is the real console, filled with a made-up company of 12 phones. Lock a phone, send a message or change a rule. You will see it happen on a sample phone.</p>
        <p>Press anything you like. No real phone is touched, and a reload starts again.</p>
        <div class="dh-btns"><button type="button" data-d="start" class="dh-main">Show me the main features</button><button type="button" data-d="look">Look around myself</button></div></div></div>`;
    document.body.appendChild(root); document.body.classList.add('demo');
    const hello = el('.demo-hello'), start = withGuide => { hello.remove(); if (withGuide) guide.show(true); try { sessionStorage.setItem('mdm.demoSeen', '1'); } catch { } };
    let seen = false; try { seen = sessionStorage.getItem('mdm.demoSeen') === '1'; } catch { }
    if (seen) hello.remove(); else el('[data-d=start]').focus();
    root.addEventListener('click', e => {
      const b = e.target.closest('button'); if (!b) return;
      const d = b.dataset.d;
      if (d === 'start' || d === 'look') start(d === 'start');
      else if (d === 'guide') guide.show(el('.demo-guide').hidden);
      else if (d === 'guide-x') guide.show(false);
      else if (d === 'phone') phone.show(el('.demo-phone').hidden);
      else if (d === 'phone-x') phone.show(false);
      else if (b.dataset.step) guide.run(+b.dataset.step);
      else if (b.dataset.p) phone.press(b.dataset.p);
    });
    root.addEventListener('keydown', e => {
      if (hello.isConnected) {
        if (e.key === 'Escape') start(false);
        if (e.key === 'Tab') { const bs = [...hello.querySelectorAll('button')], i = bs.indexOf(document.activeElement); e.preventDefault(); bs[(i + (e.shiftKey ? bs.length - 1 : 1)) % bs.length].focus(); }
      } else if (e.key === 'Escape') { guide.show(false); phone.show(false); }
      e.stopPropagation();
    });
  }
  // The console's own first-visit tour would cover the welcome; "Take a tour" on the overview still starts it.
  const realGet = Storage.prototype.getItem;
  Storage.prototype.getItem = function (k) { return k === 'mdm.tourDone' ? '1' : realGet.call(this, k); };

  // The sample phones stay in touch: they report in, and their batteries drain slowly.
  setInterval(() => {
    if (!S || document.hidden) return;
    active().filter(d => d.online).forEach(d => { d.lastSeenAt = now(); if (Math.random() < .15) d.batteryLevel = Math.max(5, Math.min(100, d.batteryLevel + (d.charging ? 1 : -1))); });
    emit('device', {});
  }, 30000);

  // The login has an end time. The server decides; this only shows it, and closes the page when it is over.
  let ends;
  const session = async () => {
    let r; try { r = await realFetch('/api/demo/session', { cache: 'no-store' }); } catch { return; }
    if (r.status === 401) return location.replace('/demo?ended');
    if (r.ok) ends = (await r.json()).expiresAt;
    const left = ends ? Math.round((new Date(ends) - Date.now()) / 6e4) : null, t = root && el('.db-left');
    if (t && left !== null) t.textContent = left < 60 ? `${Math.max(1, left)} min left` : left < 2880 ? `${Math.round(left / 60)} h left` : `${Math.round(left / 1440)} days left`;
  };
  setInterval(session, 60000);
  ready.then(() => setTimeout(session, 0));

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', () => ready.then(controls)); else ready.then(controls);
})();
