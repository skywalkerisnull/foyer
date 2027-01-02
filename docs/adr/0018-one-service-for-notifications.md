# ADR-0018: One service for notifications

28 December 2026. **Accepted.** Extends ADR-0004.

## Context

Foyer has two halves that don't know each other. `INotifier` sends to phones and keeps nothing anyone can see. `IAttention` feeds the bell, and is asked live. So a thaw reminder
swiped away is gone, someone with no phone signed up is never told, and a part never learns that a person has dealt with something.

## Decision

### 1. Told, and waiting

A part has two ways to say something, and they stay different:

- **Waiting** (`IAttention`): true until it's done. Asked each time, so it's never out of date. Foyer stores nothing of it.
- **Told** (`INotifier`): something happened, or is about to. Foyer sends it to phones and now also **keeps it for the list**, as a *notice*.

`ListAttention` puts them together: one list, one count, for the bell, Home and `/attention`. **Something that must not be missed until it's done has to be waiting as well as told.** A notice alone goes when it's opened or its time passes.

### 2. When a notice is kept, and when it goes

- It's kept for each person it's sent to, **whether or not they have a phone signed up**. So `ListenersAsync` names everyone who can open the part, and Foyer decides about phones as it sends.
- It goes when that person clears it or opens it, when the part withdraws it, or when its time is up. A newer one with the same tag replaces it, as on the phone.
- `NotificationKind` gets an optional `ListedFor`. Without it a notice is listed for the kind's `GoodFor`, or an hour. A timer isn't worth delivering to a phone after 5 minutes but is worth listing for an hour.
- `ListedFor` of zero is for what's only news or is already shown: Mise's "Plan changes", Tablinum's "Something to buy" (it's waiting anyway) and an assistant's question. Those go to phones, as now, and aren't kept.
- **Nothing old turns up when this starts.** A part tells of what's due only within the time that kind is worth sending, and Foyer remembers what it has sent already. So the first round lists, for people with no phone or with the kind off, only what would still be sent now.

### 3. "Off" means off the phone

The switch on `/notifications` is about being interrupted. A kind that's off isn't sent to that person's phones and is still listed; the page will say so. Nothing is kept for someone who can't open the part, or when the feature the kind belongs to is off. Nor for someone who has never signed in, or whose latest sign-in had no role here: that sign-in also deletes what was kept for them, and what they'd been let in to.

**In quiet hours** (ADR-0019) a phone is left alone in the same way, by one rule. **A kind goes at any hour (`AnyHour`) when somebody set its time, somebody's waiting, or it's too late by morning; everything else waits and is told once.** So a meal's start, what to thaw for tonight's, a timer, a medicine, an assistant's question, a frost and the good time to spray that somebody asked to be told of go; a job that's due, something to pick and a change to the plan wait. What waits is marked as held in `home.notifications_sent`, whether or not its kind is listed, so nothing is lost. Once it isn't quiet for that person any more, because the hours ended, were turned off or were moved, the marks are taken off and one notification says how many there are still to see: not what they cleared or opened meanwhile, nor what was withdrawn. What was never on the list, or ran out of time there meanwhile, is named by its kind.

`Push:Enabled=false` is the same for the whole house: nothing is sent to any phone, and everything is still listed.

### 4. The same thing appears once

- `AttentionItem` and `Notice` can both give `About` ("job:4f…") and `Occasion` ("2026-12-28"). While a part has something waiting with an `About`, what it told people about that isn't listed beside it: the live one is current. **Once the live one is cleared, it stands only for the same occasion and for what was told before then.** So a dose cleared at 2 pm doesn't hide the one told of at 8, and doesn't uncover "tomorrow" from the day before.
- Where `About` is given, it and the occasion are what's cleared, instead of the path and title. **With the same occasion, clearing one therefore clears the other**, and a cleared live item doesn't uncover its notice.
- **What's said ahead of its day has an occasion of its own.** Otherwise whoever cleared "Clean the filter: due tomorrow" wouldn't see the job on the day.
- **What's worse late comes back once.** The occasion of a job, or of something ready to pick, changes the day after it was due and then stays put (`AttentionItem.When`). Someone who cleared it while it was due sees it once more when it's late. Never daily: that would be nagging. Prospera's payments that haven't come aren't on the list until they're late, so they have only the one.
- What was cleared is forgotten when neither the part's answer nor a kept notice has it any more.
- Clearing doesn't stop a phone reminder that's still to come. Someone who tidied their list this morning still hears at 2 pm.

### 5. Withdrawing

`INotifier.WithdrawAsync(module, about, occasion)` takes a notice off **everyone's** list, whoever did the job. Without an occasion it takes every one about that. Withdrawing what isn't there does nothing. A part calls it once its own change is saved, and looks again straight after telling people, for a job that was done just then.

**A change takes back what it makes untrue with itself** (added 2 January 2027). Withdrawing after the change was saved lost the notice's end when Foyer stopped in between: it stayed on everyone's list until its time was up. Now the change saves a row in `home.taken_back`, in its own transaction (`db.TakeBackAsync(part, about)`). Once that's committed the notice is withdrawn at once, and the row goes. What a stop leaves, the loop does within a minute or so. `WithdrawAsync` is for a part that has just told people and finds it's no longer so.

**Withdrawing never fails the change it follows.** That's saved already, and someone told it failed would do it again: two more minutes on a timer, a harvest picked twice. A failure is logged, and the notice goes when its time is up.

Mise withdraws a meal's thaw and start-by reminders when it's taken off the plan, skipped, cooked or started. Another day, serve time or roasting weight withdraws the start-by, which is told again at its new time; the thaw one goes only when the meal is put off, as one brought forward may still be frozen.

### 6. Telling the part

A part that wants to know registers one interface. Without it nothing happens.

```csharp
public interface IHearsBack
{
    string Module { get; }
    Task HeardAsync(HeardBack news, CancellationToken ct);
}

public sealed record HeardBack(Guid Id, string Subject, Did What, string? Kind, string About, string Occasion, DateTimeOffset At);
public enum Did { Cleared, ClearedWithAll, PutBack, Opened }
```

`Subject` is the person's sign-in, as `INotifier` uses. `Kind` is null for a live item. Only things with an `About` are told of, and "Opened" is only for notices: a live item's link is an ordinary link.

**How it gets there: a small stored queue, `home.heard_back`, which the part's own container empties.**

- The row is written in the same transaction as the press. The press never waits for a part, and never fails because of one.
- Every container already reads and writes `home` (ADR-0004: "a part in its own container needs nothing from the front"). It's the same whole or split.
- A container that wrote a row for a part it runs wakes its own reader at once. Otherwise a reader looks every 5 seconds. A container whose parts don't hear back has no reader, and nothing is written for a part that doesn't (`ModuleInfo.HearsBack`).
- A row is locked while it's handled and deleted afterwards. One that fails is tried again, further apart each time, for a day, then dropped. News of one thing for one person arrives in order. Each part has its own reader, so a slow one keeps no other waiting.
- **It can arrive twice**, if a container stops between the two. The part must do the same thing once: by `Id`, or because doing it again changes nothing.
- It's dropped if the part has closed to that person since.
- What an assistant or Lumen clears for someone isn't told. An assistant that may only look could otherwise stop a timer.

**Why not call the part over HTTP, as `PartsGateway` does?** That call carries the person's token. A part that's down would need trying again later, and Foyer never keeps a token (ADR-0006). Calling once and giving up loses news every time a container is replaced. The alternative, a token of the front's own, would be a new way in to every part. With the queue there's no address to protect: what can write the row is what can already write to `home`.

### 7. What a part may do when told

**Clearing means "I've seen it", never "it's done".** Told of a clear, a part never marks a job done, a medicine given or a payment made, and changes no record. It may stop bothering people.

`HeardBack` isn't permission either. A part does only what that person could do by hand.

**A part's own full list stays full.** `/prospera/attention` goes on listing what someone cleared from the bell: clearing is about Foyer's list. A part doesn't use `HeardBack` to hide things from its own.

### 8. The words are private

A notice can name a medicine or an amount.

- Title, body and path are stored encrypted with the keys the containers share, as an assistant's question is. The nightly backup holds them only in that form.
- **Without the keys** (a database restored somewhere else, or new keys) a notice can't be read. It's dropped without a word, and the rest of the bell is whole.
- They're deleted when the notice is opened or withdrawn, or its time is up (looked for every minute, by every container, so words don't stay because the front is down). A cleared one keeps its words until then, so it can be put back. Nothing is kept longer than a day unless the kind says so, and never more than seven.
- Only that person's own list ever has them. Each time, the part's rules are checked again: a notice from a part since closed to them isn't shown, and is deleted.
- Never in logs or telemetry. `home.heard_back` has ids and no words, so a part never puts words in `About` or `Occasion`. An empty `About`, or a control character in either, is refused.
- The Home that's saved for being offline leaves out notices from a part that keeps nothing on a device.
- **Assistants and Lumen aren't given notices.** A part can tell an assistant less than its person (Prospera tells it nothing), and kept words have already passed that point. They go on seeing what's live. So `OpenAttention` is the one method here with no tool.

### 9. The phone's own notification

- **It comes with its part's logo** (`assets/icons/part-<id>.png`, drawn by `scripts/part-logos.py`). iPhones, iPads and Safari show the Home Screen app's icon whatever is sent (WebKit bug 280162), so what goes to Apple's push service has the part's name before the title instead: "Mise · Pasta is done". The list under the bell has the plain title.
- **Swiping one away doesn't clear it in Foyer.** `notificationclose` isn't supported on iPhone: browser-compat-data has `safari_ios: false`, and WebKit bug 247978 is open. Chrome on Android has it (since 50), but clearing that works on one phone and not another is worse than none. I found nothing that says whether "Clear all" on Android sends it.
- **Clearing in Foyer closes it on a phone the next time Foyer is opened there**, and not before. The page asks the phone what it's showing (`getNotifications`), and closes those that are finished with. That needs no push. Closing it at once would need a silent one, and Safari revokes a subscription for those.
- **A notice whose stale copy could do harm is worded so that it's still true after someone else has acted.** The phone can go on showing it long after, and withdrawing takes it off the list, not off the phone. "Check it hasn't been given", never "not given yet".
- Closing it there is a nicety, and nothing relies on it. It's supported on iPhone from 16.4, but WebKit bug 258922 has reports of `close()` doing nothing on 17.1, and of a later fix that isn't confirmed.
- **Tapping one counts as opening it.** The service worker opens the page as it does now, and tells Foyer separately, so a tap with no connection still opens the saved page.

### 10. A page sent to a phone

Added 1 January 2027. An iPhone never opens a link in an app on its Home Screen, and a tapped notification does. So everyone's menu has "Send to my phone", for the page they're on.

- **It opens that very page**, path and query. `PageAddress` refuses anything that isn't a page of this Foyer's: another site, `//`, the API, a file, a piece of a page, signing in or out, and an address with a key or token in it. So does a page in a part the sender can't open.
- **It says "A page in Mise" and no more.** The page's own title could name a medicine or an account on a locked phone, or to someone who can't open that page. Nothing in it comes from the request.
- **To oneself it's always sent**, "off" and quiet hours or not: it was pressed a moment ago. With more than one device the sender chooses, and the one in their hand starts unticked.
- **To another adult of the home**, only one who may open the part, asked on the server. The page asks again as it's opened. It's a kind of Foyer's own (`home.page_sent`) that each person can have off, and it waits for their quiet hours. Whoever sent it isn't told which. Children are sent nothing, and may send to adults.
- **It's under the bell** in the page's part, for 3 days. Foyer's own pages are the first notices that belong to no part.
- `home.pages_sent` is how many one person may send in an hour. An assistant's count as its person's, and it asks first when it's to someone else.
- **A tap asks the open page to go there** (`foyer.open` in `js/foyer.js`), so something half typed or a cook under way is asked about, not lost. A page that doesn't answer in a second and a half is taken there, and when that fails a new window opens.

## Mise's kitchen timer, the first to use it

- The notice is about `timer:{id}`, and its occasion is when the timer ended.
- **Cleared on its own: the timer is dismissed**, which stops its alarm on every screen. Any member may already dismiss any timer, and it's no record of anything. It's checked under the timer's row lock: only if it's still done, with that same end. If someone added a minute meanwhile, nothing happens.
- **"Clear all" doesn't stop it.** Someone emptying their bell in another room hasn't said that the pan is off the heat. The timer rings on until someone dismisses it.
- Opening the notice, or putting it back, changes nothing about the timer.
- Dismissing it anywhere, or adding time, withdraws the notice from everyone.
- Timers inside a cook session, and the oven's, are listed and withdrawn but not dismissed this way: they're steps of what the cooks are doing.

## Does it suit a medicine reminder?

Yes, with care. Feeding's isn't built. It would be:

1. **Only for a medicine someone has set to be given regularly.** Feeding knows when a dose *may* be given (the least gap, the most in a period), not when one is due. For any other medicine it says at most "may be given from 2 pm", and only if someone asked for that. Nobody is ever pushed to give one that's only needed sometimes.
2. **About the child and the medicine**: `baby:{id}/medicine:{id}`. Children may share a medicine, and one child's dose must never clear or withdraw another's. `/` and `:` are allowed. `About` is hashed and carried as a piece of its own, and always compared whole, never by how it starts. The notice's `Tag` names both too, or one child's notice would take the place of the other's. The occasion is the time the dose is for.
3. The dose is waiting (`IAttention`) from that time, and told of then with the same `About` and `Occasion`. The bell shows one line, the live one.
4. **The words never say it hasn't been given.** A phone goes on showing the notice after someone else has given the dose, until Foyer is next opened there. So: "Vitamin D, from 2 pm. Check it hasn't been given."
5. **The same words cover a dose logged with no connection.** Foyer doesn't know of it until that phone sends it, so a reminder can go out for one already given.
6. **Opening it lands on the medicine as it is now**, with what's been given, and never on a form ready to save. The dose is still waiting until it's logged.
7. Logged by anyone, the live item goes by itself, and `WithdrawAsync` takes the notice off everyone's list.
8. Cleared without logging, it's off that person's list only. Feeding records nothing. The next dose is another occasion, so it comes back.
9. Correcting or deleting an earlier dose moves the time. Feeding then calls `WithdrawAsync` without an occasion, so the notice with the old time goes, and the new time is another occasion.

## Consequences

- Two new tables, `home.notices` and `home.heard_back`. `home.cleared_attention` serves both halves.
- Everything added to `Foyer.Shared` is optional. A part's container from before this goes on sending to phones, and what it sends isn't listed.
- Parts work out what's due even when nobody has a phone signed up. Until now they could skip that. The dearest is Mise's round, every 30 seconds: some 20 queries, and about 10 more for each meal today or tomorrow that has
  a serve time and two dishes, until it's been on the table. Ten such meals take under a millisecond to plan. A household where anyone has a phone on already pays it.
- Someone who turned a kind off will start to see it in the bell. The page says why.
- Prospera is left as it is: it sends nothing, and its live items work as now. Tablinum and Potager give `About` to theirs, or a job due would be listed twice.
- A swipe on the phone and a clear in Foyer stay two different things.

## What would make us revisit it

- iPhones supporting `notificationclose`.
- More than one or two parts that hear back, or one in a container of its own that needs to in less than 5 seconds: then `LISTEN`/`NOTIFY`, as Feeding has.
- A wish for a history of notifications. This keeps none, on purpose.

## Sources

- [browser-compat-data: ServiceWorkerGlobalScope](https://github.com/mdn/browser-compat-data/blob/main/api/ServiceWorkerGlobalScope.json) and [ServiceWorkerRegistration](https://github.com/mdn/browser-compat-data/blob/main/api/ServiceWorkerRegistration.json)
- WebKit bugs [247978](https://bugs.webkit.org/show_bug.cgi?id=247978) (`notificationclose`) and [258922](https://bugs.webkit.org/show_bug.cgi?id=258922) (tags, `close()`, `getNotifications`)
- [WebKit: Meet Declarative Web Push](https://webkit.org/blog/16535/meet-declarative-web-push/), on revoking a subscription for a silent push
