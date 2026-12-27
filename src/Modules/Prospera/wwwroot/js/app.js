// An htmx request that fails (an error status, or no answer) says so at the top of the page, or of the panel over it, instead of failing silently.
// Refused forms (409, 422) aren't failures: they come back as the page, with what is wrong beside each field.
(function () {
  'use strict';

  function clear() {
    var old = document.getElementById('request-failed');
    if (old) old.remove();
  }

  // A request nobody made by hand, such as for the count on the bell, neither says anything nor takes away what another said.
  function isQuiet(event) { return !!(event.detail && event.detail.elt && event.detail.elt.closest('[data-quiet]')); }

  function show(event) {
    if (isQuiet(event)) return;
    // A search changes nothing, so it can't have failed to save.
    var status = event.detail && event.detail.elt && event.detail.elt.closest('[data-changes-nothing]') && document.getElementById('search-status');
    if (status) {
      status.textContent = "Search didn't work. Check your connection, then try again.";
      return;
    }
    var template = document.getElementById('request-failed-template');
    // With a panel open over the page, only what is in that can be seen.
    var main = document.querySelector('#over[open] .over-body') || document.getElementById('main');
    if (!template || !main) return;
    clear();
    main.prepend(template.content.cloneNode(true));
    document.getElementById('request-failed').focus();
  }

  document.addEventListener('htmx:responseError', show);
  document.addEventListener('htmx:sendError', show);
  document.addEventListener('htmx:afterRequest', function (event) {
    if (event.detail && event.detail.successful && !isQuiet(event)) clear();
  });
})();

// What is left of a transaction while it is split between categories. The words are SplitForm.Left's.
(function () {
  'use strict';

  function cents(text) {
    var value = Number(text.replace(/[$,\s]/g, ''));
    return isFinite(value) ? Math.round(value * 100) : 0;
  }

  document.addEventListener('input', function (event) {
    var form = event.target.closest ? event.target.closest('form[data-split-total]') : null;
    if (!form) return;
    var left = Number(form.dataset.splitTotal);
    form.querySelectorAll('input[name$=".amount_cents"]').forEach(function (input) { left -= cents(input.value); });
    var amount = (Math.abs(left) / 100).toLocaleString('en-AU', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
    form.querySelector('[data-split-left]').textContent = left === 0 ? 'All allocated' : '$' + amount + (left > 0 ? ' left over' : ' too much');
  });
})();

// What a payment to a card was for: adds up the ticked purchases. SettlingText.Sum says the same without this.
(function () {
  'use strict';

  function money(cents) {
    return (cents < 0 ? '\u2212$' : '$') + (Math.abs(cents) / 100).toLocaleString('en-AU', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
  }

  document.addEventListener('change', function (event) {
    var form = event.target.closest ? event.target.closest('form[data-pick-total]') : null;
    if (!form) return;
    var total = Number(form.dataset.pickTotal), ticked = 0;
    form.querySelectorAll('input[data-cents]:checked').forEach(function (input) { ticked += Number(input.dataset.cents); });
    form.querySelector('[data-pick-left]').textContent = money(ticked) + ' of ' + money(total) + ', '
      + (ticked === total ? 'all of it' : ticked < total ? money(total - ticked) + ' to go' : money(ticked - total) + ' too much');
  });
})();

// Search. What is typed is kept here in memory only, never in an address or the browser's storage. It fills /search again when
// the field at the top of a page takes it there, and when back leads there from a result.
(function () {
  'use strict';

  var typed = '', fromTop = false;

  // The search page's own field, or else the one at the top where it shows.
  function field() {
    var input = document.getElementById('search-q') || document.getElementById('top-q');
    return input && input.offsetParent !== null ? input : null;
  }

  document.addEventListener('input', function (event) {
    if (event.target.id === 'search-q') typed = event.target.value;
  });

  // Before pages.js, which swaps in /search instead of sending the form.
  document.addEventListener('submit', function (event) {
    var form = event.target;
    if (form.hasAttribute && form.hasAttribute('data-finds')) {
      typed = form.elements.q.value;
      fromTop = true;
    }
  });

  // pages.js has put a page in place.
  document.addEventListener('prospera:shown', function (event) {
    var input = document.getElementById('search-q');
    var again = fromTop || event.detail.back;
    fromTop = false;
    if (!input || input.value || !typed || !again) return;
    input.value = typed;
    window.htmx.trigger(input.form, 'submit');
  });

  document.addEventListener('keydown', function (event) {
    if (event.defaultPrevented || event.ctrlKey || event.metaKey || event.altKey) return;
    var at = event.target;
    if (event.key === '/') {
      if (at.closest && at.closest('input, textarea, select, [contenteditable]')) return;
      var input = field();
      if (!input) return;
      event.preventDefault();
      input.focus();
      input.select();
      return;
    }
    // Down and up go through the results, and back to the field.
    if (event.key !== 'ArrowDown' && event.key !== 'ArrowUp') return;
    var search = document.getElementById('search-q');
    var results = document.getElementById('search-results');
    if (!search || !results || (at !== search && !results.contains(at))) return;
    var stops = [search].concat(Array.prototype.slice.call(results.querySelectorAll('a[href]')));
    var next = stops[stops.indexOf(at) + (event.key === 'ArrowDown' ? 1 : -1)];
    if (!next) return;
    event.preventDefault();
    next.focus();
  });
})();
