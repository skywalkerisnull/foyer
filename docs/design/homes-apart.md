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
| 15 | The home in the sign-in, and switching | |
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
- **Step 15** changes one thing here: at the front the home comes from the sign-in (ADR-0028, section 1), and not from `Homes.One`. An address names no home, `localhost` or any other. A call of ours still has it in its proof.

**While containers of two versions run side by side,** for the moments a split install is brought up to date, or taken back:

| | |
|---|---|
| New front, part from before | Works. The part doesn't read the home |
| Front from before, new part | Pages, forms, the API and live pages work: the part sees another version's build on the request and takes the one home. Home, search, the calendar and "Needs a look" are without that part, as when it doesn't answer. Removing, linking or merging people says it can't be reached |
| Part from before, asking the new front | Links to other parts work, and count towards that person's own limit. A question to a model gets "didn't answer" |

Nothing is saved in the wrong place or lost, and it ends when the last container is replaced. A front of the *same* version that forgot the home is refused. The leniency is one method, `HomeGate.IsFromTheVersionBefore`: it goes in the release after, and has to be gone before a second home (step 15). In one container, as Foyer is installed, none of this happens.

**The loop that does what's due** (step 4) opens the home its row names, in one place, and goes by nothing else: not the home Foyer was started in.

1. `CurrentHome.Be(row.HouseholdId)` is said around the job, before its scope is made, and `CurrentHome.None()` for a row without a home.
2. What's changed has only the work of the home it's changed in looked at again, by `CurrentHome.Id`, in a request and in a job alike.
3. **Work of the whole installation is in no home, and has to ask each by itself.** There's one, which looks after the files: it reads what every home's rows name before it takes a file for nobody's. A home that was left out would lose its photos.
4. If a job is begun with no flow of its context, from a timer or a queue, the home is said inside what's begun. `CurrentHome` goes along with what's awaited and nothing else.

#### 2b, as built

- **`Whom` takes its home from `CurrentHome`** as it's made. `Whom.Platform` has none, and a setting that's Foyer's alone needs none. Anything else without a home fails, by every way there is to ask. Nothing falls back to the one home.
- **The plan had each place hand the home over, for the compiler to find.** There are some 400 of them, and each could only have handed over `CurrentHome.Id`: no check, and a clash with every other branch. So it's refused when asked, in the one place every answer comes from.
- **Today's background jobs are begun in the one home,** by one line in `StartFoyerAsync`, and stay in it. Foyer's own are in the loop by now; the parts' follow. A request doesn't get a home that way: only `HomeGate` gives it one.
- **That line goes when the loop has the last of the jobs** (step 4), and must be gone before a second home (step 15).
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
5. The home first in the others, beside the old, unless they begin with somebody's id that's always there: that finds the rows by itself. A table with no index that begins with the home gets one of the home alone.

**In three migrations for each part:** 1 and 2 with the keys `NOT VALID`; `VALIDATE`; 4 and 5. Each migration is one transaction, and what the first `ALTER` locks stays locked to its end, so `VALIDATE` in the same one lets nobody write. Tried with 235,000 rows: under a second for each part. The longest anyone waited was 0.24 seconds with one migration, and 0.07 with three.

#### How a part does it

Every part's context is a `PartDbContext`, and nothing else compiles. It gives each table the home's column and the filter called `home`, gives new rows the home, and refuses to save another's. **Nothing in a part reads or writes the home, or can forget to.** What's left to do is for tables that were there before:

1. **The context.** Take out `HasNoHomeYet`. To go a few tables at a time, have it name those that come later. What's the installation's is in `Installations`, with why. Name the part's own filters, and name them where they're left out: `IgnoreQueryFilters([Deleted])`. Without a name all are left out, and `HomeFilterTests` fails.

2. **Three migrations,** made one after the other with `dotnet ef migrations add`. The first comes with `AddColumn`s from EF Core. **Delete them all, and its `Down`:** they'd make every row nobody's. The others come empty. Then, with the same tables in each:

   ```csharp
   private static readonly string[] Tables = ["sprays", "spray_beds"];

   // 1. SprayDiaryHome                                    // Down
   migrationBuilder.AddTheHome("potager", Tables);         // migrationBuilder.TakeTheHomeAway("potager", Tables);
   // 2. SprayDiaryHomeChecked
   migrationBuilder.CheckTheHome("potager", Tables);       // nothing
   // 3. SprayDiaryHomeIndexed
   migrationBuilder.IndexTheHome("potager", Tables);       // migrationBuilder.TakeIndexesAway("potager", Tables);
   ```

   The tables' names are as PostgreSQL has them, capitals too, and without the schema. **The helper takes them all at once,** with what they point at and what points at them, or none and again a moment later. So it never holds one table while it waits for another, which could make PostgreSQL end somebody's save. Don't lock anything before it in the same migration. It gives up after ten seconds, and can be run again. The third also runs `ANALYZE` on the tables that have rows, as PostgreSQL would otherwise guess whose they are.

3. **The lists.** `Whose` and the context have to say the same. In `Whose`, each table goes from `NotYet` to `OldKeys`, if it has an old key left. `HomesApartTests` says which, and what's still missing. It also fails for a table with the column and no filter, or the other way round.

4. **The tests.** A context made by hand in a test shows nothing and saves nothing until a home is said: `using var home = CurrentHome.Be(...)`. A test that makes a part's tables by themselves, with rows that come from a migration, has to bring `home` up to date first, which makes the household too.

**Good to know:**

- **New rows** get the home as they're added to the context, or by `Upserts`. Without a home that fails. **Saving, changing or deleting a row of another home** is refused, and nothing is saved.
- `Upserts` names the key with the home in `ON CONFLICT` by itself, once the one without has gone (step 14). Nothing changes for the caller.
- **A table made from now on** is a home's by itself, and EF Core writes `household_id` into its `CreateTable`. One line goes after that, for the keys: `migrationBuilder.KeepNewTablesApart("potager", "new_table")`. It's on no list, and a test fails without the line.
- **A uuid isn't somebody's own just for being one.** A phone makes one for what it saves offline, a file brings its own, and two homes may be brought the same. The helper and the catalogue test trust a uuid only if it's its table's whole key, or points at a uuid or at a number the database counts. A unique index with any other gets the home, with nothing to do by hand.
- **A new part** has a context that's a `PartDbContext`, registered with `AddModuleDatabase`, and that one line in its first migration, with all its tables. There's nothing else to do for the home.
- **A foreign key to another part's or the installation's table** is given the home only if that table has it by then. So a part that points into `home`, which today is only Potager, comes after `home`'s own three.
- **A key that's the same in every home,** or a table that may have one row, would refuse a second home its own. The catalogue test finds them: a check or a default that writes an id out (one, one of a few, or for some rows), a fixed number, a word or a yes, and a unique index of nothing. What points at such a row is the same in every home too. The helper changes them like any other key: the new one is the home and the fixed id, and what points at it has the home too. **The check stays as it is,** as it then says "one for each home", and so does the code that asks by the fixed id, as the filter adds the home. Until step 14 has dropped the old key a second home is still refused, so each is on `Whose.FixedKeys`:

  | Table | One of | Comes with |
  |---|---|---|
  | `home.weather_place` | The place weather is for, id 1 | `home`, done |
  | `prospera.assumptions` | What forecasts assume (`ck_assumptions_one_row`) | Prospera, done |
  | `prospera.budgets` | The house's own budget (`ck_budgets_id_says_whose`), and the keys that point at it | Prospera, done |

- **`AssumptionsEntity.OnlyId` and `BudgetEntity.JointId`** are in no SQL by hand, no name of a turn and no key for something kept in memory: they're only asked for through the context, whose filter adds the home.
- **Prospera's `household_version`** is in the model now. Each home has its own 32 counts, made by the trigger with its first write. A write moves its own home's alone, and only that home's `start_agains` refuse a save that began before.
- **A part that keeps files** has a table `files_to_remove`, today only Mise. Name it in the three migrations like any other: that puts the home in its key. Do it **in the same three as the tables `IFilesInUse.NamesAsync` reads,** and take both out of `HasNoHomeYet` together. Until then the list is every home's, and one home's round would forget another's line, so that file would never go. And `NamesAsync` would name every home's files, so the count of those missing would be wrong. Nothing in the part's code changes, as both are asked through the context.
- Indexes that aren't b-trees (words, overlaps) are left alone, and are the part's to look at.
- **SQL by hand** isn't filtered. It's for the home that's said only once the policies are on, so each has to name the home until then, or have a reason on a list.
- `Find` and navigations are filtered as well. A row that's still in the context from before is given without asking: a context is for one home, as a request and a job are.
- **Step 14** is one call, `DropOldKeys`. The new ones take the old ones' names, so the model never notices.

**Two layers.** The filter catches ordinary questions, at once and in a part's own tests. The policies of step 10 catch the rest: SQL by hand, bulk work, a filter that was forgotten. [ADR-0028](../adr/0028-homes-kept-apart.md) has both side by side.

**A question that calculates on a column can't use an index through a policy.** PostgreSQL looks at the home first, and lets nothing else near the rows before it but plain comparisons. So `-a.amount = b.amount` or `b.day >= a.day + 3` between two tables is worked out for each pair of rows. It's only ever the home's own rows, so it's slow and not unsafe. Work the value out first and compare the column as it is, with an index that begins with the home.

- **Prospera's search for two payments that are one transfer** was like that: half a second with one home and no policies, 13 seconds with them. Now it reads the few that wait first, and then asks for the others by those amounts turned round and a range of days, as values. The index for it is on the home, the amount and the day where `transfer_account_id IS NULL`. What looks for the other side of something that went straight through an account does the same.
- **The same goes for a question inside another that's asked once for each row.** Prospera had four: the newest price of each holding, what's not reconciled by account, the last value in each month, and a payment that a transfer's other side should have come after. Each now asks once for all, and joins that.
- **SQL by hand names the home in each of its inner questions too,** and not only in the outer one. From step 14 the index begins with the home, and without it each look-up reads the whole index. That made the search for free transfers twenty times slower until it was put right.
- **An index that answers by itself needs the home in it.** Prospera's for the balance of an account has it as an included column.
- [What Prospera's questions take](homes-apart/measured.md#prosperas-share-of-step-6), before and after.

**`home.files` is the installation's.** It's the file store, when that's the database, and a file's name says whose it is there as in any other store (step 8). With a home's column and a policy, one home couldn't read the store's mark, and `files copy`, which is no home's, would see nothing. So no filter or policy is on it, and a test lets only the store read it.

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
- A column for the id is put beside the old one. It's filled as Foyer starts, asking `IPeople.WhoseAsync` whose the subjects are, as no part reads `home`. Both are written for a release, and the id is read. The old one goes in step 14.
- A subject nobody has any more leaves the id empty, and is shown as somebody who has left.
- **Two things change.** When a sign-in moves to another person, what was done stays with the person it was done as. And two people made one are joined by id, so `MergedPeople` and `GardenPeople` take these columns in, and the "a sign-in" lines leave the list.
- **In one migration for a part,** where the tables have few rows: the home's three calls are for filling and checking rows there are, and the new column is empty. `AddTheHome` comes first, though the tables have the home already, as it takes them all at once with `people`. Then come EF Core's columns, keys and indexes, and then `AddTheHome`, `CheckTheHome` and `IndexTheHome`. The way back begins with `AddTheHome` too. Not `TakeIndexesAway` there: it would take the tables' other indexes with the home as well. The garden's `ByPerson` is one.
- **A row may still have no person:** its sign-in asked before Foyer knew whose it was, or the version before wrote it. Where that matters today, it's also looked for by the sign-in.
- **A sign-in that's another person's by now** may meet the old key, which is of the sign-in. So before a part writes for somebody, what the other did by it gets a name that's no sign-in's (the garden's `SignInRows`).
- **These stay a sign-in's,** as that's what they're about: `sign_ins`, `kept_sign_ins`, `sent_changes.sent_by` (has this sign-in sent this already; kept briefly, and gains the home) and `merges.by_*` (who it was then). Feeding's old chat goes with the chat. Prospera's are step 6 of ADR-0014.
- **New columns from now on** are person ids. The list in `PersonColumnsTests` may only get shorter.
- **Before the accounts' step 8,** where a new account may take somebody's place.

On an empty database there's no home yet when the tables are made. `home`'s first migration of this kind makes it, and `HouseholdRecords` takes it over.

**Tests:** the catalogue tests of step 1, for the tables that left "not yet". Migrating from the version before with a made-up home: every row there, the same, with the home's id. The time it takes with 1.4 million payments. Starting on an empty database. For 6b: somebody's subject changes, and their votes, notices and weeks are still theirs.

**Taken back by:** the version before. What it writes in the meantime has no person's id, and gets one at the next start. Columns, keys and indexes may stay. If a migration stops half way it's undone, as each is one transaction. It gives up if it waits five seconds for a table.

#### Mise's 6b, and its share of ADR-0014's step 5

- **Mise keeps its own people this release.** Each gains `person_id`, Foyer's id: set from a sign-in Foyer knows, as Foyer starts and as somebody first comes, and **never by name**. Whoever is left is listed on "Are these the same people?". Portions, allergies, dislikes and days out stay on Mise's row.
- **Beside each sign-in Mise wrote down** is Foyer's id, written together and filled as Foyer starts. One that's nobody's any more stays empty. Nothing shows them yet: the votes, which are shown, name Mise's person, and so keep up when a sign-in changes.
- **Foyer's merging and removing ask Mise.** Two made one are one in Mise, with every allergy and dislike. Someone with an allergy, a dislike or a day out can't be removed until that's taken out in Mise.
- **Going back** a version works: the new columns are empty to it, and a person's removal leaves them with nobody.
- **The release after** reads names, colours and birth years from Foyer for those who are linked, makes new people there, and leaves Mise's People page with food only. The sign-in columns go in step 14.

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

#### 7, as built

- **`HomeMemory`** is a thin layer over .NET's `HybridCache` (ADR-0028, section 7). A part declares a kind once, `new Remembered<T>("part.what", how long, how much it weighs)`, and asks with `OfAsync(kind, key, read, ct)`: what's there, or what `read` gives, with one reading for all who wait. `Find` only looks here, at once. All homes have one limit in each container (`home.memory_most`, 128 MiB), and what's longest unused goes first. Only for what can be read again.
- **`Shared = true`** lets every container of the same build have it from Valkey, where there is one. Then it's a plain record or a message, its key says everything it was worked out from, and it's in `Whose.SharedKinds` with a reason. `SharedKindsTests` sees that it comes back whole. Never for who may do what, or a secret.
- **`TellOthers(kind)`**, after saving, has the other containers read a kind again that stays in each: who may open what, settings, the day a week starts on. `MemorySignal` carries it by PostgreSQL's `NOTIFY`. A container that lost its connection for a while forgets what it alone had and reads its settings again.
- **In Valkey:** Prospera's worked-out answers, what needs a look, what seems to recur, coming bills, and where a sent form led. Everything else stays here: who may open what, settings, models and agreements, the week's first day, and the parts Prospera's answers share while they're worked out.
- **Not remembered but going on, and right in each container:** answers under way (Lumen, Feeding, Prospera), turns, open pages, who watches the camera, limits on requests. **What two containers would have got wrong** is mended in step 13.
- **Live pages:** `LivePages` is in front of every hub. It gives a connection the home of the sign-in it was opened with, puts it in that home's group, and does what it asks as that home. A part sends to `LiveGroups.Of(home)` or `LiveGroups.Mine("name")`, never to all. It's the one place where step 15 compares the home a page says it was drawn for. `Close` ends the connections of a session, a person or a home, in this container.
- **`ContainersSignal`** says which home, and which kind of thing. Feeding's `ChangeSignal` and `MemorySignal` are two of it, each with a channel and a connection of its own. What the version before says has no home, and counts for any.
- **A turn** is `{home}/{name}`. `TakeInstallationsTurnAsync` is for before a home is known, and only `HouseholdRecords` takes it, as Foyer starts. Within one container, `OneAtATime` is the same by home and name.
- **Prospera's whole tables** are three turns: categories, rules and goals. Deleting a rule takes one as well, as the lock on the table had held it off. Only "start again" still holds tables, until step 8.
- **Feeding's `Turns`** put all of their work on the turn's one connection, in its transaction. So it's all kept or none of it, and open pages are told once it's kept.
- **`home.changing_people`:** whoever begins has it for 30 seconds, made longer every 7.5 while it goes on, by the database's clock. Another waits five seconds and is then told to try again, as before. The last thing before a commit is `StillMineAsync`.
- **Large work:** `HomesInTurn` lets so many go on at once in a container, and of those waiting the home goes next whose last turn began longest ago. Forecasts, exports, imports worked out together and photos go through it. Running work is never in `HomeMemory`.
- **Settings:** `SettingsReader` has Foyer's own always, and each home's in `HomeMemory`, with which model answers and what was agreed to. A request first sees that its home's are here (`HouseholdSettings.KnowAsync`), and looks again when nobody has for a while. Asked for in a home that isn't here, they're read there and then, while whoever asks waits. So nobody is ever told what's usual for want of knowing what was chosen, or that nothing was agreed to. The same goes for the day Mise's weeks start on.
- **Not by home yet, and where it's done:** the parts' loops that the one loop (step 4) hasn't taken over yet go on in the home Foyer started in. The one loop calls `HouseholdSettings.KnowAsync` for each home it opens, as a request does. Limits for a home, and access tokens, are in step 12. The camera and the room sensors are one of each for the whole installation, and aren't offered where there are many homes (step 12). What code still reads from `IConfiguration` of a home's choice is the one's that Foyer started in, so none may be left of that before step 10.
- **Not tested until there can be two homes (step 10):** two whole merges side by side, in two homes. What is tested is that the turn, a sign-in and a change to who may open what go on in B, with two connections for everything, while A's turn is held.

### 8. Files, and copies that were schemas

- New files are called `homes/{home}/{part}/{name}`, put there by `PartFiles`. **Files there are now stay where they are**, and are the first home's: a name without `homes/` is found as before. A row says where its file is.
- Prospera's "start again" keeps rows with a home in place of a schema (done, with its share of step 6). Copies there are go after their seven days. Dropping those schemas is the owner's to do, so the code for them goes before step 10.
- `Kept.cs` counts a home's own rows, and not the size of a table.

**Tests:** old and new names, in each kind of store. B asking for A's file by its full name gets nothing. Start again, and back.

**Taken back by:** the version before finds old files, and **not new ones.** So reading both ships one release before writing the new.

#### 8, as built

- **`PartFiles` puts the home in the name,** from `CurrentHome`, and no part can say which. With no home it fails.
- **The first home is written down,** once, in `home.server_marks` (`files.first_home`), by the first server to start with this version. Only it looks under `{part}/{name}`. It isn't worked out from which home is oldest, as deleting the first home would then hand its old files to the next.
- **In the first release the first home's files are still written under `{part}/{name}`,** so the version before finds them. Another home's are never anywhere but in its own folder. The second release writes the first home's there too.
- **Whichever is written, a file of that name in the other place is removed,** so there's never an older one to be read in its place, going forward or back.
- **A name has to fit with the folder in front of it,** 43 characters longer than before. A recipe's photos are well inside.
- **Tidying goes a home at a time,** each in its own folder. The list of homes is one long until step 9 or 15 gives a longer one (`FilesWatch.TidyAsync`).
- The only address that serves from a store is a recipe's photo. Tablinum's papers, cook help's photos and the exports are made from rows, which steps 6 and 10 keep apart.

**What this needs from step 6 and after**

| Who | What |
|---|---|
| `home` | `home.files`, the database store, is the installation's: every name in it says whose. With a home's column and a policy, one home couldn't read the store's mark, and `files copy`, which is no home's, would see nothing |
| Each part that keeps files | The home in the key of `files_to_remove`. Until then the list is every home's, and one home's round would forget another's line, and so never remove that file |
| Each part that keeps files | `IFilesInUse.NamesAsync` gives the current home's rows alone, or the count of files missing is wrong with two |
| Step 16 | Deleting the first home takes `{part}/` as well as its folder. A home put back under a new id has its files moved |

**Not built: Prospera's "start again"** (`StartAgain/KeptCopies`). It needs the home's column on Prospera's tables, so it's Prospera's share of step 6:

1. Every table it copies has `household_id`, and from step 10 a policy. Its `DELETE`s and `SELECT`s then see the home's rows alone.
2. In place of a schema for each copy, two tables of the home's: one for each copy, with the migrations it was made under, and one for its rows (copy, table, the row). A copy can't lie in the tables themselves, where every question and unique key would meet it.
3. Putting back inserts by the columns each row was kept with, so a column added since takes its default, and keeps `OVERRIDING SYSTEM VALUE`. `CopiesFit` then speaks of the kept rows and not of schemas.
4. Holding every table (`LOCK TABLE … EXCLUSIVE`) stops every home. It becomes the home's turn (step 7).
5. The migration that adds the column is `CopiesFit(true)`, so that copies already in schemas, which are the first home's, can still be put back: the column's default is that home. The code for schema copies stays until the last has gone, seven days or more, and before a second home is begun.
6. `KeptCopyCleaner` drops a copy's rows in its own home.

**Not built: `Kept.cs`,** Feeding's count of what's kept. Its counts go through the model, and are the home's own once there are policies. The size, "All of Feeding takes up … in the database", is the tables', and so every home's. Rows can be measured (`pg_column_size`, under the policy), but that leaves out indexes, so the one home there is would see another number. Feeding's share decides: show the tables' size while there's one home and the rows' after, which the part would have to be told, or take the sentence away.

### 9. Two homes in tests, and the test that goes through everything

**Changes:** `Homes.BeginAsync`, which makes a home, and `IBeginsAHome`, by which each part gives it its first rows (roast guides, starting plants, categories). 9 of a home's tables have rows before anyone signs in. From outside tests it refuses.

#### 9, as built so far

- **A part that gives a home its first rows** registers an `IBeginsAHome`, as scoped. It's asked with the home said, and writes through the part's own context, with new ids. It may be asked again after stopping half way, so it adds what's missing. The rows come from the part's code and never from the first home, who have changed theirs.
- **Which parts need one** is in `Whose.BeginsWith`: Mise (roast guides, when the shop's list began), Potager (plants and their months), Prospera (categories, the house's budget, one row for each kind of thing that changes) and Feeding (a first child without a name). `TwoHomesTests` compares them with what the first home began with, ids and times aside. **It looks at a part from the day its tables have the home,** so each part writes it with its share of step 6. What a later home shouldn't get goes on `Whose.BeginsWithout`, with why.
- **In a test,** `SecondHome.BeginAsync` takes the old keys away as step 14 will, and begins a home in every container. `client.In(home)` has all a client asks be for that home, where step 15 will have the sign-in say it. Nothing in `src` can switch this on, and a unit test holds to that.
- What's kept in memory isn't by home before step 7. So the test below, through pages and the API, needs that too.

Both homes have a Sam, and one account is a person in both: an adult in A, a child in B.

[The two-household test](#the-two-household-test) below is written here, with the policies on in its own database.

**Taken back by:** reverting.

### 10. The policies are turned on

**This is the step.** One migration for each part turns on row-level security and makes the policy, for every table of a home's. With it come `foyer migrate`, the three functions, and the check at each start of whom Foyer is connected as.

- **For a home with one database user, nothing changes.** It owns the tables, and the policies don't hold for it. So this deploy can't hide anyone's records.
- From here all integration tests run as `foyer_app`. Anything that forgot its home then finds nothing, and fails.

**Needs:** `Whose.NotYet` and `Whose.Both` empty. `Whose.OldKeys` needn't be. Prospera's search for transfers mended (step 6). The two-household test whole. The rehearsal.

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

#### 13, as built

Two or more containers may run the same part in front of one database. Each request may go to any of them. One is still enough for a home that hosts itself.

**In the database now:**

- **Proofs good once** (`ProofOnce`: `ModelProof`, `FrontProof`): `home.used_proofs`, the installation's. Whoever puts the row in first has the proof.
- **Lumen's answers under way:** `home.lumen_answering` says which conversation has one and, each second, how far it is. Any container shows it and refuses a second question. Deleting the conversation stops it wherever it's written. If its container dies, the question can be asked again after 20 seconds (`Answers.Gone`).
- **Feeding's live number:** `RecordsVersions`. It only goes up, and it's raised before anyone is told. A page that gets another container than it had looks again whatever the number.
- **Feeding's file between choosing and bringing in**, and what it then says: `HeldFiles`, for as long as `feeding.file_held`.
- **Feeding's second press** was already the database's: `ClientId` is unique, and `MakeOnceAsync` answers with the record that's there. The guard in memory beside it did nothing and is gone. A repeat now also tells open pages, in case the first container died between saving and telling.

**Told to the other containers:**

- **Mise's cook mode and kitchen timers**, by `CookSignal`. It listens on a connection of its own, one more for each container.
- **A part's container stopping.** Another says at once that the part is there, and takes over from one that died before it would be thought silent. Without that, a deploy of one of two shut the part for some seconds.

**Looser, and let be:** `Whose.SeveralContainers` has each with its reason. Work in the background is claimed in the database, a turn or a row at a time. Migrations and set-up wait for each other (`InTurnAsync`).

**What an installation with several needs:** the same folder for the keys that close cookies (`DataProtection:KeysPath`) until the keys go into the database with accounts (docs/design/accounts.md), a file store they all reach, and WebSockets or a balancer that keeps a browser with its container.

### 14. What was only for going back is taken away

A release or more after step 10, a pull request for each part. Old unique indexes, primary keys and foreign keys go, and the default becomes the home that's been said, in place of the first home's id. **`Whose.OldKeys` is empty then,** and has to be before a second home may be begun.

**From here, no version before step 9 can run on these tables.** The release notes say so, and `rehearse-deploy.sh` refuses.

**Tests:** two homes may have the same names everywhere. Going back one version still works.

**Taken back by:** the version before it, which already says the home. Not further.

### 15. The home in the sign-in, and switching

[ADR-0028, section 1](../adr/0028-homes-kept-apart.md) says what holds. **The sessions, cookies, tokens, the choice of home and the switch itself are the accounts'** ([step 13](accounts.md)). This step is how a request gets its home from them, and what the browser keeps. In three pull requests:

**15a. At the front.** `HomeGate` takes the home from the claim `home`, and `PlaceGate` the membership in it. Signed in with no home chosen, only what's on the accounts' short list opens. Everything else with none is refused.

**15b. The page's home.**

- `App.razor` writes the home a page is drawn for, once. One script says it, as a header, with every htmx request and fetch, and as a field in every form. A form sent without JavaScript has the field beside the token against forged ones, which every form has already.
- Live connections say it as they connect. A change in the queue has it from when it was made.
- **One middleware compares it,** after `HomeGate` and before anything is read or done. It's never given to `CurrentHome`.
- How it knows that a page of ours is asking: anything posted; what has htmx's or our own script's header; a live connection; and a fetch, by `Sec-Fetch-Mode` and `Sec-Fetch-Site`. From one of those, no home is refused like a wrong one. What's left is a visit: `Sec-Fetch-Mode: navigate`, or a browser that says nothing of it, asking for a whole page.
- A swapped link (`hx-boost`) says it like any htmx request. An ordinary link in an old tab is a visit, and draws a whole page of the home there is now.
- The refusal has a status of its own (409, with the home's name only for somebody who is in it), so the script can tell it from an error. It shows "You're in X now" over the page and leaves what was typed. "Switch back to Y and save" posts the switch, fetches a new token against forged forms, and sends the same form again, once: the form has an id of its own, as a change made offline has (`sent_changes`), so it can't be done twice. Without JavaScript the refusal is a page that has what was typed in a form of its own, with the same buttons.

**15c. In the browser.** The names of caches and of IndexedDB's stores have the home and the person in them. The queue only sends what's the open home's, and says how many wait for another. Signing out of Foyer clears this browser's for that person, in every home.

**Notices:** one for another home than the open one has its home's name first. Opening it, or a link from another home, goes to "This is in X. Switch to X?" and not to an error. What it would show isn't said before the switch. A link names its home, which is used for that question only.

**"Who are you?" comes after the home is known, and not for everyone.** It lists the names of those without a sign-in. Where there are many homes, only somebody with an invitation to this home is asked, and sees this home's names only. An invitation made for one person doesn't ask at all. Anyone else signed in gets "There's no home here for you", which names nobody. Alone it's as now, since whoever can sign in belongs there.

**Tests,** in a browser where it says so:

- **Tab A is in one home. Tab B switches. Save in A:** nothing in either home, and what was typed is still there. "Switch back and save": it's in Y, once.
- The same tab reads a fragment, opens a live connection, and sends from the queue: refused, and nothing of the new home is in any answer.
- Each kind of request a page makes, with its home left out: refused. A first visit and a link: the sign-in's home. Every form there is has the home, found by a test and not by a list.
- A home in a header, field, query or path that differs from the sign-in's never changes whose rows are read.
- A slow answer to the old cookie, with a renewal due, after the switch: still in the new home. A copy of the old cookie: refused.
- Another device, an assistant and the phone app are where they were. An assistant's token for A is refused nothing in A and everything in B.
- Offline in B, with A used before: no page, name or count of A. A change made in A waits, says so, and is sent once A is open again.
- A membership that's over while its home is open: out at the next request, and "Which home?" if there are others.
- A stranger with an account opens every page there is: no names.
- Alone: `docker-compose.yml` as it was starts, nobody is asked anything, and a page left open over the deploy works, as it has no home in it and there's only one.

**Taken back by:** the version before, while there's one home. With a second it refuses to start, as now.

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
| `IPushTransport` | the home whose notice it is | done. Mise's plan news waits in the database, with its home |
| `Gateway`, `ModelsAtFront`, `LiteLlmClient` (models) | the home | done |
| `EcowittClient`, `CameraEndpoints`, `CameraSource` | the one home that runs alone | done; not there where there are many |
| `ServiceTries`, by HTTP and the camera's socket | whoever runs Foyer, from their home | done |
| `S3Store`, `AzureStore` | the home, which `PartFiles` asks for first; whose the store is and whether it's there are the installation's | done |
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
- ADR-0014's step 6 (Prospera's `person_id`) before Prospera's share of step 6 here: done with it. Its step 7 (the membership decides) is our 2c.
- `PersonColumnsTests`, which is our list for 6b.

**From [what's due](due-and-sync.md) (ADR-0030):** its steps 1 to 4, before step 1. The home opened in one place in the loop, and nothing in `home.due` but ids, names of jobs and times. Its two calls for phones come after step 15, as it says itself.

**From [the accounts](accounts.md) ([ADR-0029](../adr/0029-foyers-own-accounts.md)):**

- A subject that never changes, and is one for all of somebody's homes.
- A token is for one home, by its claim, and never says adult or child.
- The schema `accounts` with its own database user, and **one connection** for each container. No part reads it.
- No question by the clock. Waits of days go in `home.due`, without a home. Ending a session "in a second or two" goes by looking when a page is asked for.
- An invitation says which home it's for, and for whom if that's known, before "Who are you?" is shown.
- Their plan waits for our 2c before its step 3, and for 6b before its step 8.
- The step that begins a home calls `Homes.BeginAsync` and nothing else.
- Foyer is one client of its own provider, with one return address. The home is the claim `home`, in the session and in each token.
- No answer to a request that came with an ended session sets a cookie.

**What the two now agree on:**

| | |
|---|---|
| People | In each home. Accounts above |
| `kept_sign_ins`, `households` | The installation's. `sign_ins` and `memberships` are a home's |
| Who did it | Person ids in every part: ours, in 6b. The subject in `sign_ins`, `kept_sign_ins` and `accounts`: theirs |
| Passkeys | At Foyer's one address, which never changes where it's shared |
| Open to all | Only when this is done and people from outside have tried it |

## To try early

Each could change the plan, and takes a day or less:

1. **Done:** saying the home in front of a question, with Foyer's own six contexts. It changed step 3.
2. **Done:** one pool for all parts. It works, with 20 connections and with 6.
3. **Not needed any more:** a wildcard certificate. There's one address.
4. **Read, not tried:** whether a managed PostgreSQL lets the owner make the two extensions. Azure's Flexible Server does, by its documentation (read in January 2027):
   - Both are [offered](https://learn.microsoft.com/en-us/azure/postgresql/extensions/concepts-extensions-versions) for PostgreSQL 17. Whoever runs the server first names them in its setting [`azure.extensions`](https://learn.microsoft.com/en-us/azure/postgresql/extensions/how-to-allow-extensions): `BTREE_GIST,PG_TRGM`.
   - Then a user who may `CREATE` in the database [can make them](https://learn.microsoft.com/en-us/azure/postgresql/extensions/how-to-create-extensions). Some say that only a member of `azure_pg_admin` can.
   - `public` [belongs to `azure_pg_admin`](https://learn.microsoft.com/en-us/azure/postgresql/security/security-access-control), and Prospera's extension goes there. So `foyer_owner` needs `CREATE` on `public`, or an administrator makes both extensions once, by hand.
   - The smallest server has [35 connections](https://learn.microsoft.com/en-us/azure/postgresql/configure-maintain/concepts-limits) for users, as planned for.

## Size

Large. Steps 6 and 9 are most of it. Steps 1 to 4 are worth having for one home even if the rest never came: fewer connections, less work when idle, and lists that keep themselves.
