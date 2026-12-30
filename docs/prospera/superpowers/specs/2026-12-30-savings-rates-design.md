# What a savings account really pays

The home loan's rate is read from its bank's notes. Savings accounts have no such notes, but they have the interest itself: with what the account held each night, it shows the yearly rate. Prospera works it out each
time it is asked, offers it on the account's page, and says so when the rate somebody entered no longer fits. The forecast changes only after a yes. One migration keeps the balance that a bank's file gives. The contract is
`proto/prospera/v1/paid_rates.proto`.

## Which rows are interest

`InterestReceived`: money in, not linked as a transfer, that has "interest" as a word of its own or only a category for interest.

- **Never:** money out; anything that says transfer, from, direct, loan, charged, free, fee, term deposit, dividend and such.
- **In doubt:** a reversal, refund, adjustment or correction of interest, tax withheld, interest "net of tax", and a "bonus" that isn't said to be interest. The payment that it is about isn't used, so an account with tax taken
  out of each payment is offered nothing.

## The sum

`InterestChecker.Paid` uses the interest check's own `Nights`: the account as if the bank owed it, 365 days to the year.

- **A payment** is for the nights since the one before it. Rows up to four days apart are one, so a bonus counts with its base. The first in the records has none before it and is left out.
- **Which nights:** the night of its own day or the one before, or the calendar month before for a bank that pays some days late. The way under which most payments agree is taken. Where two do as well and differ by over 0.05, nothing is told.
- **A range, not a figure:** each payment leaves room for half a cent of rounding a night and one for the total. One that leaves over 0.25 of room is too small to count.
- **The rate** is what two payments or more in a row have in common, with at most 0.10 of room left. It is rounded to a whole 0.05 where that is as likely, as banks set rates so.
- **While the rate keeps moving**, no two agree. Then it is the last payment's alone, if that leaves at most 0.10 of room, isn't far from those before it, and comes out the same by every way of counting the nights that fits as well or
  nearly. It is said as what it is: "Paid 4.9% a year in November 2026. The rate has been moving: about 4.65%, about 4.78%, 4.9%." A month between two others may be some nights of each rate, so it has "about".

## Banks' habits

| What happens | What is said |
|---|---|
| **A bonus not earned** in a month or two (under four fifths of the usual) | The usual rate, and "1 of those 6 payments was much less". It is never averaged. When it is the last month, the usual is still told only if such a month came and went before; otherwise nothing yet |
| **Far less, month after month** | It is the rate only after four months, or six where months came and went before. The history shows what was paid until then |
| **A slow slide**, each month within a fifth of the last | A real change: the last month's is told. A bonus missed on the way is passed over. Missed in the last month, or earned again after three without, nothing is told yet |
| **A change part-way through a month** | The last month is told alone until two whole months agree. Then the month of the change is in neither rate |
| **Less above a balance (tiers)** | What the balance earns on the whole. While it moves, that is the last month's alone. After two months that agree with nothing it takes four that do to say more |
| **A change of rate and of balance together** | The rate now, without a history: it may be the balance and not the bank |
| **A small balance** | Nothing: under about $1,600 a month alone leaves over 0.25 of room, and up to about $4,000 it takes several months together |

## When nothing is said

- **Nothing of the bank's bears the balance out.** With a balance that is wrong and hardly moves, every month agrees on a wrong rate. So a balance of the bank's own has to agree with the account's, on a day of the months that show the rate or
  after. Until then there is no rate, nothing to use and nothing in Needs a look, only "Import a newer file, or reconcile a statement, to see what it pays." See below for what counts.
- **A statement differs:** nothing around it is used.
- **A month is missing.** After a gap, only a statement that agrees shows that the balance is right again.
- **The interest goes to another account:** there are no rows, so there is no rate. That isn't one at 0% either.
- **Old records:** no payment in the last 100 days, or the account's rows go on and its interest doesn't.

## Paid no interest

Many banks pay none on a savings account that is a loan's offset: it takes interest off the loan instead. `Savings/InterestElsewhere` alone says when that is.

- **By itself:** an account is paid none on the nights it is linked to a loan, and may be on others. One linked for a time goes back by itself, though a savings account that was linked stays an offset account by kind. An offset account
  takes a rate like a savings account, for the nights it isn't linked. Nobody is asked for it.
- **Said by a person:** "It's paid no interest", beside the rate, for one whose loan isn't here (`accounts.no_interest`). "It's paid interest" takes it back. Each is in the change record.
- **Then** the forecast pays none for those nights (`SavingsTerms.Unpaid`), and what was paid before isn't taken for income to come. No rate is asked for or offered, in the gaps, Needs a look, after an import, or in what-ifs. The page
  only says "Pays no interest: it takes it off Home loan instead." or "No interest." A rate that was entered is kept, unused, and is there again after.
- **The last payment** for the time before arrives after the link's first day, so the first one since then says nothing. If another comes, and in the last 100 days, the page says so until somebody answers "It's right as it is". Nothing is
  turned back by itself, and Needs a look doesn't have it.
- **Months of a link** are left out of what the interest shows, and are no gap in it.

## Whose balance it is

`Savings/BankBalances` alone says which balances are a bank's own:

- **A finished statement's.** It can only be finished when the account comes to it.
- **A bank file's**, after its last row. Confirming an import keeps it with that row's day (`imports.bank_balance_cents` and `bank_balance_on`), when every row could be read. A file that has nothing new counts too, when it is confirmed.
  That is only so for one of several files imported together: a single file with nothing new can't be confirmed on its own page, and isn't kept.

Whether one agrees isn't stored. It is held against what the account comes to on that day each time, so a correction since, or removing the import, takes the proof away by itself. A balance that somebody typed is never one. Imports from
before this have none, and their accounts need a newer file or a statement. A bank feed's balance is to be added in the same place.

## Offering it

- **On the account's page**, "What it pays": "Has paid about 4.75% a year since October 2026", with "Use it for the forecast". Which months go by it, and what was paid before, are under a heading that opens.
- **Using it** enters the rate from the first night it was paid for. Rates from before stay. A bonus that was entered stays too: the rate is then what is left. Where the bonus is more than all that was paid, there is only
  the way to the form. It can be undone while the rates are still as it left them.
- **A rate that was entered no longer fits** when it is out by 0.10 or more: the home's setting `prospera.paid_rate_fits`, 0.05 to 1. A rate entered from the last month on is newer than what was paid, so it isn't questioned.
- **Needs a look** says it once, with the account's name and the two rates, and no balance or account number. "Keep mine" ends it for everyone until the account pays a rate that is that far from the one that was answered.
- **While the rate keeps moving**, once for each rate that was used or dismissed would still be nearly every month, as the moves are bigger than the setting. So it is said once for the movement, again each time what is paid has gone five
  times the setting from what was last answered (0.50 as it comes, `PaidRateComparison.SaidAgain`), and again when the rate stays and still doesn't fit. The page offers each month's all the while. A movement begins after the last rate that three payments went by.
- The change record keeps what was answered (`paid_rate`) and what undoing puts back (`rates`), as for [a loan's notes](2026-12-29-rate-notes-design.md). Whoever trims it must mind both.
- An everyday account is only told: the forecast has no rate for it.

## How right it is

Measured on 2,000 invented accounts of each kind, $3,000 to $150,000 unless small, paid in five ways, a quarter of them rounding every night (`InterestPaidMeasure`; the same accounts each time). "Right" is what the last month's balance
earns with its bonus.

| Accounts | Offered a rate | Within 0.05 | Within 0.15 | Out by over 0.25 |
|---|---|---|---|---|
| Plain | 99.6% | 100% | 100% | 0 |
| Small, $100 to $3,000 | 6.3% | 99.2% | 100% | 0 |
| A bonus, missed one month in six | 87.6% | 99.8% | 99.8% | 4 (0.23%) |
| One or two changes of rate | 94.4% | 87.5% | 94.5% | 37 (1.96%) |
| Tiers | 95.3% | 98.1% | 99.8% | 0 |
| **Moving in most months for half a year**, a bonus missed once a year | 85.0% | 44.7% | 82.9% | 29 (1.71%) |
| All but the moving mixed | 75.7% | 94.5% | 98.0% | 20 (1.32%) |
| Mixed, with a month missing | 5.9% | 87.2% | 95.7% | 2 (1.71%) |
| Mixed, with a typed opening and nothing of the bank's | 0% | | | |
| Mixed, with a typed opening wrong by up to a fifth, or none, and a balance of the bank's | 0% | | | |

But for the last two lines, a balance of the bank's own agrees on the last day. The moving ones are held against the rate on the day of the offer, bonus included. Those that are out were mostly told right what the last month paid: the rate
changed during it, by up to 0.3, or 0.5 in the lines of one or two changes. The bonus ones that are out had no bonus for three months or more in a row. Before a balance of the bank's own was asked for, 39% of the accounts with a wrong
opening were offered a rate, and 40% of those were out by over 0.25.

## Left out

- **Credit cards.** With interest-free days, interest depends on which purchases were paid by when, and that can't be worked back from the interest.
- **A savings account's own notes of its rate.** A search of banks' public pages in December 2026 found no wording of such a row, so none is read.
- **Car and other loans** needed nothing: the notes and the interest check already take them. A test now goes through both, from the note to a charge that is right.
