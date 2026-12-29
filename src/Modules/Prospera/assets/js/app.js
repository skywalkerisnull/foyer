// An htmx request that fails (an error status, or no answer) says so at the top of the page, or of the panel over it, instead of failing silently.
// Refused forms (409, 422) aren't failures: they come back as the page, with what is wrong beside each field.
(function () {
  'use strict';

  // Where the panel and the charts' tooltips go: at the end of the body, so they outlast the page under them. The shell's styles stop inside a
  // main[data-own] and nowhere else, so app.css starts by taking them back here. Made with the first page of Prospera's.
  var beside = null;
  window.prosperaBeside = function () {
    if (beside) return beside;
    beside = document.createElement('div');
    beside.className = 'prospera';
    beside.setAttribute('hx-disinherit', '*'); // the shell's own htmx settings are for its pages
    document.body.append(beside);
    return beside;
  };

  function clear() {
    var old = document.getElementById('request-failed');
    if (old) old.remove();
  }

  // A request nobody made by hand, such as for the count on the bell, neither says anything nor takes away what another said.
  function isQuiet(event) { return !!(event.detail && event.detail.elt && event.detail.elt.closest('[data-quiet]')); }

  // One of Prospera's own requests, from its page or from the panel over it.
  function isOurs(event) {
    var by = event.detail && (event.detail.requestConfig && event.detail.requestConfig.elt || event.detail.elt);
    return document.querySelector('main.prospera') !== null && !!(by && by.closest && by.closest('.prospera'));
  }

  // The shell shows no answer that is an error inside a page. A refused form's is the form again, with what is wrong.
  document.addEventListener('htmx:beforeSwap', function (event) {
    var xhr = event.detail.xhr;
    if (!isOurs(event) || !xhr.getResponseHeader('X-Foyer') || (xhr.status !== 409 && xhr.status !== 422)) return;
    event.detail.shouldSwap = true;
    event.detail.isError = false;
  });

  function show(event) {
    if (!isOurs(event)) return;
    // The shell has said its own words at the bottom, which can't be reached from a panel, and are about saving even if this only asked.
    var said = document.getElementById('said');
    if (said && said.matches(':popover-open')) said.hidePopover();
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
    var notice = template.content.cloneNode(true);
    var by = event.detail.requestConfig && event.detail.requestConfig.elt || event.detail.elt, form = by && by.closest('form');
    var once = !!(form && form.querySelector('[name=sent_once]'));
    notice.querySelector(once ? '[data-unsure]' : '[data-once]').remove();
    if (once) notice.querySelector('[data-once]').hidden = false;
    main.prepend(notice);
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

// What went straight through an account: the button says what it does with what is ticked, and one press ticks all from a sender.
// TransferText.ZeroOut and ZeroOutChanges say the same without this.
(function () {
  'use strict';

  function say(form) {
    var ticked = Array.from(form.querySelectorAll('input[name="pairs"]:checked')), total = 0, first = null;
    ticked.forEach(function (input) {
      total += Number(input.dataset.cents);
      if (!first || input.dataset.from < first.dataset.from) first = input;
    });
    var amount = '$' + (total / 100).toLocaleString('en-AU', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
    form.querySelector('[data-zero-does]').textContent = first
      ? 'Zero out ' + (ticked.length === 1 ? '1 pair' : ticked.length.toLocaleString('en-AU') + ' pairs') + ', ' + amount : 'Zero out the ticked ones';
    form.querySelector('[data-zero-changes]').textContent = first ? 'Income and spending since ' + first.dataset.fromSaid + ' go down by that much.' : 'Nothing is ticked.';
    form.querySelectorAll('[data-tick-all]').forEach(function (button) {
      var all = !boxes(button).some(function (input) { return !input.checked; });
      button.name = all ? 'untick' : 'tick';
      button.querySelector('[data-tick-word]').textContent = all ? 'Untick all' : 'Tick all';
    });
  }

  function boxes(button) { return Array.from(button.closest('.tr-sender').querySelectorAll('input[name="pairs"]')); }

  document.addEventListener('change', function (event) {
    var form = event.target.closest ? event.target.closest('form[data-zero-out]') : null;
    if (form && event.target.name === 'pairs') say(form);
  });

  // Before htmx hears of it: this only ticks, and sends nothing.
  document.addEventListener('click', function (event) {
    var button = event.target.closest ? event.target.closest('[data-tick-all]') : null;
    if (!button) return;
    event.preventDefault();
    event.stopPropagation();
    var on = button.name === 'tick';
    boxes(button).forEach(function (input) { input.checked = on; });
    say(button.form);
  }, true);
})();

// Search. What is typed is kept here in memory only, never in an address or the browser's storage. It fills /prospera/search again when
// back leads there from a result.
(function () {
  'use strict';

  var typed = '';

  function field() {
    var input = document.getElementById('search-q');
    return input && input.offsetParent !== null ? input : null;
  }

  document.addEventListener('input', function (event) {
    if (event.target.id === 'search-q') typed = event.target.value;
  });

  // pages.js has put a page in place.
  document.addEventListener('prospera:shown', function (event) {
    var input = document.getElementById('search-q');
    if (!input || input.value || !typed || !event.detail.back) return;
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
