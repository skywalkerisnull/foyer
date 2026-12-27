// Pages with parts marked data-fresh keep up with what anyone records, here or in today's app. The hub says only "changed"; the page
// then fetches itself again and swaps those parts. Forms are never inside one, so nothing being typed is touched.
(() => {
  'use strict';
  const root = () => document.querySelector('.fd[data-version]');
  let latest = '', busy = false, hub;

  const swap = (old, fresh) => {
    // Where each strip was scrolled to, and what had the focus.
    const strips = [...old.querySelectorAll('.over')].map(s => [s.closest('[data-day]')?.dataset.day, s.scrollLeft]);
    const at = old.contains(document.activeElement) && document.activeElement.getAttribute('href');
    const focused = document.activeElement;
    old.replaceWith(fresh);
    document.dispatchEvent(new CustomEvent('feeding:swapped', { detail: { old, fresh, focused } }));
    for (const [day, left] of strips) {
      const strip = fresh.querySelector(`[data-day="${day}"] .over`);
      if (strip) { strip.dataset.at = 'kept'; strip.scrollLeft = left; }
    }
    if (at) [...fresh.querySelectorAll('a')].find(a => a.getAttribute('href') === at)?.focus({ preventScroll: true });
    window.htmx?.process(fresh);
  };

  // Whether the day it was drawn on is over. Measured from when it came, as a phone's clock may be wrong.
  const over = page => {
    page.ends ??= Date.now() + 1000 * page.dataset.left;
    return Date.now() >= page.ends;
  };

  // A button redrawn between a finger going down and coming up never hears of the tap.
  let pressed = null, letGo = null;
  document.addEventListener('pointerdown', () => { pressed ??= new Promise(done => { letGo = done; }); }, true);
  for (const up of ['pointerup', 'pointercancel']) document.addEventListener(up, () => setTimeout(() => { letGo?.(); pressed = letGo = null; }), true);

  const refresh = async () => {
    const page = root();
    if (busy || !page) return;
    if (!over(page) && (!latest || page.dataset.version === latest) || document.hidden) return;
    busy = true;
    const asked = latest, address = location.href;
    try {
      // As a boosted link asks, so a session that has ended is a plain refusal here and not another site's page.
      const answer = await fetch(address, { headers: { 'HX-Request': 'true', 'HX-Boosted': 'true' } });
      if (!answer.ok) return;
      const next = new DOMParser().parseFromString(await answer.text(), 'text/html').querySelector('.fd[data-version]');
      if (pressed) await Promise.race([pressed, new Promise(done => setTimeout(done, 5000))]);
      // They may have gone to another page meanwhile.
      if (!next || root() !== page || location.href !== address) return;
      for (const old of page.querySelectorAll('[data-fresh]')) {
        const fresh = next.querySelector('#' + old.id);
        if (fresh) swap(old, document.importNode(fresh, true));
      }
      page.dataset.version = next.dataset.version;
      document.dispatchEvent(new CustomEvent('feeding:fresh'));
      page.ends = Date.now() + 1000 * next.dataset.left;
    } catch { /* no connection: it's looked at again when there is */ } finally {
      busy = false;
      if (latest !== asked) refresh();
    }
  };

  const listen = async () => {
    if (!root() || !window.signalR) return;
    if (!hub) {
      hub = new signalR.HubConnectionBuilder().withUrl('/feeding/hub').configureLogging(signalR.LogLevel.None)
        .withAutomaticReconnect({ nextRetryDelayInMilliseconds: c => Math.min(30000, 1000 * 2 ** c.previousRetryCount) }).build();
      hub.on('changed', version => { latest = version; refresh(); });
      hub.onreconnecting(() => { delete document.documentElement.dataset.feedingLive; });
      hub.onreconnected(() => { document.documentElement.dataset.feedingLive = 'on'; });
    }
    if (hub.state !== signalR.HubConnectionState.Disconnected) return;
    try {
      await hub.start();
      document.documentElement.dataset.feedingLive = 'on';
    } catch { setTimeout(listen, 15000); }
  };

  listen();
  refresh();
  setInterval(refresh, 30000);
  for (const came of ['htmx:afterSettle', 'htmx:historyRestore']) document.addEventListener(came, () => { listen(); refresh(); });
  document.addEventListener('visibilitychange', () => { if (!document.hidden) { listen(); refresh(); } });
})();
