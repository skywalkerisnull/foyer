# What's due, and two calls for phones

**Steps 1 to 4 agreed, and built first.** 2 January 2027. The rest is planned, not started. The decisions and why are in [ADR-0030](../adr/0030-what-is-due-and-what-a-phone-does.md).

- [What it costs at rest](#what-it-costs-at-rest)
- [The due times](#the-due-times)
- [Each job](#each-job)
- [Never lost, late or twice](#never-lost-late-or-twice)
- [Quiet when nobody's there](#quiet-when-nobodys-there)
- [The start call](#the-start-call)
- [The changes call](#the-changes-call)
- [What a phone can do by itself](#what-a-phone-can-do-by-itself)
- [The steps](#the-steps)
- [Later](#later)
- [Left out](#left-out)
- [Sources](#sources)

## What it costs at rest

Measured 2 January 2027 on one computer: Foyer's own image from `main` with every part in one container, PostgreSQL 17, `tools/Foyer.MadeUp`'s household, and nobody signed in. They had no network but each other. No sensor, calendar, bank or phone was connected, so a real home does somewhat more.

| | Now | Every timer as slow as its setting allows | After, estimated |
|---|---|---|---|
| Processor, Foyer | 0.0114 | 0.0107 | about 0.003 |
| Processor, database | 0.0065 | 0.0037 | under 0.001 |
| Received by Foyer | 3,242 B/s | 1,919 B/s | under 100 B/s |
| Statements a second | 11 | 3.7 | under 0.5 |
| Memory of its own | 420 MB | 290 MB, started ten minutes before | the same |

- **Nearly half of today's statements are the shell** asking about settings and parts and saying it's running, with the `BEGIN`, `ROLLBACK` and `DISCARD ALL` round each.
- **The processor goes on Mise.** With the slowest timers, Foyer with Mise alone used 0.0105, with Feeding alone 0.0029 and with Tablinum alone 0.0034. One look for Mise's reminders is some 150 statements and plans each coming meal *(worked out from the difference between those, not seen by itself)*. So fewer and smaller questions aren't enough: **it has to look less often, and that needs the due times.**
- **.NET doing nothing isn't the limit.** The smallest seen, 0.003, still had its first minutes' compiling and 1.4 statements a second in it.
- These are short measurements (80 seconds to nine minutes) on a busy computer. Take them as sizes, not as figures to hold a build to.

The estimate is what's left: the smallest seen, one question each 30 seconds about what's due, one about settings, one about parts and one beat, and each job once an hour.

The host's other rule is that no request is under way. A page with a live connection (cook mode, Feeding's pages, the camera) most likely counts as one for as long as it's open *(inferred: the host's page doesn't say)*. That's somebody being there, so it's left alone.

## The due times

```
home.due
  household_id   uuid         whose; empty for the installation's own work
  part, job      text         "mise", "reminders"
  at             timestamptz  when it's next due
  taken_until    timestamptz  while a container has it
  turn           bigint       goes up whenever anything touches the row
  failures       int
  one row for each household_id, part and job; index (at)
```

Nothing in it says what's due, only which job has something to do and when. It's the installation's list, not a home's: with homes kept apart the loop has to read it across all of them, and it holds no record of anybody's.

**A job** is this, in place of a `BackgroundService` with a timer:

```csharp
public interface IDueWork
{
    string Part { get; }                                      // "mise"
    string Name { get; }                                      // "reminders"
    Task RunAsync(Moments moments, CancellationToken ct);     // for the home it's opened in
}
```

**`Moments` is what a job asks about time**, and how its next time is known:

```csharp
if (!moments.IsDue(at, goodFor)) continue;   // true when it's time and not too late; otherwise notes `at`, if it's still to come
moments.LookAgainAt(horizon);                // for what was only asked of the database up to then
```

The rounds ask `IsDue(due, now, grace)` already, in Mise's words or their own. They keep their queries and rules, and change that line. A query that only fetches what's due by now ("timers that have ended") must fetch what's coming too, or there's nothing to note: those are changed with it, and the tests below find any that were missed.

**The loop**, one in each container, for the jobs of the parts that run there:

1. Take the ten longest due, for every home at once, for two minutes, and ask when the next one is. It uses `ForUpdateSkippingHeld` (ADR-0021), so two containers never take the same and no SQL is written by hand. Nothing stays locked while the work is done.
2. Open that home and run the job. Four at once at most, and one home never waits for another's.
3. A job that takes longer (a bank) has its two minutes renewed while it goes on. One that overruns its own limit is stopped.
4. Put its next time where `turn` is still what it was when it was taken. If somebody changed something meanwhile it isn't, and the job runs again at once. For a home used in the last day the next time is an hour from now at most.
5. Sleep until the next time, or 30 seconds, or until something in this container touches a row.

A job that fails is tried again after a minute, then two, up to fifteen, and logged. A container that dies in the middle leaves a row that another may take after two minutes; starting makes every job of its parts due at once, which is also how a new build's rules are taken up.

**What touches the rows.** One piece of middleware, where the work is done and not where it's passed on (as `SentChanges` does it), for every request that isn't a read:

- to a part: that part's jobs, for that home;
- to the shell: every job of that home, since it holds the settings, people, rights, zone and lead times.

This needs nothing of [ADR-0028](../adr/0028-homes-kept-apart.md)'s. Once that has its one way to the database, every save can do it there, and what has no request is covered as well.

It's done twice. Before the request, `at` comes forward to a minute from now: if the container dies after saving and before it can say so, the job still looks. After it, `at` is now. A look too many costs a few queries.

What changes records without a request says so itself: the bank's payments and the links made from them (`prospera.bills`), a new forecast (`potager.reminders`), a move that was switched (every job), and what a notification held back in quiet hours (`foyer.after-quiet`).

## Each job

**Due** is at a time somebody or something set. **Regular** is fetching or asking. **Tidy** is clearing up, and could wait a day without harm.

| Job | Today | Kind | Its next time, and what changes it |
|---|---|---|---|
| Mise: start cooking, and nearly time to | 30 s | Due | The serve time, worked back through the plan: recipe, weight, doneness, who's eating, dishes, cooks; each person's minutes ahead; the zone |
| Mise: what's done on an earlier day, and resting | with it | Due | As above, and each person's time for it |
| Mise: thaw | with it | Due | The day it's cooked, each person's days ahead and time of day, the zone |
| Mise: timers and heat | with it | Due | A timer set, paused, changed or stopped; the session's plan |
| Potager: frost | 1 min | Due | The time each person chose, for that night. **Touched by each forecast too:** called off and back on are told at once |
| Potager: a box to fill | with it | Due | Each person's time; levels, rain and heat, so each forecast |
| Potager: a time to spray | with it | Due | Each forecast while somebody's waiting, and the next time of day the rule could say yes: the next hour at most |
| Potager: ready, sowing, chores | with it | Due | Each person's days ahead and time of day; the planting, harvest, spraying or chore |
| Tablinum: jobs, visits, batteries, buying, bins | 1 min | Due | The day it's due, whose it is, each person's lead, holidays for bins; for buying, when the allowed hours begin |
| Prospera: bills | 5 min | Due | The bill's day, each person's lead, a payment that arrives and settles it |
| Foyer: after quiet hours | 1 min | Due | The end of that person's quiet hours, if anything was held; the setting; the zone their phone is in |
| Foyer: notices taken off | 1 min | Due | The earliest `Until`. It's a promise about people's words, so it's kept to the minute |
| Foyer: telling a part what was pressed | 5 s | Due | At once, or `next_at` when it's being tried again |
| Medicine times, when Feeding has them | none yet | Due | The dose, the child's own limits, the zone. Nothing more to build here |
| Weather | 10 s | Regular | `next_fetch_at`, as now. Looking ahead for a move: its day |
| Family calendars | 30 s | Regular | The earliest connection's next reading, 15 minutes |
| Calendars from the web | 1 min | Regular | The same, hourly |
| Prospera: bank feeds | 5 min | Regular | `FeedTurns`, and at once when somebody asks |
| Prospera: links after an import | 5 min | Regular | Nothing unless an import was cut off; then its next try |
| Feeding: the room's sensor | its setting | Regular | That setting. No row when no sensor is connected |
| Feeding: camera source, and who's watching | 5 s, 30 s | Regular | Stays a timer, in memory, **but only while there's a camera** |
| Feeding: listening for changes | 30 s | Keep-alive | Stays: one `SELECT 1` on a connection that's open |
| Settings, parts, and saying it runs | 2, 1, 5 s | Keep-alive | [Below](#quiet-when-nobodys-there) |
| Files: is the store there | 1 min | Regular | Every ten minutes while somebody's there, for the Running Foyer page, and as that page opens |
| Parts that still have to change over in a move | 30 s | Regular | Only while there's a move |
| Files, old sent rows, sent changes, cook help, drafts, kept copies, assistant calls, sent forms | 10 min to 6 h | Tidy | One job for each part, once a night after a day the home was used, and monthly otherwise (ADR-0028). The two that must run though Prospera is off still do |

Weather, calendars and banks aren't fetched by the clock for a home nobody opens, but when somebody looks or a reminder needs them. That's ADR-0028's to say when, and is left for it: here they only move into the loop.

Mise's news of the plan ("Sam suggested tacos") is sent as it happens from memory and costs nothing at rest. It's left as it is.

**Time zones and daylight saving.** A time of day is turned into a moment for its own date by the same functions as now, so it's right on the day the clocks change. Changing the zone is a change in the shell, so every job looks again. What was already sent is remembered by the clock on the wall, as now, and isn't said twice.

## Never lost, late or twice

| What could go wrong | What happens |
|---|---|
| Something changed and no row was touched | The hourly look. Reminders worth less than an hour (a timer) depend on the touch, and a timer can only be set by a request |
| A job gives the wrong next time | It can't leave out a time it tested. A query that was too narrow is found by the tests, and in step 3 by running both |
| The container stops | Starting makes everything due. What's late is still sent for as long as it's worth it, as now |
| Two containers run the same job | Only one can take the row. If a slow one is overtaken after two minutes, `notifications_sent` still lets each reminder go once |
| **It stops between claiming a reminder and pushing it** | Today that push is lost. `notifications_sent` gets `pushed_at`, and a row without one, a minute old, counts as not sent. The worst is the same notice pushed twice, and the second takes the first's place on the phone, having the same tag |
| The push service is down | As now |
| The database is down | Nothing is sent. The loop tries again each 30 seconds |
| A phone is off | The push service keeps it for as long as it's worth (`GoodFor`), as now |

**Tests.**

- **The same notices as before.** A made-up home, a clock that's moved a minute at a time over a fortnight that has the clocks changing in it, and changes made at random. The old way (look each minute) and the new must send the same notices, none later. It runs for each part.
- A change made while the job runs, two containers, and a container killed at each step of the loop.
- **How much is asked at rest:** Foyer with nobody there for two minutes, and the statements counted. It fails above a number that's brought down with each step.
- No new `BackgroundService` outside a short list.

## Quiet when nobody's there

- After a minute without a request, a container asks about settings and about parts every 30 seconds, not every two and every one.
- **The first request after that asks both before it's answered.** Nobody is ever shown anything by rights or settings that are more than a second or two old, as now.
- Jobs already ask for the settings before they send.
- An open live connection is somebody being there. A health check isn't.
- Running is said every 30 seconds and a part is taken to have stopped after 75, where it was 5 and 15. Both are settings already. One that's stopped properly says so at once, and a page that can't reach a part says that by itself.

## The start call

`GET /v1/start`, in `proto/foyer/home/v1/start.proto`.

```proto
service StartService {
  // What an app needs as it opens. Anyone who's signed in; each is told only what they may open.
  rpc GetStart(GetStartRequest) returns (GetStartResponse) { option (google.api.http) = {get: "/v1/start"}; }
}
message GetStartRequest {
  // The marks an earlier answer gave. What still has the same mark is left out of this one.
  repeated string have = 1;
}
message GetStartResponse {
  string build = 1;
  Me me = 2;                    // as GetMe
  repeated Home homes = 3;      // id, name, which one this is about
  repeated StartPart parts = 4; // those they may open: id, name, what they may do there
  int32 waiting = 5;            // how many things need a look
  repeated PartSaves saves = 6; // for each part: pages and their stamps, as /{part}/offline/data gives now
  repeated string marks = 7;    // one for each of me, homes, parts, waiting and each part's saves
  repeated string unchanged = 8;
  repeated string unavailable_parts = 9;
}
```

- **Made by asking each part.** `IStart` in `Foyer.Shared` beside `IAttention`, asked in the same way in the container or out of it. What answers `/{part}/offline/data` today becomes its `IStart`. The shell knows no part by name.
- **Only what has changed:** everything is worked out again and what has the same mark left out. It saves sending, not working out, and needs no record of changes. It can't be wrong, as a list of changes could.
- A part that doesn't answer is named, and what the phone has of it is kept.
- Prospera gives no pages to save (`KeepsNothing`) and no figures. That stays until money on phones is designed ([Later](#later)).
- `js/sw.js` asks this in place of `/` for who's signed in and each part's data, then fetches the pages that changed as now. The old addresses stay for two builds, for a worker that hasn't been replaced yet.

## The changes call

`POST /v1/changes`, in `proto/foyer/home/v1/changes.proto`.

```proto
message SendChangesRequest { repeated Change changes = 1; }  // in order, 50 at most
message Change {
  string id = 1;                                // as X-Foyer-Change
  google.protobuf.Timestamp made_at = 2;        // as X-Foyer-Made
  string path = 3;                              // the form's address, in Foyer
  repeated Field fields = 4;                    // no files
}
message SendChangesResponse { repeated Answer answers = 1; }  // one for each, in order
message Answer {
  string id = 1;
  Outcome outcome = 2;
  string why = 3;       // in words, when it was refused
  string open = 4;      // the page to put it right on
}
```

| Outcome | When | The phone |
|---|---|---|
| `DONE` | It was done now, or had been already | Forgets it |
| `REFUSED` | It no longer fits: the meal is gone, the part is closed to them, the records were replaced, somebody else did it | Keeps it among what couldn't be done, with why and the way to the page, as now. The next ones are still tried |
| `AGAIN` | Foyer or a part didn't answer, or is busy | Keeps it, and stops there |
| `NOT_TRIED` | It came after an `AGAIN`, or 20 seconds had gone | Keeps it |

- **Each is posted to Foyer by Foyer**, over its own address as its pages ask its own API, with the caller's sign-in, the change's id and when it was made. So each form's own rules, rights, antiforgery check, once-only and `BeforeReplaced` hold as they do today, and nothing is written twice. What `js/offline.js` reads from the address it's sent back to (`error=`, `to=`, `said=`) is read there instead.
- Only a form's address in Foyer: not `/v1`, not a hub, not signing in or out, not this one. Something that asks who you are again ([ADR-0029](../adr/0029-foyers-own-accounts.md)) is refused with that as the reason.
- Nothing is merged. Two people changing the same thing offline is settled as now: by the form, or the last one in.
- All of them are one person's. A different sign-in from the one that made them is refused whole.
- Lost answers are harmless: the same changes sent again answer `DONE`.
- A change goes singly, as now, when there's only one. With a build that doesn't know the call, all do.

What it gains for the web app is small: several changes in one visit on a poor connection. The app gains more, as it may have only seconds to send them.

## What a phone can do by itself

With the app closed. Looked up 2 January 2027, not tried on a phone.

| | Web app on an iPhone | Web app on Android | An app of our own |
|---|---|---|---|
| Show a notification at a set time | No | No. Notification Triggers were tried in Chrome from 2019 and never shipped | Yes, both. iPhone: 64 waiting at most. Android: exact times need a permission that isn't given by default from Android 14, and are lost at a restart until the app sets them again |
| Ring like an alarm | No | No | iPhone from iOS 26 (AlarmKit), through silent and focus; Android yes |
| Send what waited, once connected | No. WebKit is against it | Yes, Chrome and Samsung (Background Sync) | Yes, when the system gives it time |
| Fetch now and then | No | Installed, in Chrome: no oftener than the browser likes, by how much it's used | When the system likes |
| Be woken silently by the server | No: each push must show something, and after three that don't the phone is dropped | The same is asked | iPhone: two or three an hour at most, and not promised. Android: similar |

**So the server sends them all.** When an app holds a timer as well, both use the same id, and whichever comes second says nothing. If that phone is off, old, or hasn't heard the plan changed, the server's still comes, and a timer of the app's that's out of date says what it was set for and when, as [the app's plan](phone-app.md) has it. A server that left a reminder out because a phone said it had it would have to trust that phone. It would save one push.

## The steps

Each is worth having by itself. Nothing here is removed from the database, so any can be taken back.

| | What | Before, with or after homes kept apart |
|---|---|---|
| 1 | **Quiet when nobody's there**, and the test that counts statements at rest | Before. Small: half the statements. Part of their step 4 |
| 2 | **`home.due`, the loop, `Moments`**, the touch, and the shell's own jobs | Before. The same |
| 3 | **Mise's reminders.** First a week at home with both: the old timer still sends, and logs whenever it finds something the new one hadn't. Then the timer goes | Before. The same. **This is the one that brings it under the line** |
| 4 | **Potager's, Tablinum's and Prospera's**, and Feeding's camera left alone when there's none. The settings for how often to look go: `mise.notices_look` and its like | Before. The same |
| 5 | **No push lost** (`pushed_at`) | Any time. It's a fault now, so it could go first |
| | *Homes kept apart, from its step 1* | |
| 6 | **The start call**, and the worker using it | After, or `homes` and the rights would be done twice |
| 7 | **The changes call**, and `offline.js` using it | After. It could wait for the phone app |

**Steps 1 to 4 are step 4 of [keeping homes apart](homes-apart.md)**, built here and not twice. They go before its step 1:

- There's one home, and `home.households` has its id already. The loop opens it in one place, which their step 2 then fills in.
- It's worth having at once, for the home there is, while their steps 2 and 3 show nobody anything.
- Their step 2 then has one loop to give a home to, and not twenty-six jobs.

Once there's one way to the database (their step 3), the touch moves to where a save is.

## Later

**Money kept on phones, encrypted.** Wanted, and next after this. It reverses ADR-0003's and `CLAUDE.md`'s "never kept on a phone", and needs an ADR of its own; until then `ModuleInfo.KeepsNothing` stands. What's known:

- **A key only a face, fingerprint or PIN gives back** is possible in a web app: a passkey's PRF extension. iPhones have it from iOS 18 (18.4 to be safe), Android in Chrome and Samsung's browser with Google's password manager. Tried in Chromium with a stand-in passkey and the server gone: the kept page opened, the passkey gave the key and the record was read; unverified, it was refused. **Not tried on a real phone**, and passkeys in Google's manager on a computer go through its servers, so may not open anything offline.
- On a phone without it, keep nothing. A short PIN can be guessed from a copy.
- The worker's saved pages can be read by anyone with the phone's files. So it would keep the API's answers, sealed, with their figures already worked out by the server, and a few pages drawn from them: balances, budget, bills due, some months of payments.
- It doesn't help against an unlocked phone in someone's hand, or a script running in the page.

**Considered, and not planned:**

| Idea | What's known | What it would cost |
|---|---|---|
| **A sealed vault for each home**, that the server can't read | How 1Password and Bitwarden do it: a random key for the vault, wrapped for each member's key pair, which is itself wrapped by what unlocks it; every device has the whole sealed copy, and the server passes on what's newer. An iPhone that clears its storage loses nothing. Bitwarden is read-only offline. In both, taking someone out doesn't change the shared key. Both warn, or show, that a web version is only as safe as the server that sends it | Recovery that doesn't depend on us, adding and ending devices, and a review from outside. Months, not weeks |
| **Health records only on phones** | Feeding's pages, sums, charts, files, search and Lumen are all worked out on the server: some 21,000 lines in the module, and dose limits in its core. Mise's allergy warnings are too. A dose warning on a phone that hasn't heard of the other parent's dose is a guess, as it says offline today | Writing most of Feeding a second time, for the browser. Backups and export by the family alone |
| **Sealed reminders**: an id, a time, and words only the phone can open | It works in Chromium: the worker opened sealed words with a key that can't be copied out, and showed "Something is due in Foyer" when it couldn't. Apple's declarative push has that fallback built in. Whether a locked iPhone can is not tried. The server still learns when and how often, and regular times through the night say "baby" by themselves | Quiet hours, choices and the bell's list would move to the phone. Useful only with the vault |

Nothing is put in now for any of these. Two things leave room for them at no cost: `home.due` says nothing of what's due, and the start call gives each part's pages with a mark and doesn't look inside them.

## Left out

- The next days' reminders in the start call, and settings such as how long to wait: nothing would use them until there's an app. Both can be added to it.
- API calls in the changes call: the same.
- Android's Background Sync for what waits: the outbox would have to move to another store, for half the phones.
- Messages from the database, a scheduler from a library, a queue, and stopping the container.
- A lighter Feeding: its live pages are what they are for.

## Sources

Read 2 January 2027:

- A container host's pages on billing (updated 25 March 2026) and scaling (20 May 2026): what it calls idle; queues looked at every 30 seconds, 300 seconds before stopping. A hosted queue's page on message sequencing: a message can be set for a time and cancelled, and when it then arrives isn't promised to the second
- MDN's compatibility data 8.1.14 (17 December 2026): Background Sync, Periodic Background Sync, push, PRF. It has PRF in Safari 18 for making a passkey and none for using one; WebKit's own notes for Safari 18.0 say it has the extension
- Chrome Platform Status, Notification Triggers: behind a flag, last changed September 2022. Chrome's pages on it and on periodic sync
- WebKit: *Meet Declarative Web Push*; the change "Enforce silent push quota"; the 2019 answer on periodic sync (found by search, not read whole); *Updates to Storage Policy*
- Apple: AlarmKit, *Scheduling a notification locally*, *Pushing background updates to your app*. The 64 is from Apple's engineers on its forum, not its documentation
- Android: *Schedule alarms*
- 1Password, *Security Design* (the copy its site gave was made 10 December 2024). Bitwarden, *Security White Paper*, *Log in with passkeys*, *Using Bitwarden offline*
- Corbado on PRF (29 December 2026), for which phones have it

Not looked up, from general knowledge: that a live connection counts as a request under way; Android's limits on silent messages.

Measured and tried on this date, and not kept: the made-up home at rest, and the passkey and the sealed notice in Chromium 160.
