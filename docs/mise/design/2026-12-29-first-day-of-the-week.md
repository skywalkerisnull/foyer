# Mise's first day of the week

29 December 2026. For ADR-0019, step 9. Built the same day. The rules are the ADR's; this says how, and where it differs.

**What a person sees.** `mise.week_starts`, "Meal plan weeks start on", usually Saturday, the home's, by an adult who may plan. Its row on Settings has a link, "Change", to `/mise/week`: choose a day, see what will happen, then press "Change to Monday". What will happen, in the family's own weeks and numbers:

> Your week will be Monday to Sunday. This week's list becomes Mon 28 Dec – Sun 3 Jan: 14 ticks and what's been sent to Coles stay with it, and it still has Saturday's and Sunday's meals. 9 meals in weeks you haven't begun move to the week of their date. Past weeks change too. No meal changes its day. You can put it back.

**The rules**

1. **Every list is renamed by the same shift, never cut**: to the new week that holds most of its days, so −3 to +3 days. Ticks, "shopped" marks and Coles sends go with it. No row is added, dropped or summed, and no two lists can meet.
2. **A meal on a list that's begun stays on it. Any other meal goes to the week of its date.** Begun is a tick, a mark or a send. Its extra to freeze is on the meal, so it goes with it.
3. **There and back is the same.** Rule 2 can't be undone by arithmetic, so each meal's list before is kept until the next change. Going back gives it back, unless the list it's on was begun since: then it stays, or its packs could be sent twice.

**How it's kept.** `week_changes`, in Mise's own schema: every change, with its first day, a number that goes up, when and by whom. The last is the one in force. `week_change_meals`: meal, list before, list given. One transaction does all of it, holding a lock that every writer of a week shares; each writer works its week out after it has the lock. If it can't have the lock in 5 seconds: "Someone is sending to Coles or changing the plan just now. Try again in a moment." Confirming sends the rule's number, so a preview that's out of date is refused.

**What else has a week in it**

- **Addresses and notices**: any date still opens its week. A notice's link names its own day, not the week's first.
- **A page left open, and ticks waiting on a phone**: the list's forms name the *middle* day of its week. The middle day is always in the week the list is renamed to, so an old one still finds its list.
- **Saved offline**: the worker is told the first day. It's in every saved page's stamp, so they're saved again.
- **Reminders** go by the meal's day and are remembered by it, so none comes twice.
- **Words**: the assistants' guide, "Start with Saturday", the contract's comments. "Weekday lunches" already names Monday to Friday.

**Where this differs from the ADR**

- **No number on every form.** The middle day does the same with nothing to compare. A tick queued by a page from before this is deployed could still miss, once.
- **No echo in the shell's settings.** Settings asks Mise for the value, as it asks for dates and search, so two copies can't differ. Mise not running: it says so. This adds one small interface to `Foyer.Shared`.
- **What's kept for going back lasts until the next change**, not 7 days.
- **New: a second change is refused while a begun list from the last one is still this week's or later**, except to put it back. Three nearest shifts (Saturday, Monday, Wednesday, Saturday) would otherwise leave a list a week out.

**Going back a version**: put the week back to Saturday first, or its lists don't show. The page refuses that while a begun list is in the way: then mend it forwards.

**The rehearsal.** A script over a made-up schema: begun, unbegun and shopped weeks, a year of past ones, meals moved after shopping, dishes, leftovers, ticks for a week with no meals, a `week_start` that isn't a Saturday, two rows two days apart. For all 42 pairs of days: forward and back leaves every table row for row the same, no row is lost, and every begun list still needs and has sent the same packs. Then with ticks and sends made in between, and with a failure half-way.

**Order.** `Weeks` takes its first day from the rule (about 90 places, no change in what it does); the tables and conversion; the API and page; Settings' link; the worker and forms; words. The move from today's Mise brings no rule, so it ends on Saturday.
