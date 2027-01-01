# ADR-0010: The shared calendar

27 December 2026. Built: Microsoft 365 in, the parts' own dates, and since 28 December calendars by their address on the web.

## Context

Meals, bills and jobs belong beside appointments, school and work, in one place. Appointments can be medical, and everyone in the house can open the page.

## Decision

- **It gathers and never changes anything.** A part adds its dates with `IDates`, asked for as the person looking, so its own rules decide what they see. People's calendars are
  read from Microsoft Graph, read only. What comes round every few days, like watering, stays on its part's own list.
- **The owner's choice is applied when it's read.** Each calendar is shared in full, as "busy" or not at all, and starts as "busy". For "busy", Graph is asked for times only; what
  isn't shared is never asked for, so it's in no table, log or backup. That holds for the owner's own view as well: they see what the family sees.
- **Marked private, personal or confidential in Outlook, it stays "busy"** even in a calendar shared in full.
- **Only their own.** Outlook also lists calendars other people have shared with someone. Those are left out, told by their owner's address against the main calendar's: each person
  shares their own, from their own account. When it can't be told, a calendar starts as not shared.
- **Sharing less takes effect at once.** What was kept is deleted before anything is read again, and a copy begun under the old choice is thrown away. Disconnecting, or no longer being let in to Foyer, deletes it all, the choices too. The nightly backups still hold
  what was shared when they were made, until they're replaced.
- **Read every 15 minutes**, from six weeks back to three months ahead (a week back until the month view came), and straight away after a choice. When it can't be read the last copy stays and the page says how old it is.
- **Times are kept in UTC** and shown by the home's clock. All-day events are kept as days, so they don't move with the time zone.

- **Google Calendar, by the same rules** (1 January 2027). "Theirs" is their main calendar and those Google says they own the data of; private and confidential stay "busy";
  declined and cancelled events are left out. Their source ids begin `google:`, which tells the two services' apart without a column. When Google says to slow down, the
  connection is left alone for longer each time.

- **"Busy" says why to its owner, and to nobody else** (1 January 2027): by their choice, with a link to change it, or marked private where it's kept. Connecting a service
  lands on that choice, and what a new calendar starts as is each person's setting, "Only when I'm busy" unless they say otherwise.

### Calendars by their address

A school, a club, Google and Apple give a calendar an address on the web (iCalendar), and Foyer reads it. Anyone may add their own, ten at most.

- **The address is a secret.** For many of these calendars, whoever has it can read them. It's kept encrypted, and it's never given back, shown, logged or traced. A refused one isn't put in the page's own
  address either.
- **They're asked how much to share as they add it**, and "Everything" comes first: it's mostly the school's. Shared as "busy", only times are kept, though the whole file has to be fetched to find them.
- **Fetched from the internet only**, over https, up to 5 MB, every hour. An address inside the home is refused, wherever it was redirected from.
- **It's somebody else's file, so nothing in it is trusted.** Each event is read on its own: one that's wrong is left out and the rest are kept. What repeats by the second or minute is refused, and so is more than
  3,000 dates or 5 seconds' work. Half a file is refused whole, or the rest would look called off.
- **A time with no zone goes by the calendar's**, or else the home's. A zone with a name of its own goes by the file's rules for it.
- **An entry shows the calendar's name**, not whoever added it. Marked private or confidential, it's only "busy".
- **Read with Ical.Net** (MIT). Working out what repeats, with its exceptions and time zones, isn't worth writing again.

### A month, a week and a list

28 December 2026. Built.

- **Three views in one address**, `/calendar?view=month&first=2026-12-01&day=2026-12-18`, so Back and a link work. Month to begin with; the last one chosen is kept in a cookie on the device. An old `?from=` is
  still the list.
- **A month is a table and a week is lists by day**, drawn on the server. On a phone each day has marks, how many are on in words, and the day tapped in full under them.
- **Where things go is worked out in `Calendar/CalendarGrid`**, which knows nothing of what they are: bars split where the week ends, things at one time side by side, one over midnight in both days, and by the
  clock on the wall when the clocks change.
- **This month is read whole.** Its grid can begin 36 days back, so calendars are read from 45. That keeps up to half as many appointments again, still only what's shared. The most read of one calendar went up as much. A day
  that isn't read is striped and says so: it never looks free. Every calendar from the web is read again as Foyer starts, so a version that reads more has it at once.
- **An empty day is only free when everything was read.** With a part not answering, a calendar never read, or a copy too old to reach it, it says "Nothing on that could be read" (`unread_days`). How far a copy
  reaches goes by when it was read. One from before Foyer last started may be an older version's, so it counts as going back 7 days until it's read again.
- **Choosing a day fetches that day alone** (`/calendar/day`), so a slow part never empties the month. A week has its seven days already.
- **A week shows 7 am to 9 pm**, and further when something is on or it is later than that. The rest is a press away. Nothing is left out unsaid.
- **What a calendar's own entry opens is on the page already** (a popover): who, when and where, as shared. There's no page for one, so no new address says anything of it.
- **Weeks start on the day the household chooses** (`home.week_starts`, Monday to begin with; `IWeeks` for any part), or the one a person chose for themselves. Mise's plan and Prospera's budgets keep weeks of their own.
- **People's calendars and how they're shared have a page of their own**, `/calendar/calendars`.

### What shows is each person's choice

1 January 2027. Built.

- **Every part with dates has a switch of its own**, on `/calendar/shows`, and the home has no say in it. A part says what it puts there (`ModuleInfo.Calendar`), and Foyer makes the setting, `{part}.on_calendar`.
- **A part may name kinds**, each with a setting of its own and what it starts as. An entry says which it is (`DatedItem.Kinds`) and shows while all of them are on. Bins are a kind of Tablinum's.
- **Nothing hidden is fetched or sent.** A part that's off isn't asked, so it isn't said to be missing when it's stopped. The front says which kinds are off as it asks, so a change holds at once in a part's own container too.
- **Only the calendar goes by it.** Around the house asks the same parts for the same dates and isn't told. Nor are reminders, Needs a look, search or a part's own pages.
- **Prospera's money in and transfers start off**, for everyone: what matters on a calendar is what's to be paid. Bills show, and stay on their day once they're paid.
- **Which bills, by category, is Prospera's own page**, linked from the switch, so Foyer knows nothing of categories. What's hidden is kept and not what shows (`calendar_hidden_categories`), so a new category is seen until
  someone says otherwise.

## What follows

- The page isn't kept on a device. If it ever is, or goes out as a feed, parts that keep nothing on a device (`KeepsNothing`) are left out.
- Foyer copies what's shared into its database, so the page is quick and works when Microsoft doesn't.
- Assistants can't see the calendar yet: no tool names its API. It needs a yes of its own first.
- Next: the way out to phones, and what the parts offer from what's on.
