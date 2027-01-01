// What can wait for a connection (js/offline.js): saying how a room was on a round, and that a job is done. The server takes the day it was pressed.
(() => {
  'use strict';
  const WAITS = 'waiting to be sent';
  const SAID = { fine: 'Fine', battery: 'Battery changed', needs: 'Needs something', '': 'Undone' };
  const result = form => form.elements.result.value;
  foyer.canWait([
    { url: /^\/tablinum\/upkeep\/[0-9a-f-]{36}\/rooms\/[0-9a-f-]{36}$/,
      label: form => `${SAID[result(form)]}: ${form.closest('[data-room]').dataset.room}`,
      same: (form, change) => result(form) === foyer.field(change, 'result'),
      // Whichever was pressed, the room is said.
      show: form => {
        const says = Object.assign(document.createElement('span'), { className: 'said', textContent: `${SAID[result(form)]}, ${WAITS}` });
        says.setAttribute('role', 'status');
        const all = form.closest('.says');
        if (all) { all.replaceWith(says); return; }
        form.closest('[data-room]').querySelector('.said')?.remove();
        form.replaceWith(says);
      } },
    { url: /^\/tablinum\/upkeep\/[0-9a-f-]{36}\/done$/,
      label: form => form.querySelector('button').getAttribute('aria-label') ?? `Done: ${document.querySelector('main h1').textContent}`,
      show: form => {
        const button = form.querySelector('button');
        button.disabled = true;
        button.textContent = `Done, ${WAITS}`;
      } },
  ]);
})();
