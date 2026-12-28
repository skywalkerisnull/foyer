// More or less than the guide, as a slider with its figure beside it. Without this it's a box for the figure: a slider alone wouldn't say what it's at.
(() => {
  'use strict';
  const say = slide => {
    const by = Number(slide.value);
    slide.nextElementSibling.textContent = `${by > 0 ? '+' : by < 0 ? '\u2212' : ''}${Math.abs(by)}%`;
    slide.setAttribute('aria-valuetext', by ? `${Math.abs(by)}% ${by > 0 ? 'more' : 'less'} than the guide` : 'As the guide');
  };
  const ready = () => {
    for (const box of document.querySelectorAll('.fd input[data-slide]:not([type=range])')) {
      const by = Number(box.value) || 0;
      Object.assign(box, { type: 'range', min: -50, max: 50, step: by % 5 ? 1 : 5, value: by });
      box.classList.remove('box');
      box.parentElement.classList.add('slides');
      say(box);
    }
  };
  document.addEventListener('input', event => { if (event.target.matches?.('.fd input[data-slide]')) say(event.target); });
  ready();
  for (const came of ['foyer:page', 'htmx:historyRestore']) document.addEventListener(came, ready);
})();
