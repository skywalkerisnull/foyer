# ADR-0016: The garden map is drawn on the server and edited by form

**Status:** proposed with the garden plan, 28 December 2026. Follows Mise's ADR-0002 (static SSR with htmx) and Foyer's [0002](0002-every-part-has-a-whole-api.md) and [0003](0003-offline-and-new-builds-are-the-shells.md).

## Context

The owner wants to see the garden from above, to scale, make beds on it and see what's planted where and what can climb. It's used one-handed on a phone, outdoors in the sun, by more than one person, sometimes with no connection. Foyer's pages are static, and
everything must work as a plain form.

## Decision

- **The map is SVG in the page, drawn by the server** from centimetres in ordinary tables. No canvas, no drawing library, no interactive render mode. What must stay one size on the screen, a name or a handle, is drawn in points and scaled by one CSS variable, so zooming redraws nothing.
- **The garden is one or more areas** (`areas`), each a rectangle with a name, a size, a north and a map of its own. A bed on a map is in exactly one, held by a foreign key that won't let an area go while anything is on it; a bed on no map is in none. Moving a bed between them is a move like any
  other, with the same revision and the same undo. With one area no address, list or form mentions it. An area holds what is true of all of it, which is where frost, shade and cover go when they come.
- **Looking and changing are different addresses.** `/potager/garden` moves nothing and has no form that could. `/potager/garden/edit` has its own header, needs `potager.plan`, and moves only the one thing that's been chosen, or that's being added: a drag on anything else moves the map.
- **Every change is a form with numbers**: position, size, turn. One small script of ours (`assets/map.js`) turns a drag into the same form and sends it. Without the script, with a keyboard, or through the API, it's the same change.
- **Dragging and arrows snap** to 5 cm and 15 degrees, unless the home has other steps (`potager.map_steps`, `potager.map_turn`). A number that's typed is kept to the centimetre: it was measured, to the nearest whole one.
- **Undo is kept by the server**, for a day and up to 20 changes, for whoever made them (`map_moves`). A page that's closed, reloaded or signed in elsewhere loses none of it, and it works without the script. A change is undone only while the bed is still where it left it: anyone else's
  change since wins, and it's no longer offered. Renaming the bed doesn't count. Undoing that a bed was drawn removes it, so that's refused once anything has been said of it, planted in it or recorded for it.
- **While looking, a tap goes to what's under it**: a planting to itself, a bed's name to its page, bare ground to planting something just there. Those are three links in the SVG; the script adds only the spot. A small bed has a wider target behind it, which goes to its page.
- **Small beds stay apart**: a name gives way to its number, and a tap that a finger can't have meant for one bed alone zooms in there instead of opening either. Neither is needed without the script, which has the list below the map.
- **The list under the map says everything the map does**, in its order. It is what a screen reader reads, and where a bed without a position lives.
- **A bed needn't be on the map.** Beds from before it carry on unplaced until someone puts them on.
- **Two shapes**, rectangle and round. **Supports are lines** with a height, alone or attached to a bed (to come).
- **Each thing has its own revision**: two people moving different beds both win; the same bed, the second is told, and sees where it is now.
- **The map is kept on the phone for looking; it can't be changed offline.**

## Consequences

Dragging is smooth only where the script runs; elsewhere it's numbers and arrows. While a change is being sent another can be started: the script sends it next, from the revision the server has by then. Beds' past positions aren't kept beyond a day, so the map on an earlier day
shows today's layout with that day's plantings.

The shell's script follows links by their `href` attribute, since a link drawn in SVG has an object where others have an address.

Every change holds all the areas' rows, in one order, before a bed's: a family has a handful, and it can't deadlock.

**Revisit** if the family wants shapes that aren't boxes and circles, or paths, taps and hoses on the map.
