// What of Potager is kept for when there's no connection (the shell's sw.js): the four tabs and the two forms always, and the page
// of whatever is growing, which /potager/offline/data lists.
'use strict';
(() => {
  const PAGES = ['garden', 'jobs', 'plants', 'harvests', 'harvests/new', 'plantings/new'].map(page => '/potager/' + page);
  self.part({
    files: ['/potager/_assets/waits.js'],
    data: '/potager/offline/data',
    // Not another season's harvests: the kept page is this one's.
    keyOf: url => (!url.searchParams.has('on') && (PAGES.includes(url.pathname) || /^\/potager\/plantings\/[0-9a-f-]{36}$/.test(url.pathname)) ? url.pathname : null),
    always: () => PAGES,
  });
})();
