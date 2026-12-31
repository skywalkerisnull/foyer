# ADR-0013 — Cook once for two nights

## Status

Accepted
**Date:** 2026-12-31
**Applies:** ARCH-001 to 008 (contract), ARCH-020 to 022 (storage); Foyer's ADR-0019 (settings) and ADR-0021 (no raw SQL)

## Context

The same recipe is often on the plan twice within a few days, and is then bought for and cooked twice. The plan can already say "leftovers of", but only
when somebody plans it that way from the start. And cooking didn't know: the list bought for the leftovers, while the start sheet cooked for one night.

## Decision

- **D1: Mise offers, by fixed rules, and never changes a plan by itself.** `CookOnce` is pure: two planned meals from one recipe, the later on a later day and
  no further than leftovers may come after their meal (`mise.leftovers_latest`). Dishes of a pick-and-mix meal count as well as mains. Each meal is in
  one offer at most as the later one, and cooks for as many later ones as are in reach.
- **D2: one cook must serve both.** Nothing is offered when what's picked differs, when either has a meat weight, when the recipe is made only in whole
  batches, when the later has extra to freeze or leftovers of its own, when both together are over 100 servings, or when either is cooked, being cooked, begun early,
  in the past, or only for the freezer. Who's eating may differ: each night is cooked for its own number. Nor is anything offered between two shopping weeks once either is shopped.
- **D3: accepting makes the later meal leftovers of the first,** in the model there already is. So the list buys for both once, and the marks, moving and
  skipping are the ones leftovers have. A dish can be leftovers of a dish or of a main, which the model allowed already.
- **D4: past the fridge, it's the same meal, frozen at plating up.** Leftovers later than `mise.fridge_days` *are* a meal waiting for a batch that isn't there yet, so nothing
  new says so. Marking the first cooked freezes them: one batch, dated that day, and each of those meals becomes a freezer meal holding its portions. From then
  on it's thawed and reminded of like any other. There's no reminder to freeze: the last step and the finish page say it, while the food is on the bench.
- **D5: a cook cooks for every night it's for.** A session stores the later servings it started with (`later_servings`) beside its own and the extra to freeze. The plan, the
  start sheet, reminders and the offline cook count them too.
- **D6: the offer says what it saw.** Accepting gives back the offer's `etag`; if either meal has changed since, it's refused. It's one transaction with both meals locked.
- **D7: only what a person said is stored** (`cook_once`): declined, or accepted with what the later meal had picked, so undoing puts it back. An offer is worked out on each read.
  Undoing is for as long as neither is cooked or being cooked. A declined pair isn't offered again; the same recipe on another night is.
- **D8: `mise.offer_cook_once`** (the home's, on) turns the offers off. What was accepted stays, and can still be undone.

## Consequences

- `js/offline-cook.js` counts the later servings as `StartCookingModel` does, and the two change together. Offers aren't on the offline pages.
- Undoing after the first meal's week is shopped leaves the later meal on that week's list: it was bought there.
- A cook already open when a plan changes keeps the servings it started with, as it always has.
- Saying at the finish that the later portions weren't frozen leaves those meals as leftovers, still marked.

## Revisit when

A home wants two different picks from one pot, or a roast big enough for two nights: then a cook needs a weight for each night, not only servings.
