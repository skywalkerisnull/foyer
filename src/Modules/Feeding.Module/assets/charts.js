// Says what's under a finger, the pointer, or the arrow keys, above a plot. Every figure is in the page's table as well.
(() => {
  'use strict';
  const marks = plot => [...plot.querySelectorAll('[data-say]')];
  const show = (plot, mark) => {
    if (!mark || mark.classList.contains('on')) return;
    plot.querySelector('.on')?.classList.remove('on');
    mark.classList.add('on');
    plot.querySelector('.readout').textContent = mark.dataset.say;
  };
  const nearest = (plot, x, y) => {
    const dots = !plot.querySelector('.slot'), even = plot.classList.contains('rows'), quiet = plot.querySelector('.quiet');
    let best, least = Infinity;
    for (const mark of marks(plot)) {
      const r = mark.getBoundingClientRect(), far = Math.hypot(x - (r.left + r.width / 2), dots && !quiet ? (y - (r.top + r.height / 2)) / (even ? 1 : 4) : 0);
      if (far < least) [best, least] = [mark, far];
    }
    return best;
  };
  const at = event => {
    const area = event.target.closest?.('.fd .plot .area');
    if (area) show(area.closest('.plot'), nearest(area, event.clientX, event.clientY));
  };
  for (const moved of ['pointerdown', 'pointermove']) document.addEventListener(moved, at, { passive: true });
  document.addEventListener('keydown', event => {
    const step = { ArrowLeft: -1, ArrowRight: 1 }[event.key], area = event.target;
    if (!step || !area.matches?.('.fd .plot .area')) return;
    const all = marks(area), now = all.findIndex(m => m.classList.contains('on'));
    show(area.closest('.plot'), all[now < 0 ? all.length - 1 : Math.min(all.length - 1, Math.max(0, now + step))]);
    event.preventDefault();
  });
  const ready = () => { for (const area of document.querySelectorAll('.fd .plot .area:not([tabindex])')) { area.tabIndex = 0; area.removeAttribute('aria-hidden'); area.setAttribute('role', 'group'); area.setAttribute('aria-label', 'Chart: the arrow keys read each mark'); } };
  // Drawn again while someone's reading it: the same mark, and the keys still in the same plot.
  document.addEventListener('feeding:swapped', ({ detail: { old, fresh, focused } }) => {
    ready();
    const now = [...fresh.querySelectorAll('.plot')];
    [...old.querySelectorAll('.plot')].forEach((plot, n) => {
      if (!now[n]) return;
      const on = marks(plot).findIndex(m => m.classList.contains('on'));
      if (on >= 0) show(now[n], marks(now[n])[on]);
      if (focused && plot.contains(focused)) now[n].querySelector('.area')?.focus({ preventScroll: true });
    });
  });
  // Turning something on or off is a new page: the place on it is kept, and the focus on what was pressed.
  let pressed = null;
  document.addEventListener('click', event => {
    const chip = event.target.closest?.('.fd .chips a');
    pressed = chip && { id: chip.id, top: document.getElementById('main').scrollTop };
  }, true);
  document.addEventListener('foyer:page', () => {
    const was = pressed;
    pressed = null;
    // After the shell has gone to the top.
    if (was) requestAnimationFrame(() => {
      document.getElementById(was.id)?.focus({ preventScroll: true });
      document.getElementById('main').scrollTop = was.top;
    });
  });
  ready();
  for (const came of ['htmx:afterSettle', 'htmx:historyRestore', 'feeding:fresh']) document.addEventListener(came, ready);
})();
