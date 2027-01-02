// Changes to a recipe, each with a box to tick (ADR-0020): the button says how many, and can't be pressed for none. Without this it's "Change the recipe", and the server says when nothing was ticked.
(function () {
  'use strict';

  function count(form) {
    var n = form.querySelectorAll('input[name=change]:checked').length, go = form.querySelector('[data-changes-go]');
    go.textContent = n === 0 ? go.dataset.changesGo : 'Change ' + n + (n === 1 ? ' thing' : ' things');
    go.disabled = n === 0;
  }
  function all() { document.querySelectorAll('form[data-changes]').forEach(count); }

  document.addEventListener('change', function (event) {
    var form = event.target.closest && event.target.closest('form[data-changes]');
    if (form) count(form);
  });
  document.addEventListener('foyer:page', all);
  window.addEventListener('pageshow', all);
  all();
})();
