// Pages swapped in place: a link or a filter within #app (MainLayout) replaces #app instead of loading the whole page again, which on
// an iPhone waits 150-400 ms before it starts. Without this script they are ordinary links and forms.
// - A page is fetched from the moment a finger lands on its link. The [data-ahead] links are fetched once a page has been left alone,
//   and a tap within FRESH shows one at once. They are held in memory only, never in the browser's storage, and any change made here
//   throws them away.
// - Anything but a good page of MainLayout's from this same version of Prospera loads the ordinary way. So a session that has ended
//   signs in again, an error shows its page, and a new version brings its own styles and scripts.
// - X-Prospera-Page tells the server that the page may never be looked at (FormPage.IsFetchedPage).
(function () {
  'use strict';

  if (!window.htmx || !window.fetch) return;

  var FRESH = 30000, AHEAD_AFTER = 2000, SLOW = 150;
  var NOT_PAGES = /^\/(export\/|v1\/|signin|signout|health\/)|\.[a-z0-9]+$/i;
  var kept = {}, asked = 0, timer = null, scrolled = null, going = false;
  var shown = location.pathname + location.search;

  function isPage(url) { return url.origin === location.origin && !NOT_PAGES.test(url.pathname); }

  function linkOf(event) {
    var a = event.target instanceof Element ? event.target.closest('#app a[href]') : null;
    if (!a || a.target || a.hasAttribute('download') || a.hasAttribute('hx-get') || a.getAttribute('hx-boost') === 'false') return null;
    var url = new URL(a.href);
    // The browser moves within a page by itself.
    if (!isPage(url) || (url.hash && url.pathname + url.search === shown)) return null;
    return a;
  }
  function isPlain(event) { return !event.defaultPrevented && !(event.button > 0) && !event.ctrlKey && !event.metaKey && !event.shiftKey && !event.altKey; }

  // ---- Fetching ----
  function keyOf(href) { return href.split('#')[0]; }
  function fresh(href) {
    var page = kept[keyOf(href)];
    return page && Date.now() - page.at < FRESH ? page : null;
  }
  function ask(href) {
    var key = keyOf(href), page = { at: Date.now() };
    page.html = fetch(key, { credentials: 'same-origin', cache: 'no-store', headers: { 'X-Prospera-Page': '1' } }).then(function (r) {
      if (!r.ok || r.redirected || !/^text\/html/.test(r.headers.get('Content-Type') || '')) throw new Error('not a page');
      return r.text();
    });
    page.html.catch(function () { if (kept[key] === page) delete kept[key]; });
    kept[key] = page;
    return page;
  }
  function forget() { kept = {}; }

  // One after another, so looking ahead never crowds out what was asked for.
  function lookAhead() {
    clearTimeout(timer);
    timer = setTimeout(function () {
      var mine = asked, left = Array.prototype.filter.call(document.querySelectorAll('#app a[data-ahead]'), function (a) { return a.offsetParent !== null && keyOf(a.href) !== keyOf(location.href); });
      (function next() {
        var a = left.shift();
        if (!a || mine !== asked || document.hidden) return;
        if (fresh(a.href)) next(); else ask(a.href).html.then(next, function () { /* no session, or no connection */ });
      })();
    }, AHEAD_AFTER);
  }

  // ---- Showing ----
  function isOurs(html) {
    return html.indexOf('id="app"') > 0 && Array.prototype.every.call(document.querySelectorAll('head link[rel=stylesheet], head script[src]'), function (file) {
      return html.indexOf('"' + (file.getAttribute('href') || file.getAttribute('src')) + '"') > 0;
    });
  }
  function light(link) {
    var nav = link.closest('nav.nav');
    if (!nav) return;
    nav.querySelectorAll('[aria-current="page"]').forEach(function (old) { old.removeAttribute('aria-current'); });
    link.setAttribute('aria-current', 'page');
  }
  function busy(on) { document.documentElement.classList.toggle('is-loading', on); }

  // how: 'push' for a link or a form, 'back' for the browser's own back and forward, which keep where the page was scrolled to.
  function go(href, how, top) {
    var mine = ++asked, page = (how === 'push' && fresh(href)) || ask(href);
    var slow = setTimeout(function () { if (mine === asked) busy(true); }, SLOW);
    going = true;
    page.html.then(function (html) {
      clearTimeout(slow);
      if (mine !== asked) return; // something else was pressed meanwhile
      if (!isOurs(html)) { leave(href, how); return; }
      delete kept[keyOf(href)]; // coming back to it asks again
      if (how === 'push') {
        if (href === location.href) history.replaceState({ top: 0 }, '');
        else history.pushState({ top: 0 }, '', href);
      }
      shown = location.pathname + location.search;
      window.htmx.swap('#app', html, { swapStyle: 'outerHTML', settleDelay: 0 }, { select: '#app' });
      busy(false);
      var at = location.hash.length > 1 ? document.getElementById(decodeURIComponent(location.hash.slice(1))) : null;
      if (how === 'back') window.scrollTo({ top: top, behavior: 'instant' });
      else if (at) at.scrollIntoView({ behavior: 'instant' });
      else window.scrollTo({ top: 0, behavior: 'instant' });
      // What a new page does for a keyboard or a screen reader: start at its content.
      if (!document.querySelector('#app [autofocus]')) document.getElementById('main').focus({ preventScroll: true });
      going = false;
      lookAhead();
    }).catch(function () {
      clearTimeout(slow);
      if (mine === asked) leave(href, how);
    });
  }
  function leave(href, how) {
    if (how === 'back' || href === location.href) location.reload(); else location.assign(href);
  }

  document.addEventListener('pointerdown', function (event) {
    var link = linkOf(event);
    if (link && isPlain(event) && !fresh(link.href)) ask(link.href);
  }, { passive: true });

  document.addEventListener('click', function (event) {
    var link = linkOf(event);
    if (!link || !isPlain(event)) return;
    event.preventDefault();
    light(link);
    go(link.href, 'push');
  });

  document.addEventListener('submit', function (event) {
    var form = event.target;
    if (event.defaultPrevented || !(form instanceof HTMLFormElement)) return;
    if (form.method !== 'get') { forget(); return; }
    if (!form.closest('#app')) return;
    var url = new URL(form.getAttribute('action') || location.href, location.href);
    if (!isPage(url)) return;
    var values = new FormData(form), by = event.submitter;
    if (by && by.name) values.append(by.name, by.value);
    url.search = new URLSearchParams(values).toString();
    event.preventDefault();
    go(url.href, 'push');
  });

  // An htmx form stops its own submit event, so its request is what says that something changed; again once it has.
  function changed(event) {
    var config = event.detail.requestConfig;
    if (config && String(config.verb).toLowerCase() !== 'get') forget();
  }
  document.addEventListener('htmx:beforeRequest', changed);
  document.addEventListener('htmx:afterRequest', changed);

  // ---- Back and forward ----
  window.addEventListener('scroll', function () {
    clearTimeout(scrolled);
    scrolled = setTimeout(function () { if (!going) history.replaceState({ top: window.scrollY }, ''); }, 200);
  }, { passive: true });
  window.addEventListener('popstate', function (event) {
    clearTimeout(scrolled);
    if (location.pathname + location.search === shown && !going) return; // only moved within the page
    go(location.href, 'back', event.state && event.state.top || 0);
  });

  lookAhead();
})();
