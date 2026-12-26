// Pages swapped in place: a link or a filter within #app (MainLayout) replaces #app instead of loading the whole page again, which on
// an iPhone waits 150-400 ms before it starts. Without this script they are ordinary links and forms.
// - A page is fetched from the moment a finger lands on its link. The [data-ahead] links are fetched once a page has been left alone,
//   and a tap within FRESH shows one at once. They are held in memory only, never in the browser's storage, and any change made here
//   throws them away.
// - Anything but a good page of MainLayout's from this same version of Prospera loads the ordinary way. So a session that has ended
//   signs in again, an error shows its page, and a new version brings its own styles and scripts.
// - A form with data-changes-nothing posts without any of that: it only asks.
// - X-Prospera-Page tells the server that the page may never be looked at (FormPage.IsFetchedPage).
(function () {
  'use strict';

  if (!window.htmx || !window.fetch) return;

  var FRESH = 30000, AHEAD_AFTER = 2000, SLOW = 500, STUCK = 3000;
  var NOT_PAGES = /^\/(export\/|v1\/|signin|signout|health\/)|\.[a-z0-9]+$/i;
  var kept = {}, asked = 0, timer = null, scrolled = null, going = '', leaving = false;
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
    }).then(function (html) { page.done = true; return html; });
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
  // The pressed tab or choice is the current one straight away, and the old one again if the page stays after all.
  var lit = null;
  function light(link) {
    var group = link.closest('nav.nav, .segmented');
    if (!group) return;
    unlight();
    var old = group.querySelector('a[aria-current]'), says = group.matches('.nav') ? 'page' : 'true';
    lit = { link: link, old: old, says: says };
    if (old) old.removeAttribute('aria-current');
    link.setAttribute('aria-current', says);
  }
  function unlight() {
    if (!lit) return;
    lit.link.removeAttribute('aria-current');
    if (lit.old) lit.old.setAttribute('aria-current', lit.says);
    lit = null;
  }
  function busy(on) { document.documentElement.classList.toggle('is-loading', on); }
  function focusOn(el) {
    if (el.tabIndex < 0 && !el.hasAttribute('tabindex')) el.setAttribute('tabindex', '-1');
    el.focus({ preventScroll: true });
  }

  // how: 'push' for a link or a form, 'back' for the browser's own back and forward, which keep where the page was scrolled to.
  function go(href, how, top) {
    var mine = ++asked, keepsPlace = how === 'push' && going !== 'back', lost = false;
    var slow = setTimeout(function () { if (mine === asked) busy(true); }, SLOW);
    going = how;
    written().then(function (saved) {
      if (mine !== asked) return null;
      if (saved === 'refused' && how === 'push') { stay(); return null; } // what is wrong shows on this page
      if (saved === 'redirected') throw new Error('the answer opens another page');
      lost = saved === 'refused';
      var page = how === 'push' && fresh(href);
      return (page && (page.done || Date.now() - page.at < STUCK) ? page : ask(href)).html;
    }).then(function (html) {
      clearTimeout(slow);
      if (html === null || mine !== asked) return; // something else was pressed meanwhile
      if (!isOurs(html)) throw new Error('not a page to swap in');
      delete kept[keyOf(href)]; // coming back to it asks again
      if (keepsPlace) history.replaceState({ top: window.scrollY }, '');
      if (how === 'push') {
        if (href === location.href) history.replaceState({ top: 0 }, '');
        else history.pushState({ top: 0 }, '', href);
      }
      shown = location.pathname + location.search;
      lit = null;
      window.htmx.swap('#app', html, { swapStyle: 'outerHTML', settleDelay: 0 }, { select: '#app' });
      busy(false);
      var at = location.hash.length > 1 ? document.getElementById(decodeURIComponent(location.hash.slice(1))) : null;
      if (how === 'back') window.scrollTo({ top: top, behavior: 'instant' });
      else if (at) at.scrollIntoView({ behavior: 'instant' });
      else window.scrollTo({ top: 0, behavior: 'instant' });
      // What a new page does for a keyboard or a screen reader: start at its content, or at the part that was asked for.
      if (!document.querySelector('#app [autofocus]')) focusOn(at || document.getElementById('main'));
      going = '';
      if (lost) document.dispatchEvent(new CustomEvent('htmx:sendError')); // app.js says so
      document.dispatchEvent(new CustomEvent('prospera:shown', { detail: { back: how === 'back' } }));
      lookAhead();
    }).catch(function () {
      clearTimeout(slow);
      if (mine === asked) leave(href, how);
    });
  }
  function stay() {
    asked++;
    going = '';
    busy(false);
    unlight();
  }
  function leave(href, how) {
    // Never reload(): a page that a form's answer showed would send the form again. Without its #, so that it is a page load.
    if (how === 'back' || keyOf(href) === keyOf(location.href)) location.replace(location.pathname + location.search);
    else location.assign(href);
  }

  document.addEventListener('pointerdown', function (event) {
    var link = linkOf(event);
    if (link && isPlain(event) && !fresh(link.href)) ask(link.href);
  }, { passive: true });

  document.addEventListener('click', function (event) {
    var link = linkOf(event);
    if (!link || !isPlain(event) || leaving) return;
    event.preventDefault();
    light(link);
    go(link.href, 'push');
  });

  document.addEventListener('submit', function (event) {
    var form = event.target;
    if (event.defaultPrevented || !(form instanceof HTMLFormElement)) return;
    // The search field at the top of a page: /search is swapped in, and js/app.js fills it there, so the text is in no address.
    if (form.hasAttribute('data-finds') && form.closest('#app') && !leaving) {
      event.preventDefault();
      go(new URL('/search', location.href).href, 'push');
      return;
    }
    if (form.method !== 'get') {
      // The browser opens the answer. Whatever is pressed before then has to take its place, as only an ordinary load does.
      forget();
      stay();
      leaving = true;
      return;
    }
    if (!form.closest('#app') || leaving) return;
    var url = new URL(form.getAttribute('action') || location.href, location.href);
    if (!isPage(url)) return;
    var values = new FormData(form), by = event.submitter;
    if (by && by.name) values.append(by.name, by.value);
    url.search = new URLSearchParams(values).toString();
    event.preventDefault();
    go(url.href, 'push');
  });

  // ---- Changes on their way ----
  // An htmx form stops its own submit event, so its request is what says that something changes. A page asked for meanwhile waits for
  // the answer: it may have figures from before the change, and the answer may be that nothing was saved. The request itself is
  // watched, because htmx tells nobody about one whose form has gone.
  var writes = [];
  function written() { return Promise.all(writes).then(function (all) { return all.find(function (one) { return one !== 'saved'; }) || 'saved'; }); }
  document.addEventListener('htmx:beforeRequest', function (event) {
    var config = event.detail.requestConfig, xhr = event.detail.xhr;
    // Some posts only ask, such as a search as it is typed: they change nothing, so nothing is thrown away and nothing waits.
    var by = event.detail.elt;
    if (!config || String(config.verb).toLowerCase() === 'get' || (by && by.closest('[data-changes-nothing]'))) return;
    forget();
    var write = new Promise(function (done) {
      xhr.addEventListener('loadend', function () {
        forget();
        writes.splice(writes.indexOf(write), 1);
        done(xhr.getResponseHeader('HX-Redirect') ? 'redirected' : xhr.status >= 200 && xhr.status < 400 ? 'saved' : 'refused');
      });
    });
    writes.push(write);
  });

  // ---- Back and forward ----
  window.addEventListener('scroll', function () {
    clearTimeout(scrolled);
    scrolled = setTimeout(function () { if (!going) history.replaceState({ top: window.scrollY }, ''); }, 200);
  }, { passive: true });
  window.addEventListener('popstate', function (event) {
    clearTimeout(scrolled);
    if (location.pathname + location.search === shown && !going) return; // only moved within the page
    if (leaving) { leave(location.href, 'back'); return; }
    go(location.href, 'back', event.state && event.state.top || 0);
  });

  window.addEventListener('pageshow', function () { leaving = false; });

  lookAhead();
})();
