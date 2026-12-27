// Keeps "2h 10m ago" true while a page is open, and shows the latest part of today first. Everything else works without this.
(() => {
  'use strict';
  let ahead = 0; // how far this device's clock is ahead of the server's
  const span = m => m < 60 ? `${m}m` : m % 60 ? `${Math.floor(m / 60)}h ${m % 60}m` : `${m / 60}h`;
  const tick = () => {
    for (const t of document.querySelectorAll('.fd time[data-since]')) {
      const words = span(Math.max(0, Math.floor((Date.now() - ahead - Date.parse(t.dateTime)) / 60000)));
      if (t.textContent !== words) t.textContent = words;
    }
    for (const one of document.querySelectorAll('.fd [data-of]')) {
      const hours = (Date.now() - ahead - Date.parse(one.dataset.of)) / 3600000, band = hours >= one.dataset.red ? 'red' : hours >= one.dataset.amber ? 'amber' : '';
      if ((one.dataset.band ?? '') === band) continue;
      if (band) one.dataset.band = band; else delete one.dataset.band;
      one.querySelector('span').textContent = band ? `Over ${one.dataset[band]}h` : '';
    }
  };
  let known = '';
  const arrived = () => {
    const now = document.querySelector('.fd[data-now]')?.dataset.now;
    if (now && now !== known) {
      known = now;
      // On a page kept earlier (the shell's sw.js says when), the time since then has passed as well: it isn't the clock that's wrong.
      const kept = window.foyer?.offline?.() && document.documentElement.dataset.saved;
      ahead = (kept ? Date.parse(kept) : Date.now()) - Date.parse(now);
    }
    tick();
    // Today's strip opens at now. Only once each: after that it's where it was scrolled to.
    for (const now of document.querySelectorAll('.fd .now')) {
      const strip = now.closest('.over');
      if (strip.dataset.at) continue;
      strip.dataset.at = 'now';
      strip.scrollLeft += now.getBoundingClientRect().left - strip.getBoundingClientRect().left - strip.clientWidth * 0.8;
    }
  };

  // The sheet a form opens in, over any page: from the plus, or a tile. First in the page, so its boxes are found before any of the
  // page's own with the same names, and emptied when it closes.
  let typed = false;
  const sheet = () => document.querySelector('dialog.sheet');
  // Emptied at once: htmx says afterSwap even when nothing is to be swapped, and would open it again.
  const close = () => { sheet()?.querySelector('#log').replaceChildren(); sheet()?.close(); };
  const ready = () => {
    const main = document.getElementById('main');
    if (!main || !document.querySelector('a[data-panel][href^="/feeding/log"]')) return;
    if (!sheet()) {
      const box = Object.assign(document.createElement('dialog'), { className: 'fd sheet' });
      box.setAttribute('aria-label', 'Log');
      box.innerHTML = '<button type="button" class="ib" data-close aria-label="Close"><svg class="i" viewBox="0 0 24 24" aria-hidden="true"><path d="M6 6l12 12M18 6L6 18" /></svg></button><div id="log"></div>';
      box.addEventListener('close', () => { typed = false; box.querySelector('#log').replaceChildren(); });
      box.addEventListener('input', () => { typed = true; });
      // Beside it: only when nothing would be lost.
      box.addEventListener('click', event => { if (event.target === box && !typed) close(); });
      // Nor by Escape or a phone's back. The key is stopped as well, as a browser lets only one cancel in a row be refused.
      box.addEventListener('cancel', event => { if (typed) event.preventDefault(); });
      box.addEventListener('keydown', event => { if (typed && event.key === 'Escape') event.preventDefault(); });
      main.prepend(box);
    }
    const plus = document.querySelector('nav.tabs a.plus[href="/feeding/log"]:not([hx-get])');
    if (!plus) return;
    for (const [name, value] of [['hx-get', '/feeding/log/panel'], ['hx-target', '#log'], ['hx-select', 'unset'], ['hx-swap', 'innerHTML']]) plus.setAttribute(name, value);
    window.htmx?.process(plus);
  };
  document.addEventListener('click', event => {
    if (!event.target.closest?.('dialog.sheet [data-close]') || event.ctrlKey || event.metaKey || event.shiftKey) return;
    event.preventDefault();
    event.stopPropagation();
    close();
  }, true);
  document.addEventListener('htmx:afterSwap', event => {
    if (event.detail.target?.id !== 'log' || !sheet() || !event.detail.target.firstElementChild) return;
    typed = event.detail.requestConfig?.verb === 'post';
    if (!sheet().open) sheet().showModal();
    sheet().scrollTop = 0;
  });
  document.addEventListener('feeding:logged', event => {
    close();
    // After the shell has cleared what was said before.
    setTimeout(() => window.foyer?.say(event.detail.said));
  });
  document.addEventListener('feeding:kept', close);

  const came = () => { ready(); arrived(); };
  came();
  document.addEventListener('foyer:page', came);
  // Kept with the page it was in, where it can't be open as it was.
  document.addEventListener('htmx:historyRestore', () => { sheet()?.remove(); came(); });
  document.addEventListener('htmx:afterSettle', e => {
    came();
    // What's just opened, or come back with a mistake, is where to read on from.
    // Unless they're already in it.
    if (e.detail.target?.id === 'log' && !e.detail.target.contains(document.activeElement)) {
      const wrong = e.detail.target.querySelector('[aria-invalid]');
      (wrong ?? e.detail.target.querySelector('h2'))?.focus({ preventScroll: !wrong });
    }
  });
  document.addEventListener('visibilitychange', tick);
  setInterval(tick, 15000);
})();
