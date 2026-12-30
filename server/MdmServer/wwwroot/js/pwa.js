/* Registers the service worker and manages the "Install app" affordance (Feature 15).
 * Kept in its own external file so no inline script is needed (Content-Security-Policy). */
(function () {
  if ('serviceWorker' in navigator) {
    window.addEventListener('load', function () {
      navigator.serviceWorker.register('/sw.js').catch(function () { /* offline-install is best-effort */ });
    });
  }

  // Chrome/Edge/Android fire this when the app is installable; stash it so a button can trigger it later.
  var deferred = null;
  window.addEventListener('beforeinstallprompt', function (e) {
    e.preventDefault();
    deferred = e;
    document.dispatchEvent(new CustomEvent('pwa-installable', { detail: true }));
  });
  window.addEventListener('appinstalled', function () {
    deferred = null;
    document.dispatchEvent(new CustomEvent('pwa-installed'));
  });

  window.PWA = {
    // True once the browser has offered installation (and it isn't already installed).
    canInstall: function () { return !!deferred; },
    // True when already running as an installed app (standalone window).
    isInstalled: function () {
      return window.matchMedia('(display-mode: standalone)').matches || window.navigator.standalone === true;
    },
    // Shows the browser's native install prompt. Resolves to true if the user accepted.
    install: function () {
      if (!deferred) return Promise.resolve(false);
      var d = deferred;
      deferred = null;
      d.prompt();
      return d.userChoice.then(function (c) { return c && c.outcome === 'accepted'; });
    }
  };
})();
