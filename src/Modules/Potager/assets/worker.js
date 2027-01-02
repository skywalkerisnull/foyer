// What of Potager is kept for when there's no connection (the shell's sw.js): the garden, jobs, plants and harvests, the seeds and the three forms always, and the page
// of each bed, whatever is growing, each packet, each thing to climb, lawn, hedge and chore and each area of the garden, which /potager/offline/data lists. Not when to
// spray: "looks suitable now" from this morning is worse than no answer. That something was sprayed can wait to be sent.
'use strict';
(() => {
  const PAGES = ['garden', 'jobs', 'plants', 'seeds', 'harvests', 'harvests/new', 'plantings/new', 'spray/new', 'chores'].map(page => '/potager/' + page);
  self.part({
    files: ['/potager/_assets/waits.js', '/potager/_assets/map.js', '/potager/_assets/potager.css'],
    data: '/potager/offline/data',
    // Not another season's harvests, or another day's shade: the kept page is this one's.
    keyOf: url => (!url.searchParams.has('on') && !url.searchParams.has('shade') && (PAGES.includes(url.pathname) || /^\/potager\/(garden|plantings|seeds|beds|supports|grounds|chores)\/[0-9a-f-]{36}$/.test(url.pathname)) ? url.pathname : null),
    always: () => PAGES,
  });
  // The last move on the map, from a page being left (map.js): what such a page sends by itself is lost while a worker is in charge of it.
  self.addEventListener('message', event => {
    const { move } = event.data ?? {};
    if (move && new URL(move.url, self.location.origin).pathname === '/potager/garden/edit') event.waitUntil(self.asks(move.url, { method: 'POST', body: new URLSearchParams(move.said), redirect: 'manual' }, move.home || undefined).catch(() => { }));
  });
})();
