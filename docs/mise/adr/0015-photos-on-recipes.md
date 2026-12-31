# ADR-0015 — Photos on recipes and their steps

## Status

Accepted
**Date:** 2027-01-01
**Applies:** ARCH-001 to 008 (contract), ARCH-020 to 022 (storage); ADR-0002 (static pages and htmx), ADR-0012 D4 (photos made again), ADR-0014 (the board); Foyer's ADR-0007 (permissions) ADR-0019 (settings) and ADR-0024 (files)

## Context

"Until it looks like this" is hard to write and easy to show. A recipe is also found faster by its picture than by its name.

## Decision

- **D1: a photo is of the dish or of one step.** The first of the dish is the main one, shown at the top of the recipe and small wherever recipes are listed. A step's photo is never the main one. A recipe
  without a photo looks as it did.
- **D2: made again on the server, by the same code as cook help's** (`PhotoMaker`): two JPEGs, 1600 pixels on the longest side to look at and 480 for lists, with nothing of where, when or by what it was taken.
  The original isn't kept.
- **D3: the pictures are files, where whoever hosts Foyer keeps them** (Foyer's ADR-0024), under `mise/recipe-photos/<id>/`. The database has only what's known of a photo (`recipe_photos`), which comes with its recipe: its id, sizes, words and step.
  Removed, or gone with its recipe, a photo is gone at once for everyone; its files go 30 days later, so that a backup brought back still finds them.
- **D4: not encrypted,** unlike cook help's. Those are one person's; these are part of a recipe everyone at home sees, as its words are, and those aren't encrypted either.
- **D5: a photo follows its step.** The editor names each step's photos as it saves (`RecipeStep.photo_ids`). For somebody who says nothing of them, a photo goes to the step with the same words. One whose step has gone stays with
  the recipe as a photo of the dish, after the others, and the editor says so.
- **D6: a photo is kept as soon as it's chosen in the editor,** not when the recipe is saved, so nothing is lost to a save that's refused. Leaving without saving keeps it, on the step as the recipe was. It's of the step it was pressed at, known by where that step was and what it said when the editor was opened, so steps moved since don't matter; if somebody else has changed that step meanwhile it's refused, never put on another. A step that hasn't been saved can't have one yet, and the editor says so once.
- **D7: whoever sees recipes sees them, whoever may change recipes adds, orders and removes them,** checked by the service. A photo's address never changes what it shows, so a browser keeps it for a year, for that person's browser alone.
- **D8: no model and no company is ever given one.** Cook help's question is written out by name and doesn't name them. An assistant can read a photo's words, change them, order photos and, once the person says yes, remove one; it can't see one or add one.
- **D9: settings.** The longest side and how many a recipe can have are the home's. The largest file taken in is whoever runs Foyer's, and is the one cook help has: it's about what the server can bear, which is the same for both.

## Consequences

- A recipe with 20 photos takes roughly 5 to 10 MB where files are kept. A backup needs that place as well as the database.
- With nowhere to keep them, photos aren't offered. While that place doesn't answer, a recipe is shown without its pictures and adding one says that it can't be kept just now.
- A photo goes through the API as any other request does, so one is held in memory on its way in, at most 20 MB.
- Without a connection a photo that isn't already in the browser is left out, never shown broken, and adding one says it needs a connection. Cooking offline shows no photos.
- A recipe read from a web page comes without its picture, which is somebody else's. The starter recipes have none.

## Later

- Keeping the photos of what's planned for cooking offline, and adding one offline to be sent later.
- Choosing which part of a photo a list shows.
- Cook help's own photos stay in the database for now: they're encrypted, and gone when the cook ends.

## Revisit when

- Recipes are shared between homes: then a photo needs a yes of its own.
