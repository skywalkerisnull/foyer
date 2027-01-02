# ADR-0030: What's due, and what a phone does

2 January 2027. Sections 1 and 2 accepted, and built before ADR-0028's. The rest is proposed. None of it is built yet. How, and in which steps, is in [the design](../design/due-and-sync.md).

Changes how the jobs of [ADR-0004](0004-notifications-are-foyers.md), [ADR-0010](0010-the-shared-calendar.md) and [ADR-0018](0018-one-service-for-notifications.md) are woken, not what they say or to whom. Adds two calls beside those of [ADR-0002](0002-every-part-has-a-whole-api.md) and [ADR-0003](0003-offline-and-new-builds-are-the-shells.md).

## Context

Foyer should cost next to nothing while nobody is using it. A host that bills by use calls a container idle when it has no request, uses less than 0.01 of a processor and receives less than 1,000 bytes a second, all three at once.

Foyer isn't idle by that, with nobody there and one made-up home. Measured 2 January 2027:

| At rest | Foyer | Counts as idle |
|---|---|---|
| Processor | 0.0114 | under 0.01 |
| Received, all of it from the database | 3,242 bytes a second | under 1,000 |
| Statements to the database | 11 a second | |

Measured the same day for [ADR-0028](0028-homes-kept-apart.md), in other conditions, it was 0.024 of a processor and 3,400 bytes: over the line both times.

Twenty-six jobs each wake on a timer and look whether there's something to do. There almost never is. With more homes it would grow with each one.

## Decision

### 1. Each job says when it next has something to do

This is section 6 of ADR-0028 (homes kept apart), worked out. The two are one design and one table.

- **One table, `home.due`: a row for each home and each job, with the time it's next due.** Not a row for each reminder: the job still works out its reminders from the records, as now, so there's no second copy of them to go wrong.
- **One loop in place of the timers.** It asks one question for every home, *which jobs are due?*, runs those, and sleeps until the next time it was given, and never more than 30 seconds.
- **A job answers with its next time.** The same line of code that asks "is this due?" notes the earliest that isn't yet, so a job can't test a time and forget to say it.
- **Any change makes the jobs that could depend on it due at once.** The shell does that in one place, for every form and call that changes something. A part has nothing to remember.
- **And every job looks once an hour anyway, for a home that was used in the last day.** That's the full check that puts a wrong time right. A home nobody opens isn't looked at until something is due: nothing there has changed.
- **Sent once stays as it is:** `home.notifications_sent` is claimed first. One gap in it is closed: a reminder claimed just as the container stopped is never pushed today.

### 2. The clockwork goes quiet when nobody's there

Every container asks for changed settings every two seconds and who may open what each second, and says it's running every five. After a minute without a request, the first two are asked every 30 seconds, and **the first request after that asks before it's answered**. So a right taken away still counts in a second or two. Running is said every 30 seconds.

### 3. The container isn't stopped

Not now. Stopping it altogether needs a queue outside Foyer to wake it, and then a cooking timer would be late by up to half a minute for the host to look, and by the time Foyer takes to start: 12 seconds here, on a fast machine. That's too late for "the rice is done", and each person who opens Foyer first would wait as long. At the idle rate there's little left to save. If it's ever wanted, for homes nobody uses, the earliest time in `home.due` is exactly what such a queue would be given, and nothing else here would change.

### 4. Two calls for phones, as small as will do

- **`GET /v1/start`:** who's asking, their homes, the parts they may open and what they may do there, how many things are waiting, this build, and what to save for offline, each part asked for its own. It takes the place of up to five requests. Asked again with the marks it gave, it leaves out what hasn't changed.
- **`POST /v1/changes`:** what waited on a phone, in order, in one call, each done once and with an answer of its own. Foyer posts each form to itself as the phone does today, so there's one set of rules. A form sent without script is posted as now.

### 5. A phone does no more by itself until there's an app

An installed web app can't set a notification for later, on an iPhone or on Android: the only proposal never left its trial. Nothing of a web app can be relied on to run while it's closed but the push it's sent. **So the server sends every reminder.** When there's a [phone app](../design/phone-app.md), it holds its own timers and the server still sends its own: whichever comes second says nothing. The server never has to know what a phone holds, so a phone that's off, old or wrong can't cost anybody a reminder.

## What was considered

| | Why not |
|---|---|
| A row for each reminder, written when a plan changes | A reminder's time hangs on the serve time, who cooks, who eats, the weight, the recipe's steps, each person's lead, the zone. Each would have to rewrite the rows, and one forgotten is a reminder lost |
| A scheduler from a library, or a queue | Another thing to run or learn, for one table and one loop |
| The database telling Foyer of changes (`LISTEN`) | It needs a connection held open and kept alive. One small question each 30 seconds costs no more |
| Only slowing today's timers to their longest | Measured: a quarter of the questions, but still 0.0107 of a processor and 1,919 bytes a second, and a kitchen timer told two minutes late |
| Batching the API's own calls in `/v1/changes` | The web app's changes are forms. It can be added for an app that needs it |

## Consequences

- Reminders come nearer their time than now: at it, not up to 30 seconds after.
- A new job is an `IDueWork`, not a `BackgroundService`. A test fails on a new one of those outside a short list.
- Something that changes records without a request (a bank's payments, a new forecast) has to say so itself. Those are few and listed, and the hourly look catches one forgotten.
- With parts in containers of their own, one may hear of a change made in another up to 30 seconds later; today it's 5. It's a setting.
- **Homes kept apart (ADR-0028)** finds one loop that opens a home before it runs its job, where today it would find twenty-six jobs. So its step 4 is done first, as steps 1 to 4 here, and the two calls after it.
- No assistant gets a tool for either. `GetStart` has nothing the other tools lack, and `SendChanges` would go round the person being asked first. Both are on the list of methods without a tool, with that as the reason, and refuse an assistant's token.

**We'd think again** if homes grow so many that hourly looks are the load, or if a host's idle rate stops being worth it.
