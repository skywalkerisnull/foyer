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

// The shell clears away by a page's address without the child in it, so one that's been turned off for a single child would stay, and be shown for them. It's taken away here.
self.addEventListener('message', event => {
  if (event.data !== 'save') return;
  event.waitUntil((async () => {
    const answer = await fetch('/feeding/offline/data', { credentials: 'same-origin' });
    if (!answer.ok || answer.redirected || !answer.headers.has('X-Foyer')) return;
    const there = new Set((await answer.json()).saves.map(one => one.url));
    for (const name of await caches.keys()) {
      const cache = await caches.open(name);
      for (const request of await cache.keys()) {
        const { pathname, search } = new URL(request.url);
        if (pathname.startsWith('/feeding/') && search.startsWith('?baby=') && !there.has(pathname + search)) await cache.delete(request);
      }
    }
  })().catch(() => { /* no connection: they stay */ }));
});
