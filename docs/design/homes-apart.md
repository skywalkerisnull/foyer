# Keeping homes apart: the plan

**Agreed, not started.** 2 January 2027. What is decided and why is in [ADR-0028](../adr/0028-homes-kept-apart.md). This is how it's built: small pull requests, each leaving main fit to run for the one home there is.

- [The inventory](homes-apart/inventory.md): every table, key, singleton, job, file name and outside address, and what becomes of each. Found in the code and a database just made, and held by tests (step 1).
- [What was measured](homes-apart/measured.md).

## Rules for every step

- **The one home there is notices nothing,** and a home that runs alone gets no new setting and no new step.
- **The version before can still run** on the tables, until step 14 says otherwise. So things are added first, and taken away a release later.
- **A second home can't be begun outside tests** until step 17.
- Tests before code. Whether they passed is Meridian's to say.
- One pull request changes the tables of one part only.

## The order

| | What | Parts at once? |
|---|---|---|
| 1 | The lists, as tests | |
| 2 | Every request, job and call knows its home, and the membership decides | |
| 3 | One way to the database, which says the home | |
| 4 | Work that's due, in one question. **Built before step 1, by [its own plan](due-and-sync.md)** | |
| 5 | What's both the installation's and a home's is split | |
| 6 | The column, the keys and the indexes. Then who did it, by person and not by sign-in | After `home`, yes |
| 7 | Memory, live pages and turns by home | Yes |
| 8 | Files, and copies that were schemas | Yes |
| 9 | Two homes in tests, and the test that goes through everything | |
| **10** | **The policies are turned on** | |
| 11 | A home that runs alone may use two database users | |
| 12 | Limits | Yes, with 13 |
| 13 | Several containers | Yes, with 12 |
| 14 | What was only for going back is taken away | Yes |
| 15 | An address for each home | |
| 16 | Export, closing, deleting, putting one back | |
| 17 | The rehearsal of a shared Foyer, and then a second home may be begun | |

Step 1 comes after `people-3-sign-ins` and `people-4-merging`. It may land before or after step 4, which adds `home.due` and takes the place of most background services: whichever is second answers for it in the lists.

---

### 1. The lists, as tests

**Changes:** nothing that runs. In `tests/Foyer.IntegrationTests/HomesApart/`:

- `Found` starts Foyer whole, with its real parts, on an empty database, and finds everything there is.
- `Whose` is all that's decided by hand: whose each thing is, and what becomes of it.
- `HomesApartTests` holds the one against the other. What's new and has no answer fails, and so does an answer for what's gone.
- `InventoryTests` writes the inventory from both, when asked.

| Read from | Every |
|---|---|
| The database | table. Rows that come with one. Trigger, view that reads as its owner, rule of overlap |
| The running app | background service. Singleton with something in it that changes. Part that keeps files |
| The built code | static that can change. Key that only the server's files may say |
| The sources | SQL by hand, connection opened by hand, whole table held, shared cache, queue, hub and what tells it something, outside address |

- **Foreign keys and unique indexes need no list.** A table on no list has to be kept apart already: it has the home, and so has each key that two homes could meet in. That rule has a test of its own, on tables that break it one way each.
- **A key that's the same in every home is on a list, `Whose.FixedKeys`.** A check or a default with the value written out tells. Three tables have one: `home.weather_place`, `prospera.assumptions` and `prospera.budgets`. A second home couldn't have its row, and a uuid alone looks like somebody's own id.
- **Settings need none either:** each declares who may set it.
- **A home's table goes through two lists,** and the tests say when it can go from one to the next:
  - **`Whose.NotYet`: no home in it yet,** or not in each key and index. Each part's share of step 6 takes its own off. **Empty before step 10:** the policies need the column and the new keys, and the old ones aren't in their way.
  - **`Whose.OldKeys`: an old key or index is still beside the new,** for the version before. Step 6 puts it there, and step 14 takes it off. **Empty before a second home may be begun,** which would be refused what the first has.
- In the same way, lines move from "has to change" to "is fine" as steps 2, 3, 4, 7 and 8 are done.

**Taken back by:** reverting. Nothing was deployed.

### 2. Every request, job and call knows its home, and the membership decides

Three pull requests.

- **2a.** `CurrentHome`, for the length of a request or a job. The front sets it, to the one home there is. `OwnCall` and `FrontProof` carry it inside, signed. That's the calls a page makes to `localhost`, YARP to a part in another container, `/_models`, `_parts` and `/mcp`. [As built](#2a-as-built).
- **2b.** `Whom` gains the home, and a home's setting asked for where nobody has said the home has no answer. [As built](#2b-as-built).
- **2c. `home.memberships` decides.** This is step 7 of ADR-0014, and it's written but not read until now. Once the home is known, whoever asks is looked up in it: no membership, or one that has ended, is not being in this home. With a provider from outside, the lower of the membership and the token's role holds, as ADR-0014 says. With Foyer's own accounts the token has no role, and the membership alone does. The role leaves the cookie.

It comes here, as the accounts' step 3 and the two-household test both need it. Before it's deployed, `deploy/check-people.sh` counts who has no membership or another kind than their role: an adult puts those right first, or somebody would be shut out.

**Tests for 2c:** each pair of role and membership. An ended membership is out at the next request, in a browser, with a token and in a live page. The last adult can't be lost. Someone signed in with no membership gets no name, page or count from this home.

**Tests for the others:** a call inside without a home is refused. A home in a header, field or query from outside changes nothing. Every endpoint in the app is asked once, in both arrangements, and had a home. The setting tests go on as they were.

**Taken back by:** the version before, which reads the role from the token. Someone whose membership was ended is then let in again if their token still says so, so that's looked at first. No table changes. In the split arrangement all containers change version together, as now; what shows while two versions run is [below](#2a-as-built).

#### 2a, as built

- **`HomeGate`** says the home, before signing in, limits or settings come into it. At the front, what comes from outside is for the one home there is. A call of ours is for the home in its proof, and that has to be a home that's here. Only the health checks are no home's (`NoHome`).
- **Every call inside has one proof, `OwnCall`, with the home signed into it:** a page to its own API, the front to a part, a part to the front. Without a home it can't be made, and that fails loudly. `FrontProof` and `ModelProof` are for one home as well: in another they aren't a proof.
- **A part's own container refuses** what says no home, with the answer of an address that isn't there. Only our own containers ask it.
- **Work that outlives its request** or leaves it is told the home as it begins: Lumen's answers, Feeding's, and what parts draw around a page. SignalR's hubs and the tools at `/mcp` have it from the request.
- **Step 15** changes one thing here: at the front the home comes from the address, and `localhost` names none.

**While containers of two versions run side by side,** for the moments a split install is brought up to date, or taken back:

| | |
|---|---|
| New front, part from before | Works. The part doesn't read the home |
| Front from before, new part | Pages, forms, the API and live pages work: the part sees another version's build on the request and takes the one home. Home, search, the calendar and "Needs a look" are without that part, as when it doesn't answer. Removing, linking or merging people says it can't be reached |
| Part from before, asking the new front | Links to other parts work, and count towards that person's own limit. A question to a model gets "didn't answer" |

Nothing is saved in the wrong place or lost, and it ends when the last container is replaced. A front of the *same* version that forgot the home is refused. The leniency is one method, `HomeGate.IsFromTheVersionBefore`: it goes in the release after, and has to be gone before a second home (step 15). In one container, as Foyer is installed, none of this happens.

**What 2a needs from the loop** (step 4). None of today's background jobs calls inside. Since 2b they're all begun in the one home, as they read its settings. The loop then has three things to do, all where it opens a home:

1. `using var _ = CurrentHome.Be(row.HouseholdId)` around the job, before its scope is made, and `CurrentHome.None()` for a row without a home. The home is the row's, never looked up.
2. A new row takes `CurrentHome.Id`, in a request and in a job alike.
3. If a job is begun with no flow of its context, from a timer or a queue, that line goes inside what's begun. `CurrentHome` goes along with what's awaited and nothing else.

#### 2b, as built

- **`Whom` takes its home from `CurrentHome`** as it's made. `Whom.Platform` has none, and a setting that's Foyer's alone needs none. Anything else without a home fails, by every way there is to ask. Nothing falls back to the one home.
- **The plan had each place hand the home over, for the compiler to find.** There are some 400 of them, and each could only have handed over `CurrentHome.Id`: no check, and a clash with every other branch. So it's refused when asked, in the one place every answer comes from.
- **Today's background jobs are begun in the one home,** by one line in `StartFoyerAsync`, and stay in it. None of them was changed. A request doesn't get a home that way: only `HomeGate` gives it one.
- **That line goes when the loop has the last of the jobs** (step 4), and must be gone before a second home (step 15). Until then a job the loop opens for the installation's own work would find the one home there, so it says it has none.
- **The line can't be forgotten.** As long as it's there, `Homes` takes no second home, and Foyer doesn't start on a database with two. `CurrentHomeTests` and `HouseholdRecordsTests` check both, and say what to take out first.
- **What a test asks of a server's services itself** is done in the home that server has. `tests/Support/TheirHome.cs` sees to it wherever a test reaches for them. That would hide a job or a call that forgets its home. So for each part, and for Foyer's own, a test without any (`TheirHome.Nobody()`) asks for a page and waits for a round of background work, begun by Foyer itself (`KnowsItsHomeTests`). The tests of step 4's loop say it too.
- The answers themselves are still kept once for the whole installation. Step 7 keeps them by home, in `SettingsReader.Of`.

**Taken back by:** the version before. No tables change.

### 3. One way to the database, which says the home

**Changes:** one `NpgsqlDataSource` for a container (`ModuleDatabase.Pool`), and `SaysTheHome`, an interceptor for all six contexts:

- It puts `SET foyer.household` and the part's `search_path` in front of **every** question, in the same message. Before a save it asks by itself.
- **It remembers nothing of what a connection was told.** The plan was to say it once after a connection opens, and again after a rollback. [Tried](homes-apart/measured.md#the-trial-before-step-3), that gave one home another's rows when the home changed on an open connection, and none at all after a transaction was let go of without a word, which EF Core doesn't tell of. Saying it every time costs no more. A test keeps the old way, and shows that it fails.
- `jit=off`, and a pool of 20. Where there are many homes, the connection string says `Maximum Pool Size=6`, after step 7.
- Whatever the connection string says, a connection forgets its home when it goes back to the pool (`No Reset On Close` is off), and an error never quotes a row.

Outside the pool, each on a connection that goes when it's closed: migrations and the turn they take, as the owner, and Feeding's listening. What writes its own SQL uses `CommandOfItsOwn`.

**Tests:** reading, saving one and many, bulk changes, upserts, SQL by hand, after a rollback and after an error, each on a small table with a policy. 20,000 questions for 500 homes over 6 connections, none wrong. For 15 seconds, everything that can break off half way, for 30 homes over 4 connections. Every page that takes nothing in its address, with a pool of 2 and two readers, to find who holds one while opening another. Opening a connection anywhere else fails a build.

**Taken back by:** the version before. **The riskiest step for the home there is before step 6, as every query goes through it.** It's deployed alone, and left for some days.

### 4. Work that's due, in one question: built first, and not here

**This is steps 1 to 4 of [What's due, and two calls for phones](due-and-sync.md)** ([ADR-0030](../adr/0030-what-is-due-and-what-a-phone-does.md)). It goes before step 1, by itself: it's worth having for one home at once, and step 2 then finds one loop to give a home to, in place of 26 jobs. The number stays, as other plans name these steps.

`home.due` has the home in it from its first day. The claim is EF Core's, with `ForUpdateSkippingHeld`, so no SQL is written by hand for it. Rows without a home are the installation's work, which the accounts may use for their waits.

**What's left to do here, each in the step where it belongs:**

| Step | |
|---|---|
| 1 | The loop, its jobs and `home.due` are found by the lists, and get an answer in them |
| 2 | The loop sets `CurrentHome` from the row, in the one place where it opens a home ([how](#2a-as-built)) |
| 3 | The loop's own question is asked with no home. A save touches the rows, in place of the middleware in front of requests, so what has no request is covered too |
| 9 | Two homes' jobs in the big test |
| 12 | A limit on how long one home may take, and how often |
| 17 | 500 quiet homes, and two containers that never do a job twice |

### 5. What's both is split

`home.parts`, `home.setting_values`, `home.setting_changes`, `home.settings_version` and `home.settings` hold both kinds of row. Each gets a table beside it for the installation's own:

| Held both | The installation's now | The home's, where they were |
|---|---|---|
| `parts` | `running_parts`: set up here, its features, and which container runs it | On or off, adults only, only those let in |
| `setting_values` | `server_setting_values`: the server's files and Running Foyer | The home's, a child's or a person's |
| `setting_changes` | `server_setting_changes` | The same |
| `settings_version` | `server_settings_version` | One row, and one for each home after step 6 |
| `settings` | `server_marks`: which gateway the homes' yeses were for | Models chosen, what's agreed to, and what an older version reads |

**For one release both are written, and the new one is read.** Foyer goes on writing the old tables just as the version before does, and triggers there copy what's the installation's to the new. So it doesn't matter which version writes: both find it, in the same transaction. There's no second way of writing to forget, and nothing to compare as Foyer starts.

- **A change still takes the home's version first,** so changes take turns as before, and two versions can't each wait for the other. The installation's version is moved by the trigger.
- **What's kept in memory says both versions** (`SettingsMark`). What's new is after the one for a home's rows, and after the other for the installation's.
- **`changed_by` has no foreign key in the new tables,** as nothing of the installation's may point at a home's row. Whoever is gone is nobody there too.
- A part that a home has no row for isn't there for that home. So beginning a home (step 9) has to make them.

**Two releases follow, before step 10:**

1. Foyer writes the new tables itself, and a change to the installation's no longer takes a home's version. The copying stays, for going back to this one.
2. The triggers, the installation's rows in the old tables and their columns go. The five go from `Whose.Both` to `Whose.NotYet`, and get the home as the others do. Step 10 needs `Whose.Both` empty too.

**Tests:** the same answer from both for every setting and level, and for parts, history and marks. What the version before writes is taken up by this one while both run. A database from before is brought over whole. The rehearsal changes settings in the old version, and they're there when it goes forward again.

**Taken back by:** the version before, which reads the tables it knows, and finds all that was changed.

### 6. The column, the keys and the indexes

Seven pull requests or a few more: a helper (`KeepApart`, for migrations), then `home`, then feeding, potager, tablinum, mise and prospera in any order. Mise and Prospera may be two or three each.

For each table of a home's, in this order:

1. `household_id uuid NOT NULL`, **with the one home's id as its default.** So the version before, which doesn't know the column, still writes rows that are right. PostgreSQL notes it without writing the table again.
2. A unique index on (home, id) where others point at it. There are 71.
3. Foreign keys with the home, `NOT VALID`, then `VALIDATE`. `SET NULL` names its column.
4. Unique indexes with the home, beside the old ones. The same for a key that's the same in every home (`Whose.FixedKeys`), and for what points at it. `Upserts.cs` names the new one.
5. The home first in the others. 45 tables have no index but their primary key, so they get one of their own.

**In three migrations for each part:** 1 and 2 with the keys `NOT VALID`; `VALIDATE`; 4 and 5. Each migration is one transaction, and what the first `ALTER` locks stays locked to its end, so `VALIDATE` in the same one lets nobody write. Tried with 235,000 rows: under a second for each part. The longest anyone waited was 0.24 seconds with one migration, and 0.07 with three.

**One question to look at:** Prospera's reconciliations by account took 12 ms, and 43 with 31 homes, as it reads every home's reconciliations for each payment it counts. Of 717 questions it's the only one that became much slower.

**In `home`, who's who** is where two homes would meet first:

| Unique today | Then | So that |
|---|---|---|
| `people.name_key` | Home and name | Both homes can have a Sam |
| `people.subject` | Home and subject. The column goes in step 14, as `sign_ins` says the same | One account is a person in each of two homes |
| `sign_ins` (issuer, subject) and (issuer, `object_id`) | The home with each | The same |
| `sign_ins.person_id` | **As it is** | Someone in two homes is two rows in `people`, so each still has one sign-in |

The old ones stop a second home from having a Sam until step 14 drops them, so each table goes to `Whose.OldKeys` here. In the tests of step 9 they're dropped already.

**Then who did it, by person (6b),** a pull request for each part, after its column. Many columns say who by the raw subject of a sign-in: most of Mise's "by" columns, `meal_votes.voter_subject`, the garden's notices, spray waits and frost nights. `PersonColumnsTests` lists them as "a sign-in".

- **They become `home.people` ids,** each with a foreign key that has the home in it. With the home beside it a subject would be safe between two homes, so this isn't what keeps them apart. It's for when somebody's subject changes: another provider, a provider registered afresh, or a new account let into their place. Their votes, notices and "added by" would then be nobody's.
- A column for the id is put beside the old one. It's filled as Foyer starts, asking `IPeople` whose a subject is (a new question for it), as no part reads `home`. Both are written for a release, and the id is read. The old one goes in step 14.
- A subject nobody has any more leaves the id empty, and is shown as somebody who has left.
- **Two things change.** When a sign-in moves to another person, what was done stays with the person it was done as. And two people made one are joined by id, so `MergedPeople` and `GardenPeople` take these columns in, and the "a sign-in" lines leave the list.
- **These stay a sign-in's,** as that's what they're about: `sign_ins`, `kept_sign_ins`, `sent_changes.sent_by` (has this sign-in sent this already; kept briefly, and gains the home) and `merges.by_*` (who it was then). Feeding's old chat goes with the chat. Prospera's are step 6 of ADR-0014.
- **New columns from now on** are person ids. The list in `PersonColumnsTests` may only get shorter.
- **Before the accounts' step 8,** where a new account may take somebody's place.

On an empty database there's no home yet when the tables are made. `home`'s first migration of this kind makes it, and `HouseholdRecords` takes it over.

**Tests:** the catalogue tests of step 1, for the tables that left "not yet". Migrating from the version before with a made-up home: every row there, the same, with the home's id. The time it takes with 1.4 million payments. Starting on an empty database. For 6b: somebody's subject changes, and their votes, notices and weeks are still theirs.

**Taken back by:** the version before. What it writes in the meantime has no person's id, and gets one at the next start. Columns, keys and indexes may stay. If a migration stops half way it's undone, as each is one transaction. It gives up if it waits five seconds for a table.

### 7. Memory, live pages and turns by home

- One store, `HomeMemory`, with one limit for all homes. What "has to change" in the inventory's "Kept in memory" moves to it, a part at a time.
- A SignalR group for each home. `ChangeSignal` says which home.
- **`PartsStore` keeps who's who by subject alone:** what somebody may open, their time zone, and whether they're confirmed. With one account in two homes, what one home allowed would hold in the other. It's kept by home, and then by subject. It's the one to do first, as it decides who may see what.
- **`ChangingPeople`** ("home.who") is one lock for the whole database, held while every part is asked, so a merge in one home would stop all the others for its length. Putting the home in its name isn't enough: it also keeps a connection all that time, and there are only six. It becomes a row for each home, with who has it and until when, made longer while the work goes on. Whoever finishes looks that it's still theirs, in the same transaction as the last change. The short lock on signing in (`home.people`) gets the home in its name.
- Feeding's `Turns` hold one connection while the work opens another. There are about five names, so with `ChangingPeople` they could take all six. **So no Foyer is shared, and no pool is made 6, before this step.**
- `TakeTurnAsync` puts the home in each name. The four whole-table locks in Prospera become turns.
- Large work: one at a time, and homes in turn.

**Tests:** each remembered answer is asked for as A, then B, then A, and is each one's own. 500 homes don't pass the limit. Two homes that take the same turn don't wait for each other. One account, an adult in A and a child in B, asked in turn: each time what that home allows. A merge in A that hangs, while B merges, signs in and changes who may open what, with a pool of 2. A container that stops in the middle of a merge: another may begin once its time is up.

**Taken back by:** the version before. One small table is added, which it doesn't know: never both versions at once while somebody merges. A deploy stops the old one first, as now.

### 8. Files, and copies that were schemas

- New files are called `homes/{home}/{part}/{name}`, put there by `PartFiles`. **Files there are now stay where they are**, and are the first home's: a name without `homes/` is found as before. A row says where its file is.
- Prospera's "start again" keeps rows with a home in place of a schema. Copies there are go after their seven days.
- `Kept.cs` counts a home's own rows, and not the size of a table.

**Tests:** old and new names, in each kind of store. B asking for A's file by its full name gets nothing. Start again, and back.

**Taken back by:** the version before finds old files, and **not new ones.** So reading both ships one release before writing the new.

### 9. Two homes in tests, and the test that goes through everything

**Changes:** `Homes.BeginAsync`, which makes a home, and `IBeginsAHome`, by which each part gives it its first rows (roast guides, starting plants, categories). 9 of a home's tables have rows before anyone signs in. From outside tests it refuses.

Both homes have a Sam, and one account is a person in both: an adult in A, a child in B.

[The two-household test](#the-two-household-test) below is written here, with the policies on in its own database.

**Taken back by:** reverting.

### 10. The policies are turned on

**This is the step.** One migration for each part turns on row-level security and makes the policy, for every table of a home's. With it come `foyer migrate`, the three functions, and the check at each start of whom Foyer is connected as.

- **For a home with one database user, nothing changes.** It owns the tables, and the policies don't hold for it. So this deploy can't hide anyone's records.
- From here all integration tests run as `foyer_app`. Anything that forgot its home then finds nothing, and fails.

**Needs:** `Whose.NotYet` and `Whose.Both` empty. `Whose.OldKeys` needn't be. The two-household test whole. The rehearsal.

**Tests:** for each table, as the app: no home, no rows; home B, none of A's; a row with A's id is refused. For each table the policy is taken off, and the catalogue test must notice. Foyer with one user refuses a second home. Foyer as a superuser does as well.

**Taken back by:** the version before, as nothing else changed. Or `foyer policies off`, as the owner, which turns them off in every table in a second and deletes nothing. It refuses when there are two homes.

### 11. Two database users, for a home that runs alone

**No code.** The guide for it: two roles, a second connection string. Nobody has to. It's worth doing in the first home though one doesn't need it: **the policies are then tried by real use for weeks before any stranger relies on them.** Whoever runs it is asked once more just before.

**What could go wrong:** something the tests missed finds no rows. A page is empty, or a save fails. Nothing is lost or shown to anyone.

**Taken back by:** putting the one connection string back and starting again. Under a minute.

### 12. Limits

Weather, calendars and banks fetched only for a home that's used, or when a reminder needs them. Cameras, room sensors and Home Assistant not offered where there are many homes. Time for a question, requests for each home, size of a home's rows and files, and daily amounts for models, mail and fetching. `SafeHttp` for what a home sets itself, where there are many. Alone they're off, or as now.

**Tests:** home A does its worst: 200 requests at once, an enormous import, a question without end. B's pages stay under twice their usual time. A setting that points at a private address is refused.

**Taken back by:** each limit is a setting.

**Built.** Each is in Running Foyer, under "Limits for each home", and 0 is none. Alone it's 0 unless somebody sets it. Where `Foyer:HomesUnder` says there are many, it's the second figure unless the server's files or Running Foyer say otherwise (`ManyHomes`).

| | Alone | Many | How |
|---|---|---|---|
| `home.rate_home` | 0 | 9000 a minute | Members and assistants of a home together, after each one's own limit. A stranger at its address uses none of it. Each container counts for itself |
| `home.requests_at_once` | 0 | 60 | The same, side by side in one container. One more is told to come back in a second |
| `home.question_longest` | 0 | 15 s | PostgreSQL ends the question itself, also one nobody waits for any more. Said with the home, in front of each command, so it's never left on a connection. What gives itself longer than the usual 15 s keeps its own time. Migrations have none |
| `home.models_a_day` | 0 | 300 | Lumen's answers and the parts' own questions, by the home's day, from the two tables that count them already. Several asked side by side may each be the last, so it can go over by those |
| `home.fetches_a_day` | 0 | 3000 | Each call to outside, counted at the one way out, by UTC's day. In memory: each container for itself, and afresh after a restart. Then it's as if the other side were away, and the last that came is used |

The figures are guesses to begin with. Step 17 measures.

- **Cameras and room sensors** have one address, in the server's files, which would be every home's. Where there are many they read as not set up, whatever the files or Running Foyer say. **Home Assistant** isn't offered, and giving its address is refused. One connected before can still be seen and taken away, and can't reach the network here.
- **`SafeHttp`** was round web calendars, recipes from an address, pushes to phones and the shop search already. Where there are many it's round Home Assistant too.
- **Mail:** Foyer sends none, so there's nothing to count. What sends it goes by [one way out](#everything-that-goes-out), and needs its daily amount then.

**Not built:**

- **Fetching only for a home that's used.** It waits for `home.due` (step 4), which already tells a job whether the home was used in the last day (`Moments.IsUsed`). What's needed then: the weather's job, the calendars' and the web calendars' ask to look again at their usual time only when it's used. When it isn't, they wait, except for what a reminder within the next two days goes by. The first request of a home that wasn't used brings its work forward already (`DueTimes.UsedAsync`), and the page shows what was kept, with its age. Banks are fetched by Prospera's own round, which needs the same. So does a home that may only look: its work goes on today.
- **The size of a home's rows and files.** It needs the column of step 6 and the folders of step 8.
- **The test of B's pages while A does its worst.** It needs two homes (step 9). That A is held back is tested.

#### 12a. What a home may have: decided outside it

An adult of a home turns its apps on and off. Whoever runs the installation can say two more things of a home, and nobody in it can undo them:

**It may not have an app.** It's then as if the app were turned off: no pages, links, cards, search, notices, assistants' tools or work in the background, and its addresses say there's nothing there. **What was recorded is kept**, still goes along when two people are made one, and is back as it was when the app is. In Settings an adult sees it, without a switch:

> Not available for this home. Whoever runs Foyer decides this. What you've recorded is kept.

Turning it on is refused in the same words, by the page, the API and an assistant alike.

**It may only look.** Everything can be read, searched and worked out, and nothing added or changed. At the top of every page, for everyone in the home:

> This home can only be looked at for now. Nothing can be added or changed. Whoever runs Foyer decides this.

A form that's sent anyway is refused in those words, and an assistant hears them too. What a phone wrote down while it was offline **stays on the phone**, and is sent when the home may change things again. Some things still work, because they're about who may look, not what's recorded: signing in and out, saying who you are, taking away somebody's access, an assistant, a connection or a phone, and the theme. Work by itself goes on: reminders already due, and calendars and weather as they're read.

**How it's decided.** One place, in front of every address (`MayChange`), refuses whatever isn't a question: anything but GET and HEAD. An address that only reads though it's posted to, or has to work all the same, says so with `[OnlyReads("why")]`, and a test has the list. So a new one that says nothing is refused, not let through.

**Where it's kept.** A row in `home.server_marks` for each home it's said of, `may:` and the home's id. No row, as in every home now: it may do everything. It's read in the question every page asks already (`PartsStore`), so it costs no trip and holds in every container within a second or two. It's said from outside, in the container:

    homes
    homes may <home> without prospera mise
    homes may <home> only-look
    homes may <home> everything

What's said takes the place of what was. Nobody in a home can read or change it, whatever they may do there.

**Taken back by:** `everything`. A version from before this takes no notice of it, and every home may do everything.

### 13. Several containers

What the inventory lists under "once two containers run the same part" goes to the database: files waiting between two pages, Lumen's answers, Mise's queue, Feeding's second presses and version, proofs good once. Keys that close cookies go in the database too (ADR-0029, "Keys"). Live pages use WebSockets alone, so no page needs the same container twice.

**Tests:** the browser tests' main paths with two containers, and each request going to the other one. One is stopped in the middle of an answer, an import and a cook.

**Taken back by:** running one container.

### 14. What was only for going back is taken away

A release or more after step 10, a pull request for each part. Old unique indexes, primary keys and foreign keys go, and the default becomes the home that's been said, in place of the first home's id. **`Whose.OldKeys` is empty then,** and has to be before a second home may be begun.

**From here, no version before step 9 can run on these tables.** The release notes say so, and `rehearse-deploy.sh` refuses.

**Tests:** two homes may have the same names everywhere. Going back one version still works.

**Taken back by:** the version before it, which already says the home. Not further.

### 15. An address for each home

`Foyer:HomesUnder`, and the address in `home.households`. Cookies as `__Host-`. Unknown home and not one's home look alike.

**"Who are you?" comes after the home is known, and not for everyone.** It lists the names of those without a sign-in. Where there are many homes, only somebody with an invitation to this home is asked, and sees this home's names only. An invitation made for one person doesn't ask at all. Anyone else signed in gets "There's no home here for you", which names nobody. Alone it's as now, since whoever can sign in belongs there.

Each link in a notification or a mail is made from the home's address. Changing between one's homes. Changing a home's address.

With it comes the accounts' step 13: each home a client, and tokens for one home.

**Tests:** a stranger with an account opens B's address and its "Who are you?" page, and its method: no names. In a browser, two homes at two addresses: saved pages, the queue, cookies and the installed app's name are each one's own. A change queued offline in A, with B opened meanwhile, goes to A. A's token is refused by B, at the API and at `/mcp`. With the setting empty, `docker-compose.yml` as it was starts, and any address works.

**Taken back by:** emptying the setting. Then there can be one home only.

### 16. Export, closing, deleting, putting one back

As ADR-0028, section 11. **The home's `may:` row in `home.server_marks` goes too** (12a): no foreign key takes it.

**Tests:** both go by the list of tables. A and B are full. A is exported: the file has every row of A's and nothing of B's. A is deleted: nothing of A's in any table or file, and B's rows are the same as before. A is put back from a copy, and is as it was. A backup from before the deletion is put back, and A goes again.

**Taken back by:** closing can be undone for 30 days. Deleting can't, and is off until this was rehearsed.

### 17. The rehearsal of a shared Foyer

On a throwaway machine, with what it will have: two containers of half a processor and 1 GiB, 35 connections, 500 made-up homes. A day of made-up use, a deploy in the middle, a container stopped, a backup put back.

**It's done when:** nothing of one home is seen in another. Nothing is done twice. Never more than 32 connections. An hour of quiet costs less than the idle limits.

Then, with `Whose.OldKeys` empty, a second home may be begun by whoever runs Foyer. **Signing up by oneself waits for the accounts' steps 14 and 15**, which include people from outside trying to break it.

## Everything that goes out

The home goes with everything that leaves Foyer, as with everything that comes in.

1. **One way out.** Every call goes through `WayOut`, last before it's sent. It's for the home in `CurrentHome`, or it's the installation's own and says why: a call with `InstallationsOwn.Call("why")`, or a whole client as it's made, as signing in and the store for files do. Otherwise it isn't sent, and that's an error in the log. `EveryWayOut` puts it round every client `IHttpClientFactory` makes, whoever registered it. A test looks through the code for a client, a socket or a library's own made in another way (`OneWayOutTests`).
2. **Nothing of one home answers another.** No client keeps cookies, as its handler is shared. Tokens from outside are kept by home.
3. **What comes back goes to the home that asked.** What was begun at Google or Microsoft carries the home and the person, sealed, and is refused for anybody else. Foyer has no webhooks. One would need the same.
4. **The home's id isn't told to anybody.** A call with it in the address or a header isn't sent, nor one with the proof that our containers know each other by. What's in a body isn't looked at: nobody writes it there, and that's for a review to see. Where files are kept is the exception (step 8).
5. **Log lines, traces and measures** carry the home's id, and nothing else of it.

| Way out | For | |
|---|---|---|
| `BankSyncClient`, `RedbarkClient` | the home, with its key | done |
| `OpenMeteo` | the home; its place, rounded | done |
| `HomeAssistantLink` | the home; not where there are many | done |
| `WebCalendars` | the home | done |
| `Microsoft365Link`, `GoogleLink`, and the way back from signing in there | the home | done |
| `RecipeImporter` | the home | done |
| `ProductSearch` (a shop's) | the home; tokens by home | done |
| `IPushTransport` | the home whose notice it is | done. Mise's `NotificationQueue` has to keep the home with what waits (steps 7 and 13) |
| `Gateway`, `ModelsAtFront`, `LiteLlmClient` (models) | the home | done |
| `EcowittClient`, `CameraEndpoints`, `CameraSource` | the one home that runs alone | done; not there where there are many |
| `ServiceTries`, by HTTP and the camera's socket | whoever runs Foyer, from their home | done |
| `S3Store`, `AzureStore` | the home, which `PartFiles` asks for first; whose the store is and whether it's there are the installation's | done. Paths by home: step 8 |
| `PartsGateway`, `PartsAboutPeople`, the parts' API clients, and requests passed on (`PartRoutes`) | our own containers, which are told the home (`OwnCall`) | done |
| Signing in: the provider's addresses and keys (OpenID Connect) | the installation | done |
| The database | the home, in front of every command (step 3) | done there |
| Traces and measures (OTLP) | the installation; lines carry the home's id, and go where whoever runs Foyer says | by the library, not `WayOut` |
| Photos of products | the browser fetches them, not Foyer | |
| Mail | none is sent | |

## The two-household test

Every part fills homes A and B with the same things under the same names. A's words also have a mark in them that B's don't. Then, as an adult of B:

1. **Every method** is called with A's ids.
2. **Every page and other address** is opened with A's ids.
3. **Every tool** of `/mcp` is called with A's ids.
4. **Every job** runs for B.

**What must hold:**

- **The answer is the same as for an id that doesn't exist.** That's compared, so "you may not see this" counts as a failure: it says that it's there.
- A's mark is in no answer, page, notice, file or log line.
- No name is "taken" by A.
- **"Who are you?" as a newcomer to B lists nobody of A's,** and somebody signed in without a place in B is never asked it.
- A's rows and files are the same before and after, in every table.
- What's remembered: each question is asked as A, as B and as A again.

**How nothing is left out.** Nobody writes the list. It's read from the running app:

| What | From | Today |
|---|---|---|
| Methods | The gRPC services' own descriptions | 718, of which 543 take an id |
| Pages and other addresses | `EndpointDataSource` | 360 pages, 693 others |
| Tools | `tools/list` | 358 |
| Jobs | What's registered as `IDueWork` or a background service | 26 |
| Singletons and statics | The services and the built code | In the inventory |
| Tables | PostgreSQL's catalogue | 268 |

- **Each id in a request must say what it's an id of.** Field names and route values are matched to a kind of thing (`recipe_id`: a recipe). One with no match fails the test, by name. So a new method is in the test the day it's written, or the build is red.
- **The test must be able to fail.** Each call is also made as A, with A's ids, and has to find something. What doesn't is on a list with a reason, and that list is counted and may only get shorter.
- **And once a night** the policy is taken off one table after another, and the test must find it, for every table that a method or page reads.
- Reading goes first, then changing, then deleting.

It will be slow: about 2,100 things, twice. It's split by part, and runs beside the other integration tests.

## A deploy with real records

About 240 tables change in steps 6, 10 and 14, in databases that may hold a child's records and a bank's. Nobody takes a copy of them anywhere.

**Before, with made-up records:** `scripts/rehearse-deploy.sh`: forward, back a version, forward again. It gains a check for each table: the number of rows, and a sum over their contents without the new column.

**Before, with the real ones, on the computer they're on:**

1. Last night's backup is put back into a second PostgreSQL there, on a network with no way out.
2. The new version's migrations run on it, and nothing else of Foyer: no jobs, so nothing is sent or fetched.
3. A script says, for each table, the number of rows and "same" or "not the same". **It never prints a record.**
4. It says how long it took and how much room. Then that PostgreSQL is deleted.

**The deploy:**

1. Stop Foyer. Make a backup, and check that it can be read.
2. Count and sum every table.
3. Migrate, start, `scripts/smoke.sh`.
4. Count and sum again. Every table must be the same.

**Taken back, in this order:**

| If | Then | Lost |
|---|---|---|
| Something in the new version is wrong | Start the version before. The tables may stay | Nothing |
| A policy hides something (from step 11) | The one connection string again, or `foyer policies off` | Nothing |
| A migration stopped | It undid itself. Start the version before | Nothing |
| A table isn't the same afterwards | The backup from step 1 of the deploy, before anyone uses Foyer again | Nothing, if it's seen then |

Each of these is done once in the rehearsal, and not only written here. The last one needs the owner's word.

## Who can work at the same time

Each part has its own migrations and its own snapshot, so **two people collide only within one part.** `home` is the exception: everyone needs it, so its migrations go one at a time.

| While | One at a time | At the same time |
|---|---|---|
| Steps 1 to 3 | All of it. They touch what every part uses | The accounts' steps 1 to 8, in schema `accounts` |
| Step 4 | [Its own plan](due-and-sync.md) says | It touches the background jobs only, so the accounts' first steps go on beside it |
| Steps 5 and 6, with 6b | 5, the helper, `home`, and the new question of `IPeople` | Then five workers, one for each part. **Prospera's is the largest:** 74 tables, 95 keys |
| Step 7 | The store itself | A worker for each part, and beside step 6, as it changes no tables |
| Steps 8 and 9 | `BeginAsync` | Each part's first rows, and each part's share of the big test |
| Step 10 | All of it | |
| Steps 12 to 16 | 15, and then 16 | 12 and 13. Step 14, a worker for each part |

- `Foyer.Shared` belongs to whoever does the step's first pull request. Others ask for a change there.
- One worker for each part all the way through steps 6, 7, 8 and 9 saves reading it four times.
- New features in a part wait until it's through step 6. After that they need the home, which the tests say.

## What's needed from others

**From `people-3-sign-ins` and `people-4-merging`:**

- Merged before step 1, and not changed in `home.sign_ins` after step 6 begins.
- People are found by sign-in in one place only, so that place can also ask "in which home".
- Their lock on who's who can take the home in its name.
- ADR-0014's step 6 (Prospera's `person_id`) before Prospera's share of step 6 here. Its step 7 (the membership decides) is our 2c.
- `PersonColumnsTests`, which is our list for 6b.

**From [what's due](due-and-sync.md) (ADR-0030):** its steps 1 to 4, before step 1. The home opened in one place in the loop, and nothing in `home.due` but ids, names of jobs and times. Its two calls for phones come after step 15, as it says itself.

**From [the accounts](accounts.md) ([ADR-0029](../adr/0029-foyers-own-accounts.md)):**

- A subject that never changes, and is one for all of somebody's homes.
- The token's audience is one home, and it never says adult or child.
- The schema `accounts` with its own database user, and **one connection** for each container. No part reads it.
- No question by the clock. Waits of days go in `home.due`, without a home. Ending a session "in a second or two" goes by looking when a page is asked for.
- An invitation says which home it's for, and for whom if that's known, before "Who are you?" is shown.
- Their plan waits for our 2c before its step 3, and for 6b before its step 8.
- The step that begins a home calls `Homes.BeginAsync` and nothing else, and has the name of its address checked there.
- Return addresses are read from `home.households`, and never have a wildcard.

**What the two now agree on:**

| | |
|---|---|
| People | In each home. Accounts above |
| `sign_ins`, `kept_sign_ins`, `households` | The installation's. `memberships` are a home's |
| Who did it | Person ids in every part: ours, in 6b. The subject in `sign_ins`, `kept_sign_ins` and `accounts`: theirs |
| Passkeys | At the accounts' address, which never changes and isn't where homes are |
| Open to all | Only when this is done and people from outside have tried it |

## To try early

Each could change the plan, and takes a day or less:

1. **Done:** saying the home in front of a question, with Foyer's own six contexts. It changed step 3.
2. **Done:** one pool for all parts. It works, with 20 connections and with 6.
3. A wildcard certificate for a name on the Public Suffix List, at the host. Not looked into.
4. **Read, not tried:** whether a managed PostgreSQL lets the owner make the two extensions. Azure's Flexible Server does, by its documentation (read in January 2027):
   - Both are [offered](https://learn.microsoft.com/en-us/azure/postgresql/extensions/concepts-extensions-versions) for PostgreSQL 17. Whoever runs the server first names them in its setting [`azure.extensions`](https://learn.microsoft.com/en-us/azure/postgresql/extensions/how-to-allow-extensions): `BTREE_GIST,PG_TRGM`.
   - Then a user who may `CREATE` in the database [can make them](https://learn.microsoft.com/en-us/azure/postgresql/extensions/how-to-create-extensions). Some say that only a member of `azure_pg_admin` can.
   - `public` [belongs to `azure_pg_admin`](https://learn.microsoft.com/en-us/azure/postgresql/security/security-access-control), and Prospera's extension goes there. So `foyer_owner` needs `CREATE` on `public`, or an administrator makes both extensions once, by hand.
   - The smallest server has [35 connections](https://learn.microsoft.com/en-us/azure/postgresql/configure-maintain/concepts-limits) for users, as planned for.

## Size

Large. Steps 6 and 9 are most of it. Steps 1 to 4 are worth having for one home even if the rest never came: fewer connections, less work when idle, and lists that keep themselves.
