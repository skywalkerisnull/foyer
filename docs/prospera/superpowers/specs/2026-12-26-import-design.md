# Bank files: the file first, no repeats, and removal

The import section of the release 1 design says what a file may be and how its rows are read. This adds three things.

Several files at once, and the bank's own categories: [their own design](2026-12-28-several-files-design.md).

## The file first

`/import` asks for the file only. It can be dropped anywhere on the page, or chosen; with scripts it uploads at once, without them
there is an Upload button. Coming from an account's page still aims at that account.

What a file says about its account is read from OFX (`BANKID`, `ACCTID`, `ACCTTYPE`, `CCACCTFROM`), from CSV columns or the lines
above the header (account number, BSB, account name), from QIF (`!Account`, `!Type`) and, last, from digits in the file's name. No
bank's format is assumed.

| Match | When | What happens |
|---|---|---|
| Certain | The same full number was confirmed for an account before | Straight to the check page |
| Looks like | Exactly one open account fits by last four digits and kind | Straight to the check page |
| Ask | Anything else | "Which account is this file from?", best guesses first, or a new account filled in from the file |

The check page says which account and why, and the account can be changed. An account that disagrees with the file's number can be
chosen, but only on purpose. A file with several accounts becomes one draft each, at most 20.

**Numbers.** A full account number is never stored, logged, shown or returned. `account_numbers` holds an HMAC of it under a random
key that is itself protected with Data Protection; a bare hash of a short number could be guessed. It is learned when an import is
confirmed, moves if the number is confirmed for another account, and is forgotten with the account or the import that taught it. A
draft's contents are encrypted. If the keys are lost, numbers are forgotten and learned again.

**The balance.** A new account from a file asks for the balance after the file's last transaction, filled in when the file settles it.
It doesn't when a row can't be read, when it ends where it began, when it has one row, or when more than one answer fits. Its opening balance is worked back from that and never asked for. A file's balances are followed from one to the next, not by
date: a bank dates a purchase when it was made and runs the balance when it was processed. "Correct the balance" on an account takes
the balance the bank shows beside the last transaction here and moves the opening by the difference.

## No repeats

The release 1 rules stand, and:

- A row without a bank id, or one whose id the file lacks, is "already here" when date, amount and words are the same, so a CSV after
  an OFX (or the reverse) adds nothing. A transaction without an id is given the file's, and removing that import takes it back.
- The same thing bought twice in a day, once at the end of one file and once at the start of the next, looks the same without ids. When the later file goes on,
  to the cent, from the balance here, has nothing else in common with the account, and nothing else explains it, the row is a possible duplicate instead, not ticked.
- A bank id that points at a transaction with another amount, or a date more than seven days away, may be a pending row now
  posted, or an id the bank used again. The row is a possible duplicate of that transaction, shown with both amounts and dates,
  not ticked; ticked, it is saved without the id. When more than half of a file's ids point elsewhere, and at least three do,
  the bank starts them again: the file goes by content alone, except that a row is still asked about when it looks like the same
  purchase as the transaction its id points to (money the same way, within 14 days, the same words or one the start of the
  other, a leading "PENDING" aside).
- A possible duplicate left out is remembered as that pair and passed over next time.
- A confirm names the plan its preview showed; if the plan changed, it is refused and shown again. Each confirm plans under the
  account's lock.
- When most rows are already in another account, the check page says so.

## Removal

Any confirmed import can be removed, however old. Its page first says what would happen: rows removed, rows kept, categories,
splits, notes and transfer links lost, and the balance before and after.

- Rows another import also found (`import_recognised`) are kept as that import's, unless "remove them too" is chosen. Imports made
  before this recorded nothing, so none of theirs are shared.
- A kept row takes the other file's date, wording and amount. A split, linked or ticked one keeps its own amount, and the page
  says so.
- A removal is sent with the token of what was seen, one for keeping shared rows and one for removing them. Without it nothing
  is removed, and it is refused when anything that would be said or done has changed.
- Two removals in an account take its confirmed imports' locks in one order, then the account's.
- A linked transfer is unlinked; the other side stays, still as a transfer to or from this account, so it counts the same. It links
  by itself if the file comes back, unless someone undoes it meanwhile. See [shared spending](2026-12-26-shared-spending-design.md).
- The opening date and balance the import moved go back only if they are still as it left them and nothing is dated before the old
  date. Otherwise they stay, and the page says so.
- A closed account that would be left with a balance must be reopened in the same step.
- On reconciled statements, the page counts the rows that go which are on one, names the statements that agree now and would
  not, and says that rows imported again come back unticked, that a statement can be undone and reconciled again, and that a
  closed account must be reopened first. A tick moves to the same transaction that stays from another import: same amount, at
  most three days away, dated within the statement, and on none itself. A kept row is not given a date past its statement.
- All or nothing. Removing twice does it once. The change log records counts only. The import stays listed as removed, by whom and when.

An import most of whose rows (at least three) have their amount within three days on an earlier import is listed as "May repeat".
