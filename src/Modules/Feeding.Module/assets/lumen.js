// A conversation opens at its last question. As the answer comes the page follows it, until its question is at the top: from there it
// waits to be read. Someone who has scrolled away is left where they are.
(() => {
  'use strict';
  let opened = '';
  const last = () => [...document.querySelectorAll('.talk .asked')].at(-1);
  // The shell's own scrolling part, and where it begins and ends on the screen.
  const main = () => document.getElementById('main');
  const top = () => main().getBoundingClientRect().top + 8;
  const bottom = () => main().getBoundingClientRect().bottom;
  const open = () => {
    const talk = document.querySelector('[data-talk]'), question = last();
    // Another question is another place to be.
    const now = talk ? `${talk.dataset.talk} ${question?.id}` : '';
    if (now === opened) return;
    opened = now;
    if (talk && document.querySelectorAll('.talk .asked').length > 1) main().scrollTop += question.getBoundingClientRect().top - top();
  };
  let following = false;
  document.addEventListener('htmx:beforeSwap', e => {
    if (e.detail.target?.id === 'reply') following = e.detail.target.getBoundingClientRect().bottom <= bottom();
  });
  document.addEventListener('htmx:afterSwap', () => {
    const reply = document.getElementById('reply'), question = last();
    if (!following || !reply || !question) return;
    following = false;
    const past = reply.getBoundingClientRect().bottom - bottom() + 16, room = question.getBoundingClientRect().top - top();
    if (past > 0 && room > 0) main().scrollTop += Math.min(past, room);
  });
  open();
  document.addEventListener('htmx:afterSettle', () => requestAnimationFrame(open));
})();
