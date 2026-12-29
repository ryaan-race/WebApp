// Apply the saved theme before first paint to avoid a flash.
// Kept as its own file (not inline) so the console can enforce a strict Content-Security-Policy.
(function () {
  try {
    var t = localStorage.getItem('mdm.theme');
    if (t !== 'dark' && t !== 'light') t = window.matchMedia && window.matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light';
    if (t === 'dark') document.documentElement.dataset.theme = 'dark';
  } catch (e) { }
})();
