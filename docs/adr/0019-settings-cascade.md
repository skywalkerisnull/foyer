# ADR-0019: Settings cascade from whoever runs Foyer down to a phone

28 December 2026. Accepted. Being built in the order at the end: steps 1 to 3 and 5 to 7 are, and the weekday of step 4. Amends [ADR-0008](0008-settings-and-flags.md) and [ADR-0012](0012-features.md).
*(Inferred)* marks what I concluded rather than read or measured. Nothing was run to write this.

The list of every choice it covers is in [`docs/settings/survey-2026-12.md`](../settings/survey-2026-12.md).

## Context

Where a value has genuine alternatives it should be a setting: changed without a code change or a deploy, and cascading from what only the platform decides, through what a part or the
household may override, to a person's own preference. That goes for limits and back-end values as much as for looks.

Today a setting has one level, the household. It is read from the process's configuration, which can't tell two households apart (ADR-0014, stage 3). Other choices are in cookies, in notification
rows and in the server's files, each kept and shown its own way. About 150 more are constants in code.

## What was decided

| Question | Answer |
|---|---|
| How far does the rule reach? | Everything that could differ. About 150, all of them in the end |
| Which of the server's own values? | Every safe limit and timing, changed while Foyer runs |
| Who changes the server's? | Named people only, on a page called Running Foyer |
| Whose choice is a look or a habit? | The home sets it. A person can differ |
| Mise's shopping week and Prospera's budget week? | Changed and converted |
| Feeding's differences from the older app | What Foyer does now is each setting's default |
| In what order? | Alongside the other work |

An older Mise's records may still come across later. The section on converting a week allows for that.

## What is never a setting

A safety figure. A protection. An agreement. A term of the law or of a source. A fact. These change by a decision written down, never on a page. The survey lists them, with where each is.

What a saved record means is changed only by a conversion, below.

## Levels

| Level | Real? | Who sets it | Kept in |
|---|---|---|---|
| **Platform** | Yes. Three sources, in order: built in, the server's files, the Running Foyer page | People named in `Foyer:RunBy`, in the files | Code, files, `home.setting_values` |
| **Household** | Yes | Adults, or the permission the setting names | `home.setting_values` |
| **Part** | **Not a level.** A part has nobody to choose for it | – | – |
| **Subject**: a child, as features have today | Yes. It wasn't on the first list | As for the household | `home.setting_values` |
| **Person** | Yes | Themselves. An adult, for a child | `home.setting_values` |
| **Device** | Yes, for how a screen looks only | Whoever holds it | One cookie for each setting. No history |

- **"For one part"** is a setting of that part which *follows* a general one. `tablinum.paper_size` follows `home.upload_size` until somebody sets it.
- **Person or subject.** A setting ends at one of the two, never both.

## One declaration

Every setting is declared once, by its part, in `ModuleInfo.Settings`:

```csharp
public sealed record Setting<T>(
    string Id,                    // "home.week_starts": never changes, never used again for something else
    SettingKind Kind,             // Flag, Choice, Number, Duration, TimeOfDay, Weekday, Size, Text, TimeZone, Order, Numbers
    T Default,                    // what we would have fixed
    Bounds<T> Bounds,             // least, most, step and unit, or the choices
    Level Highest, Level Lowest,  // Platform..Platform, Household..Person, Household..Device
    Who Who,                      // Adults, or Permission("feeding.medicines"); Children, Guests: may they set their own
    Takes Takes,                  // Live, NextRound (a worker's next turn), Restart, Converts
    string Title, string Description, string Group,
    bool Everyday = false,        // shown first
    string Measure = "",          // what a number counts: "days", "a minute"
    string? Follows = null,       // another setting whose value is this one's default
    bool Narrowing = false,       // a level's value is also the bound for those below (features)
    bool Risky = false,           // tried for ten minutes first
    bool Secret = false,          // only "set" or "not set" is ever shown
    bool InScript = false,        // given to the page's scripts
    string? Cookie = null,        // the device's cookie; today's name where there is one
    string? Key = null);          // the old configuration key, until its reads have moved
```

The page, search, history, the API, the assistants' read-only tools and the tests below all come from this. `Setting.Flag` and `Setting.Number` stay as shorthand, so today's seven compile unchanged.

## What a level may do

A level may do three things for those below it:

- **set** a value;
- **narrow** the bounds: a cap, or fewer choices;
- **lock** it.

A write is refused when:

- it is outside the bounds in force at that level;
- it is at a level the declaration doesn't allow;
- it comes from someone `Who` doesn't cover;
- it comes from an assistant. Assistants may read settings and never change them, as in ADR-0008.

It says which setting, in quotes, and what it can be, from its own limits and unit: "“Weather: days shown” has to be from 3 to 8 days." Where a level allows less than the setting does, it says whose limit it is
("Your home allows 3 to 14 days"). The page and the API say the same (`SettingRefusal`). What was typed comes back to its box (`TypedSetting`), by the page's address, so only what can't be saved is shown there: no
link can fill in a box with something that would be.

It's said in the row it was refused for, just before its box, which is marked as wrong and described by it, and that's where the person is taken: by `js/foyer.js`, as with every refused form, or by what follows the # in
the address without JavaScript. It's at the top of the page only when that row isn't there, and then it's the same whether or not there's such a setting: an app that isn't open to somebody says nothing of what it has.

## How a value is worked out

1. **Bounds in force** are the declaration's, narrowed by each level from the platform down. A level's bounds that reach outside those above it are cut to them.
2. **The lowest allowed level with a value wins.** The order is: device, person or subject, household, the Running Foyer page, the server's files, what it follows, the default.
3. **A lock stops the walk.** Values below it are kept and ignored. Unlocked, they are back. Except on what narrows (5), where "off" below it still counts and may still be said.
4. **A value outside the bounds in force**, such as one chosen before a cap was lowered, depends on its kind:
   - a number, duration, size or time takes the nearest allowed value;
   - a choice or a flag is passed over for the next level up.

   That is for bounds somebody narrowed. A value outside the declaration's own can't be one of the setting's at all, and is rule 8's: 99 seats where 12 is the most there can be leaves what's usual, as before.

   The stored value is kept. The page says "You chose 50. The most allowed here is 30."
5. **Narrowing.** The value in force is the tightest of every level's. A feature is on for a child only when it's on for the home and wasn't turned off for them.
6. **A guest** gets the household's value. They set their own only where `Guests` is true (clock, first weekday, theme). It's kept with their membership of that household.
7. **A child** sets their own only where `Children` is true. An adult may set any person-level value for a child.
8. **A value this version can't read** is passed over, as in ADR-0008.

A setting named in the server's `Foyer:Fixed` can't be changed from any page.

## The reader

`ISettings.Get(setting, whom)`. `whom` is a person, a subject, a household or the platform. It replaces `configuration[...]` and `IOptionsSnapshot`.

- **In memory.** Each container holds every row, and the answers worked out from them. No value costs a read of the database.
- **Live.** A write moves `home.settings_version` in the same transaction. Every container asks for that one number every 2 seconds and reads only what changed. The one that wrote it applies it at once.
  Without the database, the last known hold.
- **Workers and waits** read at each turn or call, never once into a timer or a client. That is what `NextRound` promises.
- **Scripts.** `InScript` settings go to the page as data, and into each part's offline data. `cook-calc.js` and `worker.js` stop carrying copies.

## Moving today's kinds, losing nobody's choice

| Today | Becomes | How |
|---|---|---|
| `home.settings`, seven of them | Household values. Lumen's three limits become platform caps with the home's value under them | Rows copied. `Key` keeps the configuration fed until each read has moved |
| "Usual": what each container was started with | The "server's files" source | Written down for each part as now, so split containers agree |
| `home.feature_choices`, `Features:{id}` | Narrowing flags, for the household and a subject | Rows copied. `IFeatures` and `[NeedsFeature]` stay, as a face over the reader |
| Cookies: `foyer.theme`, `mise-plan-range`, `mise-shopping-view`, `prospera.accounts-by`, `prospera.each-person`, `potager.area` | Device-level settings | Each declares the cookie's present name. Nothing is moved |
| `home.notification_choices` | Three settings for each kind: on, days ahead, time. Household down to person | Rows copied to the person's level. A home default is new |
| `home.people.time_zone` | `home.time_zone`, household down to person | Copied. `IZones` stays as a face |
| Keys only in `.env`: sign-in, database, proxies, keys, which parts | Declared: platform only, `Restart`, `Secret` where they are | Nothing moves. They become visible |

- **Agreements stay outside.** A part's leave to send to a company, and what a calendar shares, are not settings. They have no default and are never "put back" with the rest.
- **A part's own records stay the part's.** The formula guide and Prospera's assumptions are linked from the page.

## What a person sees

- **Settings** is the home's and their own. **Running Foyer** is the platform's, for the named few. A link sits beside the thing itself: "Meal plan weeks start on", from the calendar.
- **Several pages, as tabs** (29 December 2026; it was one, and had grown too long to use): **Yours** (`/settings`), **Shared** (`/settings/shared`: Foyer's own, the weather's place, Lumen and AI),
  **Apps** (`/settings/apps`: on or off, and who can open each) with a page for each app (`/settings/apps/mise`), and **Running Foyer** (`/running`), whose tab only those named in `Foyer:RunBy` see.
  A child has Yours, and no tabs. Which page a setting is on comes from its part alone (`SettingsPlace`): nothing is written for one app.
- **Each value has one editor.** Search and "Changed (n)" look in every page and list links to where each lives. The home's value and a person's own are different values: each says which it is and leads to the other.
- **A page of more than 8 rows has its groups closed** (`SettingsLook.Lay`, `Fold`), Running Foyer's too. Closed, each says how it's set ("Quiet hours: off"), how many it has and how many were changed. An app's `Everyday` ones (eight at most) are a group of their own, "Used most". The one somebody was sent to, or just saved, is open.
- **An address doesn't tell what an app has.** For an app that's off or that they aren't in, a setting there is and one there never was come to the same page, which says the same.
- **`/settings/at/{id}` finds a setting wherever it is.** Every link to one goes by it, so these pages can change again. What isn't there, or isn't theirs to see, is "not here any more" either way.
- **A part of Foyer's is changed when it isn't as it starts**, whoever or whatever left it so: opened wider than that, it has to be seen. The page says beside it how it starts.
- **Each row** has the value in force and one line for where it came from:
  - "Usual"
  - "Set for the home by Alex on 28 December"
  - "Your own"
  - "On this phone"
  - "Fixed by whoever runs Foyer"
  - "The most allowed here is 30"
- **Each row also has** "Put back", and its past changes. Where a person may differ, both are shown: "Home: Monday. You: Sunday."
- **A value read only at start** shows both: "In use: 12 hours. After a restart: 8 hours." It never looks live.
- **A child or a guest** sees only what they may set.

## History

`home.setting_changes` is only ever added to: who, when, level, for whom, from, to, bounds, lock. "Put back" writes a new row. Turning a part on or off, and taking an agreement back, are written there too.

## The way back, and safe combinations

- **Declared bounds are the guard.** They're chosen so that any value inside them starts and answers. A protection has a floor and no "off".
- **Rules across settings** are declared beside them: a part's time to answer is under the proxy's. A write that breaks one is refused. If the files break one, both fall back to their defaults and the page says so.
- **`Risky` settings are tried for ten minutes.** The change lapses unless it's confirmed from a page loaded after it. One that locks everyone out undoes itself.
- **`Foyer:Settings:Ignore=true`** in the files starts Foyer on what's built in and the files alone. Nothing is deleted. A banner says so. Each container needs it.
- **Never reachable from the web:** secrets, the database's address, the certificate, keys, sign-in, trusted proxies, `Foyer:RunBy`. Foyer needs them to start and to know who is asking.
  `ModuleSet` allows only what's declared. That replaces today's list of refused keys, which would let through `Home:FirstIn`, the weather's address and the camera's password.
  One exception (1 January 2027): the client ID and secret Foyer has at Google are given on Running Foyer, because nothing needs them to start and asking a home to edit files
  for them was too much. The secret goes in and never comes out, as a Home Assistant token does. It isn't a setting: no value, history or assistant tool has it.
  Widened the same day to the other services nothing needs in order to start: the AI gateway (address, key and models), the nursery camera, the weather station and the Coles
  search's partner name. All are kept one way (`Foyer.Host/Services`), under Running Foyer, and:
  - only who runs Foyer, checked at the API, never an assistant;
  - the server's files still win, and "Keep these here" copies what they say across without showing it;
  - a secret is sent only to the address it was given with, and another address needs it given again;
  - an address may be on the home's own network, but not this server, a link-local one or one of Foyer's own containers, and no call with a key follows a redirect;
  - consent doesn't loosen (ADR-0013): another gateway drops every yes; a model that's new, gone or sends elsewhere is chosen nowhere, and a yes to words no model says any more goes with it;
  - `Foyer:Settings:Ignore` leaves them out, and one that can't be read is left out and never stops Foyer starting.

## Tests that hold for every setting at once

One set, run over everything declared, in both arrangements:

1. **The declaration is sound.** The default is inside its bounds. The words are there. The id is its part's. No part has more than eight `Everyday`.
2. **Each allowed level.** A good value is read back for the right person, and not for another person or household. A bad value, a wrong level, a child, a guest, a parent on a platform
   setting, and an assistant are each refused.
3. **Cap and lock.** A cap lowered under a stored value gives rule 4. A lock hides lower values, and unlocking returns them.
4. **Timing.** `Live` is seen in another container within seconds. `Restart` is not, and the page says so.
5. **Combinations.** Every setting at its least and at its most, and random mixes inside the bounds: Foyer starts, is ready, and Home answers.
6. **No way round.** A test of the source fails on a read of a declared key that doesn't go through the reader, and on a declared setting that no test names.

**What this can't prove** is that a feature obeys its setting. Each setting needs one small test of its own, marked `[Setting("mise.eat_at")]`. That is 150 small tests, not 150 suites.

## A setting that changes what records mean

Two settings do: `mise.week_starts` and `prospera.week_starts`. Their `Takes` is `Converts`. Any other found later follows the same rules.

- **The household's level only.** No person or device differs. The platform may lock it.
- **The part keeps the value in force, in its own schema, beside the records.** It's written in the same transaction as the conversion. The cascade's row is its echo, written afterwards. Where they
  differ the part's holds, and the echo is put right at the next start. So a kept copy, a restore, and Mise's move each carry the week with the records it describes.
- **It's changed by the part's own API**, which the Settings page calls. Never by a plain write.
- **A preview first.** It says what will change, in numbers and in the family's own weeks. Nothing is written until it's confirmed.
- **One transaction.** All of it or none.
- **Refused while something is under way**, in a sentence that says what, and to try again.
- **A way back**, said in the preview.
- **Every change is kept**: when, from, to, by whom.

### Converting Mise's week

Four tables hold a week (`Data/MiseDbContext.cs`):

| Table | Key | Also holds |
|---|---|---|
| `meal_entries` | `id` | `shopping_week`, and the meal's own `date` |
| `shopping_checks` | `week_start`, `item_key` | `checked`, `checked_at` |
| `shopped_weeks` | `week_start` | `via`, who, when |
| `coles_sends` | `week_start`, `stockcode` | packs sent so far, who, when |

Since [Mise's ADR-0018](../mise/adr/0018-shop-today.md) ticks and sends are kept for each meal, so those tables hold only what was there before; the only new records by week are `shopping_starts`' marks, which are converted the same way.

**What makes it hard.**

- A tick, a send and a "shopped" mark belong to a whole week. None says which meal or day it was for.
- An item's key depends on which meals share the week (`Plans/ShoppingListBuilder.cs:157-160`).
- Coles sends are a running total, and "sent" only means a link was made.
- `shopping_week` can't always be worked out again. After a move it can mean "bought already, with that week" (`Plans/ShoppingWeeks.cs:17`).

So a list that has been begun can't be cut in two exactly. Splitting its packs between two new weeks would be a guess. A guess one way sends twice. The other way forgets.

**The rule: a list that's been begun is renamed, never cut.**

1. **Every old week gets one new name**: the new week that holds most of its days. Saturday to Friday becomes the Monday to Sunday two days later. The shift is never more than three days, and it's the
   same for every week, so no two old weeks ever get the same name. Nothing is merged.
2. **Ticks, sends and "shopped" marks keep their week, under its new name.** Not one row is added, dropped or summed.
3. **A meal whose old week was begun stays with it.** "Begun" means the week has a tick, a send or a mark. Its list is then the same meals, ticks and packs as before. Nothing is sent twice. Nothing is forgotten.
4. **A meal whose old week wasn't begun follows its date** into the new week. There's nothing to lose.
5. **Where the two meet**, a begun list keeps its old days, and gains the unbegun meals whose dates now fall in it. That's what adding a meal to a begun list does today: the packs needed rise, the packs
   sent stay, and only the difference is sent.
6. **The list says so**: "This list still has Saturday's and Sunday's meals, from before the week changed."

A meal on a list outside its date's week is nothing new. A moved meal that was already bought is that today.

**What else carries a week.**

| Where | What happens |
|---|---|
| Links and bookmarks | Any date addresses its week, and still does. A notice's link carries the day too |
| A page open on a phone when it changes | Each form the server writes carries the number of the week rule it was drawn under. A post with an older number is read by the old rule, then given its new name |
| Ticks waiting on a phone (`mise-ticks`: week, key, when made) | The same. One from before the numbers were sent is told by when it was made |
| Meals waiting from the offline start sheet | They carry the meal's date. Safe |
| `assets/worker.js`, which has Saturday written in | It's given the first day with the offline data. Saved plan and shopping pages are dropped when the rule's number moves |
| A request that worked out its week just before | Every writer of these tables takes a shared lock and works the week out inside it. The conversion takes it alone |
| A Coles send under way | The conversion takes the send's lock too. If it can't at once, it's refused: "Someone is sending to Coles just now. Try again in a moment." |
| "Weekday lunches" (`Web/BulkDays.cs:66`) | Counts days from the week's start. It must name Monday to Friday |
| Words that say Saturday: the assistants' guide, the empty plan's button, the contract's comments | Written from the setting |

**Records from an older Mise.**

- Today's Mise stays Saturday to Friday until it's retired. It is never given the setting.
- Its records arrive as a Saturday week. The move replaces Foyer's whole `mise` schema (`deploy/mise/bring-to-foyer.sh`), and the week in force is in that schema, so it is replaced with them. Whatever
  Foyer's was set to before, the move ends with Saturday records and a Saturday week.
- Its `undo` puts back both the same way.
- Whoever wants another first day converts after the move, like any other change. **So the move copes, and the setting needn't.** Check the week afterwards.

**The copy and the way back.** Renaming can be undone by the same shift backwards. Rule 4 can't, so each meal's old `shopping_week` is kept for 7 days. "Put it back" is a conversion with its own preview. Meals
added or moved since follow the old rule by their date.

**Can it be made safe? Yes, as a renaming.** A begun list keeps the days it had. For a week or two, one list doesn't line up with the new week, and says so. Re-cutting a begun list can't be made
safe, and isn't offered.

**As built** (29 December 2026, `Plans/WeekChange.cs`; the note is `docs/mise/design/2026-12-29-first-day-of-the-week.md`). Where it differs from the above:

- Forms carry no rule number. They name the middle day of their list's week, which is in the same list whichever day weeks start on.
- There's no echo in the cascade's rows. The Settings page asks the part (`IKeepsSettings`), so two copies can't differ.
- Which list each meal was on is kept until the next change, not for 7 days. Put back, a meal stays on a list that's been used since.
- A second change is refused while a list begun before the last one is this week's or later, except to put it back.
  So is one that would make an older begun list this week's. Putting it back counts as a change too: straight after, the only other day is the one just left.
- **Before going back a version, put Mise's week back to Saturday.** The version before looks for every list by its Saturday, so with weeks that start on another day it finds none of them: the
  meals, ticks and what was sent to Coles aren't lost, but they don't show, and could be bought again. The page refuses Saturday while a begun list is in the way (weeks have changed twice). Then
  don't go back: mend it with a newer version.
- The list itself doesn't say it has days from before the change (rule 6). The change page does, and each dish shows its days.

### Converting Prospera's week

These are money records.

Nothing is stored for a week. Every figure is worked out from dated rows (`proto/prospera/v1/budgets.proto:14-15`). But six columns hold a week's first day, four with a database check that it's a Monday:

| Column | Means | Check |
|---|---|---|
| `budgets.start_week` | Transactions before it are ignored | Monday |
| `budgets.shared_from` | The joint budget is shared from here | None |
| `owed_openings.from_date` | What was owed between two people on that day | None |
| `envelopes.start_week` | The envelope runs from here | Monday |
| `envelopes.archived_from` | It stops here | Monday, and not before its start |
| `envelope_amounts.from_week` | This much a week, from here | Monday |

**Moving these dates can't be made safe.** I'd say so plainly.

- A start moved earlier takes in up to six more days of transactions, and more days of the weekly amount. Later, and it drops them. Every balance carried since would change.
- An amount moved would have applied on days it didn't.
- What was owed "as at that day" would be stated for another day.
- Changed there and back, dates drift a week (*inferred*).

**So no stored date moves. The weeks are cut again over the same days.**

1. **Every stored date stays the day it is.** No amount, start, transaction or payment is rewritten.
2. **A week's amount is already spread over its seven days** (`Budgets/BudgetCalendar.cs:35-46`). That spread must count from the amount's own first day, not from the calendar's Monday. Then every past day
   has the same cents as before, and every balance on every day is unchanged.
3. **New rows begin on the new first day.**
4. **A week that an old amount begins inside** shows some days at one amount and the rest at the next. That's true to what happened. Month view does it already.
5. **Budgets set for each week, and rollover**: unchanged day by day. What's carried into a week is the balance on its first day, as now.
6. **Closed weeks**: there are none. Nothing is stored for a week, so nothing closed can be broken.
7. **What does change**: past weeks' totals, because each week now holds different days. The preview says so, with this week's figures both ways.

**What must change in the code.**

- The four Monday checks go, in a migration, before any household can choose. A check can't read a household's choice. The write path checks instead, inside its lock.
- `BudgetCalendar.WeekStart`, the second copy at `Prospera.Forecasting/Forecaster.cs:227`, `Forecasts/PlanBuilder.Spending.cs` and `Goals/EnvelopePlan.cs` take the first day.
- "This week's amount" becomes the sum of its days.
- The words that say Monday: three pages, the assistants' tools, the contract's comments, the export's week columns.
- `docs/prospera/superpowers/specs/2026-12-26-budget-design.md:38` says the week "is not configurable". This replaces that line.

**Under way.** An import writes dated transactions, and no week, so it needn't stop a change and a change needn't stop it. The change takes the budget tables' lock for a moment, as "start again" does
(`StartAgain/KeptCopies.cs:140-158`), and is refused if a budget is being saved: "A budget is being changed just now. Try again in a moment."

**The copy and the way back.** Nothing is rewritten, so the way back is to change it back, and it's exact. A kept copy put back later is right under either week, because no row depends on it. The
change goes in Prospera's own list of changes, with who and when. Forecasts kept in memory are dropped, as the change writes a row they watch.

**Can it be made safe? Yes, because converting here means cutting again, not moving.** If somebody wants old amounts to start on the new first day too, that's a change to each amount, made by hand and
seen in the preview first. It is never done for them.

**As built** (29 December 2026, `Budgets/WeekRule.cs`; the note is `docs/prospera/superpowers/specs/2026-12-29-first-day-of-the-budget-week-design.md`). Where it differs from the above:

- **Forecasts don't change at all.** They take averages over whole weeks from a Monday, whatever day the home's own weeks start on, so `Forecaster.cs` stays as it was.
- **"What's left this week" and "safe to spend" can change**, not only past totals: they count to the end of the week, which is another day. The page shows both, both ways.
- A lock of its own, not the tables': shared by whatever writes a week's first day, and alone for the change, which waits five seconds for it.
- Whatever names a week carries the number of the change it was drawn up after. An older one is refused, says the day there is now, and keeps what was typed.
- **An amount that began inside a week is set along with that week**, and what it was goes in the list of changes. Else setting this week's amount would leave some of its days at another.
- "Start again" leaves the day as it is, like the home's other settings.
- Going back a version loses nothing. The version before cuts the same rows at Mondays; an amount that began on another day is spread a cent or so differently over its days until the newer one is back.

## Pull requests, in order

1. **This ADR and the rule.** `ModuleSet` allows only what's declared. `Foyer:RunBy`. *Built.* A part's keys are under its own name (`Mise:EatAt`), so one nobody thought of is refused without being
   listed. `Coles:Enabled` is the one exception, from before. What's the server's own is listed in `Parts/ServersOwn.cs`, and no part may be called by a name in it. `Foyer:RunBy` names people as `Home:FirstIn` does,
   and `Policies.RunsFoyer` asks for them. The page itself is step 5.
2. **The core.** The declaration, both tables, the rule for working a value out, `ISettings`, the version, today's rows copied, and the tests for all. Nothing looks different. *Built*, and in building it:
   - **The old tables are still written**, in the same transaction, so going back a version finds everything. As each container starts it compares the two, and where they differ it was the older version that changed it since,
     so that is taken up. That is also how the first copy is made.
   - **A container writes down what its own files say** of its parts' settings, as the level "files", so split containers agree.
   - **The version row has an id of its own** beside its number. Tables made again count from 1, and a container that had seen as many would otherwise find no news in them. A different id, or a lower number, and it reads everything.
   - **A lock on something that narrows is only the most there may be.** A feature the server fixes, or the home does, stays off for a child it was turned off for, and may still be turned off for one.
   - **An older version running beside this one is heard** within two seconds: each poll marks the old tables too, and what differs is taken up. What's said here again is written there again, so an older word doesn't come back.
   - **Notifications ask for the version before they choose and before they send**, so "off" holds at once and not within two seconds.
   - **"Put back" leaves an empty row**, or the other containers would never hear of it.
   - **Which model, and what was agreed to,** stay in `home.settings` and are looked at with each poll, so an agreement taken back counts whichever version took it back.
   - **`Risky`, `Secret` and `InScript` aren't in the declaration yet.** Each comes with the step that uses it (5 and 8). `Who` is `Needs`, `Children` and `Guests`. The levels are `SettingLevel`, as Potager has a `Level`.
   - **Lumen's three limits** may now be capped from the platform. Nothing is capped until the page of step 5 is there.
   - **Notification choices and a person's time zone** moved here rather than in step 4, as their rows had to be copied anyway. Their pages are as they were.
   - **A change here first takes up what an older version was just told**, in the same transaction, as writing to the old tables would otherwise undo it unseen.
   - **`Needs` is asked of the part the permission is in**, whichever address the change comes to, as a request to Foyer's own API is in no part.
3. **The Settings page from declarations.** Where a value came from, "Put back", history, search, "Changed", "More". *Built*, and in building it:
   - **"More" is only for a part with more than eight.** One with fewer shows them all. Of one with more, those marked `Everyday` show, or the first eight when none is.
   - **Search and "Changed" cover the whole page**: parts, where home is, Lumen and AI, and the pages of their own for a time zone and notifications.
   - **"Put back" is for the choice the page showed.** If somebody has chosen something else since, it's refused.
   - **The page is everyone's.** "Yours" is what each may choose for themselves. A child sees only that.
   - **One somebody may not change is told and not offered**, with why: it's fixed, or it needs a permission, by its name on a person's page. Sent all the same, the page says nothing was changed.
   - **Turning a part on or off, choosing a model, and each yes and no to a recipient** are in the history from here on. An adult sees nothing of a part closed to them, but that it was turned on or off. What someone chose for themselves is in nobody's.
4. **Person and device.** Notification choices, time zone and theme move in. The calendar's first weekday. The calendar grid can then go ahead. *The weekday is built*: the home's on the Settings page, and each person's own on "Your calendars".
   `YourSettingsService` (`/v1/people/me/settings`) lists and changes what someone may choose for themselves, for any setting there is, so the next needs no API of its own.
   *Theme is built*: a person's, then a device's. The cookie is still the device's, as it was. "Auto" on a phone is a choice of that phone's when its person chose light or dark, and choosing what the person has clears it.
   Potager's saved pages are still stamped by the cookie alone, until its own sweep.
5. **Running Foyer.** The platform's level, everything shown, restart marks, ten-minute trials, the switch that ignores what's stored. *Built*, and in building it:
   - **What's the home's to choose isn't chosen here, only limited or fixed.** Fixed, it may be at a value said here. A value without the lock is refused.
   - **A limit only tightens** what the setting could be anyway. A change is refused if something else was said since its page was opened.
   - **`Risky` is only for the platform's alone, and for what's in use at once.** The limits of step 7 are.
   - **A trial is a row in `home.setting_trials`.** It ends by the database's clock, in whichever container looks first, or as Foyer starts. The change's own answer doesn't say what keeps it, and nothing is kept in its first five seconds,
     as it isn't in use everywhere yet. Changed again meanwhile, it still goes back to what was there before the first. Its going back is in the history, by nobody.
   - **Ignoring what's stored doesn't turn anything on.** What was turned off stays off, or assistants and features somebody didn't want would start by it. What people and devices chose for themselves holds too.
     So does a use of AI models that was stopped by its "times a day" being nought, or limited to nought (`NoneIsOff`).
     Meanwhile things can be turned off, and nothing else of the home's or the platform's can be changed or kept.
   - **Split into containers, each needs `Foyer:Settings:Ignore`**, as each works out for itself what's in force. The compose file gives it to all it starts. `true`, `1`, `yes` and `on` are all yes. What's neither yes nor no is
     passed over, with a line in the log.
   - **Going back a version, what was fixed isn't fixed any more, and the home's choice holds.** The version before knows a lock and passes over the value beside it, which would have turned on a feature fixed off. So what's fixed
     at something is in a column of its own, `fixed_at`, that it doesn't read. Limits and what's whoever runs Foyer's to choose hold there as they do here.
   - **Going back a version, nothing ends a trial.** What was being tried stays until this version is back, which ends it as it starts. So before going back, keep what's being tried or put it back.
   - **A box shows what it would be without the home's choice**, or saving it would make one home's choice everyone's. A value for what's the home's to choose, without the tick that fixes it, is refused and says why.
   - **What only the files say is listed**, and of nearly all of it only that it's set. Settings of a part closed to whoever looks aren't there.
6. **Features move in.** *Built*, and in building it:
   - **They were already kept with the rest** since step 2. What's new is that they're listed with the rest, by one API and in one kind of row, so they have "Put back" and their past changes too.
   - **Any setting may be for each child**, or whatever its part looks after, and not only a feature: `Lowest = SettingLevel.Subject` is all it takes. A part with one registers an `IFeatureSubjects`, or it doesn't start.
     Feeding's are the first that aren't features: how long a breastfeed may be going, what the two milk boxes start with, and when the night starts and ends.
   - **A change for one names who** (`subject` in `UpdateSetting` and `ResetSetting`). Left out it's the household's, and an empty one is refused, so a slip never changes everyone's.
   - **"Same as everyone" takes one child's back**, if it's still what the page showed. Off for everyone, a feature's children aren't shown, and what was chosen for each is kept.
   - **`FeaturesService` stays**, as another way to the same rows, for whoever calls it. `/settings/value` takes a `subject`, and the form address `/settings/feature` stays for one release, for pages already open.
   - **Going back past this step is ruled out since 29 December 2026**, so a setting that isn't a feature may be for each child. The version before knows only features' children: it neither shows nor lets anyone change what was
     chosen of another. This step is in every version there would be to go back to: one or two before what's live, or else the backup taken before each deploy.
     Nothing from before #100 (29 December 2026) can run at all since `DropTheVersionBefore`, which took away what #100 had brought to let it (`KeepTheVersionBefore`): such a version writes a baby's records without saying whose.
   - **Fixed on, the home may still turn a feature off**, as it may for one child. Fixed off, there's no switch.
   - **A setting may go with a feature** (`Setting.Feature`, of the same part). Off, no page or API lists it and nobody changes it, and a line says how many are hidden, with a link to the switch. What was chosen stays, holds, and comes back with the feature. Off for one child, only that child's is hidden. What a kind of notification is chosen with goes with the kind's feature.
   - **A part may say what a change would do** before the home or a subject makes it (`Setting.AsksFirst`, `Feature.AsksFirst`, `ISaysWhatChanges`): a sentence and at most one link to its own pages, asked over its signed-in route as `IFeatureSubjects` is. With nothing to say, nobody is asked anything. With no answer in time the page says it couldn't check, and they may go on.
     The API's callers ask with `GetSettingEffect` or `GetFeatureEffect`; a change made without asking isn't refused for it, except where it deletes. Assistants change no settings, so they aren't told.
7. **Limits on how fast requests may come.** There were none, and Foyer is on the internet. *Built* (`Infrastructure/RequestLimits.cs`), and in building it:
   - **Four, each by the minute:** 3000 for a person, 600 for an assistant, 300 for an address that isn't signed in, and 30 sign-ins for an address. A whole minute's may come at once, as a phone's does that has been away.
   - **The survey's figures were too tight.** It had 60 to 1200 for a person. A phone saves several hundred pages after an update, and a person may have three devices doing so. The least is 600.
   - **Someone signed in is counted by who they are**, never by address, as a home may share one. The newer kind of address is counted by its first half (a /64), which is one home's network.
     Some are given a /48, which is 65,536 of those, so one of them could have that many counts. It's left so: what a stranger may ask is cheap, and a wider count would put several homes in one.
   - **Signing in can't be used up by others.** With none left for the address, whoever asks for a page signed out is still sent to sign in, or a page of another site's asking for pictures here would lock the home out.
     The way back is counted only from a browser that began a sign-in, and any other is turned away uncounted.
   - **Not counted:** live connections and the camera's asking (`ModuleInfo.Ongoing`), files, and Foyer's calls to itself. A part's own container says so with `OwnCall`, made with the keys the containers share.
   - **The answer is 429 and a few plain words**, with how long to wait. What a phone has waiting is kept, and goes later. The answer says which request was turned away (`X-Foyer-Refused`): a form that
     was itself refused may wait and be sent again, and one that was done and whose next page was refused never is.
     Pressed again by hand, one that was done could be done twice. A calendar already there is refused, and the rest of Foyer's own forms set something to what it's then already at.
     Only a question to Lumen (a second conversation, or a second answer) and a test notification happen twice.
   - **They're `Risky`**, so a change is tried for ten minutes first.
8. **The parts' sweeps, side by side, any time after step 2.** Mise, Feeding, Prospera, Potager, Tablinum, and the shell's workers, waits, sizes and keeping. Each is one area of the survey and its tests.
   *Mise's is built*, but for the plan's week, and in building it:
   - **There's no `InScript`.** Nothing would read it. What a script needs is said on the page it runs on (Mise's `CookSounds`) and in the part's offline data (`ways`), and every stamp has it, so what's saved is made again when a value changes.
   - **A part's offline data may name pages to save each time** (`always`), as how many weeks are kept is the home's to say and the worker can't ask.
   - **How roasts are liked is a wish, not a rule.** Where the roast's own guide doesn't offer it, it's the next the guide has that's more done (medium rare too, once somebody has chosen it; unchosen is a choice of its own, `usual`), so poultry, pork and mince can't be made to be cooked less. A planned meal goes by its cook's when there's one, else the home's; anything else by whoever is asking.
   - **A done timer can be made quieter, never silent**: it always rings once.
   - **A cook that's under way keeps what it started with**: how long the oven takes to heat, and how well done. Its plan is worked out again each time it's read, and a cook started "now" would otherwise have its meat come out at another time.
   *Tablinum's is built*, and in building it:
   - **A paper is 20 MB at most, not 50.** Sent as JSON it's a third bigger, no request over 30 MB is let in, and each is held in memory a few times over while it's saved, in a container every part shares. It doesn't follow `home.upload_size`, which isn't there yet.
   - **At most four papers are let in at once, not eight**, for the same memory.
   - **One paper at a time from each person, and how slowly one may arrive, stay as they are**: they're protections.
   - **The most work done in one answer isn't a setting.** It would only hide some from whoever asks for them.
   - **Late news of what to buy keeps to hours each adult may choose** (`tablinum.late_from`, `tablinum.late_until`), until quiet hours are every part's.
   *The home's and people's part of the shell's is built*, and in building it:
   - **There's no language to choose.** Every word in Foyer is written in Australian English and there are no others. Offering New Zealand's or Britain's would change nothing but how a few months are shortened.
   - **The clock is said once for each request** (`Wording`), from whoever is asking, and once for each person a notification is written for. Feeding keeps the clock of its own it already had.
   - **The currency sign is the home's, and changes no amount.** What Mise says of Coles' prices, and Prospera's figures, stay in dollars: that's what they are.
   - **The emergency number is one of a list**, never typed, so it can't be empty or wrong by a digit. A guide says `{emergency number}` and it's filled in as it's sent.
   - **The order of parts isn't offered to a child**, as its choices would name parts that are closed to them. A part added later comes last.
     Nor does it name a part that's closed to an adult, in its value, its choices or its history: that part stays where it was when they change the order. Whoever runs Foyer isn't shown it there when some part is closed to them.
   - **How long Lumen's conversations are kept deletes, so it asks.** The page says how many would go, and the API refuses a change that deletes more than its caller says it knows of (`deletes`).
     Only what the home itself chose ever deletes: limited or fixed to less by whoever runs Foyer, what's kept is still what the home chose, and a home that never chose loses nothing. Nor does Foyer started without what's stored.
     **Nothing goes until 7 days after the choice**, whoever last made it. The page says which day, and that it can be put back until then; everyone of whose own some would go has it under the bell, as they're private and it was one adult's choice.
   - **The emergency number holds even when Foyer is started without what's chosen** (`HoldsAlways`): 000 on a page in New Zealand is worse than whatever that start is for.
   - **Quiet hours hold back the push and nothing else.** What there is to see is on Home as it comes, and one notification says so when they're over, or are turned off or moved. They're each person's, by their own clock.
     A kind goes at any hour (`AnyHour`) when somebody set its time, somebody's waiting, or it's too late by morning; everything else waits and is told once (ADR-0018, section 3). A test holds the list of those that go.
   - **Tablinum's own hours stay**, as they decide when its news is made and not when it's sent. Both hold.
   - **A new web calendar is offered as "Only when I'm busy".** Those already there keep what they have.
   *What's for whoever runs Foyer is built* (`Home/ServerSettings.cs`, `PartSettings.cs`), and in building it:
   - **Each is as it was until somebody says otherwise.** A test has the list of what was fixed.
   - **Where one can't sensibly be less than another, the reader sees to it**, rather than the page: a part is silent, and a calendar behind, only after twice as long as they're said or read, whatever is set.
   - **A change to how often parts say they're running goes round safely**: they do so at once, and a shorter silence counts only when every container has had time to hear of it (`Parts/Settles.cs`).
   - **Times under a second are a choice of a few** (`PartSettings.Moments`), as a duration is whole seconds.
   - **The log's level only leaves things out.** What's finer than usual may quote what people wrote, so only the server's files can ask for it. What they say of one library stays. The one that answers assistants is the exception: it repeats what they sent, so nothing gets more than errors out of it.
   - **What people can look back on can't be kept for less than it was**: what assistants did (90 days) and the weather's hours (40, which the garden counts back over). Nor can what phones sent (60), or one that was away could do a thing twice. What was sent to phones may be (8). Where shortening one again deletes, its words say so.
   - **The weather is fetched every 5 hours at the slowest**, so it's never stale (6 hours) for want of being asked for. When it's stale and too old stays fixed: the parts count on it.
   - **Changed settings are looked for every 10 seconds at the slowest**, as a change that's tried first is kept only once every container has it.
   - **A page says what its scripts need, and only when it isn't as usual** (`data-waits`). The service worker's one is written into it, so it's a new worker when that changes.
   - **`Lumen:LiteLlm:QuietSeconds` still holds**, as what `Lumen:Quiet` is when that isn't said.
   - **Not made settings**: `home.upload_size` (no two parts have the same size, so nothing would follow it), `home.calendar_reach` (how far a copy goes isn't kept with it, so days nobody has read would look free;
     it needs a migration first), `home.weather_reach` (what comes back is checked hour by hour, and the garden needs the days behind), `home.weather_old` (above), `home.notices_listed` (each kind says its own) and
     `home.heard_back_kept` (an hour more than `home.heard_back`, always).
   *Prospera's is built*, 63 settings, all but the budget week's first day, and in building it:
   - **What it remembers goes by every setting in force for the home**, limits and fixed values too. What works figures out can't read a setting that a person or a screen may choose.
   - **What it links, marks, learns or settles by itself always goes by the usual values.** Another number changes what it suggests and shows, how long it waits before it says something, and how bills are read. Whether it links and marks by itself at all stays the home's choice.
   *Feeding's is built*, 48 settings, and in building it:
   - **What's for safety isn't here**, though the survey listed some of it: how long since a feed, a nappy or a sleep is too long, how warm a room is too warm, how old a weight the formula guide may go by, and the reminder of vitamin D, which is
     a feature already. Nor what would be new: 12 hours, and pounds and ounces.
   - **Three can only be made more careful**: which foods are suspected first in a reaction, and for how long one press, and one record sent twice, is one. The second and third stand between a tired tap and two doses.
   - **What a milk box starts with is said not to be advice.** It fills in the box and nothing else, there's one for each child, and no medicine has anything like it.
   - **Times that follow each other can't be put out of order**: each one's latest is before the next one's earliest, so a night always goes over midnight and breakfast always ends before lunch.
   - **Vitamin D ticked on a feed is one of a medicine's doses**, so the shorter of the two pages never decides what the other lists.
   - **An only child is named in Settings while something of theirs isn't the home's**, as they already were for a feature.
   - **Its scripts are told only what isn't as usual**, on the row over each of its pages (`data-waits`), and ask at each use, since the shell changes pages without loading the scripts again.
   - **Weeks in its charts start as the home's do** (`home.week_starts`), with no setting of its own.
9. **The two weeks**, each its own pull request, after its part's sweep. *Built: Mise's, then Prospera's.*
10. **The old configuration overlay goes**, before ADR-0014's stage 3. *Begun*: sign-in, Lumen, models and Mise's time zone (`IZones.Home`) are read like everything else. `AllSettingsTests` has
   what's left, and since Feeding's time zone went with its own sweep that's nothing. Only the overlay itself (`LiveSettings`) has still to go.

## Before others join

- **Merging two people** moves their rows in `home.setting_values` and `home.setting_changes`, those for a child too, and raises the version in the same transaction. Where both chose, the one who stays has their own, unless they
  never did. Moving a sign-in does the same (`Home/SettingsFollow`, `docs/adr/0014`).
- **Before a second home**, `home.setting_values`, its history and `Whom` each need the household: what that asks is in `docs/adr/0014`, stage 3. Until then a household's row is the only home's.

## Consequences

- About 150 settings, each a path to keep working. One that nobody has changed in a year is looked at again. None is removed without saying.
- A setting's id outlives its code. A retired one's stored values are ignored and its id is never given to another.
- Words that quote a value ("15 minutes") are written from it.
- The dead settings in Feeding go: `UserPreferences`, and `UseOlderGuidelines`. Nothing reads them.
- Mise's lists may, for a week or two after a change, hold days outside their week.
- Prospera loses the database's own guard on Mondays. The write path keeps to the home's own day in its place, and `WeekStartTests` goes through every change of day.
