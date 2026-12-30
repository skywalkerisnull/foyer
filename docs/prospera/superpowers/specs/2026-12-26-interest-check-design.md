# Interest check

Was the interest on a loan right? For
each interest charge on a home, car or other loan, Prospera works out what it should have been and shows the difference.

## The sum

It is the forecast's rule (`LoanBehaviour`), with its own `Rates` and rate steps:

- each night: what was owed when the day closed, less what its offset accounts held (never below zero), times the yearly rate. An account
  counts only on nights inside its [days as an offset](2026-12-26-offset-dates-design.md);
- 365 days to every year; the nights are added up exactly and rounded once, half a cent up.

**Which nights a charge covers:** from the day of the charge before it to the night before its own day. A charge on 1 June after one
on 1 May covers 1 to 31 May. Some banks charge at the end of a day and count that night, not the first. Both ways are worked out
to the end, and the one that explains more charges is used: right, only timing, in a pattern, or what they would be without the offset.
The second way has to explain at least three more. When they explain about as many, it is used if three more are right as they are, or if
what explains them comes far closer to the cent: a wrong rate or balance leaves no charge right either way, and the wrong way of counting
still puts most of them within rounding of something. The page says when it is used.

**Leap years** are divided by 365 as well, unless at least six more charges come out right with their nights divided by 366. With fewer
it is only given as the likely cause of a charge that is out.

**What a bank says it does.** One bank's published terms for home loans, as background: each day's closing balance times the rate over 365,
"including in a leap year"; interest is debited on the last business day of the month, to the loan or to an account the borrower
names; and an offset doesn't reduce interest while the rate is fixed.
([Home loan general terms](https://www.nab.com.au/content/dam/nabrwd/documents/terms-and-conditions/loans/home-loan-general-terms.pdf), as one bank's example, read in
December 2026.) A borrower's own contract may differ.

**What counts as rounding:** half a cent for each day covered, rounded up, plus a cent: 17 cents for 31 days. That lets through a bank
that rounds every day's interest.

## What is interest

Money out of the loan, not a transfer, with "interest" in its description or its category's name, and not a "fee", even when its
category matches (a part of a split one counts by its category). Charges on one day are added up. Something that says it is a
reversal, refund, adjustment, correction or rebate is a correction, and so is money in that says "interest credit"; a payment isn't:

- reversed in full and charged again within 15 days: one charge, on its first day;
- otherwise it goes to the latest charge it puts right, which is then right;
- otherwise it stands alone and is listed. Money back comes off the total only when a charge before it is out, and never takes the
  total below zero.

## Right, out, or can't be checked

A charge within rounding is right, whatever is missing. One that isn't is **out** only when nothing is missing that would explain it.
Otherwise it **can't be checked**, isn't in the total, and the page says why:

| Reason | When |
|---|---|
| Before the records | Some of its nights are before the loan's opening date |
| First charge | No charge before it, or only the loan's start. It is tried from the charge day before |
| Charge missing | More than one and a half times the usual gap since the last one. It is tried from the last charge day |
| Extra charge | Less than half the usual gap since the last one, or the same amount again more than a week early. The next charge still counts from the one before |
| Offset before its records | An offset account's opening date is after a night that it was this loan's offset |
| Offset's records stop | Its latest transaction or statement balance is before the last night that it was one, however recent, and nothing else explains the charge |
| An offset's date | It and at least one more fit if an offset account had become one on another day, [below](#an-offsets-first-day) |
| No rate entered | Some nights are before the first rate step. That step is assumed, and the rate the charge implies is shown |

| Records incomplete | A charge is missing before it, or an extra one may be a repeated row, and none has come out right since |
| Statement differs | A recorded statement balance on the loan or an offset account isn't what the transactions come to: from the last one that agreed to the next that does, or to the next charge that comes out right |
| Fixed rate | It fits without the offset, and has nights up to the day the rate is fixed until |
| Counting undecided | It fits with the night of its own day counted, and the charges don't yet show which way this bank does it |
| Records out, rate doubtful | It is part of a pattern, below |

**An offset whose records stop.** It may only be quiet: some offsets never move, and then no newer file can help. So the charge
shows what it is out by if nothing has moved, which accounts are quiet and since when, and both ways to settle it: "This doesn't fit:
$250.27 too much if nothing has moved in Rainy day since 1 January 2025. Import a newer file or, if there is nothing newer, record its
balance from a statement." These have a section of their own with their sum, outside the total. A quiet offset is the last reason
tried, so it doesn't hide another rate, a fixed rate or days counted another way.

**Nothing is shown as all right while a charge that was worked out doesn't fit**, for any of these reasons. The page says how many need
something from the owner instead, and each note says what. Two leave the rest to be called right: a charge from before the records,
which isn't worked out, and the first charge, because a file that starts partway through a month would otherwise rule it out for
good, and nothing the owner enters would settle it. So that it hides nothing, the page and the workbook say right beside the result
what the first charge is out by on the days it probably covers.

An extra charge is shown under "Worth asking about", outside the total: it may be a second charge for the same days or a repeated
row. Nothing is shown as all right while there is one.

Time with no charge, although interest was due, is listed as a gap. A loan whose balance comes from recorded values, or without a rate,
isn't checked at all.

## An offset's first day

An account taken off before it was an offset makes right charges look wrong. So for each time that an account is an offset, every other
first day is tried on every charge at once. A day is suggested only when:

- it spoils no charge that is right as it is;
- it explains more of those that are out than it leaves unexplained, and more than any other day does: when two days do as well,
  neither is said;
- no other account explains the same charges as well;
- it isn't before the account's records, or while it was an offset at another time.

When two or more charges agree, they can't be called wrong. They have a section of their own, "Waiting on an offset's date", with the day,
what they come to together as entered, and both endings: set the day, or ask the bank to explain and refund. They aren't in the total. One
charge by itself stays out, in the total, with the day as a likely cause, and only if one night more or less would show. A link opens the
form with the day filled in. Nothing is set until someone saves it.

This is looked for before the patterns, since a wrong day also looks like a balance that is out.

## Patterns

One thing wrong in the records makes every later charge look wrong, so charges in a row are looked at together. Three or more that
fit one of these can't be checked, and the page says it once, at the top:

- **The records are out.** They all fit one balance that is out by the same amount: "Your records look out by about $1,000 from
  1 June 2025", with what the charges come to together. It isn't said when recorded statement balances since then agree on the loan
  and every offset account: the charges are then out, in the total. The page asks for just that.
- **Another rate.** They all fit one other rate, to 0.01%. The page gives what they come to at the rate entered and both endings: if the
  bank's rate letter has the other rate, correct it here; if it has the one entered, ask the bank to explain and refund. The charges
  have a section of their own with their amounts, "Waiting on the rate", and there is no total until it is settled.

The one that fits more charges wins, then the closer; a rate wins when they are as close but for rounding, as on an interest-only loan.
What went wrong may have begun or ended inside a charge, so the one before a run (up to two for a balance) and the one after go with it
**only if** the same rate or balance, from some day of it, explains it. For a balance, a charge at a time when an account that usually has
something every few days has nothing goes with it too: a missing file, whose money may have gone up and down. Any other keeps its own
difference. One or two months at another rate are still the bank's, and so is an offset ignored for months. When the charge after one
fits another rate, that rate is tried from each day of the one before.

## Only the days differ

These are right once some days are counted another way. They have their own section with what they come to together, and aren't in
the total:

- charges next to each other that fit when the day between them moves by up to a week and the last ends where it should, such as one
  posted on a Monday for the days up to the Saturday;
- weekend money in the offset counted on the Monday, when that puts at least three more charges right than it spoils.

## Likely causes

A cause is given for a charge that is out only if working it out again with that cause comes within rounding and explains at least
three quarters of the difference. The closest wins:

1. a rate step within 62 days that started on another day of the period;
2. an offset account that became one on another day, or one of them, or all, not taken off;
3. a leap year divided by 366, or by 365 when the others are by 366;
4. up to three days more or fewer at either end, or all the nights a day earlier or later;
5. one transaction on the loan or an offset account counted a day earlier or later, or all weekend money in the offset on the Monday;
6. if none of those fits, another rate, a whole number of 0.05% steps from the one entered.

Causes 4 and 6 aren't tried when a step is so small, as on a small loan, that any figure would be near one. The rate that the charge
implies is still shown. A cause is a strong hint, not proof: the loan contract decides, and the page says so.

## Where

- `src/Prospera.Forecasting/Checks`: the pure calculator. `src/Prospera.Server/Loans`: finds the charges and reads the balances.
- API: `GET /v1/accounts/{id}/interestCheck`. Nothing is stored. Each charge has its stretches of nights with balance, offset, rate and
  `interest_units`; the sum of units ÷ (10,000 × `days_in_year`), rounded once, is what it should be.
- Page: `/accounts/{id}/interest`, from "Check the interest" on a loan's page.
- Excel: the page exports a workbook with every sum as a formula ([its design](2026-12-26-excel-export-design.md#the-interest-workbook)).

## Known limits

- Interest charged on an earlier mistake isn't in the total: each charge is checked on the balance as it was.
- An offset counts on the days entered for it. One without a first day is taken to have always been one, and only a first day is suggested:
  a last day that is wrong or missing shows as charges that are out, or as records that look out.
- An offset that the bank never counted, or with too little in it to tell one day from the next, gets no suggested day.
- While a rate is in doubt, a separate mistake shows its amount at the rate entered, so it changes a little once that is settled. Beside a
  balance that is out it has that balance's share in it.
- Two or fewer charges after a mistake in the records that no gap or statement shows still look out. The page says to compare a
  statement first.
- A bank that uses a wrong rate, or a balance that is out, for three months or more is reported as a question, with its amount but not in a total.
- Only the fixed period in the terms is known, not one that has ended and been taken out.
- Interest taken from another account isn't found, and the page says so when there is none on the loan.
- What an import said about a file's balance isn't kept, so only recorded statement balances are compared.
- A CSV file with a separate transaction type column loses it: when only that column says "interest", the charge isn't recognised, and
  a row whose details are empty is refused. Putting the type in the description would change what imported rows are compared by, and
  the stored mapping, so it needs a change of its own.
- The same amount again 24 to 27 days after a charge isn't taken for a repeat: some months are that short between two charges.
- A real mistake in a month whose offset file is missing goes with "your records look out", not on its own.
- The month after a double charge can't be checked until a later charge comes out right, because the extra one may be a repeated row.
- On a loan of about $3,000 rounding is wide beside the interest, so a wrong balance can read as a wrong rate.
- A quiet offset can delay a finding about the owner's own records, such as a balance that is out, until its balance is recorded.
