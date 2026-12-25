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
