# The rates and offset accounts in a bank's notes

Some banks put rows of $0.00 on a loan and its offset accounts whose words say the loan's rate, and which accounts are its offsets since when. Prospera reads them each time they are asked for, compares them with
the loan's terms and offers what is missing. Nothing changes until somebody accepts. The contract is `proto/prospera/v1/loan_notes.proto`.

Rates without the offsets would make the interest check call right charges wrong, so both are one offer, accepted, undone and dismissed together. Any line of it can be left out.

## What is read

- Only rows of no money, only in the wordings in `BankNotes`, with a date within 90 days of the row's own.
- **Rates**, on a mortgage, car loan or other loan: above 0% and up to 25%, in whole basis points. A row with a date in its words is a change from that date. One without confirms the rate on its own date, and
  counts only before the first change. Of two notes for one date the row with the later date holds, and the offer says that there were two.
  When both rows are from one day nothing says which came last, since the order of a file's rows isn't kept: each is a line, neither is ticked, and only one can be taken.
- **Offsets**, on the loan: a row that names an account by its number. Its last four digits are held against every account's. On the account itself: that it is in an offset arrangement from a night, or isn't any
  more. The loan has such a row about itself, which says nothing.

## When an account was an offset

- Its first night is the one in its own note when that is within 31 days of the day the loan's row named it, and otherwise that day.
- Its last night is the one before the note that it stopped. Such a note ends only a time that had begun: an account that came from an earlier loan has the end of that one a day before, or on the same day.
- The loan's row proves only that it was named that day, and the page says no more.
- It is offered only when one open account that can be an offset fits, the bank counts all of its balance and no other loan has it on those nights. A closed loan that still had it gives it up from the day it closed, even when the bank named it on this loan sooner, so the old loan's charges stay as they were. The page says so beforehand, and the old loan has it again when that is undone. Otherwise it is named with the reason, and the page says that
  the interest check may not agree without it.

## Beside the terms

- Terms don't say who entered a rate or an offset, so each counts as typed. One that differs from the bank's stays, and its line isn't ticked, unless somebody chooses it. A rate dated after the loan's last
  transaction never differs, nor does a last night that somebody entered.
- An offset entered without a first date states none. When the bank's notes give one, its line is ticked and says so, and the offer names it as a first date, not as an account that is missing. An end that was
  entered stays, and where the bank says it ended and the entry doesn't, the line isn't ticked. Undoing gives the entry back without a date.
- A rate that is the same as the bank's from an earlier date goes, and the offer names it.
- When the bank's rate replaces a typed one, the bank's later rates that the typed one had covered come in too. So with every line taken the loan has the bank's rate on each day from its first note.
- Two rows of one day that give two rates for the same date decide nothing. Both are offered, neither is ticked and one at most can be. Only an entry from that very date says which it was, so it stays even where it changes nothing.
  A rate typed for later, before the bank's next, is held against both. All the rates of such a day are what somebody answered, so a later row that settles it is offered.
- What only differs is on the loan's page alone, not in "Needs a look".
- A savings account that is accepted becomes an offset account, as when somebody links it. An everyday account stays one.

## What the page says

Closed, the offer stays short: how many rates, the offset accounts by name, what isn't ticked, what can't be offered, and what the ticked lines come to, with any savings account that becomes an offset account and any closed loan that gives one up. Each
line and each reason is in the choice. A loan's first terms are saved by their own form, which has no undo and says so.

## What accepting comes to

The page says what the forecast and the interest check go by with the ticked lines, and how many past charges agree. That is the interest check itself (`InterestRun`) with those terms. "Work it out for these"
does it again for other ticks: the form goes by post and the answer is a page of its own, so it works without scripts. The offer's token goes along. It changes when any line would do something else, and an old
one is refused.

## The change record is read back

There is no table for this. For these terms the change record is read back for two uses only:

1. **Undo.** `noted_terms_used` keeps the loan's rates (`rates`) and offsets (`offset_times`) before and after, and which accounts became offset accounts (`offset_kinds`) and what closed loans had until then (`offsets_taken`). Undoing is offered while that is the
   last change to either, both are still exactly what it left, and all of it can be read whole. It puts back both, and a savings account that became an offset account is one again.
2. **Dismissing.** `noted_terms_used`, `noted_terms_undone` and `noted_terms_dismissed` each keep what the notes gave then (`bank_rates`, `bank_offsets`), ticked or not. None of it is offered again.

`RecordedRates` and `RecordedOffsets` write and read the lists, in one form for every language and zone; tests hold a sample of each. A list that can't be read whole counts as not there: no undo, and it is
offered again.

Nothing trims the change record today. **Whoever trims it one day must mind both uses**: without the first entry undoing ends, and without the others a dismissed offer comes back. Neither changes a loan's terms.
Older code reads the record for other things (`ClearedCategories`, `ImportLinker`, and reopening a loan), and that stays as it was.

Start again clears the record with the accounts, and putting back brings both back together, so both uses go on.

## Removing an import

Its rows go, and with them what they offered. What was already accepted stays, as it is the loan's own then, and the page says so.
