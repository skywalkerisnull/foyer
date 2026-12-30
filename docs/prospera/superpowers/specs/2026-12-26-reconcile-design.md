# Reconciling

"Check balance" only said whether a statement matched. This finds what is
wrong and keeps what was checked.

## How it works

- For every account whose balance comes from transactions. `/reconcile` lists the open ones, the longest ago first.
- Start with the statement's closing date and balance (what is owed, for a debt), then tick each transaction that is on it. Ticks are
  saved as they are made. The page keeps "statement says", "ticked come to" and "left to explain" in view.
- Ticked come to = the opening balance, plus everything on earlier reconciled statements, plus what is ticked now.
- Finish only when nothing is left to explain. It records the statement's balance as the account's recorded value for the date and marks
  the ticked transactions as reconciled. What is left unticked is offered again next time.
- A transaction the statement has and the account hasn't can be added from the page. It is added and ticked in one step, and sending the
  form again adds nothing more.
- One under way for each account. An unfinished one can be discarded. The latest finished one can be undone, which makes it under way
  again and puts back what was recorded for the date before.

## A statement that no longer agrees

Nothing is locked. A finished statement agrees while the opening balance, plus the transactions on it and on those before, still come to
its recorded balance. So deleting one, changing its amount, moving it past the statement's date, undoing its import or changing the opening
balance shows "No longer agrees" with the difference. Category, note and splitting between categories never change it: parts total the
amount. The pages say so before an edit, delete or undo. A reconciled statement's recorded value can't be changed or removed by itself.

A file imported later with dates inside a reconciled statement doesn't break it: those transactions are on no statement. The list says how
many are "dated before then", and they are offered in the next one, where a repeat of a reconciled one is pointed out.

Older history is different. When an import moves the opening back, what it brings from before the old opening was inside the old opening
balance, so it is ticked onto the earliest finished statement, and everything still agrees if the new balance is right. Undoing the import
removes those and puts the old opening back. Moving the opening back by hand does not do this: there is nothing yet to tick, so statements
say they no longer agree until they are undone and ticked again.

A transaction moved past its statement's date is off that statement, and a later one can tick it.

## Hints

`DifferenceFinder` is pure. When there is a difference it suggests, never changes: a transaction that is exactly it (tick or untick), one
that may be the wrong way round, likely repeats (same amount and description within 3 days), one dated up to 5 days after the statement,
the earliest statement that stopped agreeing, and, the first time, the opening balance.

## Two people

Every write locks the account. Ticking is "make this ticked", so two can tick at once. Each tick changes the reconciliation's version, so
finishing, changing or discarding from an older page is refused.

## Kept

`reconciliations` and `reconciliation_ticks` (a transaction is in at most one). Starting, finishing, discarding and undoing go in the
change record, on the account. AI assistants are given none of it. A tick changes no forecast, but its tables are watched like any other
(`HouseholdVersion`), so the next forecast after ticking is worked out again.

The interest check holds a statement against the end of its day, so for a reconciled date it adds back what was carried over from the last
3 days: transactions ticked on a later finished statement. Anything else unticked still counts against it, since the bank may never have
had it.

## Not done

Matching a bank file against the statement by itself, a statement attached as a file, and reconciling from the other side of a transfer at once.
