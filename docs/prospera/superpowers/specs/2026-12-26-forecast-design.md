# Where we are heading: forecast and what-ifs

**Date:** 2026-12-26. **Parent:** [overall design](2026-12-25-prospera-design.md).
**Status:** being built now, alongside the [budget](2026-12-26-budget-design.md).

Settled: one simulation engine; a scenario is a set of combinable changes to the baseline; full tax modelling
eventually; the first what-ifs
are mortgage, buying property, job change or leave, car loans, savings and interest rates.

Lines marked **(decided)** were decided at design time, and any can be changed.

**Since 2026-12-29** a home can choose the periods offered, the day prices and pay rise each year, and what a what-if starts with: `src/Modules/Prospera/ProsperaSettings.Planning.cs` has
each with its bounds. The figures below are the usual ones, which hold until somebody chooses otherwise.

**Everything this produces is an estimate from the household's own figures and stated assumptions. It is not financial or tax
advice, and every page that shows a projected figure says so.**

## Outcome

The household sees net worth, each account's balance, debts and cash flow projected from today, with the assumptions beside
the graphs. They build what-ifs from typed changes, combine them, and compare each with the baseline. Every projected figure
opens the dated events that made it.

## The engine: `Prospera.Forecasting`

A class library with no reference to the database, the web host, the contracts or the clock. It takes a plan and returns a
result. The same plan always gives the same result, on any machine.

- **Whole cents** (`long`) for money. **Basis points** (`int`, hundredths of a percent) for rates.
- **No floating point anywhere.** `decimal` is used in one place, inside `Rates.Repayment`, to raise a rate to a power; it never
  holds money, and its result is rounded up to a cent before it leaves the method.
- **No randomness, no clock, no culture.** The start date is an input.

### Input: the plan

| Part | Holds |
|---|---|
| Dates | Start (the first projected day; balances are as at the start of it) and end |
| People | Id, name, order of creation |
| Accounts | Id, name, type, opening balance, owners and shares, and the terms for its type (below) |
| Pays | A salary: person, account paid into, gross a year, pay schedule, pay after tax per pay if known, salary sacrifice per pay, super account |
| Flows | Other dated money: income into an account, a bill out of one, or a transfer between two; amount, schedule, indexation, and a tax line |
| Spending | Week-to-week costs: account, weekly amount, indexation |
| Rentals | An investment property: its property account, its loan, yearly capital works and depreciation, whether a loss can reduce other income |
| Assumptions | Inflation, wage growth, rate movements, the tax settlement day |

The server builds the plan from what the household already keeps: accounts and balances, recurring items, envelopes, and the
terms entered for forecasting. The engine never sees where it came from.

### Output: the result

| Part | Holds |
|---|---|
| Events | Every change to every balance: date, order within the day, kind, account, amount, balance after, what caused it (pay, flow, spending line, loan, tax year), and the scenario change that added or altered it, if any |
| Months | For each month end: every account's balance, money in and out, interest charged and earned |
| Tax years | For each person and financial year: each income and deduction line, taxable income, each tax component, tax withheld, and the amount settled |
| Warnings | Shortfalls, a concessional cap exceeded, a loan not cleared by its term, rates assumed for an unpublished year, last year's tax left out, tax with no account to settle through |

**Traceability.** An account's balance on any date is its opening balance plus its events to that date; the engine's tests
assert it. A month's money in and out is the sum of that month's events
that count as each (below). A tax figure lists its lines. The API
returns the events behind any figure, and the pages link each figure to them. A figure that no set of events adds up to, such as a
balance or the lowest cash, has no link. A person's share of an event is how far it moves their share of the balance, rounded
as the balance is, so all of this holds in their view too, and two people's shares still make up the household's.

**Money in and money out.** Cash is what the everyday, offset and savings accounts hold.

- **Money in** is cash that arrives in them from outside: pays, other income, savings interest, dividends paid out and tax
  refunds. A reinvested dividend isn't money in.
- **Money out** is cash that leaves them for outside: bills, spending, tax bills and loan repayments. What is bought by card, and
  interest charged on a card, counts when it is charged; paying the card doesn't count again, and money back on a card takes away
  from money out.
- **Loan interest** is its own figure. It reaches money out through the repayments.
- Moves among the everyday, offset and savings accounts count as neither. A transfer between them and any other account of the
  household's (shares, a loan, a car) counts as money in or out when it repeats. Made once, such as a deposit on a home, it is a
  **one-off** and is shown apart, so that it doesn't hide the month.

For every month: `change in cash = money in − money out + one-off (in less out) + rise in what is owed on cards`.

### What happens each day, in order

1. **Rates.** Rate changes dated today take effect.
2. **Money in.** Pays, income flows, dividends, a tax refund.
3. **Super.** Contributions for today's pays, less contributions tax.
4. **Transfers.** In the order the plan lists them (contributions to joint, savings).
5. **Loans.** Interest charged today is added to the loan; then repayments due today are made.
6. **Money out.** Bills, then the day's part of each spending line.
7. **Cards.** A card payment due today is made.
8. **Tax bill.** A tax bill due today is paid.
9. **Close.** Interest accrues on the closing balances. On the last day of a month, savings interest is paid and growth is
   applied to value-based accounts.
10. **Check.** A cash account that closes below zero raises a shortfall warning with its date and amount. The engine does not
    move money to cover it and does not charge overdraft interest **(decided)**: a forecast that shows the gap is more useful
    than one that hides it.

A payment is made even when its account lacks the money; the account goes negative and step 10 reports it.

### Interest

- **Accrual.** At the close of each day, `units += balance × rate in basis points`. One cent of interest is 3,650,000 units
  (10,000 basis points × 365 days). **Every year counts 365 days (decided)**, as most Australian lenders do.
- **Charging or paying.** On the account's charge day each month (clamped to the month's length), interest is `units ÷
  3,650,000` rounded half away from zero, and units return to zero. Days accrue up to and including the day before.
- **Interest from before the start.** When the plan says how far an account's records go, as the server's always does, "The join between the records and the first day" applies to it in place of
  this and the next point. A loan, a card that carries a balance and a savings account start with the interest of the
  days since they were last charged or paid, worked out on the opening balance at the rate and offset of the start. It is part of
  the first charge or payment. **Nothing waits when the forecast starts on the charge day itself (Opus)** (for savings, the last
  day of the month): a balance taken that day may already include the charge, and counting it twice is worse than leaving it out. A loan
  that opens after the start owes nothing then, so it has nothing waiting.
- **Interest charged before the start and not yet repaid (an assumption).** An interest-only loan's first repayment also covers
  what was charged since the last repayment before the start, a charge on the start itself included. The opening balance is taken to
  hold that charge already, so it isn't charged again: the first repayment brings the balance back to what was borrowed. Its amount is
  worked out from the opening balance, the days it was for, and the rate and offset at the start. Repayments before the start are
  taken to have been made, on the same schedule, even when the terms give only the next one.
- **Offset.** A loan accrues on `max(0, owed − Σ positive balances of its offset accounts)`. An offset account earns no
  interest itself. An offset larger than the loan accrues nothing.
  On any night an account offsets one loan only; a plan in which two loans have it at once is refused. It counts from its first day to its
  last ([offset dates](2026-12-26-offset-dates-design.md)), so one still to begin or end does so in the forecast.
- **Savings.** Base rate plus an optional bonus rate. The bonus applies for a month under one rule: always, never, or **when
  the balance grew** (the closing balance, before interest, is higher than the month's opening balance). Interest is paid at
  the close of the last day of the month, that day's included, and is assessable income of the owners by share. **Tiered rates are left out (decided):** they differ
  by bank and move a household's forecast by a few dollars a year.
- **Rate changes.** A loan or savings account has a list of rate steps by date. Assumptions may add a general shift (say +0.25
  points from a date) to every variable loan and savings account. A loan fixed until a date ignores shifts until then. A rate that
  a what-if sets is exact on its date, and only shifts dated after that date move it ("How changes combine").

### Loans

- **Minimum repayment.** `owed × r ÷ (1 − (1 + r)^−n)`, rounded **up** to a cent, where `r` is the yearly rate divided by the
  repayments a year and `n` is the repayments left to the end of the term. At a zero rate it is `owed ÷ n` rounded up.
- **What is paid** each time is the greater of the minimum and the household's set repayment, and never more than what is owed.
- **The minimum is worked out again** when the rate changes, when interest-only ends, and at a refinance. It is otherwise left
  alone, as lenders do.
- **Interest only.** Each repayment equals the interest charged since the last one. On the day interest-only ends, the loan
  becomes principal and interest over the remaining term at the rate then in force; the result records the old and new
  repayment and warns of the rise. Switching to interest only ends a set repayment from that date; one set from a later date
  holds from then, whichever change comes first.
- **The final repayment** is whatever is still owed including interest. Later ones are zero.
- A loan still owing at the end of its term raises a warning.
- **Extra repayments and redraw** are a higher set repayment or a one-off transfer into the loan. Money in the offset is the
  household's and stays available; money paid into the loan is not drawn back out by the engine.
- **A transfer into a loan takes no more than is owed**, with the interest waiting to be charged when it covers that too. The rest
  stays in the account it came from, later transfers stop, and the forecast says in which month the loan was cleared.

### Credit cards

- Spending lines and bills may be paid by card; they add to the card's debt on their day.
- **Paid in full** (default): on the due day each month the balance at the last statement day is paid from the named account.
  No interest arises.
- **Not paid in full:** a set amount is paid on the due day, and the whole debt accrues daily at the card's rate, charged on
  the statement day. Interest-free days are not modelled for a card that carries a balance **(decided)**; the result is slightly
  cautious.

### Value-based accounts

- **What is bought during a month** grows that month for the days it is owned, the day it is bought included.
- **Property, shares, vehicles, other assets:** a nominal yearly rate (negative for a vehicle), applied monthly as `value ×
  rate ÷ 120,000` in whole cents on the last day of the month.
- **Shares** may also have an income yield: paid half-yearly on 31 March and 30 September into a named account, or reinvested.
  It is assessable to the owners by share. Franking credits wait.
- **Super:** grows like any value-based account at a rate the household states **after fees and the fund's tax on earnings**,
  plus contributions.

### Pay, super and tax: what goes in now

**The decision (decided):** model each person's financial year properly but simply, and settle the difference once a year. That
is the smallest model in which a rental loss, a pay change and a year of leave all show their real effect.

| In now | How |
|---|---|
| Pay | Gross a year and a schedule. The cash is the **pay after tax the household enters from a payslip**. Where there is none (a what-if job), it is estimated: gross per pay less the year's tax on that salary spread evenly over the pays. One that comes once, such as a bonus, has the tax it adds to a year of the person's regular pay taken off |
| Tax withheld | Gross per pay − salary sacrifice − pay after tax |
| Interest in the tax year | Counted in the year it is charged or paid |
| Resident income tax | Rates and thresholds for the year |
| Low income tax offset | For the year; cannot take tax below zero |
| Working Australians tax offset | From 2027–28, for income from work; cannot take tax below zero; claimed when the year is settled |
| Medicare levy | 2%, with the low-income reduction for a single person |
| Employer super | The guarantee rate on gross pay, up to the maximum contribution base, paid on payday, less 15% contributions tax |
| Salary sacrifice to super | Reduces taxable income; arrives in super less 15%. A warning when a year's concessional contributions pass the cap |
| Rental property | Rent, less agent fees and costs, less the investment loan's interest as the engine charged it, less the capital works and depreciation the household enters; split by ownership share |
| Negative gearing | A rental loss reduces the owner's other income, unless the property is marked as one whose losses cannot (below) |
| Interest and dividends | Savings interest and share income as the engine paid them |
| Standard deduction for work expenses | Up to $1,000 from 2026–27, less the other deductions entered; its own line in the tax year; claimed when the year is settled |
| Other deductions | One yearly figure per person, entered. All are taken to be for work, so they count in place of the standard deduction |
| Settlement | Tax for the year less tax withheld is refunded to, or paid from, the person's pay account on the settlement day (default 31 October after the year ends). Without a pay: an account of theirs that received the year's income, an everyday one first; otherwise an everyday account of theirs, joint ones included; with none, a warning gives the amount |

Taxable income for a person and year:

```
Taxable = gross pay − salary sacrifice + share of net rent + interest + dividends + other income
          − the larger of other deductions and the standard deduction     (not below zero)
Tax     = max(0, tax on Taxable by the year's rates − working offset − low income offset) + Medicare levy
Settled = Tax − Σ tax withheld
```

Each part of taxable income is one or more signed lines: what reduces the income (salary sacrifice, a rental loss, a deduction)
is a negative line, and taxable income is their sum. Other income is any recurring income marked as assessable that is not a pay
or rent.

**The first year.** A forecast usually starts part-way through a financial year. The engine works the tax lines for the days
from 1 July to the start date from the plan's own schedules (pays and rent as scheduled), without touching any balance. A rental
loan's interest counts in the year it is charged, so the estimate takes the charges dated from 1 July to the start, at the
opening balance less any charge not yet repaid; what has accrued since the last of them is charged by the run. A charge due on the start itself is taken to be
in the opening balance, and so in the estimate. The tax year is marked "part estimated from your schedule".

An item's first due date is often only when it was entered. So for this estimate alone, a pay, rent or rental cost first due no
later than one period after the start is run back before that date, at its own amount and frequency, and never past 1 July:

- to its earliest transaction since 1 July, told by account, direction and text, whatever its amount. A job that really started in
  November counts from November;
- not at all, when the account's transactions go back to 1 July or before and none is the item's;
- to 1 July, when the account's transactions begin later and the item is among them within a period of the first, or the account
  has none. The tax year then says that it is assumed to have been paid since 1 July.

**The year before.** A forecast that starts from 1 July to the settlement day can't know last year's refund or bill. It warns that
it isn't included.

**Rental losses after the 2026 changes.** The ATO states that a net rental loss on an established property contracted after
7:30 pm AEST on 12 May 2026 cannot reduce other income from 1 July 2027, and is carried forward; properties held before then,
and new builds, are unaffected. Each rental therefore carries one switch, "losses reduce other income". When it is off, a loss
from 1 July 2027 is carried forward and used only against that person's later net rent. **The order (an
assumption):** in a year, a person's other rents are added up first, with the losses that may reduce other income taken off;
then the losses held, that year's included, use up what is left above zero, and the rest is carried forward. The buy-property what-if turns it off
unless the purchase is marked as a new build.

| Waits | Slots in as |
|---|---|
| The ATO's PAYG withholding formulas | A second way to estimate pay after tax, beside the even spread |
| Medicare levy family reduction and surcharge; private health rebate | Further tax components that read both people's income |
| Salary packaging other than super, and fringe benefits | New pay fields and a reportable-benefits line |
| Capital gains (selling shares or property), including the rules from 1 July 2027 | A sale change type and a capital gains line |
| Franking credits | An offset component fed by a franked share of dividends |
| Division 293, excess contributions tax, carry-forward of unused cap | Components on the super side |
| Sole trader income, PAYG instalments | A business income line and quarterly settlements |
| Automatic indexation of thresholds | Stays off: unpublished years reuse the last published year |

It slots in because tax is a list: a **tax year table** (data), a list of **income and deduction lines** gathered by the engine
during the year, and a list of **components** (income tax, offset, levy), each a small function of the lines and the table.
A new rule is a new line kind or a new component. The daily loop does not change.

### Tax and super rates are data

Each financial year is one record with every figure and its source. Looked up on 25 December 2026.

**What confirms a figure.** An Act in force is the primary source. A figure is **Confirmed** when it was read in the Act or
compilation that applies to that year, on `legislation.gov.au`, or on the ATO page itself. `ato.gov.au` refused direct automated
reading (HTTP 403), so a figure no Act states was read only in a search engine's extract of the ATO page, and stands as **Seen in
extract** until someone reads that page. A figure is never confirmed because it agrees with memory or with another figure. The data
carries each figure's standing, provision and ATO page, and the Assumptions page shows them.

The Acts, as in force on 1 July 2026 unless a date is given:
[Income Tax Rates Act 1986](https://www.legislation.gov.au/C2004A03348/2026-07-01/2026-07-01/text/original/epub/OEBPS/document_1/document_1.html) (Rates Act),
[Medicare Levy Act 1986](https://www.legislation.gov.au/C2004A03351/2026-07-01/2026-07-01/text/original/epub/OEBPS/document_1/document_1.html) (Levy Act),
[Superannuation Guarantee (Administration) Act 1992](https://www.legislation.gov.au/C2004A04402/2026-07-01/2026-07-01/text/original/epub/OEBPS/document_1/document_1.html) (Guarantee Act), and
[Income Tax Assessment Act 1997](https://www.legislation.gov.au/C2004A05138/2026-08-27/2026-08-27/text/original/epub/OEBPS/document_2/document_2.html) as on 27 August 2026 (ITAA 1997).

**2026–27 (1 July 2026 to 30 June 2027)**

| Figure | Value | Read in | ATO page | Standing |
|---|---|---|---|---|
| Resident rates | Nil to $18,200; 15% to $45,000; 30% to $135,000 ($4,020 at $45,000); 37% to $190,000 ($31,020 at $135,000); 45% above ($51,370 at $190,000) | Rates Act, s 3 and Sch 7, Pt I, cl 1 | `https://www.ato.gov.au/tax-rates-and-codes/tax-rates-australian-residents` | Confirmed |
| Medicare levy | 2% of taxable income | Levy Act, s 6(1) | Same page | Confirmed |
| Medicare low-income thresholds, single | No levy to $28,011; full levy from $35,013 | Levy Act, s 3(1); for 2025–26 and later years by [Act No. 58 of 2026](https://www.legislation.gov.au/C2026A00058/asmade/2026-06-30/text/original/epub/OEBPS/document_1/document_1.html), Sch 5, item 14 | `https://www.ato.gov.au/individuals-and-families/medicare-and-private-health-insurance/medicare-levy/medicare-levy-reduction/medicare-levy-reduction-for-low-income-earners` | Confirmed. They are often raised after the year has begun, so check again |
| Levy between the thresholds | 10% of the income above the lower threshold | Levy Act, s 7(2) | Same page | Confirmed |
| Low income tax offset | $700 to $37,500; less 5c per $1 to $45,000 ($325); less 1.5c per $1 to $66,667 (nil) | ITAA 1997, ss 61-110 and 61-115, for 2020–21 or a later year | `https://www.ato.gov.au/individuals-and-families/income-deductions-offsets-and-records/tax-offsets/low-income-tax-offset` | Confirmed |
| Super guarantee | 12% | Guarantee Act, s 17A(2) | `https://www.ato.gov.au/tax-rates-and-codes/key-superannuation-rates-and-thresholds/super-guarantee` | Confirmed |
| Concessional contributions cap | $32,500 | Not stated: ITAA 1997, s 291-20(2) indexes $25,000 from 2017–18 | `https://www.ato.gov.au/individuals-and-families/super-for-individuals-and-families/super/growing-and-keeping-track-of-your-super/caps-limits-and-tax-on-super-contributions/concessional-contributions-cap` | Seen in extract |
| Maximum contribution base | $270,830 for the year | Not stated: Guarantee Act, s 10A(5) works it out from the cap (cap × 100 ÷ 12, down to $10) | `https://www.ato.gov.au/businesses-and-organisations/super-for-employers/paying-super-on-payday/what-payments-are-qualifying-earnings/maximum-contributions-base` | Seen in extract |
| Super paid on payday | From 1 July 2026 | Not looked for | `https://www.ato.gov.au/businesses-and-organisations/super-for-employers/payday-super/about-payday-super` | Seen in extract |
| Tax on concessional contributions | 15%, taken by the fund | Rates Act, s 26(1)(a), on contributions that are the fund's income under ITAA 1997, s 295-160 | `https://www.ato.gov.au/individuals-and-families/super-for-individuals-and-families/super/growing-and-keeping-track-of-your-super/caps-limits-and-tax-on-super-contributions/understanding-concessional-and-non-concessional-contributions` | Confirmed |
| Rental losses | Rule described above | [Act No. 49 of 2026](https://www.legislation.gov.au/C2026A00049/asmade/2026-06-26/text/1/epub/OEBPS/document_1/document_1.html), Sch 2 (ITAA 1997, s 26-155) | `https://www.ato.gov.au/individuals-and-families/investments-and-assets/property-and-land/residential-rental-properties/negative-gearing-changes-for-rental-properties` | Main rule read in the Act; its exceptions beyond those above are not modelled |

**2027–28.** Confirmed where the Act's own text covers the year:

- The 15% rate becomes 14% (Rates Act, Sch 7, Pt I, cl 1, "2027–28 year of income or a later year of income";
  `https://www.ato.gov.au/about-ato/new-legislation/in-detail/individuals/personal-income-tax-new-tax-cuts-for-every-australian-taxpayer`).
- The low income tax offset is unchanged.
- The working Australians tax offset begins (below).

Every other 2027–28 figure is carried forward from 2026–27, so the year is labelled an assumption. Later years reuse 2027–28,
its offsets included, also labelled.

**Working Australians tax offset.** ITAA 1997, Subdivision 61-E, inserted by Act No. 49 of 2026, Schedule 3, "for the 2027–28 income
year and later income years" (item 4); ATO page
`https://www.ato.gov.au/about-ato/new-legislation/in-detail/individuals/working-australians-tax-offset`.

| Question | The Act | In the model |
|---|---|---|
| Who | An individual who is an Australian resident at any time in the year and whose net labour income exceeds the tax-free threshold, $18,200 (s 61-155(1)) | Everyone is a resident |
| Net labour income | Labour amounts less labour deductions (s 61-155(2)). Labour amounts are wages and other payments tax is withheld from, business income earned as an individual, personal services income, discounts on employee shares and labour-hire payments. Interest, dividends and rent are not among them | Pay, less salary sacrifice, less the standard deduction and other deductions, all of which are taken to be for work. Other income is not counted, because the plan doesn't say whether it was worked for |
| How much | The lesser of $250 and the basic income tax liability on net labour income alone (s 61-160) | The same, by the year's rates. The Medicare levy is not part of it |
| Order | First, before the low income tax offset (s 63-10(1), item 3; the low income offset falls under item 20) | The same |
| Refundable | No, and it can't be transferred or carried forward (s 63-10(1), item 3) | It uses up tax on income only |

Schedule 3 says nothing about withholding, so the offset counts when the year is settled and never in estimated pay.

**Standard deduction for work-related expenses.** ITAA 1997, s 25-130
([compiled text](https://www.legislation.gov.au/C2004A05138/2026-08-27/2026-08-27/text/original/epub/OEBPS/document_1/document_1.html)),
added by Act No. 49 of 2026, Schedule 4, "for the 2026–27 income year and later income years" (item 17), so Confirmed for both years;
ATO page `https://www.ato.gov.au/individuals-and-families/income-deductions-offsets-and-records/deductions-you-can-claim/work-related-deductions/standard-deduction-for-work-related-expenses`.

| Question | The Act | In the model |
|---|---|---|
| Who | An individual who is an Australian resident at any time in the year and has assessable labour income (s 25-130(1)) | Anyone with pay |
| Assessable labour income | Payments tax is withheld from as an employee, director or office holder, on return to work, on retirement or termination, and parental leave pay (s 25-130(4)). Business and investment income are not among them | Pay, less salary sacrifice |
| How much | The lesser of $1,000 and that income (s 25-130(2)(a) and (b)) | The same |
| When expenses are claimed | It is reduced, not below zero, by the person's deductions for earning that income (s 25-130(2)(c) to (g)) | Reduced by all of "other deductions", so the larger of the two counts, never the sum |
| What doesn't reduce it | Premiums for income protection, sickness and accident insurance, and membership of a trade, business or professional association (s 25-130(3)). Deductions that aren't for work, such as gifts, don't either | Not told apart. The page where the figure is entered says to add $1,000, or their work deductions if more, to deductions like these |

Schedule 4 says nothing about withholding, so the deduction counts when the year is settled and never in estimated pay. It comes
off net labour income too (s 61-155(2), labour deductions, (c)), so it can take a low income below what the working Australians tax
offset needs.

**Not used, so not held:** the tax a super fund pays on its earnings (the household states super's return after it), the
private health and surcharge thresholds, and any 2025–26 figure. The date the lodged return is settled is an assumption of the
household's, not an ATO figure.

No rate appears in code outside this table. A year without its own record is never guessed: it reuses the latest record and
every figure that depended on it carries the warning "uses 2027–28 rates". The warning also says that tax
thresholds and the super cap are held still while pay rises, so tax is likely overstated in later years.

### Indexation

- An amount may be fixed, or rise with inflation, with wages, or by its own rate.
- **An amount is stated as at a date**, and steps on each 1 July strictly after it. For the household's own items that date is the
  start of the forecast. An amount entered with a scenario change is as at the change's date, so a pay changed to $130,000 from
  1 July 2027 is $130,000 that day and first grows on 1 July 2028. A percentage keeps the original amount and its date, so a
  pay that comes back after leave has the growth it would have had.
- **Every indexed amount steps once a year on 1 July (decided)**, by `amount × rate ÷ 10,000` rounded half away from zero,
  compounding. Pays step by wage growth and bring their entered pay after tax up by the same percentage. Bills, rent and
  spending lines step by inflation unless set otherwise.

### Income, bills and spending

- **Pays** come from Income items that have pay details. **Other income, bills and transfers** come from the remaining
  recurring items, at their amounts and schedules. The amount is the one in force on the next due date, and steps to any later
  dated amount on its date. A bill marked "varies" uses its amount.
- **Variable spending (decided):** for a budget with envelopes, each envelope, Spending or Set aside, is a spending line at
  its weekly amount **less** the weekly equivalent of the recurring bills and transfers it pays for (not below zero), because
  those are already projected as bills. An envelope pays its own bills, so the household spends the larger of the two, never
  the sum. What is left changes when a bill's dated amount does. For a budget with no envelopes, one
  spending line per budget at the average weekly spending of the last 13 full weeks, leaving out transfers and anything matched
  to a recurring item.
- **An envelope pays the repayments it covers.** When a loan or card with terms is paid from the budget and is among the outside
  accounts an envelope covers, the repayment's weekly equivalent is taken off that envelope's spending line, never below zero. It
  is taken off by the terms, so the recurring transfer they stand for is not taken off as well. It follows the repayment day by day: a rate
  change and the end of interest only. Interest only is a year's interest at today's debt and
  rate. A card paid in full takes its last payment until the next.
- **An envelope's money goes where the envelope says, once.** It pays its bills and transfers, then the repayments it covers.
  An account it covers that nothing recurring pays then gets what lately went there each week, as far as the envelope goes,
  and the rest is spent. An envelope that covers only accounts spends nothing: all that is left goes to them, in the
  proportions of what lately went to each. A debt without terms doesn't count as such an account. Each account this pays is said.
- **Spending outside the envelopes:** a budget with envelopes also has a line for spending in categories that no envelope
  covers, at the average of recent weeks. The assumptions say how much it is. Spending with no category yet isn't in it,
  because an envelope may already have it, or it may be a card payment that isn't linked. The forecast says how much that is and
  how many of the payments look like transfers between the household's own accounts: as a next step from $50 a week, since it can
  make the forecast too hopeful, and among the assumptions below that.
- **Set aside for later:** what a Set aside envelope with no bills holds back counts as spent week by week. The assumptions name
  those envelopes and their weekly total.
- **A rental whose loan has no terms:** its interest is still deducted from rent when it can be told: the average interest charge
  in the loan's own transactions over the last year, as often as they come, or else a recurring transfer to the loan that says it
  is interest. Otherwise none is deducted, and the forecast says that the tax shown is too high.
- **Only what is left rises with prices.** A repayment doesn't, so an envelope's amount less its repayments, as they are when
  the amount is decided, is what steps by inflation. A repayment that rises takes from it, down to nothing.
- **What ends frees its money.** When a repayment falls or its loan is cleared, or a bill passes its last date, the envelope's
  other spending doesn't grow: the money stays in the everyday account, even if the envelope also covers a savings or shares
  account. An envelope with no spending of its own in recent weeks spends nothing once everything it covers has ended. A bill
  that ended before the envelope's amount was set is not counted. The assumptions name each envelope, the amount a week, what
  ends and the month, such as "$139.00 a week is freed once Car loan is cleared in May 2029".
- **When a scenario changes the repayment**, the envelope's amount stays as it is. A higher repayment leaves less of it for
  spending, and total money out rises only once the repayment is more than the envelope; a lower one frees money. A scenario that
  sets an envelope to an amount means the whole of it, bills and repayments included. When they come to more, they are paid in
  full, nothing else is spent from it, and a warning gives both amounts. A percentage is of what they leave, and the page says how
  much of the envelope that is.
- **A set amount is the envelope from its date**, after every change to its bills and repayments, whatever their order: end a bill
  and what it took is spent. It rises with inflation from its own date, except for its repayments, as above. What a bill or loan
  that ends by itself took is still freed.
- **The join between the records and the first day.** One rule decides it, in one place (`PlanBuilder.CatchUp`): *every dollar due
  before the start, and every loan's interest up to the start, is exactly once in the opening balances, on the first day, or
  named as left out.* It is asked of each account that a payment moves money in, so the two ends of a transfer can differ:
  - **The account showed it before the start:** it is in the opening balance, and its due date isn't paid again, even when that is
    still to come.
  - **It was shown on the first day itself, or only by the other account:** it goes on the first day, at the amount it really was.
    An account whose own records go past the day it moved may still be waiting for it, for 14 days. After that it is named and not
    counted there.
  - **Nobody has shown it, and the records go further than its due date:** up to 14 days late, a bill or transfer is paid on the
    first day, and income is named and not counted until it arrives. One paid at another amount isn't late. Later than that it is named and not counted. What pays a card
    isn't, because the card still owes it.
  - **Nobody has shown it, and the records of every account it moves money in stop before it, one of them old:** it is taken to have been
    made, whatever it is, as far back as days are filled in (below). A bill or an income whose words and amount came on another account around that day has moved there, and isn't. An account
    that had about as much by those words while the old one still had its own has one of its own, such as the other half of a pay.
  - **A balance that was typed in and has never had a transaction** is taken to have everything in it, unless another account
    shows a payment.

  An account that goes by recorded values lacks what other accounts sent it after its latest value. Growth and employer super since that
  value aren't added. An account with old records also gets what was marked as sent to it after they end. What goes on the first day counts for no tax there, and no scenario changes it.
- **Days without records are filled in** (`MissingDays`). A balance is as old as its records, and without what was spent since, the line began some $2,700 too high at four weeks
  for a household that spends $700 a week.
  - **Which accounts:** those that are old by the same rule as This week. A balance recorded or reconciled later than the latest transaction counts as records up to its day: what it differs by goes on the first
    day as "Not in your transactions", and only the days after it are missing. The day that a bank's file goes up to isn't stored, so a file with nothing new in it says nothing.
  - **How much:** for each day from then to yesterday, the account's own part of what the forecast takes a week to come to: the averages, or the envelopes' plan with what pays the bills taken off. What moves
    between two accounts is only filled in for days that neither has, since one that goes further shows it. A loan's repayment by its own terms is made on its dates when no recurring transfer makes it.
  - **Only where something is surely missing** (`AccountRecords.IsMissingSome`). A card that is used now and then is old by This week's rule as soon as it goes longer than its longest gap, and that happens by chance. What is usual is only filled in, and the weeks since are only left out of the average, for an account
    with four payments or more that come like clockwork (no gap more than twice another; the last four within 182 days when they are two weeks or more apart), or one that would go so long by chance less than once in ten: (days between its first and last / those and the days since) ^ gaps. Used on 6 and 8 October and 3 November, it takes 61 days; used every other
    day, eight. Before that its purchases count over all 13 weeks, as they did, and what was due on it is still filled in. Without this, two purchases of a card in October were spread over six weeks instead of 13, more than twice as much.
    On invented households, with the last four, a monthly card whose file is old is seen in 22, 48, 73, 95 and 100% after 1, 2, 3, 4 and 8 weeks, as by This week's rule alone. Within 13 weeks it was 8, 17, 25, 32 and 35%, which cost $894 against $599 over three months at four weeks.
    One in ten does as well as one in five, and better where quiet accounts are the more common.
  - **13 weeks at most.** An account with nothing for longer is taken to be used no more, and neither its days nor what was due on it are filled in. A closed one never is.
  - **The averages leave such weeks out.** An account whose records end before those of the others in its budget goes by the full weeks it has, at least four of the 13: $350 a week on a card that
    is four weeks old stays $350, and isn't 350 × 9 / 13 = $242. When the others spend more since then, by half of what it had, they have taken over from it and it stays as it is: neither stretched nor filled in, and the details say so. Only accounts that aren't old can have taken over.
    What counts for all 13 weeks already, such as a yearly bill for a quarter of itself, isn't stretched.
  - It begins on the eighth day and ends after the 91st, so the line steps on both. Safe to spend goes by the balances as they are, and says that the forecast doesn't.
  - The forecast says so under its graph with what it comes to and the accounts that need a newer file, and each account's detail says since when.
- **Interest up to the start**, of a loan, a card that carries a balance and a savings account, is worked out night by night, from the
  last interest that the account's records have. What was due since then is charged or paid on the first day, at the rate of the day
  it was due (a card has one rate), and the nights after it wait for the next time. What each night's balance was goes by what moved
  since, whichever records show it; a loan's offset accounts are taken at their opening balances. Interest due on the start isn't in the
  records, which go to the day before, so the run makes it. Interest is taken to be on its day: a bank that shows it a day later can put the first
  month's out.
- **When nothing shows or says how a debt was repaid** since its records stop, it is named. For a loan, neither the repayments nor the
  interest are counted, because they mostly cancel. A card's interest is counted.
- **A repayment up to 7 days early** pays its own due date: the one it is nearest to, or the next when the one before has a payment of
  its own as near. It counts when it is within 5% under what is due and less than twice it. For a card paid in full any payment
  does, and what was bought since waits for the next statement.
- **Interest and dividends from 1 July to the start** count in the first year's tax when a transaction's category, or the bank's
  description when it has none, says what they are. Otherwise the account is named.
- **Closed or changed accounts:** a pay whose super account is closed loses its super, and dividends whose account is closed stay
  invested. Both are said. What was entered for an account's old kind isn't used after the kind changes.
- A spending line leaves the budget's main everyday account in day parts, using the budget's own division of a week.
- **Contributions** to the joint account are the Transfer items, as scheduled.
- **Where nothing was entered, recent weeks stand in, and the forecast says so.** They are the last full weeks there are
  records for, thirteen at most, without what paid a recurring item or is like its
  payments (same account, direction, text and amount), even before the item's first date. A bill or pay with the item's text at another amount, no further from its own than half, is the
  item's too, one for each of its dates that nothing nearer paid: what it was before a rise. So is one that came on another account while its own had none, as after a change of bank, unless that account had about as much while
  the item's own still had it. Where a date could have several, as the week's food at the shop that also delivers a box, only an amount that keeps coming is a price; for a bill that comes more often than monthly, always, since one shop a week looks like the box itself. A date after the
  recent weeks takes one at most four days early, or seven when that amount came before, and a payment that someone answered about is left alone. When the latest two or more were all one other amount, and nobody has changed the item since, the details say so ("The last 7 were $560.00; this item says $480.00"), with
  the item's form filled in or "It varies" ticked; the forecast goes on with what the item says until then. Transfers go by their amounts alone. A budget with no recurring income earns their average,
  taken to be after tax and to rise with wages. In a budget that has some, what else comes in goes on at its average too, rising with
  inflation: money from an account that isn't here is mostly that, and leaving it out while its spending stays shows a
  shortfall that isn't there. Nothing in it is counted twice. Interest, dividends and tax refunds that the run pays by itself are left
  out. Where nothing was recognised for one of a recurring income's dates, a payment from two thirds to one and a half times its
  size around then is likely to be it under other words, and comes off, for no more than it was. Without one nothing comes off: the
  income may be new, or have stopped for a while, and what someone else pays in isn't it. What comes off is always said, as it may be someone else's after all. Two
  budgets' everyday accounts move the average between them of what no recurring transfer makes, by the same rule for its
  dates. Transfers stay the same, recurring ones too, while spending and pay grow, and the page says so. A transaction without a
  category goes by its direction.
- **What comes seldom counts for as often as it comes** (`RecentPayments`). A payment of $200 or more goes by the time between
  those like it: the same words the same way, months and anything with digits left out, for from two thirds to one and a half
  times as much. A yearly bonus that fell in these weeks counts for a quarter of itself. Seven fortnightly pays that fall in
  thirteen weeks count as six and a half. Three or more that come regularly in these weeks go by themselves, whatever came long before.
- **A one-off isn't repeated.** A payment, in or out, is one when it is $1,000 or more (or what the home chose, `prospera.one_off_size`), more than all the rest of the average it
  would be in comes to in four weeks, and nothing in the records is like it, or within 5% of it on the same account the same way
  at least six days apart. The budget's records have to begin 13 weeks before the weeks averaged, or a quarterly bill would look
  like one: until then it counts, and the page names its size and says why. A yearly bill whose last payment is before the
  records is taken for one: it is said, and repeating it each quarter would be worse. The forecast says how many there are and
  what they come to, never what they were for, and asks for one that will come again to be made recurring.
- **A one-off transfer isn't repeated either** (`RecentPayments.Moved`), or savings that $6,000 was once taken from would fall for ever. The size is judged against what else
  moved the same way between the two accounts, and since a transfer has no words, those from a third to three times as much are alike, besides
  those of a recurring transfer. It is left out on both accounts, since it is one transfer. In the first two months of the records it counts, and that is said: a monthly one has come once by then.
  One that others were like but seldom counts for as often as they came, when these weeks have only the one: two are what goes on now, but for the next point. A loan without terms has the whole
  average, as its own balance does. The page says so, and offers to add it as a recurring transfer.
- **Two large transfers in these weeks may be two of a few a year** (`RecentPayments.ByYear`). Of five large withdrawals in a year two fall in 13 weeks as easily as one, and taken for what goes on now they were
  eight a year, and savings that rise fell. So they count for as often as such transfers came in the last 52 weeks, or in all the records from 39 weeks on, when two came in these weeks at least 35 days apart, and two to six
  others earlier that weren't all within nine weeks. The gaps tell them from a habit that just began: one each month is nearer, one old transfer isn't enough, and three in these weeks are what goes on now. Deposits that are
  regular, and all else, go by the 13 weeks. The page says "except that large withdrawals are counted as often as they came in the last year", or "since your records began" when those are shorter, and an assistant gets no sentence.
  They are looked for in 65 weeks and not 52, or four a year became eight on the day after the oldest was a year ago. Between the two the oldest counts for less each day, so nothing jumps.
  When they began less than 39 weeks ago, and nothing came for more than twice their longest gap before that, they go by the gaps since: one each six weeks since June isn't thinned out by the spring.
  Measured on 34 kinds of invented household, 300 of each on seeds that nothing was chosen by, in 13 weeks each, in dollars a week from the truth when two were in the weeks: four a year 86 before and 71 now; five a year 65 and 52;
  five never within five weeks 64 and 29; quarterly give or take a week 115 and 27. One who took three a year and now takes one each six weeks is further off for a while, 22 and 48, and one who took three a year and
  began to each month 155 and 170: two gaps can't tell those from chance. When none fell in the weeks nothing is counted, as before, so over a year of forecasts the mean comes out 10 to 20% low for who takes a few a year.
  Counting those by the year too would help who goes on and harm who stopped (49 and 92 over all weeks), so it was left.
- **What looks like a transfer is one here, before anyone links it,** when nobody undid it, gave either side a category by hand
  or said whom it was for. When several could be each other's, as many are taken as there can be: of two equal amounts out and
  two in, two; of two out and one in, one, and the other is spending. Neither side of one is then spending or income, and they
  are in the transfers' average. Counting both sides shows money in and out that never was, and repays a loan with terms twice.
  Linking still matters: the forecast says how many there are.
- **Transfers into a loan make up its own repayment first** (`TermRepayments`). A year of the recurring ones is held against a
  year of what the terms repay, the minimum or the set amount: those from the account the terms name first, then the larger.
  Only what is above it, by $1 a repayment or more, is paid besides it, on the transfers' own dates until the loan is cleared,
  and the page says how much. So a repayment made in two halves is paid once. What a transfer from another account puts towards
  it goes to the account that the terms name, which pays it. What is besides never raises the minimum or counts as the loan's
  own repayment made early. What was paid by hand above all of that isn't added: it is told, with what it came to a week. A
  card's terms pay whatever it needs.
- **Money from outside into a savings or offset account that no budget has** isn't in the forecast, and is told.
- **A budget's money is on one everyday account**, so the line of a second one isn't a forecast of its own. It is the one
  used most lately, an offset that the budget spends from included, and the page says which when there are several.
- **A loan without terms goes by its own recent weeks.** What is owed changes by the average of its repayments less interest and
  fees, until it is cleared, and its repayments leave the everyday account, so net worth falls only by what the loan costs. A
  loan with no transactions of its own, or with more drawn at once than was repaid, stays at what is owed today and its
  repayments are left out. Either way the forecast asks for its rate and term.
- **A card without terms stays at what is owed today**, and what is bought on it is taken straight from the everyday account. A
  person's income without pay details is after tax and rises with wages.
- A repayment that isn't linked and isn't taken as a transfer, because someone sorted it or there are more out than in, is in the spending
  average, and again in the loan's own repayments once it has terms. The forecast says how many there are.
- Each of these comes back with a run as a gap: what was done, and what to enter to make the forecast better.

### Assumptions and their defaults

Every default is an assumption the household should change to suit itself; none is a prediction. **(decided, all of them.)**

| Assumption | Default | Note |
|---|---|---|
| Period | 5 years; choices of 1, 5, 10 and 30 | |
| Inflation | 2.5% a year | The middle of the Reserve Bank's 2 to 3% target |
| Wage growth | 3.0% a year | |
| Interest rates | Stay as they are | Each loan and savings account keeps its own rate |
| Home and investment property | 3.0% a year | |
| Shares | 6.0% a year, no income yield | |
| Super | 6.0% a year after fees and fund tax | |
| Vehicles | −15.0% a year | |
| Rent received | Rises with inflation | |
| Tax settlement day | 31 October after the year ends | |
| Rental losses reduce other income | On for a property the household already holds | |

The Forecast page lists the assumptions in force and marks any that a scenario changed.

## Scenarios

A scenario has a name, a note and an ordered list of changes. The baseline is the plan with no changes.

| Change | Fields | Covers |
|---|---|---|
| Set a rate | Account, from, rate | One loan or savings account |
| Shift rates | Variable loans, savings or both; from; points up or down | Interest rate rises and cuts |
| Set a repayment | Loan, from, amount, frequency | Paying more; fortnightly instead of monthly |
| Set a repayment type | Loan, from, type, interest-only until | Switching to or from interest only |
| Refinance | Loan, on, rate, term end, costs and the account that pays them | A new loan deal |
| One-off | On, from account, to account, amount, name | A lump sum into the loan or offset; a one-off cost (no "to"); a windfall (no "from") |
| Add, change or end a flow | The flow, from, new amount or percentage | A new bill, a cancelled subscription, more into savings |
| Change spending | One spending line or all; from, to; percentage or weekly amount | Tightening or loosening |
| Change a pay | Pay, from, to, new gross a year or a percentage of pay | A new job, a raise, leave (0% or 50% between two dates), going part-time |
| Add a pay | A whole pay, or one that comes once | A second job; returning to work; a bonus |
| Buy a car | On, price, deposit and its account, rate, months, frequency, paid from, depreciation | Car loans. Adds the vehicle, the loan and the repayment |
| Buy a property | On, price, deposit and its account, costs (entered, including stamp duty), loan terms, owners; home or investment; for investment: weekly rent, yearly costs, capital works, new build or established | Buying a home or an investment property. Adds the property, the loan, and the rental with its flows |
| Set an assumption | Which, value | Inflation, growth, wage growth |

Selling an asset waits for capital gains. Stamp duty is entered, not calculated; state rates are not held.

### How changes combine

- A forecast run names zero or more scenarios **in an order**. Their changes are applied one after another: each scenario in
  the order given, each change in its position. Each change transforms the plan the one before left.
- **Set** changes replace: the last one wins, from its date on, over earlier and later-dated ones alike. **Shift** and
  **percentage** changes stack. **Add** changes add. A percentage is of what there was before: 90% is a tenth less.
- **A rate that is set is the rate asked for.** 6% from a day is exactly 6% that day, whatever general shifts there are by then,
  that day's included, and in whatever order the changes come. Only shifts dated after it move it. A refinanced loan is no longer fixed.
- A change that refers to something a previous change ended or removed, or that never existed, is **left out and reported**
  with the reason. It never stops the run.
- Changes are dated. A change "from 1 March 2027" leaves earlier days exactly as the baseline had them, and what is changed
  keeps its own due dates. Setting an assumption is the exception: it holds for the whole run, is made after every other
  change wherever it comes in the order, and a growth rate replaces that of every account of its type, what other changes buy
  included.
- **Nothing dated before the forecast starts has any effect**, on tax included. A change that is all in the past is left out and
  reported: a purchase, refinance or one-off, anything added whose last date has gone, and a change to a pay, spending or interest
  only that has ended. One that began earlier and goes on counts from the first day. The first year's tax, and the interest waiting
  to be charged, go by the records alone.
- What a change adds or alters names the change in its events. Events that differ only through inflation or wage growth do not.
- **Buying (Opus).** The car or property and its loan open empty and are filled on the day. The first repayment is one period
  later. A car loan's rate is taken as fixed, so general shifts pass it by. A property's buying costs come from the account the
  deposit does; rent arrives weekly from a week after, and yearly running costs are paid monthly, both rising with inflation.
- Applying changes is a pure function from a plan and a list of changes to a plan and a list of what was left out. The engine
  then runs the result like any other plan.
- Scenarios hold references to real accounts and items, not copies, so they follow the household's data as it changes.

### Comparing

A comparison runs the baseline and each chosen scenario (or combination) over the same dates and reports, per scenario: net
worth at the end, the difference from the baseline, total interest paid, the date each debt is cleared, the lowest total
across the everyday, offset and savings accounts and its date (labelled as a total across accounts), tax settled, and the month-end series for the graphs. Differences are always "scenario minus baseline".
When the changes to loans make an envelope spend $100 or more less, or more, because its repayment does, the page says how much. The
figure is what the envelope spends in the run against the same run without those changes.

The pages lead with week-to-week money, accounts that go below zero and goals; net worth comes after them. See
[What if: the budget first](2026-12-26-what-if-budget-design.md).

## Storage and API

- **Terms** for forecasting are stored beside the account: loan terms and rate steps, savings terms, card terms, a growth
  rate. **Pay details** are stored beside the Income item; **rental details** beside the property account. Assumptions are one
  row. Scenarios and their changes are rows with typed, nullable columns for the fields above; no JSON columns.
- Services: `ForecastService` (terms, pay and rental details, assumptions, run, events, tax table) and `ScenarioService`
  (scenarios, changes, compare). Routes are in the plan.
- Nothing projected is stored. A run is repeatable from the same data, and is remembered only as "How quick it is" says.
- Terms, pay details, assumptions and scenarios are written to the change record.

### How quick it is

Milliseconds to answer, for the demo household on 4 processors, as the median of a page asked for again and again. "Before" is with each
forecast worked out in turn and nothing remembered.

| Page | Before | After a change | Remembered |
|---|---|---|---|
| Overview | 266 | 200 | 42 |
| Goals | 236 | 161 | 12 |
| Forecast, 5 years | 117 | 88 | 9 |
| Forecast, 30 years | 251 | 172 | 11 |
| One what-if | 416 to 465 | 202 to 225 | 29 to 30 |
| What if, three compared | 625 | 316 | 18 |

The aim for the last was 250 after a change. What is left is mostly the six runs of thirty years, one more for each what-if that changes a
loan, and the memory they take. .NET's collector gets it to 248 with its adaptive mode off, but takes some 500 MB more for it.

- **Forecasts run side by side**, one for each processor at most in the whole server. The database is read first, by one
  connection, and let go before any of them starts: a run needs nothing but the plan.
  One answer is worked out at a time. A comparison over thirty years holds some 280 MB of events until it is done, and the server has 1 GB.
  Eight different ones at once used to run out of memory there; now they take about two seconds, one after another.
- **The period and the thirty years are two runs.** One can't be the start of the other. How far an account goes below zero, how far
  super contributions pass the cap, which tax isn't settled, what envelopes are freed and whether the amounts grow too large all go by
  where a run ends.
- **Answers are remembered in the server's memory**: a run as each person sees it, a comparison, and how goals are going. Both people
  share them. Nothing is written to disk or logged. At most 40 are kept, in about 16 MB; what was asked longest ago goes first.
  The plan is remembered too, so what is asked next about the same records skips the 60 queries that build it.
- **One number says whether they still hold.** A trigger on every table moves the household's version on inside each transaction that
  writes a row, so it is seen exactly when the write is: imports, bulk updates, the demo tool, migrations and SQL typed by hand alike. An
  answer is worked out in one transaction that reads the version too, and is given only to who asks at that version on that day.
  A write that commits meanwhile makes the version another, so the answer is not kept. There is no list of what a forecast depends on, so none can be
  wrong. The cost is that any write, even one no forecast reads, ends all of it. Only a table that is written whenever something is asked is
  left out, by name in `HouseholdVersion.LeftOut`: so far the log of assistants' calls. A test holds that nothing remembered reads it.
- **Why not another way.** PostgreSQL's own transaction numbers would need no trigger, but the server is shared: every write of another
  application would end what is remembered. A hook in EF Core wouldn't see SQL. A single counter row would make writes wait for each
  other, and could stop two for good. The version is therefore the sum of 32 rows, and a write moves on any that no other holds.
- **Asked twice at once, it is worked out once.** Someone who leaves the page doesn't end it for the other. A refusal goes to both and isn't kept.

### Pages that open before their figures

What if, one what-if, Forecast, Goals and the goals on the overview open at once with their title, choices and headings, and grey shapes
where the figures will be. No other page waits for a forecast.

Milliseconds in a phone-sized Chromium on the same 4 processors, for the demo household after a change, from asking for the page. The figures take as long as they did.

| Page | First seen, before | First seen | Figures, before | Figures |
|---|---|---|---|---|
| What if, three compared | 556 | 32 | 558 | 564 |
| One what-if | 220 | 28 | 220 | 213 |
| Forecast, 5 years | 88 | 28 | 88 | 80 |
| Goals | 124 | 36 | 124 | 123 |
| Overview | 140 | 72 | 140 | 140 |

Remembered, each is there whole in 40 to 68, as before.

- **Only when it isn't remembered.** The page's calls carry `prospera-only-remembered`. The API then answers with what it remembers, or begins to work it
  out and refuses with UNAVAILABLE. It goes by that and not by a guess at the time, so a remembered page never flickers.
  An assistant always waits, so none can begin work and go on asking, and a page is never told that an assistant's answer is there: those are kept apart.
- **`js/pages.js` fetches the same page whole** and puts in only the parts that were waiting (`LaterPart`). It joins the work already begun.
  What was opened or scrolled to meanwhile stays, and going on to another page drops it. This is a fetch of its own and not an `hx-get` on load, because the
  script knows which page is being looked at, and there is then no second address for each part to keep in step.
- **Whole from the start**: for a form's answer; a page fetched ahead, gone back to, or opened at a place in it by a link; and a browser not known to run
  scripts. The script says that it runs with the cookie `prospera.script`, so the first page ever opened is whole. If scripts are turned off later, a
  `noscript` refresh goes to `/whole`, which forgets the cookie. If the script never comes, a link there shows after ten seconds.
- **If they don't load** within 30 seconds, or at all, a message and Try again take the shapes' place. An ended session signs in again.
- "Working this out" is said once to a screen reader. The shapes are hidden from it, and shimmer only without reduced motion.

On a phone, what What if compares is one line, such as "Comparing 3 of 4 what-ifs, 5 years", with Change to open the choices. They are open when nothing is
compared.

## Pages

| Address | Shows |
|---|---|
| `/forecast` | Period and view (household or a person). Graphs: net worth, account balances, debts, cash flow, each by person when asked (`2026-12-26-forecast-by-person-design.md`). Assumptions in force. Warnings. Tax years |
| `/forecast/events` | The events behind a figure: account, dates, kind |
| `/forecast/assumptions` | The assumptions, with each default and the tax table with its sources |
| `/accounts/{id}` | Gains a "For the forecast" panel: the terms for that account's type |
| `/whatif` | Scenarios; pick up to three to compare with the baseline: the cash graph, then net worth, then a short comparison, with everything in words folded away |
| `/whatif/{id}` | One scenario: its changes in order, add, edit, move, remove; its result against the baseline: the headline, the graphs, the short comparison, then the words folded away |

Forecast and What if form the "Looking ahead" group in the navigation. Graphs are server-drawn SVG, each with its figures as a
table, and work without JavaScript. The look is now `2026-12-27-redesign-design.md`.

## Testing

- **Unit, in `Prospera.Forecasting.Tests`-style classes within the unit tier:** every figure in
  `docs/prospera/superpowers/plans/2026-12-26-forecast-figures.py`, which computes them independently; the daily order; balance equals
  opening plus events for every account on every day; the same plan twice gives identical results; each change type; each
  combining rule; each tax line and component.
- **Integration:** the plan built from stored data matches a hand-built plan; a run over the demo household finishes inside
  two seconds for 30 years; scenario references survive an account being renamed, and a change to a deleted item is reported.
- **End to end:** enter loan terms, see the debt graph fall; build a rate-rise what-if and compare; both without JavaScript.

## Done when

- The engine builds and passes its tests with no API or database in the solution's dependency path to it.
- Every figure on the Forecast and What if pages opens its events, and the events total the figure.
- A scenario combined with another gives the same result whichever page it is run from.
- Each tax and super figure has been confirmed in the Act that applies or on the ATO page itself, by the owner if the builder cannot
  reach `ato.gov.au`, and the date recorded in the table. Until then the Assumptions page shows each figure's standing.
- All three test tiers have a Meridian PASS verdict.
