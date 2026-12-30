/* Prime Shield console service worker (Feature 15: installable phone app).
 * Conservative by design: it only ever touches same-origin GET requests, never the API,
 * never anything but GET, so it cannot interfere with sign-in, uploads or live data.
 * It precaches the app shell so the console opens instantly and still loads when offline;
 * API calls always go to the network. Bump CACHE when shell files change. */
const CACHE = 'prime-shield-v1';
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
  if (req.method !== 'GET') return;                       // never touch POST/PUT/etc. (sign-in, uploads, commands)
  const url = new URL(req.url);
  if (url.origin !== self.location.origin) return;        // let cross-origin (map tiles) go straight to network
  if (url.pathname.startsWith('/api/')) return;           // live data: always the network, never cached
  if (req.headers.has('range')) return;                   // range requests (media) bypass the cache

  // Navigations: network first so a signed-in user always gets the live shell; fall back to the cached
  // shell when offline so the app still opens.
  if (req.mode === 'navigate') {
    e.respondWith(
      fetch(req).catch(() => caches.match('/index.html').then((r) => r || caches.match('/')))
    );
    return;
  }

  // Static assets: serve from cache for instant loads, refresh the copy in the background.
  e.respondWith(
    caches.match(req).then((cached) => {
      const network = fetch(req).then((res) => {
        if (res && res.ok && res.type === 'basic') {
          const copy = res.clone();
          caches.open(CACHE).then((c) => c.put(req, copy));
        }
        return res;
      }).catch(() => cached);
      return cached || network;
    })
  );
});
