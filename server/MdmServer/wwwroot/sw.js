/* Prime Shield console service worker (Feature 15: installable phone app).
 * Conservative by design: it only ever touches same-origin GET requests, never the API,
 * never anything but GET, so it cannot interfere with sign-in, uploads or live data.
 * It keeps a copy of the app shell so the console can still open, and say so, when offline.
 * Files and API calls always come from the network when it is reachable. */
const CACHE = 'prime-shield-v2';
const SHELL = [
  '/',
  '/index.html',
  '/js/app.js',
  '/js/theme-init.js',
  '/js/pwa.js',
  '/css/app.css',
  '/site.webmanifest',
  '/icons/icon.svg',
  '/icons/icon-192.png',
  '/icons/icon-512.png',
  '/icons/apple-touch-icon.png',
  '/vendor/inter/inter-latin.woff2',
  '/vendor/leaflet/leaflet.css',
  '/vendor/leaflet/leaflet.js'
];

self.addEventListener('install', (e) => {
  e.waitUntil(
    caches.open(CACHE)
      // addAll fails if any one file 404s; add them individually so a missing optional file can't block install.
      .then((c) => Promise.all(SHELL.map((u) => c.add(u).catch(() => null))))
      .then(() => self.skipWaiting())
  );
});

self.addEventListener('activate', (e) => {
  e.waitUntil(
    caches.keys()
      .then((keys) => Promise.all(keys.filter((k) => k !== CACHE).map((k) => caches.delete(k))))
      .then(() => self.clients.claim())
  );
});

self.addEventListener('fetch', (e) => {
  const req = e.request;
  if (req.method !== 'GET') return;
  const url = new URL(req.url);
  // Only the console's own shell files. Everything else (API, phone app download, staff page, logo, map) is left alone.
  if (url.origin !== self.location.origin || !SHELL.includes(url.pathname)) return;

  // Always ask the server first ('no-cache' = check for a newer copy), so an upgrade shows on the next load.
  // The saved copy is only for when the server cannot be reached.
  e.respondWith((async () => {
    const cache = await caches.open(CACHE);
    try {
      const res = await fetch(req.mode === 'navigate' ? req.url : req, { cache: 'no-cache' });
      if (res.ok) e.waitUntil(cache.put(url.pathname, res.clone()));
      return res;
    } catch (err) {
      const saved = await cache.match(url.pathname);
      if (saved) return saved;
      throw err;
    }
  })());
});
