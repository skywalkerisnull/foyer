# Bills that come up: last time, the year ahead and reminders

29 December 2026. A bill that comes once a year or a quarter is easily forgotten. This says that one is likely to be near, and what it was last time.

## What was chosen

- A reminder on a phone may show the amount. The shared calendar still shows none.
- How early it comes can be set, and depends on the bill's size more than on how often it comes.
- Prospera looks back further than 13 months for bills.
- A bill Prospera found and nobody confirmed is told of as "likely", and never counted in a budget or a forecast until it's added.

## 1. Looking back further

`RecurringSuggestions` goes on looking at the last 13 months as it does, with the same results. Then it looks at the last 49 months for what comes quarterly, half-yearly or yearly and wasn't found:
four yearly payments, at most the latest four of any. The rules are the detector's own (gaps, amounts within the home's 25%, text). What an item explains, what was dismissed and what has stopped stay out as now.
What was found is remembered until a record, the date or a setting changes (`HouseholdMoments`), since the bell, the forecast and Bills and income all ask for it.

Not found: two bills with the same words (two alike policies), whose payments look like one uneven bill. In `follow-ups.md`.

## 2. Last time

`RecurringItem` gets `last_paid_on` and `last_paid_cents`: the latest payment of any of its dates. When none is paid, the payment on the date before its first one: in its account, going the same way,
with its text, and no further from that date than a quarter of the time between two, 14 days at most. That's what a bill just added
from a suggestion has. A payment somebody chose for a date still ahead counts; one entered for a day that hasn't come yet doesn't.
One that nobody chose counts only within half of the planned amount: an insurer's $45 a month isn't last time's $1,200 a year. Otherwise last time is unknown, and says nothing.

It's shown in every bill's panel, and in the lists beside those that come each quarter or less often: "$1,240.00 last time, on 12 Jan 2026". Transfers have none.

## 3. The year ahead

A fourth choice on Bills and income, "Year": a column for each of the next 12 months with what its confirmed bills come to (weekly ones too), then the bills that come less often than monthly, by month, each with
its date, last time's amount and a "Likely" mark on those nobody confirmed. Likely ones link to adding them, and are in neither the columns nor any total. The graph comes first; no words above it.

Confirmed bills are in the forecast already, on their dates.

## 4. Reminders

One kind, `bills`, "Bills coming up", on unless somebody turns it off, told through `INotifier`. No `Lead`: seven days is too few, so the days are Prospera's own settings, each the home's and
a person's own:

| Setting | Usual | Bounds |
| --- | --- | --- |
| Tell me about bills from | $100 | 0 to 5,000 |
| How long before | 3 days | 0 to 14 |
| A big bill is one from | $500 | 0 to 20,000 |
| How long before a big one | 21 days | 0 to 28 |
| At | 8:00 | |
| Whose bills | Mine and joint ones | or everyone's |

- **Size** is the amount planned; for one whose amount varies, the larger of that and last time's, so a low one after a rebate hides nothing.
- **A big bill that comes quarterly or less often is told of twice:** at the longer time, and again at the shorter. Foyer keeps a notice for 7 days at most, so the second stands in for it; between them there's the year ahead.
- **Weekly, fortnightly and four-weekly bills** aren't told of by their size, and a monthly one only once, at the shorter time, however big: rent would be told of twice every month for ever. "Remind us" can ask for more.
- **Of one that comes often only the next date** is told of. A weekly bill said four weeks ahead is one bill, and its next date has its turn once this one is paid or past.
- **Whose:** joint ones are those a person is among the owners of. An account shared by two others isn't theirs; one with no owner is everyone's.
- **One bill can differ:** "Remind us" on the bill is by its size, a number of days before (0 to 28), or never. It's the household's, like the bill, and holds for weekly ones too.
- **Only bills.** Not income, and not transfers, home loan repayments among them.

**Words.** "Car insurance is due around 14 January" with "It was $1,240.00 last time, on 12 January 2026." A fixed amount that's another now: "$1,300.00. It was $1,240.00 last time". With nothing known of last time:
"$95.00", or "About $95.00" where it varies; an amount from last time is never called what's due. Monthly ones say "on", rarer ones "around". Not confirmed: "Car Rego is likely due around 3 March", then "Prospera found it in your transactions. Open it to add it or say it isn't a bill."
A tap opens that date of the bill, or what was found.

**Paid early.** A payment counts as paying a bill from 4 days ahead (`MatchBefore`), and that stays. But one may have been for a bill all the same: from its account, with its words, within half
of its amount (or of last time's, where it varies), made in the 28 days before its date, and paying nothing else. Nor while it can still be for the date before: up to 6 days after that one, or the middle of the two when
nothing has paid that. Each payment is held against one bill, the nearest in amount (`EarlyPayments`).

- **Before the last telling** they are asked, once, when they'd have been told of the bill: "Car insurance: was this it, on 27 December?" What said it was due well ahead is withdrawn.
- **At the last telling** it's always said to be due, asked before or not: "Car insurance is due around 14 January", "Unless the payment on 27 December was for it." Silence mustn't lose a real bill. It comes at the person's
  shorter time (or the bill's own, when that's shorter still), also where the bill is told of only once and further ahead.
- **There's one last word for a date.** A payment that turns up after it, or turns out to be another's, changes nothing. Linked, the bill is paid, and all of it is withdrawn.

The tap of both opens that date of the bill with that payment first and "This paid it" beside it, which links it. Nothing is linked by itself, and opening it changes nothing. When the payment turns out to be another's
before the last telling, the bill is told of as due after all. The rows say which it was: `Early`, `Once` (as far ahead as "Remind us" says), `Asked`, `Last` or `AskedLast`, each with an occasion of its own.
Among several it's "may be paid already".

**Once, and never a burst.** What was told is kept in `bill_reminders`: whom, what (the item's id, or for a likely one the id of its latest payment), its date, which telling, and the notice it was in. Each round gathers all that a person hasn't been told and that is within its time.
Whom is Prospera's own person, with a foreign key, and not Foyer's: making two people one in Foyer changes nothing here, so nobody is told twice for it, and the rows go with the person.

- One is a notice of its own. Several are one notice, "4 bills are coming up", with the first three by date and how many more. So a first run, an import or a price change makes one notice at most.
  It opens the year ahead, or the list of what's due when one that comes monthly or oftener is among them, since the year's list hasn't those.
- Nothing whose date has passed. When both tellings of a big bill are due at once, it's told once, and both count as told.
- The rows are written down first, all of a round's in one transaction, without the time they were sent. Then `SendOnceAsync` is asked, by what was written down (one bill's id, date and telling, or a hash of them all), and
  the time is filled in. After a stop between the two, the next round hands over the same notice, which Foyer sends once. So nothing is told twice or lost, whatever has been paid or come up meanwhile.
- Someone let out and in again gets one notice, of what is still to come.
- A likely bill that is then added isn't told of again for the same telling: its last payment is the one the likely one went by, and their dates are within 14 days.
- Someone who hasn't opened Prospera yet, so has no person in it, isn't told.

**Told again.** What was taken back and holds again (a skip undone, a wrong payment unlinked) is told again while it's ahead. Its row counts how many times (`again`), which is part of the occasion, so Foyer doesn't take it for the one it sent.

**Taken back.** A round withdraws a notice once everything in it is paid, skipped, ended, dismissed or past; "past" is a day after its date, for whoever is furthest behind. It's withdrawn by its occasion too: a weekly
bill's skipped date goes though another date of it is still to come. Start again withdraws them all.

**Who.** `ListenersAsync` gives those let into Prospera: adults only, by the module. `IAttention` gets nothing new, as assistants can ask for it. `About` is `bill:` and an id, or `bills:` and a hash for several, `Occasion` the date and telling, or the hash, `Tag` the same as `About`: no words and no amounts. Not `AnyHour`: quiet hours hold it.

**When.** A worker looks every 5 minutes, where Prospera runs, and stops at once when nobody listens or Prospera is off. It works the household's bills out again only when a record, the date or a setting has changed (`HouseholdMoments`).
A person's day and 8:00 are by their own zone (`IZones.OfAsync(subject)`), a bill with a zone of its own by that date. From 8:00 to midnight there, so a day's telling comes later that day when nothing was running at 8:00. Failures are logged by kind only (`SafeFailures`), and one person's keeps nobody else from being told.

## Stored

One migration, `[CopiesFit(true)]`: `recurring_items.remind_days smallint null` (null by size, -1 never, 0 to 28; over the API an update that leaves it out keeps it, and -2 is by size again), and the table `bill_reminders`. The table is left out of the household's version (`HouseholdVersion.LeftOut`), since nothing worked out reads it and
a round mustn't have every forecast worked out again. Start again clears it with the rest.

## Tests

- Units: the finder over four years; size, days and tellings; words; the digest; the year's months; which payment may have been early; whose amount is last time's.
- Integration: last time from a payment and from before the first date; a first run with many bills tells once; a second round, a restart and two workers at once tell nothing more; paid, skipped and dismissed withdraw; a child, an assistant and somebody not let in hear nothing; amounts and names in no log, `About`, `Tag` or `Occasion`; each setting; put back and cleared; paid early, asked and linked, left at that, or asked late; taken back and told again; one person's failure. Four years of rows are quick, and read once for each change.
- Browser: the year ahead at phone and desktop width, and "Remind us" on a bill.
