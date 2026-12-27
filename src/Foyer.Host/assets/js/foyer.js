// What the shell does once a page is up. Everything here is an improvement: without it, links load pages and menus still open.
(() => {
  'use strict';
  const app = () => document.getElementById('app');
  const say = words => { const p = document.getElementById('said'); p.textContent = words; clearTimeout(say.t); say.t = setTimeout(() => { p.textContent = ''; }, 6000); };
  const last = id => 'foyer.last.' + id;
  const within = (path, id) => path === '/' + id || path.startsWith('/' + id + '/');
  document.documentElement.classList.add('js');

  // Each area remembers its last page on this device, so switching away and back loses nothing.
  const remember = () => {
    const { area, at, failed } = app().dataset;
    try {
      if (area !== 'home') {
        if (failed !== undefined) localStorage.removeItem(last(area));
        else if (within(at.split('?')[0], area)) localStorage.setItem(last(area), at);
      }
      for (const a of document.querySelectorAll('#switcher [data-to]')) {
        const page = localStorage.getItem(last(a.dataset.to));
        if (a.dataset.to !== 'home' && page && within(page.split('?')[0], a.dataset.to)) a.setAttribute('href', page);
      }
    } catch { /* storage may be refused: the switcher goes to each area's first tab */ }
  };

  let shell = app()?.dataset.shell;
  const arrived = () => {
    if (!app()) return;
    // The parts this person can open have changed, or Foyer has been updated: this page has the wrong files for it.
    if (app().dataset.shell !== shell) { location.reload(); return; }
    remember();
  };
  arrived();
  const isPage = e => e.detail.target?.id === 'app' || e.detail.elt?.id === 'app';
  document.addEventListener('htmx:afterSwap', e => { if (isPage(e)) arrived(); });
  document.addEventListener('htmx:afterSettle', e => { if (isPage(e)) document.getElementById('main')?.focus({ preventScroll: true }); });

  // htmx took each link's address when the page arrived, before remember() changed it.
  document.addEventListener('htmx:configRequest', e => { if (e.detail.elt.matches?.('#switcher [data-to]')) e.detail.path = e.detail.elt.getAttribute('href'); });

  // An answer that isn't Foyer's own (a proxy refusing us, a Wi-Fi sign-in page) has no page to swap in: go there properly.
  document.addEventListener('htmx:beforeSwap', e => {
    const { xhr, boosted, requestConfig } = e.detail;
    if (xhr.getResponseHeader('X-Foyer')) return;
    e.detail.shouldSwap = false;
    if (boosted && requestConfig.verb === 'get') location.assign(requestConfig.path);
    else if (boosted) say("That didn't save. Check your connection, then try again.");
  });
  for (const lost of ['htmx:sendError', 'htmx:timeout']) {
    document.addEventListener(lost, e => { if (e.detail.boosted) say(e.detail.requestConfig.verb === 'get' ? "Can't reach Foyer. Check your connection, then try again." : "That didn't save. Check your connection, then try again."); });
  }

  // Menus close as menus do.
  const close = except => { for (const m of document.querySelectorAll('details.menu[open]')) if (m !== except) m.open = false; };
  document.addEventListener('click', e => close(e.target.closest?.('details.menu')));
  document.addEventListener('keydown', e => {
    const open = e.key === 'Escape' && document.querySelector('details.menu[open]');
    if (open) { open.open = false; open.querySelector('summary').focus(); }
  });

  // A part's switch in Settings saves as it's changed.
  document.addEventListener('change', e => { if (e.target.closest?.('form.part')) e.target.form.requestSubmit(); });
})();
