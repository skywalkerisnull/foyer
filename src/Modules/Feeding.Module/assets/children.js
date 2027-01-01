// Going from one child's page to another's. The switcher at the top of the page does it without this; here, on a phone, the page is also
// in a strip that scrolls sideways, with a narrow panel each side naming the next child, and coming to rest on one goes there. It's the
// browser's own scrolling and snapping: nothing here follows a finger. First of Feeding's scripts, as the page is moved into the strip.
(() => {
  'use strict';
  const main = () => document.getElementById('main');
  const names = () => document.querySelector('#main nav.kids');
  const strip = () => document.querySelector('#main > .fd-strip');
  // On a wide screen it's as if it weren't there (feeding.css).
  const swipes = box => !!box && getComputedStyle(box).display !== 'contents';
  const page = box => box.querySelector('.fd-pane');
  // What scrolls up and down: the shell's part of the screen, or the page in the strip.
  window.feedingScrolls = () => { const box = strip(); return swipes(box) ? page(box) : main(); };

  // How long Feeding's scripts wait, in thousandths of a second. The page says only what isn't as usual (Ways.Waits), so it's asked for at each use.
  const USUAL = { refresh: 30000, ages: 15000, stuck: 6000, rest: 800 };
  window.feedingWait = name => { try { return JSON.parse(document.querySelector('.fd[data-waits]')?.dataset.waits ?? '{}')[name] ?? USUAL[name]; } catch { return USUAL[name]; } };

  // Forms with something entered and not saved. One that came back with a mistake has it as its own values.
  const begun = new Set();
  for (const kind of ['input', 'change']) document.addEventListener(kind, event => {
    const form = event.target.form;
    if (form?.method === 'post' && form.closest('#main') && !form.closest('dialog')) begun.add(form);
  }, true);
  const unsaved = () => [...begun].some(form => form.isConnected) || [...document.querySelectorAll('#main form[data-begun], #main form[method=post] [aria-invalid=true]')].some(one => !one.closest('dialog'));

  // At rest on the page itself.
  const rest = smoothly => {
    const box = strip();
    if (swipes(box)) box.scrollTo({ left: page(box).offsetLeft, behavior: smoothly && !matchMedia('(prefers-reduced-motion: reduce)').matches ? 'smooth' : 'instant' });
  };

  // Before the shell hears of it (js/foyer.js), which then goes there as by any link.
  window.addEventListener('click', event => {
    const link = event.target.closest?.('#main nav.kids a, #main .fd-side, header .kid-go a');
    if (!link || event.button > 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
    const here = link.hasAttribute('aria-current');
    if (here || unsaved() && !confirm(`Go to ${(link.querySelector('strong, b') ?? link).textContent.trim()} without saving what you've entered? It won't come along.`)) {
      event.preventDefault();
      event.stopImmediatePropagation();
      if (!here) rest(true);
      return;
    }
    begun.clear();
    if (!link.matches('.fd-side')) return;
    // Most of what's on the screen is still the child they've left: nothing on it can be pressed.
    strip().classList.add('going');
    page(strip()).inert = true;
  }, true);

  // The width has changed, which moves the strip as well, and nobody asked to go anywhere.
  let turned = -Infinity;
  // A swipe is seen on its way. What's there at one jump is the browser bringing something into view, as a field that's gone to.
  let moved = 0;
  document.addEventListener('scroll', event => { if (event.target === strip()) moved++; }, { capture: true, passive: true });
  const settled = () => {
    const box = strip();
    if (!swipes(box) || box.classList.contains('going')) return;
    const jumped = moved < 3;
    moved = 0;
    const end = box.scrollWidth - box.clientWidth, side = [...box.querySelectorAll('.fd-side')].find(one => one.matches('.before') ? box.scrollLeft < 2 : end - box.scrollLeft < 2);
    if (!side) return;
    if (jumped || performance.now() - turned < 500) { rest(false); return; }
    // As the switcher has it now: the timeline's filter changes it where it is.
    side.href = names()?.querySelector(`[data-child="${side.dataset.child}"]`)?.href ?? side.href;
    side.click();
  };
  if ('onscrollend' in window) document.addEventListener('scrollend', event => { if (event.target === strip()) settled(); }, true);
  else {
    let quiet;
    document.addEventListener('scroll', event => { if (event.target === strip()) { clearTimeout(quiet); quiet = setTimeout(settled, 200); } }, { capture: true, passive: true });
  }
  window.addEventListener('resize', () => { turned = performance.now(); requestAnimationFrame(() => rest(false)); });

  const side = (link, where) => {
    const to = Object.assign(document.createElement('a'), { className: `fd-side ${where}`, href: link.href, tabIndex: -1 });
    // The switcher says the same to someone who can't see it.
    to.setAttribute('aria-hidden', 'true');
    to.dataset.child = link.dataset.child;
    to.innerHTML = '<svg class="i" viewBox="0 0 24 24"><path d="M9 5l7 7-7 7" /></svg><span></span>';
    to.querySelector('span').textContent = link.textContent.trim();
    return to;
  };
  const build = () => {
    const was = strip(), its = document.querySelector('#main > .wrap.fd'), links = [...names()?.querySelectorAll('a') ?? []], at = links.findIndex(link => link.hasAttribute('aria-current'));
    if (was) {
      // Come back to, as it was left.
      was.classList.remove('going');
      page(was).inert = false;
    } else if (its && at >= 0) {
      const focused = its.contains(document.activeElement) && document.activeElement, box = document.createElement('div'), pane = document.createElement('div');
      box.className = 'fd-strip';
      pane.className = 'fd-pane';
      its.replaceWith(box);
      pane.append(its);
      box.append(...[links[at - 1] && side(links[at - 1], 'before'), pane, links[at + 1] && side(links[at + 1], 'after')].filter(Boolean));
      if (focused) focused.focus({ preventScroll: true });
    }
    rest(false);
  };

  // The shell's tabs have no child in their address, and go by the one last looked at. The server hears that only of a page that's loaded:
  // one that's swapped in may have been fetched ahead, and is looked at once it's here. The tabs fetched ahead are of the one before.
  const looked = () => {
    const now = names()?.querySelector('[aria-current]:not([data-away])')?.dataset.child;
    if (!now || `; ${document.cookie};`.includes(`; feeding_baby=${now};`)) return;
    document.cookie = `feeding_baby=${now}; path=/; max-age=34560000; samesite=lax${location.protocol === 'https:' ? '; secure' : ''}`;
    window.foyer?.forgetAhead?.();
  };

  // With no connection the page kept for a tab is of whoever was looked at when it was kept, which is nobody choosing: on to the same one of the child last
  // looked at. If that isn't kept either, the worker says there's no connection, rather than show another's.
  const anothers = () => {
    const at = new URL(location.href), last = document.cookie.match(/(?:^|; )feeding_baby=(\d+)/)?.[1], now = names()?.querySelector('[aria-current]')?.dataset.child;
    if (document.documentElement.dataset.saved === undefined || !at.pathname.startsWith('/feeding/') || at.searchParams.has('baby') || !last || !now || last === now) return false;
    document.documentElement.style.visibility = 'hidden';
    at.searchParams.set('baby', last);
    location.replace(at);
    return true;
  };

  const came = () => { build(); looked(); };
  if (!anothers()) came();
  document.addEventListener('foyer:page', came);
  document.addEventListener('htmx:historyRestore', came);
  window.addEventListener('pageshow', event => { if (event.persisted) came(); });
  // Another tab, or a window beside this one, may be on another child: the one in front is the one that's looked at.
  document.addEventListener('visibilitychange', () => { if (!document.hidden) looked(); });
  window.addEventListener('focus', looked);
})();
