# ADR-0010: The shared calendar

27 December 2026. Built: Microsoft 365 in, and the parts' own dates.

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
- **Read every 15 minutes**, from a week back to three months ahead, and straight away after a choice. When it can't be read the last copy stays and the page says how old it is.
- **Times are kept in UTC** and shown by the home's clock. All-day events are kept as days, so they don't move with the time zone.

## What follows

- The page isn't kept on a device. If it ever is, or goes out as a feed, parts that keep nothing on a device (`KeepsNothing`) are left out.
- Foyer copies what's shared into its database, so the page is quick and works when Microsoft doesn't.
- Assistants can't see the calendar yet: no tool names its API. It needs a yes of its own first.
- Next: calendars by subscription address (Google, Apple, school), the way out to phones, and what the parts offer from what's on.
