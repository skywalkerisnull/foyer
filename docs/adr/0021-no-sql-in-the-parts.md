# ADR-0021: The database is spoken to through EF Core

Accepted, 31 December 2026.

## Context

About 180 statements of SQL had been written by hand across the parts: rows held for a change, turns taken, rows added that may be there already, many rows at once. Each spelled out its tables and
columns, so renaming one was found out only by running it, and each part had its own way of doing the same few things. EF Core has no words for those things.

## Decision

- **A part reads and writes with EF Core**, and has no SQL of its own.
- **What EF Core has no words for is said once, in `Foyer.Shared/Data`**, from the part's own model:
  - `UpsertAsync`, `UpsertAllAsync`, `InsertMissingAsync`, `InsertAllMissingAsync` and `BulkInsertAsync`;
  - `ForUpdate()`, `ForUpdateSkippingHeld()`, `ForNoKeyUpdate()`, `ForShare()` and `ForKeyShare()`, at the end of a LINQ query;
  - `TakeTurnAsync` and `ShareTurnAsync`, for work that has no row to hold;
  - `WaitAtMostAsync`, for how long to wait for any of these. (`HoldTableAsync`, which held a whole table, is gone: a table is every home's. A rule about every row of a home's is a turn, ADR-0028.)
- **A lock is for reading, deciding and then writing what others may be changing too**: portions in the freezer, an import being confirmed, a turn at the bank. One statement that does it all
  (`ExecuteUpdateAsync` with its condition) needs none, and an edit of one record that only has to notice another's uses EF Core's version check (`IsRowVersion`).
- **A running total** is added at nought with `InsertMissingAsync` and added to with `ExecuteUpdateAsync`, whose condition is its limit.
- **SQL stays where it's the point**: migrations; making a schema or an extension before there's a model; questions about PostgreSQL itself, such as how big its tables are.
  `RawSqlTests` has the list, each with its reason, and a file that isn't on it fails the build.

## Consequences

- The lock is put on by an interceptor that `AddModuleDatabase` adds. A context made some other way needs it too, and a query of a query can't be held: it says so.
- Rows that are added this way aren't tracked: read them again to go on with them.
