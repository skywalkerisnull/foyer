# ADR-0017: What a part may put round its own pages

28 December 2026.

## Context

Feeding's quick buttons and how long since the last feed have to be there on each of its pages, and on a wide screen its charts are a list at the side. The frame is the shell's, and a part had no place in it.

## Decision

- **Two places at most:** a row above the page, and the side of a wide screen. A part names a component for each (`IHasAround`), as it does its card. They're on that part's pages only, for people let in to it.
- **A tab may list its pages** (`Tab.Under`), each with the permission and feature it needs. The list is at the side while the tab is open. A phone doesn't show it, so the tab's own page still links to them.
- **Nothing moves between parts.** The side is drawn in the margin a page already has, from 1440 pixels. On a narrower screen there's no room for it, so it isn't shown.
- **They can't take the page down.** Each is drawn apart from the page, in the part's own container. One that fails, or takes over a second, is left out and logged.
  Each has a request of its own that says what the page's does, as they're drawn on other threads and a request is for one. What they put in its items or its answer goes nowhere. After a form it has the fields the page read, and none of the files.
- **Links and words only.** Drawn apart, there's no form token, and none is needed: a button there leads to a form.

## What follows

- The page waits for them, up to that second. A part keeps them to a question or two of its own API.
- A part with nothing for either sees no change at all, on any screen.
