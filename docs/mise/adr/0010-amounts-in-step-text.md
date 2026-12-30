# ADR-0010 — A second measure, and amounts in a step's words

## Status

Accepted
**Date:** 2026-12-30

## Context

"500 g self-raising flour (4 cups)" kept its cups in the note, and a step that said "add the 500 g flour" was only words. Cooking for twice as
many showed 1 kg of flour, still "4 cups", and a step still asking for 500 g.

## Decision

- **D1: a line has a first amount and may have a second.** `Ingredient.second_quantity` and `second_unit` are the same amount measured another
  way. The recipe's line decides which is first; there is no setting for it. Both scale. Shopping, packs and the pantry use the first only.
- **D2: read from brackets, and only when sure.** `SecondMeasure` takes "(4 cups)", "(about ½ cup)" and "(200 g, packed)". Each-sizes, pack sizes,
  per-something amounts, ranges, "drained", "cooked" and how a thing is made stay in the note. A miss costs a tap; a wrong amount spoils dinner.
- **D3: a step names an ingredient in curly brackets**: `Dissolve the {yeast}.` reads "Dissolve the 3 g (1 tsp) yeast." for the servings being
  cooked. The words are the writer's own, so the sentence still reads; `{butter, melted}` picks one of two butters by its note and reads "50 g butter".
- **D4: by name, not by number or id.** `{2}` or an id means nothing in a text box, moves when a line is added, and leaves nothing to show once the
  line goes. A name does: with no such ingredient, no amount, or one not picked, the step says the name alone.
- **D5: an unknown or unclear name is refused on save,** by step number, and so is a bracket on its own. Reading never fails, and never shows a bracket.
- **D6: `RecipeStep.text` is what was written; `shown_text`, the `steps` mirror and `CookStep.text` are what's read.** A client that gives back the read
  text of a step it didn't change keeps what was written. No stored step is changed: one that happens to hold a curly bracket
  is shown without it, and saving it again asks for it to be put right. An imported step's become round ones.
- **D7: one formatter.** `AmountText` says every amount, on every screen: "4 cups" but "1 cup" and "½ cup", kilograms and litres to two decimals, and
  never "0" for a very little. `cook-calc.js` copies it and `CookCalculatorTests` compares them.

Turned down: `{{flour}}` or `[flour]` (more to type, and square brackets turn up in imported recipes); finding amounts in plain text and
scaling them (it can't tell "add 2 cups" from "a 2 cup jug"), so typed amounts stay as typed.

## Consequences

- Renaming an ingredient that a step names has to be done in both places; saving says which step.
- Saving an old recipe reads its lines again, as it always has, so its brackets become second amounts then. `tools/Mise.ReadAgain` lists what would.
- A phone may save a recipe while it still runs the scripts from before a deploy. `/offline/recipes/{id}` therefore sends a step's `text` as plain words and
  what's written beside it as `written`: old scripts show words without amounts, never brackets.

**Revisit when** a step needs only part of an ingredient ("half the {butter}").
