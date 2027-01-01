// What of Tablinum is kept for when there's no connection (the shell's sw.js): which bins go out, which is often looked at from the driveway.
'use strict';
self.part({
  files: ['/tablinum/_assets/js/tablinum.js', '/tablinum/_assets/js/bins.js', '/tablinum/_assets/css/tablinum.css', '/tablinum/_assets/css/bins.css'],
  keyOf: url => (url.pathname === '/tablinum/bins' ? url.pathname : null),
  always: () => ['/tablinum/bins'],
});
