# ADR-0019 — Cooking ahead of the day a meal is eaten

## Status

Accepted
**Date:** 2027-01-01
**Applies:** ARCH-001 to 008 (contract), ARCH-020 to 022 (storage); Foyer's ADR-0018 (notifications), ADR-0019 (settings) and ADR-0021 (no raw SQL)
**Changes:** ADR-0011 D5 (bought early for a part: now also for a whole meal), and where leftovers are counted from

## Context

Lunches from Monday to Friday are one quiche, baked on Sunday. Mise took a meal to be cooked on the day it's first eaten, so the only way to say Sunday was a
long wait written into the recipe, which then said so for everyone who ever cooked it. Monday's leftovers counted from Monday, a day later than they were made.

## Decision

- **D1: it's a choice on the planned meal, and only the day and the time cooking starts are stored** (`cook_ahead_on`, `cook_ahead_at`: both or neither). When it's ready, what it's for, the
  prep day's card and the oven warning are worked out on read, as parts are (ADR-0011 D3). A meal has one day it's cooked, `MealEntryEntity.CookedOn`, and everything that asks goes by it.
- **D2: what can be cooked ahead** is a planned meal with something to cook: a recipe, a freezer meal with a recipe that finishes it, something simple with a dish. Its dishes are cooked with it; a dish
  isn't cooked ahead by itself. Not an option, a freezer cook, leftovers or a takeaway.
- **D3: how far ahead.** A day before the meal, today or later, within the days the fridge keeps (`mise.fridge_days`), and early enough for its last leftovers (`mise.leftovers_latest`).
  The picker offers only those days and says in a line why there are no earlier ones. Earlier than that is a freezer cook.
- **D4: a recipe's own waits work back from the prep time.** A dough that rests two days, baked on Thursday for Friday, is made on Tuesday. Waits after the last of the cooking ("overnight in
  the fridge, then cut it up") are what cooking ahead already is, so they're folded away (`CookedAhead.Of`): the chosen day wins, once, with no second card. A part moved by hand goes back to its worked-out
  time when a day is chosen, because it was moved for another plan. The recipe isn't changed.
- **D5: the prep day has a card of its own,** "Meal prep: Zucchini Quiche · 2 quiches · for lunch Monday to Friday", with Start cooking. It's in no slot and takes nobody from that day's meals. It's on the plan, the
  Cook tab, Home, the calendar and the offline copy. The days it's eaten have no Start cooking, and are all shown alike: the recipe's own name and colour with "Meal prep · cooked ahead on Sunday", then
  "Meal prep · cooked Sunday". The later days were made for, not left over, so they aren't called leftovers; that's only how they're shown. They're still LEFTOVERS rows, to the API and for the fridge, freezing and shopping.
- **D6: bought by the prep day.** The item is needed by then, and is on the list of the week the prep day is in.
- **D7: the start-by reminder is for the prep time** and isn't sent again on the day it's eaten. No new kind: wanting one is wanting the other.
- **D8: days in the fridge count from the day it was cooked** wherever they're counted: the latest day for leftovers, "past the fridge", "Freeze this one when you plate up" and the age of a frozen extra. Finishing a cook stores the
  day it was really cooked, so a quiche baked on Saturday instead of Sunday counts from Saturday. Marked cooked with a tap, it was cooked on the planned day, or today if that's sooner.
- **D9: moving** keeps the prep day while it will still do, else makes it the day before the meal, else drops it. Skipping or removing takes it along. Moving or removing some of the leftovers leaves the cooking alone.
  A meal already cooked keeps the day it was cooked.
- **D10: two things wanting the oven at different heats at one time are said, never stopped.** The day's own planned meals count when their time is known. Two of the day's own meals alone aren't warned of: nobody chose that by prepping.
- **D11: "cook once" offers** treat it as cooked on its prep day, and never offer to fold a meal cooked ahead into an earlier one: somebody has already said when it's cooked.
- **D12: no new setting.** The usual time is the home's early-steps time; how long food keeps is already the home's. There was nothing else with two good answers.

## Consequences

- `CookedAhead` is mirrored in `js/cook-calc.js` and the two change together (`CookCalculatorTests`).
- Choosing a day works offline and is sent later. If the day has gone by then, it's refused and said so like any other change.
- A meal with dishes is cooked ahead whole. A salad to go with it on the day has to be a meal of its own.
- A version from before this one doesn't know of the columns. Going back to it and moving a meal to before its prep day would be refused by the table's check.

## Revisit when

Someone wants to cook one dish of a meal ahead and the rest on the day, or to cook one thing over two prep days.
