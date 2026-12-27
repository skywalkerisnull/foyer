// What of Feeding is kept for when there's no connection (the shell's sw.js): today, and the pages for logging something.
'use strict';
self.part({
  files: ['feeding.css', 'feeding.js', 'waits.js', 'signalr.min.js', 'live.js', 'foods.js'].map(name => '/feeding/_assets/' + name),
  keyOf: url => (/^\/feeding\/(today|log|log\/(feed|nappy|sleep|dose|measurement|event|solids|reaction))$/.test(url.pathname) ? url.pathname : null),
  always: () => ['/feeding/today', '/feeding/log', ...['feed', 'nappy', 'sleep', 'dose', 'measurement', 'event', 'solids', 'reaction'].map(kind => '/feeding/log/' + kind)],
});
