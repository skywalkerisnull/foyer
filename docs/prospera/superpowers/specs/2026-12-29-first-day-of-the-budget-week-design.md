# The first day of the budget week

The home chooses the day its budget weeks start on, at Budget settings, "Change the day" (`/prospera/week/starts`). Foyer's settings page shows the day and leads there. The rules it follows are ADR-0019's,
"Converting Prospera's week".

## What it does

- **No stored date moves.** A change adds one row to `week_changes`: the day, the day before it, who and when. The latest row is in force; with none it's Monday. Putting it back adds another.
- **Weeks are cut elsewhere over the same days.** Every weekly amount is spread over seven days counted from the day it began (`BudgetCalendar.PartsBetween`), never from the week's first day, so what an
  envelope holds at the end of any day is the same whichever day weeks start on. A week is the sum of its days.
- **A week that an amount, a start or a stop falls inside** has some days on each side of it. Only new ones begin on the new first day.

| Stays the same | Changes |
|---|---|
| Every balance on every day, account and envelope | Each week's totals, past ones too |
| Every record and date | What's left this week, and safe to spend: they count to the week's end |
| What budgets owe each other, and months | What an envelope or goal says it needs a week, a little |
| Forecasts | |

## Under way at the same time

- Whatever writes a week's first day holds a shared lock (`WeekRule.HoldAsync`). The change holds it alone (`TakeAsync`) and gives up after five seconds: "A budget is being changed just now."
- A form that names a week has `week_number`, always from the stored budget. If the day has changed since, it's refused and says the day there is now.
- What this week is comes from the home's own date (`HouseholdClock.Today()`), never UTC's.

## Setting an amount for a week that another begins inside

After a change of day, an amount can begin on, say, Thursday of a week from Monday. Setting that week's amount sets the Thursday one as well, or four of its days would stay at the old amount. The
form names what it would replace before it is saved, the answer (`replaced`) says what it was, and so does the list of changes.

## Not done

- Old amounts and starts aren't moved to the new first day. Setting an amount again does that for one envelope, seen by the person who does it.
