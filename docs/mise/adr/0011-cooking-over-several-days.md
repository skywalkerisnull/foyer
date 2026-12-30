# ADR-0011 — Recipes that take several days

## Status

Accepted
**Date:** 2026-12-30
**Applies:** ARCH-001 to 008 (contract), ARCH-020 to 022 (storage); Foyer's ADR-0018 (notifications) and ADR-0019 (settings)

## Context

Pizza dough waits 2 to 3 days in the fridge; brines, marinades and slow bread wait a night or more. A fixed step stops at 24 hours, so such a wait
had no time at all, the start time was days out, and nobody was reminded to begin.

## Decision

- **D1: a long wait is a kind of step timing.** `STEP_TIMING_KIND_LONG_WAIT` has the best length, an optional shortest and longest, where it waits
  and what the steps before it are called ("Make the dough"). One wait, and a recipe's together, is at most 28 days. Every field is new: no
  stored recipe changes, and an old client reads such a step as one without a time.
- **D2: waits split a recipe into hands-on parts,** placed back from the serve time by one pure rule (`PartSchedule`). An early part starts at the
  household's usual time ("Early steps start", 6 pm) on the day nearest the best length, else as near as 7 am to 9 pm allows. A wait with no give
  is kept exactly. A meal with one cook goes by their own usual time. Waits are counted on the home's clock, so daylight saving doesn't move the time of day; hands-on time is real time.
- **D3: parts are worked out, not stored.** Only what a person said is kept (`meal_entry_parts`: moved to, done at). So moving the meal, its serve time or
  its recipe moves the parts, and skipping, removing or cooking it takes them with it. Moving a part is limited to what the waits allow.
- **D4: too late is said, never refused.** The meal keeps its day and says the soonest it could be ready.
- **D5: what's needed early is bought early.** An item a part needs before its meal's day says "Needed by", and a list also buys what a later week's
  meal needs for a part done in this one; the later list leaves that out. The week is the one planned, so a late start doesn't move a line between lists.
- **D6: reminders are their own kind,** "Early steps", because wanting to know on Wednesday about Saturday isn't wanting a nudge at the stove. One goes per
  part, once, to the meal's cooks or else everyone with it on, and is withdrawn when the part is done or the meal changes. The last part keeps the
  ordinary start-by reminder. A cook with no planned meal is reminded of too, by the same two kinds and lead times: once for each part, to whoever cooked it,
  with a link to the cook. A cook that has a meal is only ever reminded of by its meal. The page promises a reminder only to someone who'll get one on their phone (`CookSession.reminds_me`).
- **D7: one cook session lasts the whole recipe.** Finishing the wait's step ends the part: the session rests, stops its timers and leaves "Cooking now"
  until someone takes the next part's first step. When a part is done, the next is timed from then. Starting at a later part takes the ones before it as done.
  With no planned meal there's no day to keep: when its serve time can't be met (a recipe given a wait while it's being cooked), it's served when its waits
  say, at the same time of day. It stays on the Cook tab until its next part has been over as long as an unfinished cook is listed.
- **D8: wording only suggests.** "Refrigerate for 48 hours" gets a "Make it a long wait" button in the editor; nothing is changed until it's pressed.

## Consequences

- `CookPlannerOverDays` and `js/cook-calc.js` hold the same rules and change together (`CookCalculatorTests`).
- Plans, reminders and lists look 30 days ahead for a meal whose first part could be now.
- If a meal is moved after its early part was shopped for, the lists follow the new day; nothing remembers what was bought.
- While a meal's cook is open, its parts are ticked off there, not on the plan.
- A cook shared by several phones isn't timed again offline; it is once back.

## Revisit when

Someone cooks things that wait longer than 28 days (curing, ferments), or a part needs an amount of its own, such as feeding a starter.
