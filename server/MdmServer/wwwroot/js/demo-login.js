/* Sign-in for the client demo. The demo itself is only sent after this succeeds: see Api/DemoApi.cs. */
'use strict';
(function () {
  const form = document.getElementById('dl'), error = document.getElementById('dl-error'), button = form.querySelector('.primary'), eye = document.getElementById('dl-eye');
  eye.addEventListener('click', () => {
    const show = form.password.type === 'password';
    form.password.type = show ? 'text' : 'password'; eye.setAttribute('aria-pressed', String(show)); eye.setAttribute('aria-label', show ? 'Hide password' : 'Show password');
  });
  if (location.search === '?ended') { error.textContent = 'Your demo has ended. Sign in again, or ask your contact for more time.'; history.replaceState(null, '', '/demo'); }
  form.addEventListener('submit', async e => {
    e.preventDefault(); button.disabled = true; error.textContent = '';
    try {
      const r = await fetch('/api/demo/login', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(Object.fromEntries(new FormData(form))) });
      if (r.ok) { location.replace('/demo'); return; }
      error.textContent = r.status === 429 ? 'Too many tries. Please wait 5 minutes.' : ((await r.json().catch(() => ({}))).error || 'Could not sign in. Please try again.');
    } catch { error.textContent = 'Could not reach the server. Check your connection.'; }
    button.disabled = false;
  });
  form.username.focus();
})();
