# 28. Homes kept apart

2 January 2027. Status: accepted, not started

Brings stage 3 of [ADR-0014](0014-people-guests-and-households.md) up to date. That was written for a second family who know whoever runs the server. This is for strangers. What it settled stays, but for the changes listed [below](#what-changes-from-adr-0014). Who somebody is, and how they sign in, is [ADR-0029](0029-foyers-own-accounts.md)'s. The order of work is [the plan](../design/homes-apart.md), the facts are in [the inventory](../design/homes-apart/inventory.md), and the figures are in [what was measured](../design/homes-apart/measured.md).

## Context

Foyer will run in two ways, from one image:

- **Alone:** one home, run by someone who lives there. As easy as now.
- **Shared:** many homes that don't know each other, run by somebody else. It starts small: one container with half a processor and 1 GiB, and a PostgreSQL with 2 GiB and about 35 connections. Containers are added when it's busy.

Today nothing in Foyer says which home a row, a figure in memory, a job or a file belongs to. When this was written there were 263 tables, 318 foreign keys between homes' tables and 26 background services.

## Decision

### 1. One address, and the home is in the sign-in

**Changed on 2 January 2027.** At first each home was to have an address of its own. Now there's one for everything, accounts included: nothing to choose, to change or to set up again, one certificate, one app on a phone. What the browser would have kept apart by itself we now have to, and this says how.

**The sign-in says which home it's for, and the membership whether they're in it, and as what.**

- **The home is in the encrypted cookie, and a signed claim (`home`) in each token.** It's never read from an address, a header, a field or a query. Adult or child is in neither: the membership is looked up at every request.
- **Signing in with one home goes straight there.** With several it's the last one used on that device, or else a choice. What the device remembers decides nothing.
- **Signed in with no home chosen,** only "Which home?", `/account` and signing out open. A home somebody isn't in is never named to them.

**Switching home** is a form that's posted, with the token against forged ones. The membership is looked up, a new session and a new cookie are made, and the old session is ended on the server, so a copy of its cookie is refused. That's for this browser only: other devices, assistants and the phone app keep theirs. **An assistant's token is for one home,** chosen when it's let in, and never follows a switch. An answer to the old cookie that comes late, be it a renewal or something slow, sets no cookie.

**One home at a time in a browser,** as its tabs share the cookie. So a tab can be of a home that isn't the sign-in's any more:

- **Each page carries the home it was drawn for, and says it with everything it asks:** forms, htmx, live connections, changes made offline, and what it only reads. So an old tab never shows a piece of the new home either.
- **It gives nobody anything.** It's compared with the sign-in's home and never used in its place. If they differ it's refused, and nothing is saved or shown.
- **What comes from a page of ours and leaves it out is refused** as well, and isn't taken for the sign-in's home. A first visit or a link from elsewhere comes from no page, and gets the sign-in's home.
- The page then says "You're in X now", with "Go to X" and "Switch back to Y". **What was typed stays on it.** After trying to save, it's "Switch back to Y and save": that switches, with a new session as always, and sends the same form again, in Y.

**What the browser keeps is kept by home and by person:** saved pages, IndexedDB, and the queue of changes. A change made in A is only sent while in A, and till then is shown as waiting. Switching with some waiting says so first. In B nothing of A's is shown, offline either.

**Notices come from every home somebody is in,** as a device belongs to the person in each. One for another home than the one that's open names its home, and opening it asks to switch first. So does a link somebody in another home sent.

| | **One address** | An address for each home |
|---|---|---|
| The app, certificates, passkeys | One of each | An app for each home, a wildcard certificate, two names |
| Changing it | Nothing to change | Apps, saved pages and notices set up again |
| Saved pages and the queue | **Ours to keep apart,** with tests | The browser does |
| Two tabs, two homes | One at a time. The other is refused, and says so | Work |
| A bad script in a page | Reaches the home it's signed in to. It could switch, for somebody with several | Reaches that home only |

The last line is the price. There's no script of anyone's in a page, and the rules for what a page may load stay as strict as they are.

**Inside,** Foyer calls itself and its parts at `localhost`. Those calls have no sign-in of somebody's browser to go by, so the home goes along with the proof that one of our own containers is asking (`OwnCall`, `FrontProof`), is part of what's signed, and is taken from nowhere else.

**Alone,** there's one home, and a sign-in is for it. Nobody is asked, and there's nothing to switch to.

### 2. People are in a home, accounts are above it

ADR-0029 left this to us.

- **`home.people` is a home's table.** Someone in two homes has a person in each, with the name, colour and kind they have there.
- **The account is what's the same in both.** `home.sign_ins` joins an account's subject to a person. It gains the home, and its unique indexes on the sign-in become one sign-in to one person *in each home*. `person_id` there stays unique by itself, as someone in two homes is two people rows. Names are unique in a home, so both may have a Sam.
- **The membership decides** who is in a home, and as what (ADR-0014, its step 7). It does so before anything here is kept apart.
- **"Who are you?" is asked only once the home is known,** and where there are many, only of somebody invited to it. It lists names, and a stranger may not have them.
- **A part says who did something by the person's id,** not by the subject of their sign-in, as many columns do today. A subject with the home beside it would be safe between homes, but is lost when somebody's sign-in changes.
- So what a person chose, their devices, their notices and every part's `person_id` are a home's without more work, and no id changes.
- **Above homes:** the schema `accounts`, `home.households` and `home.kept_sign_ins`. `home.memberships` and `home.sign_ins` are a home's: who somebody is in it. Which homes an account is in is asked of a function (section 3).

### 3. The database keeps homes apart

- Every table of a home's has `household_id`, and a policy: only rows of the home that's been said. **With none said, no rows come back and none go in.**
- **The home is in every foreign key** between two such tables. PostgreSQL checks a foreign key without asking the policy, so B could otherwise point at A's row.
- **The home is in the unique indexes two homes could both meet,** 57 of 328. They are those made only of words, dates or fixed numbers, and one whose id may be missing, where two missing ones count as the same.
- **The home comes first in the other indexes too,** for speed, unless they begin with somebody's id, which finds the rows by itself. Without that, one query took 138 ms in place of 6.
- "Set to nothing" names its one column, or it would clear the home as well.

**Two layers.** The policies are the one that can't be got round. Before them, each context filters by the home itself. Every one is a `PartDbContext`, which does it: a part writes nothing for it, and can't leave it out. A table that isn't a home's has to be named as such, with why:

| | EF Core's filter | The policies |
|---|---|---|
| What they catch | Ordinary questions and saves | Everything: SQL by hand, bulk work, a filter that was forgotten or left out |
| When | At once, in a part's own tests, and with one database user as well | Only as `foyer_app`, which a home alone needn't have |
| With no home said | No rows. Making or saving a row fails | No rows, and none go in |
| Another home's row | Isn't found. Saving, changing or deleting one that was read before is refused, and says so | Isn't found, and is refused |

- The filter is called `home`, and parts name the filters they leave out. A test fails for one that leaves out every filter, or this one, without a reason on its list; and for a home's table without the filter.
- The home is read as each question is asked. It's never in the model that EF Core keeps, nor in a compiled question.

**Two database users:**

| | Owns the tables | Policies hold for it | Used for |
|---|---|---|---|
| `foyer_owner` | Yes | No | Migrations, and nothing else |
| `foyer_app` | No | Yes | Everything Foyer does while it runs |

- **Shared,** the container that serves pages never has the owner's password. Migrations are a command, `foyer migrate`, run once before the new version starts.
- **Alone, there's one user, as now.** It owns the tables, so the policies are there and don't hold. That's right for one home. It migrates as it starts.
- **Foyer refuses a second home with one user.** At each start it looks at whom it's connected as. If that's an owner, a superuser or one that may pass by policies, it holds one home and no more.
- A home that runs alone may use two users as well, by a second connection string.
- **The policies aren't in the migrations.** They're made from each part's model as the owner's Foyer starts or `foyer migrate` runs. So no table can be forgotten, and going back a version, or turning them off, needs no migration back.

**Before a home is known** three functions, owned by the owner, answer one thing each: which homes this account is in, who this sign-in is in a home, and which home an invitation is for. Beyond that, the app can't read across homes. `sign_ins` and `kept_sign_ins` have the home and a policy as well, so once a home is known only its own are seen, as `PartsStore` needs.

**What it doesn't stop:** somebody who can run any SQL as the app can say any home. It catches a filter that was forgotten, not a break-in.

### 4. The home is said in one place, and costs nothing

Every query of Foyer's goes through one source of connections, and that says the home.

- A page opens a connection about 34 times and asks about 48 questions. One more trip each time would be felt once the database isn't next door.
- So **`SET foyer.household = '…'` goes in front of the first question, in the same message.** It took 0.43 ms with it and 0.43 without. Asking separately took 0.64.
- **Before EF Core saves, it's asked by itself.** EF counts the answers to a save, and one more in front made it fail (tried).
- **It's said with every question,** and nobody remembers what a connection was told. PostgreSQL takes the setting back with anything that's undone, and a connection may be kept open while the home changes. Said once for a connection, it gave one home another's rows (tried).
- Npgsql clears it when a connection goes back to the pool (tried), and a connection string can't stop that.
- The same place sets which schema a part uses, so **every part shares one pool.** Today each has its own.

### 5. Few connections, however many homes

| For each container | |
|---|---|
| Foyer, all parts | 6 |
| Accounts, as their own user | 1 |
| Listening for changes | 1 |
| **Together** | **8** |

Three containers and one more during a deploy are 32. Three are left for migrations and a person. Today one container may take up to 50.

- 20,000 questions for 500 homes, 64 at a time, went through 6 connections in 2.1 seconds, and none got another home's answer.
- **Nobody holds a connection while waiting** for a bank, a model, a file or another connection. With six, a few that do would stop everyone. A test fails for anything that opens a second while it has a transaction. Feeding's `Turns` and `ChangingPeople` do today.
- **A pooler in front of the database** that lends a connection for one transaction at a time (PgBouncer's usual way) would mix homes up, as the setting stays with the connection. Foyer doesn't use one. If it must, every question has to be in a transaction with `SET LOCAL`.

### 6. One question finds the work that's due

Today each job wakes by itself, mostly every 30 seconds. One quiet home costs 11 statements a second and keeps a container busier than what hosts call idle. With a loop for each home it would grow with every sign-up.

[ADR-0030](0030-what-is-due-and-what-a-phone-does.md) works this out, and **it's built before anything else here.** What matters for homes:

- **`home.due` is a table of the installation's:** home, part, job and times. It says nothing of what is due.
- **One question, for every home:** the ten longest due, taken for two minutes, with rows that another container holds passed over. So two containers never get the same. With 500 homes and 10,000 rows such a question took 0.5 ms and 157 bytes with nothing due.
- **Then the work is done as that home,** through the policies. One that fails or hangs doesn't stop another's, and has a time limit.
- **Each job says when it next has something to do,** and any change a home makes has its jobs look again. So a home nobody uses isn't looked at.
- **Never twice:** what can't be had back, such as a notification, is also claimed in the home's own table before it's sent, as now.
- **Tidying** is done once a night for a home that was used that day, one job for each part, and monthly for the others. Otherwise 500 homes would keep a container awake with sweeping.
- **Weather, calendars and banks** are fetched when somebody looks or a reminder needs them, and not by the clock for a home nobody opens. ADR-0030 leaves this to us: it comes with step 12 of the plan.

**One container must always run,** or nobody's timer rings.

### 7. Memory has one limit, for all homes together

- Everything remembered for a home is in one store, with the home in its key. **The limit is for the whole store** (128 MiB in each container), and what's longest unused goes first.
- **The store is .NET's own `HybridCache`**, not one of ours: memory in front, and behind it nothing or any store .NET has a driver for. One class, `HomeMemory`, is the only way to it. It makes the cache itself and puts it nowhere else, so no part can get round it. It puts the home in every key and as a tag on every entry, and fails without a home.
- **Behind it is nothing, or Valkey,** as whoever runs Foyer says (`Memory__Store`, `memory` or `valkey`). Nothing is the usual, and one container needs no more. Valkey is BSD-3 and the client MIT. Anything else that speaks Redis's protocol does as well, as only old commands are used. PostgreSQL isn't offered as a third: it would save little of what it costs, as a page's answers come from there anyway.
- **Who may open what, and a home's settings, stay in each container's memory, and never go to Valkey.** They decide what somebody may do. From a store that several write to, an old answer could come back after a newer one, for as long as it's kept. In one container they're as new as one short question to the database a second. So that the others don't wait for that second, a container that changes them says so through PostgreSQL's `NOTIFY` (`ContainersSignal`), which home and which kind, and the others read again.
- **What is in Valkey is never out of date,** because its key says what it was worked out from: the version of the records, the date, the settings, who asks, and which build of Foyer worked it out. So nothing has to be taken out when something changes, and a new release never reads an old one's.
- **Everything in Valkey is locked and signed** with the keys that Foyer's sign-ins are locked with, together with the name it's under. It holds people's money, and such a server often has no password, no encryption on the way and somebody else's things beside it. Whoever reads it learns which home has something, and not what. Whoever can write there can't pass anything off as Foyer's, or give one home what's another's. Tokens, passwords and keys aren't put there even so.
- **So containers that use Valkey need the same keys.** Without a folder for them, Foyer says at start that it can't use Valkey, and why. With a folder that isn't shared, each container's keys are its own, and every entry would fail one by one without a word. So each leaves a small locked mark there. One that can't open the mark it finds says so as an error and keeps to its own memory.
- **Valkey away is never a fault.** Nothing is only there. Foyer reads from the database, says it once, and looks for Valkey every five seconds. A page waits half a second at most, and only the first does.
- **What's going on isn't remembered:** work under way, turns, open connections, what may be used once. That's in fields of its own, each with its home, listed by a test. Four of them are wrong with two containers and go in the database: section 8.
- **Large work is done one at a time in a container,** and homes take turns. Comparing 30 years in Prospera holds about 280 MB. Two at once wouldn't fit beside Foyer's own 470 MB.
- A test lists every singleton and static that can change, and fails for a new one that hasn't said whose it is.

### 8. Several containers

Nothing may rely on the next request reaching the same container. Six things do today, and are listed in the inventory. The worst are a file waiting between two pages, an answer Lumen is writing, and Mise's queue of notices. They go in the database. Live pages keep their connection to one container, which hears of changes through the database.

### 9. One home's bad day stays its own

| What | Limit |
|---|---|
| Requests, for a home and at once | In the front, beside each person's |
| A question to the database | 30 seconds, then it's stopped |
| Waiting for a turn | Five seconds. The home is in every turn's name, so one never waits for another. Four places in Prospera that lock a whole table take a turn in its place. Changing who's who (`ChangingPeople`) holds one lock for everyone while it asks every part: it becomes a home's, and no longer holds a connection |
| Large work | Turns, and a time limit |
| What's fetched by the clock | Only for a home that's used (section 6) |
| Rows and files | A size for each home, counted nightly, with a warning at 80% |
| Models, mail, fetching from outside | An amount a day for each home |

All of these are settings, and generous to begin with.

**Cameras, room sensors and Home Assistant aren't offered where there are many homes,** to begin with: they're at addresses inside somebody's house. Whatever else a home sets itself, such as a calendar's address, goes through `SafeHttp`, which refuses private addresses. Otherwise a stranger could look around the host's network.

### 10. What whoever runs it can see

- **In Foyer: how many homes, how large, when last used, whether their jobs fail.** No names, no contents, and no way to enter a home.
- **With the database and the keys: everything.** That's so in any design where the server works out dinner, budgets and reminders. People are told plainly before they begin.
- Backups are encrypted, and few hold the keys. Opening the database by hand needs a reason and is noted. Logs have ids and never words.
- **Support** helps with an account as ADR-0029 says. To see a home, they're invited by it, as a guest with an end.

### 11. Taking it away, closing and deleting

- **Export:** an adult gets one file with every row of the home's, by table, and its files. It goes by the list of tables, so a new one can't be left out. Secrets (tokens to a bank or calendar) are left out, and it says so.
- **Closing:** an adult, after signing in again. All adults are told. It's shut at once, jobs stop, and any adult may open it again for 30 days.
- **Deleting:** after that, its rows from every table, in small amounts so others don't wait, then its files. A test counts what's left in each table: nothing.
- **Backups** still have it until they're replaced. The ids of deleted homes are kept apart from the database, and deleted again after a backup is put back.
- **Bringing a home that runs alone into a shared Foyer** is for later, and not in the plan. The export is made so that it could be read in again.
- **Putting one home back:** a script copies its rows from a backup restored elsewhere. It's rehearsed, as one home's mistake can't be undone by putting everybody back.

### 12. A home on its own has nothing new to do

One container, one database user, one address, no new setting and no new step. An update adds the column by itself. The policies are there and don't hold. Tests start Foyer with today's `docker-compose.yml` and `.env` and nothing else, at every step.

## What changes from ADR-0014

| It said | Now | Why |
|---|---|---|
| Name and colour move to the membership, and `person_id` points at the membership | People stay, and are a home's | The account is now what's above homes. Nothing has to be moved |
| Forced policies | Policies that are on, and not forced | Forced, the owner sees nothing either, so a migration that puts rows right would quietly do nothing. The way round needs a superuser, which a managed PostgreSQL doesn't give. **This departs from ARCH-023.** In its place Foyer checks at each start that it isn't the owner |
| Two users always | One is enough for one home | No new steps |
| The home is in every unique index | In the 57 that need it. In the others for speed | The rest have somebody's id in them |
| An address, a certificate and a line in Entra for each home | One address, and accounts of Foyer's own | Nobody can do that by hand for each sign-up, and the home is in the sign-in |
| One shared loop, a household at a time | One question for all of them, then only those with something due | 500 homes, and a container that should be idle |
| Nothing on size, memory, connections, several containers, limits | Sections 5 to 9 | Strangers, and a small start |
| Signing up by oneself is left out | ADR-0029's, and shut until this is done | |

## Considered

- **A store of our own for what's remembered,** as it was first built. It did the same with one container. But it was ours to keep right, and couldn't be put in Valkey.
- **`HybridCache` with its own ways between containers.** It reads once when a tag was taken away and never looks again, so the other containers would go on with what was forgotten. That's why they're told.
- **A database for each home.** Apart by itself, and easy to delete. But 500 pools, or a new connection for every page, and 500 migrations at each deploy. Not with 35 connections.
- **A schema for each home.** The same migrations, and 130,000 tables.
- **A container for each home.** That's Foyer alone, many times over. Each takes about 470 MB.
- **A filter in EF Core only.** SQL by hand passes by it, and so does one forgotten `IgnoreQueryFilters`. Nothing would notice. It's the first of two layers.
- **An address for each home.** Decided at first, and given up: see section 1.
- **One user that changes to a lesser one (`SET ROLE`).** It could change back, and would need a right that some databases don't give.

## Consequences

- Large: every part, with other features waiting. Until the last step there's one home and it's always fit to run.
- Each table a part adds needs the home. A helper does it, and a test fails without it.
- `LIKE` and searching by words can't use an index under a policy, as PostgreSQL won't run them before it. They look through one home's rows only, which is fast enough: 0.4 ms for recipes. Two indexes on an old chat of Feeding's are no longer of use.
- PostgreSQL's `jit` should be off. With it on, one of Prospera's questions took 289 ms and with it off 56. That's so today as well.

**We'd think again if** one home needs more than its share of a database, a home must be kept in another country, or homes want records that not even the host can read.
