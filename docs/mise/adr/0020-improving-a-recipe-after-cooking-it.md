# ADR-0020 — Improving a recipe after cooking it

## Status

Accepted
**Date:** 2027-01-02
**Applies:** ARCH-001 to 008 (contract), ARCH-020 to 022 (storage); ADR-0002 (pages that work without script), ADR-0008 (every RPC has a tool), ADR-0012 (what Lumen may say about food); Foyer's ADR-0013 (models), ADR-0019 (settings) and ADR-0021 (no raw SQL)
**Changes:** ADR-0012 D8: a note Lumen suggests while cooking is kept as one of these, no longer added to the recipe's description

## Context

What's learned by cooking something was lost: too salty, ten more minutes. Mise had a "How was it?" box whose words stayed with the cook and were never seen again, and a cook knows a few things for certain that nobody was told.

## Decision

- **D1: notes for next time belong to the recipe**, with who wrote them, when, and the cook they're about. Anyone at home may leave one and clear their own; whoever may change recipes may clear any. Cleared means deleted. They're on the
  recipe, and the latest is one line on the start sheet, where it's needed.
- **D2: never a step that has to be answered.** "Anything to change next time?" is something to press on the Cook tab after a cook and on the recipe, and the one optional box on the finish form, in place of "How was it?". Finishing takes no more presses. What was
  written in the old box stays with its cook. A recipe with its most notes doesn't stop a cook being finished: the page after says so, shows what was written and which notes could be cleared, and keeps it once there's room. Sent later by a
  phone, the bar says it and leads there; a note by itself waits on the phone. A note is never lost without a word.
- **D3: what a cook says for certain is offered by rule** (`CookOffers`), worked out once, as it finishes, because only then does the plan surely match what was cooked. Three things can be backed:
  a fixed step whose timer was given longer; the same picks, other than the usual, twice running; a roast's weight, for as many as the recipe serves, when it's a tenth or more away.
  Not offered: a timer that only ran on (nobody may have been there to hear it), when steps were ticked (people tick late), how many it was for (the start sheet sees to it), nor anything about a recipe edited while it was cooking. One that's
  refused isn't offered again, and a newer one takes an older one's place.
- **D4: "5 more minutes" on a timer that's done** is what makes the first of those certain. It adds up, and the timer keeps how much it was given until it's started again from its own length. The kitchen's timers have it too. Offline it works, on
  that phone: those timers are never sent, so they offer nothing.
- **D5: Lumen turns notes into changes only when somebody presses**, and only where it's on for Mise, by the one way Mise has to a model (`IModels`, use `mise.improve_recipe`), with its consent, its daily limit, and names taken out. No photos. What it
  answers is a stranger's: kept only if it's to a line that's there, from a note that's there, and could be made. It can't change a temperature, drop a thermometer, or shorten a step of a recipe with meat, seafood or eggs in it, whatever a note says.
- **D6: every suggestion is a stored set of changes**, shown before and after, each with its own box, none ticked. Those made are kept with what was there before, so they go back line by line. A line that has been edited since isn't touched, either way, and it says
  so. Making a change clears the note it came from, and putting it back brings the note back. Steps are changed, never added or removed: their photos, timers and appliances hang on them.
- **D7: an assistant has every one of these but asking Lumen**, as a model asking a model goes round. Making changes and clearing a note ask the person first.
- **D8: settings**: whether anything is asked or offered (`mise.ask_next_time`), whether Lumen may turn notes into changes (`mise.suggest_changes`), how many notes a recipe can have (`mise.recipe_notes_each`), and how long "more" is (`mise.timer_more`).

## Consequences

- Notes are family words. They're never in a log, a trace or an error, which a test holds to at the finest level of logging.
- Rules see one cook, or two. Nothing is learned over many, which would need more than a cook keeps.
- A recipe's old versions aren't kept, only what these changes replaced.

## Revisit when

- A step could do with being split or added from a note, which D6 leaves to the editor.
- Cook mode's offline timers are sent when back: D4's rule could then count them.
