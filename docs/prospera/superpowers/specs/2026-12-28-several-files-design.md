# Several bank files at once, and the bank's categories

Someone with an empty Prospera has every file the bank will give, and wants to drop them all. This is the same import, by the same
operations and with the same rules ([Bank files](2026-12-26-import-design.md)). What is new is a page for a drop that gives more than one draft, and
what the bank's own category column does.

## Dropping

- `/prospera/import` takes up to 20 files in one drop or choice, 5 MB each (or what is set) and 40 MB together, in one post. Without scripts it is a file
  field that takes several and a button.
- Each file is read by itself. One that can't be read is named with its reason, and the others go on. When none can, the form says so.
- One file for one account goes to its own page, as before. More than one draft goes to `/prospera/import/together`, which the Import page
  also links to while drafts wait.

## Everything found, on one page

`GetImportPlan` plans the drafts it is given, or without any the caller's own. The rest are listed below as waiting and not included, another person's among
them. Every file says who uploaded it and has a box. When the boxes differ from what the figures were worked out for, the button only shows the new figures.

**Which drafts are one account's** (`DraftGroups`): those already chosen or matched; those with the same full number in the file (a keyed fingerprint, never
returned), where a missing BSB fits any; and those with exactly the same rows. One number at two branches is two accounts, and a file with it but no BSB is then
asked about. What only may be the same (a shared number, most of the same rows, or most of them in an account that is here) is said, and somebody decides. "A new
account" is filled in only when the file has a full number and nothing here or on the page could be the same account.

**One account's drafts** are planned one after the other (`AccountFiles`), each against the account and the files before it, so a payment two files have is
counted once. Two alike in one file are two, as ever. A draft is read by the columns its account remembers, unless a person chose its own.

**Balances join files; dates never do.** A bank dates a purchase when it was made and runs the balance when it was processed. So a file follows the others when their
latest balance and its new rows come to its own, and leads up to them when its opening and its new rows come to theirs.

- A new account shows the latest balance and its date, and its opening is worked back from that. When the latest file gives none, the latest balance is asked
  for: for a card or loan it is what is owed, with or without a minus. The opening is neither asked for nor shown. A kind is offered from the same balance: a debt is a card, a large one a home loan.
- When something is missing between the files of a new account, those nearest to today go on and the earlier ones wait.
- An account with transactions, or an opening someone gave, takes an earlier file only when that leads up to its opening, so that no later balance changes. The
  nearest go first. A single file's page doesn't hold it, and says by how much today's balance would change.
- A later file whose balance doesn't come out waits, and says by how much it is out.
- An account that is here with no transactions and a zero opening, which nobody has set, is treated as a new one that is known.

**What waits.** These stay drafts, each with its reason and a link to its own page: the balances above, columns that can't be made out, rows that can't be read, a number that
doesn't match its account, most rows in another account, a file that can't be opened any more, and possible repeats. The bank's sum can settle the last: when the balance
comes out only with every possible repeat counted, they are separate purchases; when only without them, they are repeats. The page says so.
The same purchase twice in a day, split between two files, is settled the same way where one file goes on from the other. A file with nothing new whose balance is out by one of its last
day's rows, or several, waits too. An earlier file that comes after the later one isn't settled: it waits, as its balance doesn't lead up to the opening.
The page names the row that is counted again. It isn't settled this way while a file of the account waits or has said that the account is out, nor where rows of that day come to nothing
together. A file that ends within the days of the others, differs from them and has one of several purchases that are alike waits, as nothing says which of them it has.

Known limits, all for purchases that are the same in day, amount and words:
- If the account already misses a purchase of the same amount, and no file has said that it is out, the balance counts the next one twice: one for itself and one for the one that is missing.
  The total is then right and one of the two has the wrong day.
- Without balances the second purchase is left out, and nothing says so.
- Bringing both files in again and then removing the first import can keep both purchases, as the later import has the first one by then. Removing the first and bringing it in again alone leaves its purchase out.
- A handful of 600,000 invented ledgers still come out wrong without a word, all of them with rows missing between the files or several alike.

Days that no file covers are named when no balance shows whether anything is missing.

## Saving

1. `PrepareImports` takes the token of what was shown and every answer. In one database transaction it works the plan out again, checks all the answers, every number and every
   category, and only then adds the accounts, gives each draft its account and batch, and remembers the words. Anything wrong leaves nothing behind.
2. Each file is confirmed by itself, in the plan's order, by the same operation as a single file. It is confirmed only if that saves the same number of rows and the same money in
   and out as was shown. If one isn't, it and the account's later files stay drafts. They have their account and batch, so what is confirmed later still belongs with the rest.
3. A file whose rows are all here already is confirmed too, with nothing saved, so that the account knows it has them.

Files said to be an account that is here, or the same as another, are shown again with that account's figures before anything of them is saved.

**Limits.** One plan is worked out at a time, and one account's files are read at a time. At most 40 drafts and 20 MB are planned together (some 200,000 transactions); the rest wait below.
A request about imports may take ten minutes; any other, 100 seconds.

## The bank's categories

A CSV column headed "Category" or "Categories" gives each row the bank's word. `bank_categories` remembers, for the household, which category a word
means, or that it is to be left unsorted. Only the word is kept, without account numbers.

- The page lists the words found, with a category for each: the one answered before, else one whose meaning is plain ("Groceries"), else nothing
  chosen. A word nothing is chosen for stays unanswered and sorts nothing.
- A word about transfers is never offered. Moving money between accounts is `PaymentLinker`'s to find.
- On confirming, a rule sorts first; the word sorts what no rule did (`CategorySource.Bank`). A person's choice replaces it, and so does "Run the rules".
- Only answered words are used. An archived category isn't. Deleting a category forgets its words.

## Afterwards, and removing them

The import's own result page shows. For a file imported with others it also lists those, with what each did, and links to what Prospera can suggest from
the history on the pages that exist: the budgets' accounts and envelopes, bills and income found, transfers to check, and loans and savings that need a rate.

Imports prepared together share a `batch_id`, and one whose account was added for it has `made_account`. "Remove all of these files" is `UndoImports`: every one is removed in
one database transaction, those that moved an opening last, or none is. Its panel counts what would go: categories, transfers, splits, notes and ticks. If any of that changes before the
button is pressed, nothing is removed. An account added for them is then deleted, unless anything else is on it: an entry, another file, a rule, a goal, a place in the budget, or a
reconciliation, even an unfinished one. Then it stays, and is named. What the bank's words mean stays. Each file can still be removed by itself.

What the bank's word sorted may be a transfer all the same: `PaymentLinker` links it, takes the category off, and undoing the link puts it back.

## Records already there

The migration adds a table, and two columns on `imports`: `batch_id`, empty, and `made_account`, false. No row is changed otherwise.

**Going back a version.** The version before this can't read `Bank`, in `categorised_by` or in the change record of a category taken off a transfer. Stop the new version, run this on
Prospera's database, then start the older one. The new table and columns do it no harm. It can't be told afterwards which rows were the bank's.

```sql
BEGIN;
UPDATE prospera.transactions SET categorised_by = 'Rule' WHERE categorised_by = 'Bank';
UPDATE prospera.changed_fields SET old = 'Rule' WHERE field = 'category_by' AND old = 'Bank';
COMMIT;
```
