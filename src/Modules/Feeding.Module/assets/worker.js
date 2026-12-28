// What of Feeding is kept for when there's no connection (the shell's sw.js): today, and the pages for logging something.
'use strict';
self.part({
  files: ['feeding.css', 'foods.css', 'children.js', 'feeding.js', 'waits.js', 'signalr.min.js', 'live.js', 'foods.js'].map(name => '/feeding/_assets/' + name),
  // Nor one that says what was just done.
  // One asked for a child is kept apart, so it's never another's form. Not one asked for with a day: the kept page would say today, and it would be written down on the wrong one.
  keyOf: url => (!url.searchParams.has('date') && !url.searchParams.has('done') && /^\/feeding\/(today|log|log\/(feed|nappy|sleep|dose|measurement|event|solids|reaction))$/.test(url.pathname) ? url.pathname + (url.searchParams.has('baby') ? '?baby=' + url.searchParams.get('baby') : '') : null),
  // Each child's, when there are several.
  data: '/feeding/offline/data',
  always: () => ['/feeding/today', '/feeding/log', ...['feed', 'nappy', 'sleep', 'dose', 'measurement', 'event', 'solids', 'reaction'].map(kind => '/feeding/log/' + kind)],
});
