# Keeping homes apart: what was measured

2 January 2027, on PostgreSQL 17 in a throwaway container on a shared computer, with invented data. Local runs, one time each: good for "twice as slow", not for 10%. Nothing here is a test result.

## How large tables are in tests

`Foyer.MadeUp` fills one home with about 13,400 rows, 12 MB. The largest:

| Table | Rows | With indexes |
|---|---|---|
| `prospera.transactions` | 2,622 | 1.8 MB |
| `prospera.changed_fields` | 5,551 | 0.6 MB |
| `prospera.changes` | 1,656 | 0.4 MB |
| `prospera.imports` | 69 | 0.3 MB |
| `prospera.security_prices` | 1,107 | 0.2 MB |

## Made larger

One home got 52,440 payments and 200,000 readings of room sensors. The others got 2,622 payments and 35 days of readings each. **Two homes, and 500, as asked:** with 500 there are 1.36 million payments, 5.2 million readings and 2.7 GB, made in just over a minute. All questions are asked as the large home.

## The ten heaviest questions, and two more

Found with `pg_stat_statements` while 900 pages were opened. Milliseconds, mean of 60, `jit` off.

| Question | One home, no policy | Two homes | 500, home alone in an index | **500, home first in every index** |
|---|---|---|---|---|
| Transfers that could be a pair | 56 | 55 | 63 | **56** |
| Payments with where they went | 21 | 25 | 40 | **30** |
| Payments with everything of each | 19 | 11 | 30 | **9** |
| Sums by account and month | 14 | 14 | 25 | **14** |
| Who was paid, by a pattern of words | 10 | 13 | 18 | **18** |
| How many transfers have no pair | 8 | 10 | 24 | **7** |
| Payments in parts, to sort | 6 | 1 | 138 | **1** |
| A week of meals with all of each | 3.6 | 3.4 | 4.0 | **3.5** |
| Latest price of each holding | 3.2 | 2.2 | 30 | **2.4** |
| Plantings with their beds | 0.7 | 0.7 | 0.8 | **0.8** |
| Two days of a room's readings | 0.3 | 0.4 | 0.4 | 0.3 |
| Recipes by a word | 0.3 | 0.4 | 0.5 | 0.4 |

- **The policies cost little. The wrong indexes cost a lot.** "Two homes" has the home first in every index too.
- The policy asks for the home in a sub-select, so it's worked out once for a question and not for each row. Without it, questions that read many rows took up to twice as long with two homes.
- **`jit` on** (PostgreSQL's usual) took the first from 56 to 289 ms, with one home and no policy.

## Saying the home

| Each question on a connection just opened | |
|---|---|
| Nothing said | 0.43 ms |
| Said in front of the question, in the same message | 0.43 ms |
| Asked by itself | 0.64 ms |

The database was on the same computer. Elsewhere, asking by itself costs a whole trip. The first round of each was slower, while things warmed up, and is left out.

- Reading, bulk changes and saving work. **In front of a save it fails:** EF Core takes the first answer as the save's. So a save asks first, by itself.
- With no home said: 0 rows. Another home: 0 rows.
- 20,000 questions for 500 homes, 64 at a time, over 6 connections: 2.1 s, none with another home's row.
- The setting is gone when the connection comes back from the pool.

## Changing the tables

With 1.36 million payments: adding the column with a fixed default, 1 ms; a unique index with the home, 0.45 s. Old and new unique index can stand side by side, and `ON CONFLICT` may name either.

## Finding work

`home.due` with 10,000 rows for 500 homes, nothing due, in one statement by hand: 0.47 ms and 157 bytes from the database, network included. With all of them due and 8 taking at once: 10,000 taken, each once.

## Foyer today, doing nothing

One home, all parts in one container, 90 seconds, nobody looking, a test build: 1,029 statements (11 a second), 0.024 of a processor, 3,400 bytes a second from the database, 470 MB, 9 connections. Opening 400 pages made 19,277 statements and 13,725 openings of a connection.

## The trial before step 3

Foyer's own six contexts and tables, filled by `Foyer.MadeUp` and made larger: about 235,000 rows for one home. The computer was busy, so small differences mean nothing. Nothing here is a test result.

**Saying it with every question.** 24 at once over 4 connections, for 30 homes and for none, twice 22 seconds: 25,700 answers looked at, **none wrong**, and nothing left on a connection that came back. Among them questions cancelled, out of time and cut off, answers left half read, savepoints, errors, a second try, two parts on one connection, bulk changes, `COPY` out, locks kept and `LISTEN`.

| | |
|---|---|
| Said once for a connection, a transaction let go of without a word | Nothing found |
| Said once for a connection, the home changes while it's open | **Another home's rows** |
| `No Reset On Close=true` | The next to have the connection finds the home still said |

Median of 1,500, twice: nothing said 0.42 and 0.36 ms; the home and the schema in front 0.40 and 0.40; asked by themselves 0.62 and 0.62.

**One pool for all parts.** Every table read through one source. 20,000 questions of 30 homes, 64 at once: 3.6 s with 20 connections, 4.6 s with 6.

**The questions of 700 pages,** 717 different ones, `jit` off, the home first in the indexes:

| | In all | Median |
|---|---|---|
| As today | 147 ms | 0.016 ms |
| One home, with policies | 154 ms | 0.021 ms |
| 31 homes, with policies | 183 ms | 0.024 ms |

None stopped using an index, and 268 that read whole tables use one. Prospera's reconciliations by account went from 12 ms to 43.

Five more couldn't be asked again outside Foyer, so **nothing is known of them from here**. Four add days to a date, among them Prospera's search for two payments that are one transfer, which reads payments against payments.

**Step 6's migrations,** through EF Core: 0.2 to 1 second for each part, 325 foreign keys. The longest wait was 0.23 s for someone reading and 0.24 for someone writing; in three migrations, 0.06 and 0.07. With a table held by somebody else it gave up after five seconds, and that part was as before.

## The filter beside the policies

On one of GitHub's machines, `jit` off: Foyer whole, filled by `Foyer.MadeUp`, then one home with 52,087 payments and 30 more with 4,850 each. Step 6 and 14 in one go on all 246 tables. 107 pages opened in turn, 4 rounds of each after one to warm up, first one way and then the other. Not a test result.

| For one round, the middle of four | Policies alone | Filter and policies |
|---|---|---|
| Running the questions | 37.7 s | 36.8 s |
| Planning them | 7.1 s | 7.2 s |
| Opening the pages | 39.9 s | 39.3 s |

**The filter costs nothing that can be seen.** Between rounds of the same kind there's up to a tenth.

**The policies cost one question a lot.** Most of the time above is Prospera's search for two payments that are one transfer, asked twice a round:

| | One home, no policy | 31 homes, policies |
|---|---|---|
| Two payments that are one transfer | 457 ms | 13,200 ms |
| Newest price of each holding | 6 ms | 79 ms |
| Balance of each account | 11 ms | 35 ms |
| All the rest that were among the slowest | up to 500 ms | up to 91 ms |

- The first joins payments to payments on `-amount_cents` and on a day with days added. With a policy on the table, neither may be looked up in an index, as PostgreSQL has to see to the home first. So all 42,307 of the home's payments were read for each of 360 that wait. Never another home's.
- PostgreSQL also took the home to have far fewer payments than it had, as it's ten times larger than the others.
- The second wasn't looked into.
- The large home's payments are the same ones twenty times, 97 days apart, so there are more alike than in a real one.

## Mise's share of step 6

PostgreSQL 17 on the developer's machine while it was busy, with made-up rows: 20,000 meals and 7,200 ingredient lines.

- **The three migrations**, with one home's rows: half a second altogether, run from a script. The longest of 4,000 writes made meanwhile waited 174 ms.
- **Meals by the day they're cooked** (the day cooked ahead, else their own) was one question worked out from two columns, which no index answers. It's two now, one to each column. With 31 homes and a policy on the table, a week's meals took 2.7 ms the old way, reading all of the home's 20,000, and 0.2 ms the new.
- Nothing else of Mise's calculates on a column to find rows, and none of its SQL is by hand but what Foyer's shared writes and turns make.
- A turn's name (`mise.shopping` and the like) is the same in every home, so two homes wait for each other briefly. Nothing is read or written across them.
## Prospera's share of step 6

PostgreSQL 17 on the developer's machine while it was busy with other things, `jit` off in Foyer, made-up records. The single figures are only good for comparing with each other.

**Nobody's figures change.** 60 answers of the API (every total, budget, goal, forecast and scenario) from the version before and from this one are the same to the letter but for the rows' versions: with 54,820 payments, and with 1,480,140. They're the same again with 31 homes in the tables, the old keys gone and the policies on.

**The questions of 250 pages,** one home with 54,820 payments. Each of the other 30 has the same but for payments older than 400 days:

| For one round | One home | 31 homes, no policies | 31 homes, policies |
|---|---|---|---|
| Running the questions | 10.0 s | 15.1 s | 9.8 s |
| Planning them | 2.5 s | 3.4 s | 2.3 s |

The machine was busier during the middle one. What was mended, with 31 homes:

| | First try, no policies | First try, policies | Now, policies |
|---|---|---|---|
| Two free payments that may be one transfer | 940 ms | 63 ms | 52 ms |
| What's not reconciled, by account | 112 ms | 131 ms | 16 ms |
| Newest price of each holding | 33 ms | 37 ms | 0.4 ms |
| Balance of each account | 14 ms | 16 ms | 3.7 ms |

The question that took 13 seconds above, payments that wait for their other side, now takes 11 ms with the policies on, with 420 that wait.

**The five migrations,** while another connection wrote one row and read one again and again:

| | 54,820 payments | 1,480,140 payments |
|---|---|---|
| All five | 0.9 s | 6.2 s |
| The longest a write waited | 0.3 s | 4.1 s, while the indexes are made |
| The longest a reading waited | 0.3 s | 1.2 s |

That was before three small indexes and the statistics below were added to them.

**A new column has no statistics,** and PostgreSQL then takes a home's rows for a few. Confirming an import of 8,000 rows took 8 s before the two things this showed were mended, and undoing one 11 s; now up to 3.6 and 3.4. `ANALYZE` is part of the migrations since, for the tables that have rows.

**"Start again",** the version before beside this one, 54,820 payments: clearing took 3.5 s and 5.1 s, putting back 4.3 and 3.2. With 1,480,140 it took 85 and 138 s. For some minutes after that, four questions took longer than the 15 s they may, until PostgreSQL had tidied up. Then every answer was as before, but for an import that hadn't been finished, which no copy keeps.

## Not measured

- A release build on half a processor, or a database across a network.
- Saving with the policies under load.
- Real records. Nobody should copy them to find out: the rehearsal in [the plan](../homes-apart.md) does it where they are.
