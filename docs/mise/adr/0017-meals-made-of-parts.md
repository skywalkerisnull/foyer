# ADR-0017 — Meals made of parts

## Status

Accepted
**Date:** 2027-01-01
**Applies:** ARCH-001 to 008 (contract), ARCH-020 to 022 (storage); Foyer's ADR-0019 (settings) and ADR-0021 (no raw SQL)
**Supersedes in ADR-0016:** "Saved meals don't hold a pizza meal", "The planning page is …" for a home that keeps a Pizza meal, and the Pizza tile in the add sheet. The rest of it stands: D1 to D9 are how a meal that makes several of a size works.

## Context

Mise had three things that were nearly the same: a saved meal (dishes, always the same), a pizza night (a dough, and several pizzas with toppings of their own) and "pick from these" in a recipe. Tacos, burgers, a roast with a choice of
sides or a curry fitted none of them. And someone who wants pizza thinks "pizza", not "Three-day pizza dough", and not a tile that only pizza has.

## Decision

- **D1: one concept.** A saved meal becomes a **meal** made of **parts**, each with things to choose from. What saved meals were is the same thing with one thing in each part, and plans with one press as before. Pizza is a meal like any other, which
  happens to make several of a size. There's no second kind of meal, no second table of plans, and no second way to shop or cook: what's chosen becomes an ordinary planned entry with its dishes.
- **D2: a part has a kind** (base, bread, main, filling, topping, side, sauce, salad, mix-in, broth, seasoning, garnish) **and may have the home's own word.** The kind says how it usually goes: one or several, the same for all of them or not, and where it comes in a cook.
  `PartKinds` is the one table of it.
- **D3: a choice is an ingredient line.** Single ingredients are the ordinary choice, with how much one person, or one pizza, has. So the parser, products, the pantry, allergies and one line for the same thing all work as they do for recipes. A line may name
  a recipe, and then says whether it's **made** or **bought**; or a batch in the freezer. The same thing may be in several parts (pesto as a sauce and to finish), and is bought once.
- **D4: what's made is a dish; what's bought is a line.** On planning, the main thing made is the meal's own recipe and anything else made is a dish served with it, so cooking together, early parts, reminders and the freezer are the ones there are. Everything else is
  bought for the servings, or for the number made. A sauce made for some of several is scaled to what they need of it. With nothing made, the meal is planned by its name.
- **D5: a plan keeps what was chosen, not the meal.** The lines are copied. Changing, joining or deleting a meal never changes what's planned from it. What was chosen can be changed until it's cooked.
- **D6: "make several" is any meal's.** With a size it's pizza: a base that says what it makes, by area (ADR-0016). Without one (burgers, loaded potatoes) each line is for one, and nothing is scaled by size.
- **D7: garnish goes on after the heat.** The step before the last bake lists only what's baked; a step after it lists what goes on each once it's out. What's set out for everyone to help themselves comes in one step of its own.
- **D8: meals come first.** The add sheet's search puts meals above recipes, by name, then other names, then what's in them, and says which recipes are only part of a meal. The home can have them mixed instead.
- **D9: fifteen meals come with Mise,** added by choice with the starter recipes they need. Anything without one of its recipes (the person may not add recipes, or has one of that name that's different) is left out or can only be bought. Nothing of the home's is changed.
- **D10: meals that are nearly the same are offered as one,** shown first, and joined only when someone says so. The names that go are kept as other names.
- **D11: settings** (the home's): `mise.meal_ticks` (its usual ones, last time's, or none), `mise.meals_first`, `mise.part_words`.

Rejected: a "meal type" beside saved meals, with pizza as the first. It would have been two lists of meals, two searches and a question about which one to make, for the same thing to eat.

## Older versions

The migration only adds. A meal's usual recipes are also kept as its dishes, and a pizza meal's rows read as they did, so the version before can still show the plan. It can rename a meal with parts but not change what's in it: a change that leaves the parts out keeps them.
A line with no part is a topping, as every pizza's line was.

## Left out

- **Cook mode for a meal with nothing made** (sandwiches). It's planned, shopped for and marked had.
- Something from the freezer for only one of several: it's for the whole meal.

## Consequences

- A new rule for a part goes in `PartKinds` or `ChosenMeals`; anything about the steps in `PizzaCook`, and in `cook-calc.js` too.
- The word for what a home makes ("Tacos") is the plan's title; the recipe it's made from is said beneath it.
