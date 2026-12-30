// Takes the place of the service worker Mise left on phones and computers, and removes it with everything it saved. The changes still
// waiting aren't here but in the page's own storage: js/moved.js shows those.
'use strict';
self.addEventListener('install', () => self.skipWaiting());
self.addEventListener('activate', event => event.waitUntil((async () => {
  for (const name of await caches.keys()) await caches.delete(name);
  const pages = await self.clients.matchAll({ type: 'window', includeUncontrolled: true });
  await self.registration.unregister();
  // A page of Mise's still open hears there's a new build and loads itself again, once nobody is typing on it.
  for (const page of pages) page.postMessage({ version: 'moved' });
})()));
