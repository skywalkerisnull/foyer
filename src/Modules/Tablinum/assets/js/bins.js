// Bins: saying they're out or in can wait for a connection (js/offline.js), and a colour can be picked as well as typed.
(() => {
  'use strict';
  foyer.canWait([
    { url: /^\/tablinum\/bins\/(out|in)$/,
      label: form => form.querySelector('button').textContent.trim(),
      same: (form, change) => form.elements.day.value === foyer.field(change, 'day'),
      show: form => {
        const button = form.querySelector('button');
        button.disabled = true;
        button.textContent += ', waiting to be sent';
      } },
  ]);

  // A lid chosen takes the place of one typed, and one picked is typed.
  document.addEventListener('input', event => {
    const input = event.target;
    if (!(input instanceof HTMLInputElement)) return;
    const all = input.closest('[data-colours]'), typed = all?.querySelector('input[type=text]');
    if (!typed) return;
    if (input.type === 'radio') typed.value = '';
    if (input.type === 'color') typed.value = input.value;
  });
})();
