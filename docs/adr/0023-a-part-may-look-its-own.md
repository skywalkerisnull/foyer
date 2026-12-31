# ADR-0023: A part may have a look of its own, inside Foyer's

31 December 2026. Built for Feeding. Adds to [ADR-0001](0001-modules-run-whole-or-split.md).

## Context

Foyer has to feel like one application. That was read as every part looking the same, and Feeding, used many times a day and often at night, was harder to read for it.

## Decision

- **Foyer keeps** its font, icons, bars and where things are in them, the switcher, search, the bell, Lumen and its violet, sheets, focus rings and sizes to press.
- **A part may choose** its colours for the page, its surfaces and its edges, how heavy its cards and buttons are, and how its own pages are laid out.
- It does so by giving Foyer's own custom properties other values, for `:root:has(.app[data-area=…])`, in its own stylesheet. What opens over the page follows, and nothing of another part changes.
- The same rules hold: text at 4.5 to 1 and the edges of boxes at 3 to 1, in light and dark, and nothing said by colour alone.

## Consequences

- A change to Foyer's bars has to be looked at in Feeding too.
- On a wide screen Feeding has no Log tab, as every kind is in the row over the page.
