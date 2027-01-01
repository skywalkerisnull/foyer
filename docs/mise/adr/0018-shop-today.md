# ADR-0018 — Shop today, and starting the list again

## Status

Accepted
**Date:** 2027-01-01
**Applies:** ARCH-001 to 008 (contract), ARCH-020 to 022 (storage); Foyer's ADR-0019 (settings) and ADR-0021 (no raw SQL)
**Changes:** ADR-0001 D7 (what was sent to Coles was kept by week)

## Context

The shopping list is worked out from a week's plan each time it's read. All that was kept was a tick by week and item, a "shopped" mark by week, and packs sent
to Coles by week. So on a Wednesday the list still had Sunday's dinner on it, next week's was another page, and there was no beginning again for a second shop.

A tick had no amount and didn't say which meals it was for. That's what made a list for any other days impossible: a tick for the week can't be split between two
of its meals, and an amount that grew after the tick stayed hidden.

## Decision

- **D1: what's got is kept for each meal.** A tick writes, for every meal the item is for, the ingredient, unit and amount (`shopping_got`). Which days a list covers is
  then only a way of looking: it's in the address, isn't stored, and two phones looking at different days agree. The week's page reads the same records.
- **D2: a tick is for the amount it showed.** The form carries it (`ShoppingItem.seen`), so one made offline, or while somebody added a guest, never covers more than the
  person saw. When a meal needs more than was got, the difference is back on the list: "200 g more (400 g got Saturday)". A pack counts whole for the meals it was bought for, so growing within it asks for nothing.
- **D3: "Have it" and "Need to buy" are about the cupboard, not a meal** (`shopping_home`). They have no amount and hold for the days of the list they were answered on. The last answer for a day wins.
- **D4: a list for some days** (`ShoppingService`): planned meals from the first day to the last that aren't cooked, by their date; what an early part
  (ADR-0011) needs in those days, unless it's done; and what a cook feeds later as leftovers. A meal stays on it until it's marked cooked.
- **D5: starting again is a row, and undoing it is a mark on that row** (`shopping_starts`). *Untick everything* marks the ticks of this shop as cleared by it. *A fresh shop* is a
  line drawn in time: what was got before it still counts for its meals, and is named on the page as left off. Each record counts only while the start that made it stands, and not
  while one that cleared it does. So undoing puts back exactly what was there, whatever has been ticked since, and what was ticked since stays. It can be undone for 24 hours. Nothing planned is ever touched.
- **D6: "Done shopping" asks when something isn't ticked.** "Got everything" ticks the rest by its row, so "Not done yet" takes exactly those off again. What's still asked about under "Check you have these" is never counted as got.
- **D7: a send to Coles says which meals it was for** (`shopping_sends`, `shopping_send_shares`). Within a shop the packs are worked out for everything sent and still to send together, eaten
  meals too, and only the difference goes. After a fresh shop, what was sent still counts for its own meals, but spare in those packs is never relied on. What was sent and isn't ticked stays on the list, said to be sent. Only "Send it all again" sends it twice.
  Each send says where it went (`sent_to`, only the trolley so far), and the trolley's sums read only its own, so another place to send to would never count as in the trolley.
- **D8: old records are read, never rewritten.** `shopping_checks`, `shopped_weeks` and `coles_sends` have no amounts. The list is the same the minute after this goes live as the minute before. So a tick from before covers the whole amount for every meal
  planned by the time these records began (`shopping_began`, written by the migration), and packs sent before count against all their week needs, as they did: when it needs more than was sent, the difference is offered. A week marked shopped keeps its mark, and what wasn't ticked on it stays listed: nobody was asked then whether they'd got it. Nothing writes them now but a change of the day weeks start on, which still renames them.
- **D9: two settings** (Foyer's ADR-0019): `mise.shop_ahead`, how far "Shop today" looks (7 days), and `mise.fresh_shop_keeps_home`, whether a fresh shop remembers the cupboard (on).

## Consequences

- **Going back a version loses sight of ticks and sends.** The version before reads only the old tables. Everything ticked, marked shopped or sent to Coles since this one went live isn't on its lists: things would
  be listed again, and "Send to Coles" would send them again. Nothing is deleted, and going forward again finds it all, but what the old version writes meanwhile counts as an old record (D8). Before going back, finish the shop under way, and look in the trolley before sending.
- A list with ticks no longer has to be kept whole when the day weeks start on changes: new ticks go with their meals. Lists with old records, and weeks marked shopped, still are.
- An amount that grows after its tick now comes back on the week's page too.
- Spare from a meal that shrinks or is taken off isn't moved to another.
- Starting again needs a connection: one arriving late could clear ticks made since. A tick made offline before a start, and sent after it, takes its place in time: it's cleared with the others, and back with them if that's undone.
- Something that isn't for a meal isn't on the list yet. It can have records of its own beside these.
