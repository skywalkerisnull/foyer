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
  arrived();
  document.addEventListener('htmx:afterSettle', e => {
    arrived();
    // A panel that's just opened, or come back with a mistake, is where to read on from.
    // Unless they're already in it.
    if (e.detail.target?.id === 'log' && !e.detail.target.contains(document.activeElement)) (e.detail.target.querySelector('[aria-invalid]') ?? e.detail.target.querySelector('h2'))?.focus({ preventScroll: true });
  });
  document.addEventListener('visibilitychange', tick);
  setInterval(tick, 15000);
})();
