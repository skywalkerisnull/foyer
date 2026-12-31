# ADR-0014 — Cook mode on a tablet

## Status

Accepted
**Date:** 2026-12-31
**Applies:** ADR-0002 (static pages and htmx), ADR-0004 (live cook mode); Foyer's ADR-0019 (settings)

## Context

A tablet stands on the bench, is read from a step away and pressed with wet hands. Held upright it got the phone's one step at a time; on its side, a desktop's
three columns, where the step was in the middle of a list, its buttons moved with it, and what to do next was found by scrolling.

## Decision

- **D1: one board, grown.** `CookBoard` serves every screen from 48rem wide and 30rem tall, so a phone on its side keeps the phone's screens. From 56.25rem it's two
  columns: the step, large, and beside it what's for the step, the timers and what's next. Upright, the same pieces are one under another. From 90rem every ingredient
  has a column too, as before. The phone's cook mode and the offline cook don't change.
- **D2: what's next is always in view, with what to get ready** (`CookReady`): the oven to turn on and when, what isn't ticked yet, when it starts. Only what the plan already
  says. An oven in use is never said to be changed before the step that wants it, and nothing is got ready across a long wait.
- **D3: timers are rings that empty,** drawn by the server and kept going by the same two scripts, from the same end times. There's no second clock. Paused and done are words, and
  a done one is another shape too: a card with a tick and "Stop alarm".
- **D4: Previous and Next are in the bottom corners** and stay there, 60 px high at least, as are the timers' buttons and the ticks. A long list of ingredients scrolls by itself, so it
  never pushes the timers or the next step away.
- **D5: the time strip** (`CookStrip`) is the whole cook to scale, a line for each named dish. Steps with no time of their own share the gap before the next timed one. Every block is
  wide enough to press, which can start one a little late on the drawing: the step says its real time. Over several days it's the part under way.
  It's a drawing for eyes and fingers: a screen reader has a plain list, and a keyboard has "All steps".
- **D6: no settings.** The screen's size decides, and nothing here is a choice two homes would make differently.

## Consequences

- The strip follows the plan, not what's really happening: a cook running late has its line past blocks that aren't ticked.
- With two or more timers going on a small tablet on its side, a step with many ingredients shows only the first one or two until its list is scrolled.
- The steps before and after the current one are under it on a wide screen, and only in "All steps" upright.
