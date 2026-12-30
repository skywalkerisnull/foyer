# When an account is an offset

An account isn't always an offset for its whole life, so a loan's offset has days from and to. Without
them the interest check took such an account off the loan on nights before it was one, and called right charges wrong.

## The days

- A loan has **times**: an account, an optional first day and an optional last day. No first day means for as long as the records go, and no last
  day means it has no end. Links from before this have neither, so nothing changed for them.
- **Both days count.** Interest goes by what is there when a day closes, so an account that became an offset on 14 March reduces the
  interest of the night of the 14th. The form says "Counts from the night of this day".
- An account may have several times, on one loan or more. **No two share a night**, on any loans. To move one, give the time on the first
  loan a last day, then add one on the other.
- A time with no first day after an earlier one is given the day after that ended.
- A closed loan gives its offsets up, as before. It now keeps the time until the new link begins, or until it closed when no day is given.
- Any everyday, savings or offset account can have been an offset. One that isn't an open offset account now can only have a time that is over.

## The account's kind

Everyday, savings and offset can be changed to each other under Edit account: nothing stopped it, and transactions, values and a savings rate
all stay. The kind is only what it is now. Becoming an offset opens the account's page at "As an offset", with the form that asks which loan
and since when. Becoming something else ends its time the night before, and the loan's change record says so.

## Where it is entered

- On the loan's terms form, beside each ticked account, with both days optional. On "Add a loan", the first day only.
- On the account's own page, "As an offset": every time, newest first, each with Change and Remove, and a form for another.
- From the interest check, which can [suggest a first day](2026-12-26-interest-check-design.md#an-offsets-first-day).

## Contract and storage

`LoanTerms.offset_periods` has every time. `offset_account_ids` is still those linked today. A request that leaves `offset_periods` out works as it
did: an account that is named keeps its days, a new one is linked, one left out is unlinked, and other times stay.

`account_offsets` has a row for each time. Every write that names an account locks it first, so two people can't both be told yes, and the
database refuses a shared night by itself (`ex_account_offsets_days`, an exclusion constraint). That needs the `btree_gist` extension, which
PostgreSQL lets a database's owner create.

## Limits

- Only a first day is suggested, not a last day. It can be a day out while the charges don't show whether this bank counts the night of the
  day it charges. The form says so.
- Unticking an account on the loan's form removes the time it has now, as it did. The form says to give a last day instead if it stopped.
- The kind has no dates, so the budget treats an account by what it is today.

## Linking an account that came in as an everyday one

A bank file doesn't say that an account is an offset, so it is often here as an everyday or savings account, and a loan's form didn't
offer it. A home loan's form now lists the other open accounts that hold cash below the offset accounts. One that is linked for a time
that isn't over becomes an offset account in the same save, and its change record says so. One that only was an offset stays what it is.
An everyday account that was in a budget stays in it: the save also answers that for it, unless someone already had.

**Changed since: an everyday account stays everyday.** Only a savings account becomes an offset account by being linked, as it earns no interest then. An everyday account is what bills, budgets and
card payments go through, and the forecast settled tax through another account, called its transfers "withdrawals" and offered another account for a what-if once its kind changed. So its row says that it is an
offset, and its kind stays. Changing its kind to anything but offset ends the time last night, as it did; any other change to it leaves the time alone. Accounts that became offset accounts before this stay so.
