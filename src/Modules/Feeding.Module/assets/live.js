// Pages with parts marked data-fresh keep up with what anyone records, here or in today's app. The hub says only "changed"; the page
// then fetches itself again and swaps those parts. Forms are never inside one, so nothing being typed is touched.
(() => {
  'use strict';
  const root = () => document.querySelector('.fd[data-version]');
  let latest = '', busy = false, owed = false, hub, container;
  // The child something on a page is about: its form's, or the page's. Another tab may have gone on to another child since.
  // What doesn't say is about the page's own child, not the one last looked at in another tab.
  const whose = part => part.closest('form')?.elements.baby?.value ?? part.closest('[data-baby]')?.dataset.baby ?? document.querySelector('[data-baby]')?.dataset.baby ?? '';
  const about = (address, baby) => { const url = new URL(address, location.href); if (baby) url.searchParams.set('baby', baby); return url; };

  const swap = (old, fresh) => {
    const opened = [...old.querySelectorAll('details[open][id]')].map(d => d.id);
    const shut = [...old.querySelectorAll('details:not([open])[id]')].map(d => d.id);
    const at = old.contains(document.activeElement) && (document.activeElement.getAttribute('href') ?? document.activeElement.getAttribute('formaction'));
    const focused = document.activeElement;
    // A row left with less to say stays as tall: what's below it doesn't move up under a finger, where Give would be another medicine's.
    for (const row of old.querySelectorAll('[data-tall]')) fresh.querySelector(`[data-tall="${row.dataset.tall}"]`)?.style.setProperty('min-height', `${row.getBoundingClientRect().height}px`);
    // One that now does the opposite, where the other was, isn't what the second tap of two was for.
    for (const now of fresh.querySelectorAll('button[formaction][value]')) {
      const was = old.querySelector(`button[formaction="${now.getAttribute('formaction')}"]`);
      if (!was || was.value === now.value) continue;
      now.setAttribute('aria-disabled', 'true');
      setTimeout(() => now.removeAttribute('aria-disabled'), window.feedingWait('rest'));
    }
    old.replaceWith(fresh);
    document.dispatchEvent(new CustomEvent('feeding:swapped', { detail: { old, fresh, focused } }));
    if (at) [...fresh.querySelectorAll('a, button[formaction]')].find(a => (a.getAttribute('href') ?? a.getAttribute('formaction')) === at)?.focus({ preventScroll: true });
    for (const id of shut) { const d = fresh.querySelector('#' + id); if (d) d.open = false; }
    for (const id of opened) { const d = fresh.querySelector('#' + id); if (d) d.open = true; }
    window.htmx?.process(fresh);
  };

  window.addEventListener('click', event => { if (event.target.closest?.('.fd button:is([formaction], [type=submit], :not([type]))[aria-disabled=true]')) { event.preventDefault(); event.stopImmediatePropagation(); } }, true);

  // Whether the day it was drawn on is over. Measured from when it came, as a phone's clock may be wrong.
  const over = page => {
    page.ends ??= Date.now() + 1000 * page.dataset.left;
    return Date.now() >= page.ends;
  };

  // A sleep under way is longer each minute, though nobody records anything (data-ages).
  const aged = page => {
    page.got ??= Date.now();
    return Date.now() - page.got >= 60000 && !!page.querySelector('[data-ages]');
  };

  // A button redrawn between a finger going down and coming up never hears of the tap.
  let pressed = null, letGo = null;
  document.addEventListener('pointerdown', () => { pressed ??= new Promise(done => { letGo = done; }); }, true);
  for (const up of ['pointerup', 'pointercancel']) document.addEventListener(up, () => setTimeout(() => { letGo?.(); pressed = letGo = null; }), true);

  const refresh = async () => {
    const page = root();
    if (busy || !page) return;
    if (!owed && !over(page) && !aged(page) && (!latest || page.dataset.version === latest) || document.hidden) return;
    busy = true;
    owed = false;
    const asked = latest, address = location.href;
    try {
      // As a boosted link asks, so a session that has ended is a plain refusal here and not another site's page.
      const answer = await fetch(about(address, whose(page)), { headers: { 'HX-Request': 'true', 'HX-Boosted': 'true', 'X-Foyer-Live': '1' } });
      if (!answer.ok) return;
      const whole = new DOMParser().parseFromString(await answer.text(), 'text/html'), next = whole.querySelector('.fd[data-version]');
      if (pressed) await Promise.race([pressed, new Promise(done => setTimeout(done, 5000))]);
      // They may have gone to another page meanwhile.
      if (!next || root() !== page || location.href !== address) return;
      for (const old of page.querySelectorAll('[data-fresh]')) {
        const fresh = whole.querySelector('#' + old.id);
        if (fresh) swap(old, document.importNode(fresh, true));
      }
      page.dataset.version = next.dataset.version;
      document.dispatchEvent(new CustomEvent('feeding:fresh'));
      page.ends = Date.now() + 1000 * next.dataset.left;
      page.got = Date.now();
    } catch { /* no connection: it's looked at again when there is */ } finally {
      busy = false;
      if (latest !== asked || owed) refresh();
    }
  };

  // The last feed, over every page (LastFeed). Where there's no room for it, it isn't asked for.
  let looking = false, fed = false;
  const row = () => { const last = document.getElementById('live-round'); return last?.offsetParent ? last : null; };
  const lastFeed = async () => {
    const old = row();
    if (looking || !old || document.hidden || !fed && (!latest || old.dataset.at === latest)) return;
    looking = true;
    fed = false;
    const asked = latest;
    let came = false;
    try {
      const answer = await fetch(about('/feeding/last-feed', whose(old)), { cache: 'no-store', signal: AbortSignal.timeout(8000), headers: { 'HX-Request': 'true', 'X-Foyer-Live': '1' } });
      if (!answer.ok || answer.redirected) return;
      const fresh = new DOMParser().parseFromString(await answer.text(), 'text/html').getElementById('live-round');
      if (!fresh) return;
      if (old.isConnected) swap(old, document.importNode(fresh, true));
      came = true;
    } catch { /* no connection: it's looked at again when there is */ } finally {
      looking = false;
      if (came && (latest !== asked || fed)) lastFeed();
    }
  };

  // "May be given now" is acted on, so it's asked again wherever it's shown, also in a form: nothing else in one is changed. When
  // that can't be asked, waits.js says when it was true.
  let asking = false;
  const states = async () => {
    if (asking || document.hidden || !document.querySelector('[data-medicine]')) return;
    asking = true;
    try {
      for (const baby of new Set([...document.querySelectorAll('[data-medicine]')].map(whose))) {
        const answer = await fetch(about('/feeding/medicines/states', baby), { cache: 'no-store', signal: AbortSignal.timeout(8000), headers: { 'HX-Request': 'true', 'X-Foyer-Live': '1' } });
        if (!answer.ok || answer.redirected || !answer.headers.has('X-Foyer')) throw new Error(String(answer.status));
        const next = new DOMParser().parseFromString(await answer.text(), 'text/html');
        for (const old of [...document.querySelectorAll('[data-medicine]')].filter(one => whose(one) === baby)) {
          const fresh = next.querySelector(`[data-medicine="${old.dataset.medicine}"]`);
          if (fresh) old.replaceWith(document.importNode(fresh, true));
          else {
            const row = old.closest('[data-tall]');
            if (row) row.style.minHeight = `${row.getBoundingClientRect().height}px`; // As in swap.
            old.textContent = 'No longer given';
          }
        }
      }
      document.dispatchEvent(new CustomEvent('feeding:states', { detail: { asked: true } }));
    } catch { document.dispatchEvent(new CustomEvent('feeding:states', { detail: { asked: false } })); } finally { asking = false; }
  };

  const listen = async () => {
    if (!root() && !row() || !window.signalR) return;
    if (!hub) {
      hub = new signalR.HubConnectionBuilder().withUrl('/feeding/hubs/live').configureLogging(signalR.LogLevel.None)
        .withAutomaticReconnect({ nextRetryDelayInMilliseconds: c => Math.min(30000, 1000 * 2 ** c.previousRetryCount) }).build();
      // What was saved as the one before went may never have been told of: looked at once more, as the version comes.
      hub.on('container', which => { if (container && container !== which) owed = fed = true; container = which; });
      hub.on('changed', version => { latest = version; refresh(); lastFeed(); states(); document.dispatchEvent(new CustomEvent('feeding:heard')); });
      hub.onreconnecting(() => { delete document.documentElement.dataset.feedingLive; });
      hub.onreconnected(() => { document.documentElement.dataset.feedingLive = 'on'; });
    }
    if (hub.state !== signalR.HubConnectionState.Disconnected) return;
    try {
      await hub.start();
      document.documentElement.dataset.feedingLive = 'on';
    } catch { setTimeout(listen, 15000); }
  };

  // Something was saved from the sheet over this page: shown without waiting to be told.
  for (const saved of ['feeding:logged', 'feeding:changed']) document.addEventListener(saved, () => { owed = fed = true; refresh(); lastFeed(); });
  // Its address was changed where it is, and it's to show that (foods.js).
  document.addEventListener('feeding:look', () => { owed = true; refresh(); });

  listen();
  refresh();
  const again = () => setTimeout(() => { again(); refresh(); lastFeed(); states(); }, window.feedingWait('refresh'));
  again();
  // There's room for the row now, as when a phone is turned.
  window.addEventListener('resize', () => { listen(); lastFeed(); });
  document.addEventListener('foyer:back', states);
  window.addEventListener('offline', states);
  window.addEventListener('pageshow', event => { if (event.persisted) states(); });
  for (const came of ['htmx:afterSettle', 'htmx:historyRestore']) document.addEventListener(came, () => { listen(); refresh(); lastFeed(); });
  document.addEventListener('visibilitychange', () => { if (!document.hidden) { listen(); refresh(); lastFeed(); states(); } });
})();
