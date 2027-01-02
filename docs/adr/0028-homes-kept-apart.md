# 28. Homes kept apart

2 January 2027. Status: accepted, not started

Brings stage 3 of [ADR-0014](0014-people-guests-and-households.md) up to date. That was written for a second family who know whoever runs the server. This is for strangers. What it settled stays, but for the changes listed [below](#what-changes-from-adr-0014). Who somebody is, and how they sign in, is [ADR-0029](0029-foyers-own-accounts.md)'s. The order of work is [the plan](../design/homes-apart.md), the facts are in [the inventory](../design/homes-apart/inventory.md), and the figures are in [what was measured](../design/homes-apart/measured.md).

## Context

Foyer will run in two ways, from one image:

- **Alone:** one home, run by someone who lives there. As easy as now.
- **Shared:** many homes that don't know each other, run by somebody else. It starts small: one container with half a processor and 1 GiB, and a PostgreSQL with 2 GiB and about 35 connections. Containers are added when it's busy.

Today nothing in Foyer says which home a row, a figure in memory, a job or a file belongs to. When this was written there were 263 tables, 318 foreign keys between homes' tables and 26 background services.

## Decision

### 1. An address for each home

`maple.homes.example`, under one name, with one wildcard certificate. Accounts are somewhere else, `accounts.foyer.example` (ADR-0029).

| | **An address for each home** | One address, and the home is chosen |
|---|---|---|
| Saved pages | The browser keeps them apart | One store. Every saved address needs the home in it |
| Changes waiting offline | Each goes to its own home | A change made in one home could be sent after switching to the other |
| Two tabs, two homes | Work | The last choice wins in both, unless the home is in every address |
| Cookies | One home's never reach another | One cookie opens all |
| The app on a phone | One for each home, with its name | One |
| Notifications | The link opens the right home's app | The link must switch home first |
| A bad script in one home's page | Reaches that home only | Reaches every home the person is in |
| Passkeys | At the accounts' address, so one opens every home | The same |
| What it costs | Two names, a wildcard certificate, a way to change address | A piece in the path of 357 pages and everything that links to them |

So the browser does most of the keeping apart, with no code of ours.

- **The address says which home is wanted. Membership says whether it's theirs.** The home is never read from a field, a query or a header that came from outside.
- **An address nobody has and a home one isn't in look the same:** sign in, then "There's no home here for you".
- The address is a plain word its home picks. Foyer suggests some, and says not to use a surname. With a wildcard certificate no home's address is in the public lists of certificates.
- **Cookies** are `__Host-`, for that address alone. The name homes are under goes on the Public Suffix List, so no home can set a cookie for the others. It's not under the accounts' name, nor the other way round.
- **A token is for one home,** which is its audience. Another home refuses it (IDN-033). This holds for the API, `/mcp` and the phone app.
- **A home may change its address.** Passkeys don't notice. Apps on phones, saved pages and notifications have to be set up again, and it says so first. The old address leads to the new one for 90 days, and nobody else may have it for a year.
- **Inside,** Foyer calls itself and its parts at `localhost`, where the address says nothing. So the home goes along with the proof that one of our own containers is asking (`OwnCall`, `FrontProof`), is part of what's signed, and is taken from nowhere else.

**Alone,** the setting `Foyer:HomesUnder` is empty. Then every address leads to the one home, as now.

### 2. People are in a home, accounts are above it

ADR-0029 left this to us.

- **`home.people` is a home's table.** Someone in two homes has a person in each, with the name, colour and kind they have there.
- **The account is what's the same in both.** `home.sign_ins` joins an account's subject to a person. It gains the home, and its unique indexes on the sign-in become one sign-in to one person *in each home*. `person_id` there stays unique by itself, as someone in two homes is two people rows. Names are unique in a home, so both may have a Sam.
- **The membership decides** who is in a home, and as what (ADR-0014, its step 7). It does so before anything here is kept apart.
- **"Who are you?" is asked only once the home is known,** and where there are many, only of somebody invited to it. It lists names, and a stranger may not have them.
- **A part says who did something by the person's id,** not by the subject of their sign-in, as many columns do today. A subject with the home beside it would be safe between homes, but is lost when somebody's sign-in changes.
- So what a person chose, their devices, their notices and every part's `person_id` are a home's without more work, and no id changes.
- **Above homes:** the schema `accounts`, `home.households`, `home.sign_ins` and `home.kept_sign_ins`. `home.memberships` is a home's.

### 3. The database keeps homes apart

- Every table of a home's has `household_id`, and a policy: only rows of the home that's been said. **With none said, no rows come back and none go in.**
- **The home is in every foreign key** between two such tables. PostgreSQL checks a foreign key without asking the policy, so B could otherwise point at A's row.
- **The home is in the unique indexes two homes could both meet,** 57 of 328. They are those made only of words, dates or fixed numbers, and one whose id may be missing, where two missing ones count as the same.
- **The home comes first in the other indexes too,** for speed. Without that, one query took 138 ms in place of 6.
- "Set to nothing" names its one column, or it would clear the home as well.

**Two database users:**

| | Owns the tables | Policies hold for it | Used for |
|---|---|---|---|
| `foyer_owner` | Yes | No | Migrations, and nothing else |
| `foyer_app` | No | Yes | Everything Foyer does while it runs |

- **Shared,** the container that serves pages never has the owner's password. Migrations are a command, `foyer migrate`, run once before the new version starts.
- **Alone, there's one user, as now.** It owns the tables, so the policies are there and don't hold. That's right for one home. It migrates as it starts.
- **Foyer refuses a second home with one user.** At each start it looks at whom it's connected as. If that's an owner, a superuser or one that may pass by policies, it holds one home and no more.
- A home that runs alone may use two users as well, by a second connection string.

**Before a home is known** three functions, owned by the owner, answer one thing each: which home has this address, which homes this account is in, and who this sign-in is in this home. Beyond that, the app can't read across homes. `sign_ins` and `kept_sign_ins` have the home and a policy as well, so once a home is known only its own are seen, as `PartsStore` needs.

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

- Everything remembered for a home is in one store, with the home in its key. **The limit is for the whole store** (128 MiB where there are many homes), and the home longest unused goes first. A home left for 15 minutes is forgotten.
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
| A certificate and a line in Entra for each address | One wildcard certificate, and accounts of Foyer's own | Nobody can do that by hand for each sign-up |
| One shared loop, a household at a time | One question for all of them, then only those with something due | 500 homes, and a container that should be idle |
| Nothing on size, memory, connections, several containers, limits | Sections 5 to 9 | Strangers, and a small start |
| Signing up by oneself is left out | ADR-0029's, and shut until this is done | |

## Considered

- **A database for each home.** Apart by itself, and easy to delete. But 500 pools, or a new connection for every page, and 500 migrations at each deploy. Not with 35 connections.
- **A schema for each home.** The same migrations, and 130,000 tables.
- **A container for each home.** That's Foyer alone, many times over. Each takes about 470 MB.
- **A filter in EF Core only.** SQL by hand passes by it, and so does one forgotten `IgnoreQueryFilters`. Nothing would notice.
- **One user that changes to a lesser one (`SET ROLE`).** It could change back, and would need a right that some databases don't give.

## Consequences

- Large: every part, with other features waiting. Until the last step there's one home and it's always fit to run.
- Each table a part adds needs the home. A helper does it, and a test fails without it.
- `LIKE` and searching by words can't use an index under a policy, as PostgreSQL won't run them before it. They look through one home's rows only, which is fast enough: 0.4 ms for recipes. Two indexes on an old chat of Feeding's are no longer of use.
- PostgreSQL's `jit` should be off. With it on, one of Prospera's questions took 289 ms and with it off 56. That's so today as well.

**We'd think again if** one home needs more than its share of a database, a home must be kept in another country, or homes want records that not even the host can read.
