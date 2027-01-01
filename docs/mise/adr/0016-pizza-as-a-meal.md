# ADR-0016 — Pizza as a meal

## Status

Accepted. [ADR-0017](0017-meals-made-of-parts.md) makes pizza one of the meals with parts: it replaces what's said here about saved meals and the add sheet.
**Date:** 2027-01-01
**Applies:** ARCH-001 to 008 (contract), ARCH-020 to 022 (storage); Mise's ADR-0010 (amounts in steps), ADR-0011 (cooking over several days), ADR-0013 (leftovers); Foyer's ADR-0019 (settings) and ADR-0021 (no raw SQL)

## Context

A pizza night is one dough and several pizzas, each with its own toppings. As a recipe it could say none of that: servings scaled the dough, toppings went in a
note or were made up as dishes, and nobody could say how big. And more are often made than are eaten, to reheat another day.

## Decision

- **D1: a dough is a recipe that says what bases it makes** (`bases`, `base_mm`), said by a person in the editor and never guessed. That's what offers it for pizza. Its own page still cooks plain dough.
- **D2: a pizza meal is the dough's planned entry with a pizza part** (`MealEntry.pizza`: the size, and each kind with its number and toppings). Not dishes and not sides. So early parts, reminders,
  moving, skipping, cooks, voting and the serve time are the ones every meal has. Another dough keeps the pizzas and has its early parts worked out afresh, unless this one is being made.
- **D3: amounts go by area, for the number made.** The dough is multiplied by (pizzas x size²) / (bases x their size²), and toppings, written for one pizza of a size, by the same rule. Exact, never rounded
  to servings. `PizzaAmounts` is the one place, with a copy in `cook-calc.js`. A dough that no longer says what it makes is made once, as written, and the page says so.
- **D4: who's eating is still said,** for warnings (the toppings count too) and for how many are eaten that night, but doesn't change what's bought or cooked.
- **D5: what's left over is said and offered, never planned by itself.** The night's number starts at a usual-sized pizza a portion and can be changed. The rest go on later days as the leftovers there already are, with their
  days, fridge window and freezing, counted in pizzas and, if wanted, by kind. No more can be planned than are left. Making fewer afterwards is allowed: the meal then says how many short it is, and nothing goes below nothing.
- **D6: toppings are ingredients,** read by the same parser, so products, the pantry, allergies and one line for the same thing all work. The dough's are wanted by the day it's made, the toppings by the night. Each kind remembers the size its toppings
  were written for, so changing the home's usual size changes no plan.
- **D7: cooking adds one step, "Get the toppings ready",** before the last bake, with every pizza's toppings to tick, and the step that tops them shows what goes on each. A step may write `{size}` and `{count}`, how big and how many are made ("Divide into {count} equal pieces"): the night's, or for the dough by itself its own at the servings shown, always whole. An ingredient with just that name keeps it. A cook under way
  follows a change to the pizzas and forgets its topping ticks.
- **D8: pizzas kept by name** are copied onto a meal, so changing or removing one never touches a plan. Mise's own are added only by choice.
- **D9: settings** (the home's): `mise.pizza_size` (300 mm), `mise.pizza_count` (4), `mise.pizza_sizes_in` (cm). Sizes are kept in millimetres.

## Left out

- **Saved meals don't hold a pizza meal.** They keep recipes and names, so it would take the pizzas' tables again. Saving one keeps its dough's recipe.
- It isn't offered for cooking once (ADR-0013), planned across days, made just for the freezer or given extra to freeze beforehand: make more, and plan the rest. What's spare can be frozen when it's marked cooked.
- Planning one offline.

## Consequences

- A new rule in `PizzaAmounts` or `PizzaCook` goes in `cook-calc.js` too; `CookCalculatorTests` compares them.
- The planning page is a page and not the add sheet's panel: it's a form that grows, and works the same without script.
