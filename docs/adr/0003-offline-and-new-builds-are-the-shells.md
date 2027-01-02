# ADR-0003: Working offline, new builds and saved pages are the shell's

**Status:** Accepted, 27 December 2026
**Follows:** the pattern `blazor-static-ssr-htmx-pwa`; replaces `docs/mise/adr/0006` where they differ

## Context

Mise worked without a connection and installed like an app. Foyer is one installed app, and a browser gives an address one service worker, so the parts can't each bring their own.

## Decision

- **One worker**, `/sw.js`, written by the front with this build's id. It is network first, always: a saved copy is shown only when Foyer doesn't answer. Files with their content's hash in the address are kept for good.
- **A part says what's its own** in one small script, `ModuleInfo.Worker`: which files to keep, where its data list is, which pages have a saved copy and what stands in for one that can't. The worker's comments say how. A part with nothing to say has no script, and its pages show "You're offline". Money figures are never kept on a phone: a part with `ModuleInfo.KeepsNothing` is left out of the Home that's saved, which the worker asks for with `X-Foyer-Kept`.
- **Changes made offline wait in the shell** (`js/offline.js`). A part names the forms that can wait and how each looks meanwhile (`foyer.canWait`), or deals with one itself (`foyer.takes`, `foyer.sends`). They're sent in order when Foyer answers, each with an `X-Foyer-Change` id that the server does once for whoever sent it (`home.sent_changes`). A page that's left while one is being sent sends it again from the next, so the same one can come twice at once: the second waits a little to hear how the first went, and is otherwise told "not yet" (503), which keeps it on the phone. **It's never told that something is done before it is**, as the phone forgets it then, and what's refused after that would be lost. While one is being done `under_way_at` says so every few seconds; a container that stops half way says nothing more, and after 30 seconds the next to come does it. It may have been recorded just before that, so a form whose record would do harm twice has an id of its own, as every baby record has, or writes the phone's down in the same transaction, as Mise does (`DoneOnce`). A form that can wait has its id from the tap on (`X-Foyer-Tap`): when its answer doesn't come it's kept with the same one, as it may have been done.
- **Not to records that were replaced since.** A change says when it was made. When a part's records are replaced whole (Mise's, `deploy/mise/bring-to-foyer.sh`), its schema notes when, and older changes are refused with why (`BeforeReplaced.cs`).
- **Only for the person who made them.** Pages carry a hash of who's signed in. Saved pages and waiting changes belong to that sign-in, and signing out removes both.
- **`X-Foyer` is on every answer**, with the build's id. An answer without it (the proxy's 403 away from home, a Wi-Fi sign-in page) isn't Foyer and counts as offline.
- **A new build is taken at once.** An open page reloads itself, except over something half typed, an open sheet or a page marked `data-live`; a bar then offers it. The front's id is the one that counts, so a part's container replaced by itself reloads nobody.
- **A link on a computer goes to the window that's open** (`launch_handler` in the manifest: `focus-existing`, else the browser's `auto`), and the page goes there itself (`foyer.open`). Over something that would hold a new build it asks, and never goes by itself. `navigate-existing` was the other way: the browser then takes the page away with no chance to ask. Foyer's own icon brings back what was open. **It isn't a setting**: the browser asks for the manifest without saying who for, and keeps one for the whole app, so it can't be one person's or one device's. Browsers have their own choice of whether links open in the app. Chrome and Edge on a computer do this; an iPhone ignores it.

## What would make us revisit it

Changes that have to be merged rather than replayed, or a part whose pages must be kept from other people using the same phone.
