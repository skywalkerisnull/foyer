// An htmx request that fails (an error status, or no answer) says so at the top of the page instead of failing silently.
// Refused forms (409, 422) aren't failures: they come back as the page, with what is wrong beside each field.
(function () {
  'use strict';

  function clear() {
    var old = document.getElementById('request-failed');
    if (old) old.remove();
  }

  function show() {
    var template = document.getElementById('request-failed-template');
    var main = document.getElementById('main');
    if (!template || !main) return;
    clear();
    main.prepend(template.content.cloneNode(true));
    document.getElementById('request-failed').focus();
  }

  document.addEventListener('htmx:responseError', show);
  document.addEventListener('htmx:sendError', show);
  document.addEventListener('htmx:afterRequest', function (event) {
    if (event.detail && event.detail.successful) clear();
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
