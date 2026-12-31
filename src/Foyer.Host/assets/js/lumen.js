// Lumen over the page somebody is on (docs/adr/0022). What's in it is Lumen's own page, /lumen, got as any link's is and put in a dialog: there's one of everything, and without this
// script the same links go to that page. Before js/foyer.js, which would take the links.
(() => {
  'use strict';
  const foyer = window.foyer;
  const OURS = /^\/lumen(\/|$)/;
  let box = null, from = null, open = false, leaving = null, at = '';

  const usable = () => window.htmx && !foyer.offline() && typeof HTMLDialogElement === 'function' && !OURS.test(location.pathname);
  const plain = e => !(e.button > 0 || e.ctrlKey || e.metaKey || e.shiftKey || e.altKey);

  function make() {
    if (box?.isConnected) return;
    box = document.createElement('dialog');
    box.id = 'lumen-over';
    box.setAttribute('aria-label', 'Lumen');
    box.innerHTML = '<button type="button" class="ib" aria-label="Close"><svg class="i" viewBox="0 0 24 24" aria-hidden="true"><path d="M6 6l12 12M18 6L6 18"></path></svg></button>'
      + '<div id="lumen-in" hx-target="#lumen-in" hx-select=".lumen" hx-swap="innerHTML ignoreTitle:true show:none" hx-push-url="false"></div>';
    document.body.append(box);
    window.htmx.process(box);
    box.firstChild.addEventListener('click', () => close());
    // Escape, and a phone's own way of closing one.
    box.addEventListener('cancel', e => { if (e.target === box) { e.preventDefault(); close(); } });
    box.addEventListener('close', e => { if (e.target === box && open) close(); });
    // Beside it, pressed and let go there.
    let down = false;
    box.addEventListener('pointerdown', e => { down = e.target === box && e.offsetX < 0; });
    box.addEventListener('click', e => { if (down && e.target === box && e.offsetX < 0) close(); });
  }

  const inside = () => document.getElementById('lumen-in');
  // Built, never written as HTML: an address goes in it.
  function say(words, href) {
    const wait = document.createElement('div'), p = document.createElement('p');
    wait.dataset.wait = '';
    p.setAttribute('role', 'status');
    p.textContent = words;
    wait.append(p);
    if (href) {
      const a = document.createElement('a');
      a.className = 'btn';
      a.href = href;
      a.dataset.whole = '';
      a.textContent = 'Open Lumen as a page';
      wait.append(a);
    }
    inside().replaceChildren(wait);
  }

  function show(href, opener) {
    make();
    foyer.stay?.();
    for (const menu of document.querySelectorAll('details.menu[open]')) menu.open = false;
    at = href;
    say('Opening Lumen…');
    if (!open) {
      from = opener;
      open = true;
      // The page's own address, so the page under it stays as it is. Back closes it.
      history.pushState({ ...history.state, lumen: true }, '');
      box.showModal();
    }
    get(href);
  }

  const get = href => window.htmx.ajax('GET', href, { source: inside(), target: '#lumen-in', select: '.lumen', swap: 'innerHTML ignoreTitle:true show:none' }).catch(() => { /* said below */ });

  // Going back in the browser's history is what closes it, so Back never opens it again.
  function close(then) {
    if (!open) return;
    leaving = then || null;
    if (history.state?.lumen) history.back(); else hide();
  }

  function hide() {
    open = false;
    if (box.open) box.close();
    inside().replaceChildren();
    const back = from?.isConnected ? from : from?.id ? document.getElementById(from.id) : null, then = leaving;
    from = leaving = null;
    (back || document.querySelector('.tools a[data-lumen]') || document.getElementById('main'))?.focus({ preventScroll: true });
    if (then) location.assign(then);
  }

  // Ahead of htmx, and of a part's own: neither has anything to do with this one.
  window.addEventListener('popstate', e => {
    if (open) { e.stopImmediatePropagation(); hide(); return; }
    // Forward again, to a page that's there already.
    if (e.state?.lumen && document.getElementById('app')?.dataset.at === location.pathname + location.search) e.stopImmediatePropagation();
  }, true);

  document.addEventListener('click', e => {
    const a = e.target.closest?.('a[href]');
    if (!a || e.defaultPrevented || !plain(e) || a.target || a.hasAttribute('download')) return;
    const url = new URL(a.href, location.href);
    if (open && box.contains(a)) {
      if (url.origin !== location.origin) return;
      e.preventDefault();
      e.stopImmediatePropagation();
      if (OURS.test(url.pathname) && !('whole' in a.dataset)) { at = url.pathname + url.search; get(at); } else close(url.href);
      return;
    }
    if (!a.hasAttribute('data-lumen') || !usable()) return;
    e.preventDefault();
    e.stopImmediatePropagation();
    show(url.pathname + url.search, a);
  }, true);

  // The box is a line that grows. Most browsers do it by the stylesheet.
  if (!CSS.supports('field-sizing', 'content')) {
    const grow = t => { t.style.height = 'auto'; t.style.height = t.scrollHeight + t.offsetHeight - t.clientHeight + 'px'; };
    const all = () => document.querySelectorAll('.lumen .line textarea').forEach(grow);
    document.addEventListener('input', e => { if (e.target.matches?.('.lumen .line textarea')) grow(e.target); });
    document.addEventListener('htmx:afterSettle', all);
    document.addEventListener('DOMContentLoaded', all);
  }

  const its = e => open && e.detail.target?.id === 'lumen-in';
  // An answer without Lumen in it isn't put there: an error, or a sign-in page.
  document.addEventListener('htmx:beforeSwap', e => {
    if (!its(e)) return;
    if (e.detail.xhr.status < 400 && /class="[^"]*\blumen\b/.test(e.detail.serverResponse ?? '')) return;
    e.detail.shouldSwap = false;
    if (e.detail.requestConfig?.verb === 'get') say(e.detail.xhr.status === 404 ? "That isn't there any more." : "Lumen can't be opened just now.", at);
  });
  for (const lost of ['htmx:sendError', 'htmx:timeout']) document.addEventListener(lost, e => { if (its(e) && e.detail.requestConfig?.verb === 'get') say("Can't reach Foyer. Check your connection, then try again.", at); });
  document.addEventListener('htmx:afterSettle', e => {
    if (!its(e)) return;
    const to = box.querySelector('[aria-invalid=true]') || box.querySelector('[data-land]') || document.getElementById('lumen-title');
    if (!to) return;
    if (to.tabIndex < 0) to.tabIndex = -1;
    to.focus({ preventScroll: true });
    if (to.id === 'lumen-title') inside().scrollTop = 0; else to.scrollIntoView({ block: 'center' });
  });
})();
