# This week: the budget

**Date:** 2026-12-26. **Parent:** [overall design](2026-12-25-prospera-design.md).
**Status:** being built now, alongside the [forecast](2026-12-26-forecast-design.md).

Settled: both people see everything; one joint budget and one personal budget each; each person transfers a set
amount to the joint account per pay and keeps the rest; envelopes plus a pay-cycle "safe to spend"; run weekly and viewable
monthly; unspent money rolls over; shared costs come from the joint account.

Lines marked **(decided)** were decided at design time, and any can be changed.

**Since 2026-12-29** a home can choose how far safe to spend looks, how near a payment must be to pay a bill, and how long one is late or warned of: `src/Modules/Prospera/ProsperaSettings.Planning.cs` has
each with its bounds. The figures below are the usual ones, which hold until somebody chooses otherwise.

## Outcome

Each week the household can see, for the joint budget and for each person: what was planned, what was spent, what is left in
each envelope, which bills and pays are coming, and how much is safe to spend before the next pay. The same figures can be
read by calendar month. Every figure opens the transactions behind it.

**Not in this release:** settling up between the two people, goals, bank feeds, budgets in a currency other than dollars.

## Budgets and their accounts

- There are always exactly these budgets: **Joint**, and one for each person. They are created automatically and cannot be
  deleted. Both people can see and change all of them.
- **A budget account** is an account whose money the budget spends. Transaction accounts and credit cards are budget accounts
  by default; every other kind is not. Any transaction-based account (an offset or savings account, say) can be switched in,
  and any default one switched out **(decided)**. What that changes is shown first: see
  [holding accounts](2026-12-26-money-flow-design.md#holding-accounts-and-the-budget).
- **Which budget (decided):** a budget account with one owner belongs to that person's budget. A budget account with two or more
  owners belongs to the joint budget. Ownership shares play no part.
- **What counts as a budget's spending (decided):** money that left one of its budget accounts. Nothing else. A shared cost paid
  from a personal account is that person's spending until the joint account pays them back; the repayment is a transfer between
  budgets and nets off their contribution. There is no per-transaction "count this as joint" switch, because it would make the
  two views disagree with the bank.
- A budget has a **start week**. Earlier transactions are ignored.

## Weeks and months

- **A week starts on Monday until the home chooses another day.** What that changes, and what it never does, is in
  [the first day of the budget week](2026-12-29-first-day-of-the-budget-week-design.md). The examples here have weeks from Monday.
- A transaction belongs to the day of its bank date.
- **The daily record.** Every weekly amount `W` (whole cents) is divided over seven days, counted from the first day it applies. Day `k` (that day is 0)
  gets `floor(W × (k+1) / 7) − floor(W × k / 7)`. The seven parts always total `W` exactly.
- **The week view** is the sum of the seven days of one week. **The month view** is the sum of the days of one calendar
  month. They are two groupings of the same daily record, so they cannot disagree. No figure is stored for a week or a month.

## Envelopes

An envelope belongs to one budget and has a name, a kind, a weekly amount, a start week and an opening amount (what was
already set aside when it started, default zero).

| Kind | For | Example |
|---|---|---|
| **Spending** | Week-to-week living costs | Groceries, Eating out, Fuel |
| **Set aside** | Bills and irregular costs that build up and are paid in lumps | Bills, Car costs, Holidays, Home loan |

- **What an envelope covers:** a set of spending categories, and optionally accounts outside the budgets (a loan, a savings
  account). Within one budget a category or an outside account belongs to at most one envelope
  **in any week**. An envelope covers what it names from its start week until it is archived; after that another envelope may
  name the same thing, and earlier transactions stay with the first. Restoring an envelope is refused while another running
  envelope names something it does.
- **The weekly amount** applies from a given week onwards. Changing it never rewrites earlier weeks.
- **Archiving** an envelope stops it from a given week. Its history stays. Its remaining balance, positive or negative, is
  released to "Not in an envelope".

### What each transaction counts as

For a transaction in a budget account of budget B, the first rule that fits applies:

| # | The transaction is | Counts in B as |
|---|---|---|
| 1 | A transfer whose other side is a budget account of B (the everyday account paying the credit card) | Nothing |
| 2 | A transfer whose other side is a budget account of another budget | **Contribution** out (negative) or in (positive) |
| 3 | A transfer to or from an account outside every budget (loan, savings, offset, super, shares) | Spending of the envelope that names that account, otherwise **Not in an envelope**. Money coming back reduces it |
| 4 | In an income category | **Income**. A negative amount reduces it |
| 5 | In a spending category (each part of a split transaction separately) | Spending of the envelope that names the category, otherwise **Not in an envelope**. A refund reduces it |
| 6 | Without a category | **Not yet sorted**, shown as its own line with a link to sort it |

**Money back.** Money in with a spending category can say what it is: a refund, which who was paid gave back, or a rebate, which is somebody else paying part of it. Either counts by the
rows above, as that much less spent, and never as income. Another category, a split, a transfer or an amount that is money out takes it off, and undoing the transfer gives it back. A rule that says
one matches only money in. A rebate can come before its bill, so a category can have less than nothing spent for a while: its bar is then empty, the envelope has that much more left, and the
forecast takes no week to pay anyone back.

### Credit cards

- A card is a budget account. **A purchase counts once, on its purchase date, in the envelope of its category.**
- **The repayment is a transfer** between two budget accounts of the same budget (rule 1) and counts as nothing. A personal
  account repaying the joint card is a contribution (rule 2), also not spending.
- Card interest and fees are ordinary spending, in whichever category they are given.
- The amount owed on a card reduces the budget's cash in "safe to spend", because that money is already spent.

### Loans

A repayment is a transfer to an account outside the budgets (rule 3), so it counts once, when it leaves the everyday account.
Interest charged inside the loan account is not budget spending, because the loan is not a budget account. A "Home loan"
envelope that names the mortgage account budgets for the repayment.

## Envelope figures

For envelope `e` and any date `d`:

```
Recorded(e, d) = Opening(e) + Σ day parts of its weekly amount, start week to d
                            − Σ its spending to d
                            + Σ money moved in − Σ money moved out, to d
```

For the week `w` that contains `d` (Monday `m`, Sunday `s`), the week view shows:

```
Carried in  = Recorded(e, m − 1 day)          (Opening(e) in its first week)
Budget      = W(e, w)
Spent       = Σ its spending, m to d
Moved       = Σ moves in − Σ moves out, m to d
Left        = Carried in + Budget − Spent + Moved
```

For the calendar month `M` that contains `d` (first day `f`, last day `l`):

```
Carried in  = Recorded(e, f − 1 day)
Budget      = Σ day parts for every day f to l
Spent, Moved as above, f to d
Left        = Carried in + Budget − Spent + Moved
```

**How the two reconcile.** On any day `d`:

```
Month's Left − Week's Left = Σ day parts for the days after Sunday s up to l      (zero when the week ends the month)
Σ of a year's twelve month Budgets = Σ of that year's daily parts
```

A month that starts mid-week carries in only the days already past, so its "Carried in" can differ from any week's.

### Rollover and overspending

- **Everything rolls over, both ways.** "Left" at the end of a week is "Carried in" for the next, whether positive or negative.
  There is no reset at month or year end.
- **Overspending (decided):** the envelope goes negative, is shown as "Over by $x" with a word and an icon, and starts next week
  that much lower. Nothing is moved automatically.
- **Moving money:** an amount is moved from one envelope to another in the same budget, on a date, with a note. This is how
  overspending is covered. A move with only one side adds to or takes from "Not given a job" (below); that is how an old
  overspend is written off or a windfall given a purpose.
- Moves never cross budgets. Money between budgets moves only by a real transfer.

### Does the plan add up

Per budget, as weekly amounts:

```
Not given a job = Planned income + Planned contributions in − Planned contributions out − Σ envelope weekly amounts
```

A recurring amount `A` that happens `N` times a year is `floor(A × N / 52)` a week for money in and `ceil(A × N / 52)` for
money out, so the plan errs towards caution. A negative result is shown as "Planned to spend $x a week more than comes in".

## Recurring income, bills and transfers

A recurring item has: name, kind, account, amount, whether the amount varies, frequency, first due date, optional last due
date, the text to recognise it by, and

| Kind | Also has | Example |
|---|---|---|
| **Income** | Category, person | Aubrey's pay; rent received |
| **Bill** | Category | Electricity; car registration |
| **Transfer** | The other account | Contribution to joint; home loan repayment; savings |

- **Frequencies and times a year:** weekly 52, fortnightly 26, every four weeks 13, monthly 12, quarterly 4, half-yearly 2,
  yearly 1.
- **Amounts are dated.** An amount, and whether it varies, apply from a due date onwards; earlier occurrences keep the amount
  they had, so a price rise never unmatches old payments. A new amount is from the first due date that is still unpaid, a
  late one included, unless another is chosen. A date that was paid stays paid, whatever the new amount. Weekly equivalents
  use the amount in force on that first unpaid date, and the forecast the one on the next due date. How often an item falls
  due, its first due date and its accounts cannot change once it has a paid occurrence: it is ended and a new one added.
- **Due dates:** weekly kinds step by days from the first due date. Monthly and longer keep the first due date's day of the
  month, moved back to the month's last day when the month is shorter. Weekends and public holidays do not move a due date
  **(decided)**; matching allows for the bank's delay.
- **Contributions are planned transfers.** "Aubrey's contribution" is a Transfer item from Aubrey's everyday account to the
  joint account, due on Aubrey's payday. It is planned money out in Aubrey's budget and planned money in for the joint budget.
- **The same items feed the forecast.** Nothing is entered twice.
- **Closing an account ends the items that use it.** The account's page lists them first. They are shown as ended, like any with
  no date to come, and are left out of the weekly totals.
- **A category in use keeps its kind.** Changing it between income and spending would rewrite past weeks, so it is refused once a
  transaction, split, rule, envelope or recurring item has the category.

### Matching what happened

Each due date is one **occurrence**. A transaction pays an occurrence when it is in the item's account, its text contains the
item's text, it is dated from 4 days before to 6 days after the due date, the sign agrees, and (unless the amount varies) the
amount is within 5%. The nearest date wins; a tie goes to the earlier transaction; a transaction pays at most one occurrence.
Matching is calculated, not stored. Two corrections are stored: **skip this one**, and **this transaction paid it**.

A transfer has a transaction in each of its accounts, and people import their files on different days. Either one marks the
occurrence Paid. Banks word the two ends differently, so at the other end a transaction is also taken when it is a confirmed
transfer from the item's account, or has no category and exactly the amount. A transfer confirmed to some other account pays
nothing. "What paid it?" offers the transactions of both accounts.

**Each budget goes by what its own accounts have shown**, so that neither side is ever overstated:

- *Seen leaving only:* the receiving budget says it was sent and isn't there yet, and doesn't count it.
- *Seen arriving only:* the receiving budget has it once, in its cash. The sender's balance still includes the money, so it
  counts as owing there, in the words "Arrived in Joint everyday; not seen leaving Alex everyday yet". It isn't called late,
  because the payment clearly happened. If the sender's account never shows it, because it was paid from elsewhere, it stops
  counting 14 days after its due date, like anything missed.

| State | Meaning |
|---|---|
| Paid | Matched. The budget uses the real amount and date |
| Due | Not matched, due today or later |
| Late | Not matched, up to 14 days past due. A bill still counts as owing; money in isn't counted |
| Missed | Not matched, more than 14 days past due. No longer counted; listed until skipped or matched |

### Finding likely recurring items

Prospera suggests items from the last 13 months of transactions that are neither transfers nor already matched.

1. Group by account and by description with every run of three or more digits removed.
2. Keep groups with at least three transactions (two for yearly) whose amounts all have the same sign.
3. Take the gaps between consecutive dates. The frequency is the one whose range holds the median gap: weekly 6 to 8 days,
   fortnightly 12 to 16, four-weekly 26 to 30 with every gap under 31, monthly 27 to 34, quarterly 85 to 98, half-yearly 175
   to 190, yearly 351 to 379. At least three in four gaps must be inside the range.
4. Money out must also be steady: every amount within 25% of the median. Otherwise groceries would look like a weekly bill.
5. The amount is the latest one when all are within 5% of the median; otherwise the median, marked "varies".
   The text is the longest that all the descriptions contain and no other transaction in the account has, looking only at those
   that go the same way. Words that banks put on many payments, such as DIRECT DEBIT or EFTPOS, never do alone. Without such a
   text, the item is suggested only when its amount is fixed and no other transaction with the text has much the same.
6. The first due date is the last transaction's date plus one period.

A suggestion shows its evidence (the dates and amounts). Accepting it opens the add form filled in. Dismissing it is
remembered for that account and description. Transfers are suggested the same way from confirmed transfers, grouped by the
pair of accounts. Where those aren't steady, because of extra ones, they are grouped by description too. What a loan
is charged isn't suggested, because its repayments pay for it. Neither is what should have come more than 14 days ago.
Identical charges on one day, such as two phone plans, are an item each, because a transaction pays one occurrence: one item with
the combined amount would match neither. They are suggested one after the other, and dismissing one dismisses those left.

### Smoothing a quarterly or yearly bill

- A bill is funded by the Set aside envelope that names its category. The envelope's suggested weekly amount is the sum, over
  its bills, of `ceil(amount × times a year / 52)`. The page offers that figure; the household chooses the amount.
- Each week the envelope receives its weekly amount and rolls over. When the bill is paid, the payment comes out. The envelope
  absorbs the lump, and no week's budget changes.
- **Keeping up.** For each Set aside envelope and each of its bills due in the next 12 months, in date order:

  ```
  Will hold = Left now + the amount set for each week that starts after today, up to the due date
  Needs     = Σ its bills due up to that date, unpaid
  Short     = max(0, Needs − Will hold)
  ```

  The largest shortfall is shown with its bill and date: "Short by $364.41 for Home insurance on 14 Jan". The fix is a higher
  weekly amount, a move from another envelope, or an opening amount when the envelope is new. An amount already set for a
  later week counts from that week: $100.00 left and $250.00 a week from Monday keeps up with $1,000.00 due after five Mondays.
- **A paid bill that isn't sorted yet** is taken off its Set aside envelope's Left here and in Held, because the money has gone
  although the envelope doesn't show it. The envelope is found through the recurring item's category or account. The envelope's
  own Left changes only when the transaction is sorted.

## Safe to spend

One figure per budget: how much can be spent between now and the next pay without the accounts running short in the next five
weeks, if the plan is otherwise followed.

```
Cash          = Σ today's balances of the budget's accounts            (a card's debt is negative)
Next pay  n   = the earliest Income or incoming Transfer occurrence after today and within the 35 days,
                one due today that hasn't arrived counting as tomorrow's;
                when there is none, tomorrow, and the figure is not called safe to spend
P(d)          = Cash + scheduled in (today..d) − scheduled out (today..d) − Σ Living_e(d)
Living_e(d)   = max(day parts of Spending envelope e from n to d, its unpaid bills due from n to d); zero before n
Low point     = min of P(d) for d = today … today + 34 days
Held          = Σ over Set aside envelopes of max(0, Left − its bills due in those 35 days)
Safe to spend = Low point − Held
```

- **Scheduled in** is the Due occurrences of money coming in. **Scheduled out** is the Due and Late ones of money going out,
  the late ones counting as today. Paid, Skipped and Missed ones are left out.
- **Late money in is listed as "not here yet" and isn't counted** until it arrives, and neither is a contribution that another
  account shows as sent: safe to spend must never offer money that hasn't arrived. Late bills are counted, because that money
  will still go.
- **Money in that is due today counts from tomorrow** until it arrives, for the same reason. Today's figure never offers it, and
  the days ahead still expect it. Once it arrives it is in the balance; if it is still missing tomorrow, it is late.
- **Scheduled out** leaves out the unpaid bills of a Spending envelope due on or after `n`: that envelope's reserve already pays
  them, and the larger of the two is taken.
- **Day parts are dated.** Each day takes its part of the amount in force that week, so an envelope that is raised, lowered,
  stopped or started inside the 35 days counts at each amount for the days it has it.
- **Living** is zero before `n`: until the next pay, living costs come out of the figure itself; after it, they are reserved
  from the pays that follow.
- **No pay in the 35 days.** Living costs are reserved from tomorrow. The page heads the figure "Spare over the next five weeks"
  and says no pay is entered. With nothing scheduled and no envelopes it shows the cash and no figure.
- **Held** keeps money that is being set aside for later bills out of reach. A bill due inside the window is already in the
  schedule, so its envelope's balance is reduced by it rather than counted twice.
- **A limit: bills paid in parts.** One transaction pays one occurrence. A bill paid in two or more parts still counts as owing in
  full until someone says what paid it or it is missed, so the figure is too low until then, never too high.
- A negative result is shown as "Short by $x before 13 Jan", with the day of the low point. The page lists the schedule
  behind the figure.
- Beside it: **Left in envelopes this week**, the sum of the positive "Left" of the Spending envelopes. When that is more than
  safe to spend, the page says "Your envelopes allow $x but the accounts can cover $y."
- It is an estimate from the household's own schedule, and the page says so.

**On payday**, until the pay is here, the figure is headed "Safe to spend today", with the pay that is due. It isn't headed "until"
tomorrow, the day the pay counts from.

**When it may be wrong.** The figure stays as it is, with a warning beside it and in short on the overview:

- **Money that was due isn't here.** It isn't counted, so the figure has dropped. The panel says so first, with each amount, who it is
  from and when it was due, and links to Import and to the item.
- **An account's records are old.** Each account is shown with the date of its latest transaction. Its records are old when that is
  more than 7 days ago and also longer ago than the longest gap between days with transactions in the 13 weeks before it, that
  day included. With fewer than three such days the gap is taken as 35 days. Without any transaction, the days are counted from
  the account's opening date. So a busy account is old after a week, and one that gets a transfer each month after about a month.
  A closed account is never old. The end date in a bank's file isn't kept, so a file without new transactions doesn't make the
  records newer. The rule is `AccountRecords`, which the forecast uses too.
- **A bill was missed.** Money out that was due in the last 35 days, is more than 14 days late and was never seen paid. If it was
  paid, the figure is too high.
- **An account was closed** while a recurring item that uses it had a date to come. The item isn't counted any more.

## Budget against actual

For a week or a month, per budget:

| Line | Planned | Actual |
|---|---|---|
| Income | Income occurrences in the period | Rule 4 |
| Contributions in / out | Transfer occurrences between budgets | Rule 2 |
| Each envelope | Budget for the period | Spent |
| Not in an envelope | None | Rules 3 and 5 without an envelope |
| Not yet sorted | None | Rule 6 |
| Bills | Bill and outside-transfer occurrences due | Paid ones, at the real amount |

A past period is final only in the sense that nothing is stored: re-categorising an old transaction changes it and every
carry-over after it. That is intended; the record follows the facts.

## Split transactions

**Included, as the last task (decided).** One shop often covers several envelopes, and a budget that cannot split it pushes
people to miscategorise.

- A transaction can be split into two or more parts, each with an amount, a category and an optional note. The parts have the
  transaction's sign and total its amount exactly.
- A split transaction has no category of its own and is not "uncategorised". Wherever spending is summed by category (budgets,
  money in and out, filters by category), each part counts separately.
- Transfers cannot be split. Removing the split returns the transaction to having no category. Rules never split.
- The budget reads categories through one query that yields a line for each transaction or part, so nothing else waits for
  this task.

## Worked example

Checked by `docs/prospera/superpowers/plans/2026-12-26-budget-figures.py`. Today is Friday 25 December 2026. The joint budget started on
Monday 2 November 2026.

**Smoothing.** The Bills envelope funds three bills:

| Bill | Amount | Times a year | A week |
|---|---:|---:|---:|
| Electricity and gas | $520.00 | 4 | $40.00 |
| Internet | $89.00 | 12 | $20.54 |
| Home insurance | $2,150.00 | 1 | $41.35 |
| **Bills envelope** | | | **$101.89** |

**Day parts**, Monday to Sunday: $280.00 is seven of $40.00. $90.00 is $12.85, $12.86, $12.86, $12.85, $12.86, $12.86, $12.86.

**Eating out week by week** ($90.00 a week):

| Week of | Carried in | Budget | Spent | Moved | Left |
|---|---:|---:|---:|---:|---:|
| 2 Nov | $0.00 | $90.00 | $72.50 | | $17.50 |
| 9 Nov | $17.50 | $90.00 | $104.00 | | $3.50 |
| 16 Nov | $3.50 | $90.00 | $88.40 | | $5.10 |
| 23 Nov | $5.10 | $90.00 | $61.00 | | $34.10 |
| 30 Nov | $34.10 | $90.00 | $96.30 | | $27.80 |
| 7 Dec | $27.80 | $90.00 | $118.75 | | −$0.95 |
| 14 Dec | −$0.95 | $90.00 | $83.20 | | $5.85 |
| 21 Dec | $5.85 | $90.00 | $142.60 | +$50.00 | $3.25 |

The week of 7 December was over by $0.95, which came off the next week. On 25 December Eating out was over by $46.75, and
$50.00 was moved in from Groceries.

**This week, 21 to 27 December, as at the 25th:**

| Envelope | Kind | Carried in | Budget | Spent | Moved | Left |
|---|---|---:|---:|---:|---:|---:|
| Groceries | Spending | $27.45 | $280.00 | $236.80 | −$50.00 | $20.65 |
| Eating out | Spending | $5.85 | $90.00 | $142.60 | +$50.00 | $3.25 |
| Bills | Set aside | $1,467.03 | $101.89 | $0.00 | | $1,568.92 |
| Holidays | Set aside | $700.00 | $100.00 | $0.00 | | $800.00 |
| **Total** | | **$2,200.33** | **$571.89** | **$379.40** | **$0.00** | **$2,392.82** |

Bills opened with $1,480.00 and has paid Internet ($89.00 on 12 Nov and 12 Dec) and Electricity and gas ($548.20 on 3 Dec):
$1,480.00 + 7 × $101.89 − $89.00 − $548.20 − $89.00 = $1,467.03.

**December, 1 to 31, as at the 25th:**

| Envelope | Carried in | Budget | Spent | Moved | Left | Less the week's Left | = day parts for 28 to 31 Dec |
|---|---:|---:|---:|---:|---:|---:|---:|
| Groceries | −$10.30 | $1,240.00 | $999.05 | −$50.00 | $180.65 | $20.65 | $160.00 |
| Eating out | $46.95 | $398.57 | $440.85 | +$50.00 | $54.67 | $3.25 | $51.42 |
| Bills | $1,813.11 | $451.23 | $637.20 | | $1,627.14 | $1,568.92 | $58.22 |
| Holidays | $414.28 | $442.86 | $0.00 | | $857.14 | $800.00 | $57.14 |
| **Total** | **$2,264.04** | **$2,532.66** | **$2,077.10** | **$0.00** | **$2,719.60** | **$2,392.82** | **$326.78** |

December's Eating out budget is $77.15 (Tuesday 1 to Sunday 6) + 3 × $90.00 + $51.42 (Monday 28 to Thursday 31) = $398.57.
Groceries carried in −$10.30 because Monday 30 November had $40.00 of the week's budget and a $62.10 shop, on top of $11.80
carried into that week. The twelve months of 2026 for a $90.00 envelope total $4,692.85, the same as its 365 day parts.

**Keeping up.** Bills has $1,568.92 left. Internet ($89.00) is due on 12 January and Home insurance ($2,150.00) on 14 January.
Three Mondays fall before then: $1,568.92 + 3 × $101.89 = $1,874.59 against $2,239.00 needed. **Short by $364.41 for Home
insurance on 14 Jan.**

**Safe to spend.** Cash is $4,812.36 in the joint everyday account less $1,236.90 owed on the joint card: $3,575.46. The next
pay in is Aubrey's contribution on Thursday 31 December. Groceries and Eating out together are $370.00 a week.

| Day | Scheduled that day | Scheduled so far | Envelopes from 31 Dec | P(d) |
|---|---|---:|---:|---:|
| Mon 28 Dec | Health insurance −$368.00 | −$368.00 | $0.00 | $3,207.46 |
| Thu 31 Dec | Aubrey's contribution +$2,300.00 | +$1,932.00 | $52.85 | $5,454.61 |
| Fri 1 Jan | Home loan repayment −$3,236.00 | −$1,304.00 | $105.71 | $2,165.75 |
| **Wed 13 Jan** | (Internet −$89.00 on the 12th) | −$1,393.00 | $740.00 | **$1,442.46** |
| Thu 14 Jan | Home insurance −$2,150.00, Aubrey +$2,300.00 | −$1,243.00 | $792.85 | $1,539.61 |
| Fri 15 Jan | Sam's contribution +$4,200.00 | +$2,957.00 | $845.71 | $5,686.75 |
| Thu 28 Jan | Health insurance −$368.00, Aubrey +$2,300.00 | +$4,889.00 | $1,532.85 | $6,931.61 |

Low point: $1,442.46 on Wednesday 13 January. Held: Bills has $1,568.92 against $2,239.00 due in the window, so $0.00;
Holidays holds $800.00. **Safe to spend = $1,442.46 − $800.00 = $642.46.** Left in envelopes this week is $20.65 + $3.25 =
$23.90, so the envelopes are the tighter limit this week.

**Payday morning.** An account holds $500.00. Pay of $2,500.00 is due today, and rent of $2,000.00 in three days. Today's point is
$500.00, tomorrow's is $3,000.00 and the rent leaves $1,000.00, so **safe to spend is $500.00**. When the pay arrives today it is
$1,000.00. If it isn't here tomorrow, it is late and isn't counted: the rent leaves the account **short by $1,500.00**.

**A paid bill without a category.** The accounts held $3,000.00, of which Insurance had set aside $2,150.00. The $2,150.00 bill is
paid and not sorted yet: cash is $850.00. Insurance still shows $2,150.00 left, but nothing of it is held: **safe to spend is
$850.00**, before and after the transaction is sorted, not short by $1,300.00.

## Pages

| Address | Shows |
|---|---|
| `/week` | This week. `?budget=joint` or a person's id; `?view=week` or `month`; `?date=` any day in the period. Safe to spend, envelopes, what is due, budget against actual |
| `/week/envelopes/{id}` | One envelope: its weeks, the transactions behind the period, amount changes, moves |
| `/recurring` | Recurring income, bills and transfers; what is due in the next 35 days; suggestions |

"This week" sits after Overview in the navigation. On a phone it takes Import's tab and Import moves into More. Overview opens
with each budget: safe to spend, what its spending envelopes have left this week, and bills due in seven days. Money in and out
comes next and net worth last, because the budget comes first. The forecast opens with cash flow for the same reason. The look is now `2026-12-27-redesign-design.md`.

## API

Services `BudgetService`, `RecurringService`, and three additions to `TransactionService` for splits; routes are in the plan.
Money is `int64` cents, dates `google.type.Date`. Every method needs `member`. Envelopes, recurring items, moves and budget
start weeks are written to the change record.

## Errors

- A category or outside account already in another envelope that runs in the same weeks: a field error that does not name it,
  because API errors never quote stored names. The page offers only what is free and lists what is taken beside the envelope that has it.
- Split parts that do not total the transaction: field error with the difference.
- A weekly amount below zero, or a move of zero or between budgets: field error.
- A stale version is refused as elsewhere.

## Testing

- **Unit:** day parts total the week for awkward amounts; week and month figures agree by the identity above; rollover both
  ways; due dates across short months and leap years; matching windows and ties; each detection rule; safe to spend, including
  the worked example to the cent.
- **Integration:** each rule of "What each transaction counts as"; a card purchase and its repayment count once; a loan
  repayment counts once; re-categorising an old transaction changes later carry-overs; both people get the same figures; split
  parts flow into envelopes and into money in and out.
- **End to end:** set up envelopes from suggestions, import a file, see the week change; the same without JavaScript; no
  sideways scrolling at 390 px.

## Done when

- For any day, the month view less the week view equals the day parts between them, for every envelope.
- A household with a credit card and a home loan shows each dollar of spending once.
- The worked example above is reproduced by the tests to the cent.
- All three test tiers have a Meridian PASS verdict.
