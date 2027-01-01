// What of Tablinum is kept for when there's no connection (the shell's sw.js): what's due, which bins go out, and each job's page, which /tablinum/offline/data lists. A round is walked from
// room to room, often where there's no signal.
'use strict';
(() => {
  const PAGES = ['/tablinum/upkeep', '/tablinum/bins'];
  self.part({
    files: ['/tablinum/_assets/js/waits.js', '/tablinum/_assets/js/tablinum.js', '/tablinum/_assets/js/bins.js', '/tablinum/_assets/css/tablinum.css', '/tablinum/_assets/css/bins.css'],
    data: '/tablinum/offline/data',
    keyOf: url => (PAGES.includes(url.pathname) || /^\/tablinum\/upkeep\/[0-9a-f-]{36}$/.test(url.pathname) ? url.pathname : null),
    always: () => PAGES,
  });
})();
