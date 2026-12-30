# Money flow: from where it lands to where it ends

**Date:** 2026-12-26. **Parent:** [overall design](2026-12-25-prospera-design.md). **Beside it:** [shared spending](2026-12-26-shared-spending-design.md),
whose "Following the money" leads here. **Status:** slices 1, 2 and 3 are built. Slice 4 is not.
Where it was built differently is in [As built](#as-built).

Money passes through several accounts before it is spent, saved or paid off a debt. This shows the way it goes.

Lines marked **(decided)** were decided at design time, and any can be changed.

## Outcome

One page, `/flow`, "Money flow". For a pay cycle, a month, a quarter or a year it shows income on one side, each account the
money passed through in the order it really moved, and where it ended: bills and spending by group, each loan, each kind of
saving, and what was left sitting in an account. Every account balances to the cent, and the page never claims more than the
records can show. A holding account can be counted in the budget so that each dollar counts once, for what it finally paid.

**Not in it:** following one dollar or one pay through mixed money (see "What is true"), moving money, anything stored.

## The picture

**On a wide screen, a flow picture** (a Sankey). Columns run left to right: income, then the accounts in the order money
reached them, then the ends. Each band is as thick as its dollars.

```
 INCOME            LANDS             HOLDING             ENDS
 Sam's pay ═══════ Sam everyday ══4,200══ Joint everyday ══3,300══ Loan holding ══3,300══ Home loan
  6,003.34          │ ══650══ Car pot ══600══ Car loan              ══1,900══ Bills holding ══2,416══ Bills
 Aubrey's pay ════ Aubrey everyday ══4,600══╝                        ▲ 516 from its balance
 Rent ═════════════════════════════════════╝                        ══600══ Rainy day ▶ 600 left there
                    ▶ 143 left there          ▶ 350 left there       ══4,890══ Spending, by group
```

- **An account is a box** with its name, what came in and what went out. A band leaves it for each place money went.
- **A balance that changed is drawn, never hidden.** When more went out than came in, a hatched band enters the box from
  above, "From its balance $516.20". When more came in, a hatched band leaves to "Left in Sam everyday $143.34", among the ends.
  So in the picture, as in the table, what enters every box equals what leaves it.
- **Ends** are: spending and bills by category group; each loan; each account kept by values (super, shares) that money was
  marked as going to; "Left in" each account; "Not sorted yet"; "On its way".
- **Never by colour alone.** Every band has its amount on it, or beside it when it is thin, and its two ends are named. The
  four kinds of band (money in, between accounts, out, a balance drawn on or added to) differ by pattern as well as by token colour.
- **Drawn on the server** as SVG by a `FlowChart` component beside the other charts. Positions and widths are SVG attributes;
  there is no `style`, no inline script and nothing from another origin, so it passes the Content-Security-Policy as the line
  charts do. Each band and box carries the same `data-` attributes the charts on `chart-tooltips` use, so one tooltip serves
  mouse, finger and keyboard: "Joint everyday to Loan holding: $3,300.00, 1 transfer, 28 Nov". A band is a link to its transactions.
- **The same figures as a table**, always on the page, below the picture: one row for each account (started with, in, out,
  ended with) that opens to its movements. The picture is a view of the table; a screen reader gets the table.

**On a phone (390 px) the picture runs from top to bottom** (changed 2026-12-29: at first a phone had only the cards, and the
picture was missed). It is a drawing of its own, 340 wide, not the wide one made small. A row takes as many accounts as fit with the
bands that pass it, and an ending comes as soon as there is room under what paid it. Fewer of the small ones are drawn on their own.
Amounts of bands, and what left an account, are given on a touch.

Under it the same flow reads as one card for each account, in the order of the columns:

```
┌ Joint everyday ──────────────────┐
│ Started with            $4,100.00 │
│ In                     $11,039.81 │
│  ▸ Aubrey everyday  ████  4,600.00│
│  ▸ Sam everyday     ███▌  4,200.00│
│  ▸ Rent             █▊    2,239.81│
│ Out                    $10,690.00 │
│  ▸ Spending, by group ████ 4,890.00│
│  ▸ Loan holding     ██▊   3,300.00│
│  ▸ Bills holding    █▌    1,900.00│
│  ▸ Rainy day        ▌       600.00│
│ Ended with   $4,449.81 (+$349.81) │
└───────────────────────────────────┘
```

Each "from" and "to" is a link that jumps to that account's card, so a thumb can follow the money down the page. The bars are
widths only. The cards are the table's rows laid out for a narrow screen: one piece of markup. Without scripts everything but the tooltip works.

**Periods.** (Replaced: see "Periods that end today", 2026-12-29.) Month (the default), quarter, calendar year, the year from 1 July, and **a pay cycle**: from the day one pay of a
chosen recurring income arrived to the day before the next. Earlier and later step through them. **Whose:** the household, or one person.

## What is true, and what isn't

Money in an account is mixed. So the page keeps to three kinds of claim, all of which the records prove:

1. **Each account balances:** `started with + in = out + ended with`, from its own transactions, to the cent.
2. **What moved between two accounts:** "$3,300.00 went from Loan holding to the home loan", from linked transfers.
3. **What came in from outside and what left for outside**, by category: "Bills holding paid $2,416.20 of bills".

It never says "this dollar of salary paid that bill", and bands don't keep an income's colour as they pass through an account.

**"Where did this pay go?" is answered by the pay cycle, not by a rule (decided).** First in, first out, or sharing in
proportion, would each give a confident answer that is only a convention, and two conventions disagree. The pay cycle shows
what is real: everything that moved between this pay and the next, with what each account drew from or added to its balance.

**Worked example,** November 2026, to the cent:

| Account | Started with | In | Out | Ended with |
|---|---:|---:|---:|---:|
| Sam everyday | $1,620.00 | $6,003.34 pay | $4,200.00 Joint everyday; $650.00 Car pot; $1,010.00 spending | $1,763.34 |
| Joint everyday | $4,100.00 | $4,200.00 Sam; $4,600.00 Aubrey; $2,239.81 rent | $3,300.00 Loan holding; $1,900.00 Bills holding; $600.00 Rainy day; $4,890.00 spending | $4,449.81 |
| Loan holding | $50.00 | $3,300.00 | $3,300.00 Home loan | $50.00 |
| Bills holding | $2,310.00 | $1,900.00 | $2,416.20 bills | $1,793.80 |
| Car pot | $410.00 | $650.00 | $600.00 Car loan | $460.00 |

Bills holding paid $516.20 more than it received, and the picture shows that coming from its balance.

## Awkward shapes

| Shape | What the page does |
|---|---|
| **Back and forth** between two accounts in one period | The picture draws the difference, labelled "$500.00 there, $200.00 back", or a lane each way when "Both ways" is chosen. The table has both |
| **Round in a loop** through three or more | The loop's smallest amount is taken off every step of it, again until no loop is left. Every account still balances, since its in and out fall together. Listed under the picture: "Went round and came back: $200.00, Joint everyday → Rainy day → Joint everyday" |
| **A transfer across the period's end** | It left on the 30th and arrived on the 2nd. At the end it is in neither account, so it ends at "On its way: $4,200.00", and starts the next period from there |
| **One side missing or not imported** | The band goes to the account that was named, with "not in Sam's card's records yet", and ends at a stub. That account's own row is built only from what its file has |
| **Not linked yet** | Each side is "Not sorted yet", in or out, so both accounts balance. Above the picture: "4 movements look like transfers between your accounts and aren't linked ($2,430.00). Link them to see them flow" |
| **Many tiny flows** | From one box, bands under 1% of the period's money in are drawn as one, "6 small ones, $84.10". The table has each. Nothing is drawn thinner than two pixels, and a band drawn thicker than true says its amount |
| **Joint accounts, one person's view** | A person's own accounts in full. A joint account is an end: "To Joint everyday $4,200.00". What Joint did with it is the household's picture, which is one tap away. No share of mixed money is worked out **(decided)** |
| **More than twelve accounts** | Accounts nothing moved through are left out. Accounts kept by values are gathered by kind ("Super"). If more than twelve boxes remain, the smallest by flow become one, "5 other accounts", balanced as a group, with a note that moves among them aren't drawn. The table has each |
| **A loan's interest**, charged inside it | Not a flow: no money moved. The loan's row has it as "charged inside" |

Columns: an account sits one column after the furthest account that paid into it, once loops are removed.

From left to right, where money ended is at the far right (asked for on 2026-12-30, when such accounts stood wherever their payer did):

- **Nothing goes on from it:** among the ends at the edge, whatever came back from it: "$1,080.00 there, $1,000.00 back, $80.00 left there". One that sent back more than came in keeps its box, which says what it drew.
- **Only spending goes on from it,** such as a loan with a fee, or a card: the last column of accounts, as its spending is drawn further on.
- **It pays another account:** where it was, one after the furthest that paid it.

From top to bottom, on a phone, nothing changed.

## Holding accounts and the budget

**How one counts today,** read in `BudgetScheme.OfTransfer`, `OfItem` and `BudgetLines.Own`. Take pay → Joint everyday → Loan
holding → Home loan, with Loan holding a savings account, which is outside the budgets by default:

| Step | Counts as |
|---|---|
| Joint everyday → Loan holding | Rule 3: spending of the envelope that names **Loan holding**, otherwise "Not in an envelope" |
| Loan holding → Home loan | Nothing, in any budget. Neither account is a budget account, so no budget reads it |
| A bill paid from Bills holding | Nothing. A recurring bill on an account outside the budgets isn't in "what is due" either |

So each dollar is counted once and never twice, but **when it was parked, not for what it paid.** A "Home loan" envelope that
names the mortgage never sees a repayment. A Bills envelope that names its bills' categories never sees a bill, and grows for
ever, while the top-ups to the holding account sit in "Not in an envelope". Safe to spend counts neither the holding account's
money nor the bills due from it. "Keeping up" can't warn, because it sees no bill.

**How to set one up: count it in the budget (decided).** A holding account is an account whose money the budget spends, which is
what "a budget account" already means, and any savings or offset account can already be switched in. Then:

| Step | Counts as |
|---|---|
| Joint everyday → Loan holding | Rule 1: nothing. It is money moving inside the budget |
| Loan holding → Home loan | Rule 3: spending of the envelope that names **Home loan**, on the day it is paid |
| A bill paid from Bills holding | Rule 5: spending of the envelope that names its category, and it is in "what is due" |

Each dollar counts once, for its final purpose. Its balance joins the budget's cash, and "Held" already keeps set aside money
out of safe to spend. An account one person owns goes to that person's budget; a household loan paid from it is then
[for the household](2026-12-26-shared-spending-design.md).

**What must change:**

1. **Say it on the account:** "Money passes through this account. Count it in the budget" replaces the bare switch, with the
   two tables above in a sentence each.
2. **Show what moves before saving.** Switching in applies to the budget's whole history, as sorting an old transaction does.
   The form previews it: which envelopes gain and lose, and that an envelope naming the account will see nothing more, with a
   link to name the loan or the bills' categories instead.
3. **Notice them.** An account outside the budgets that, over 13 weeks, got at least 80% of its money from budget accounts and
   passed at least half of it on is offered on This week and `/flow`: "Money passes through Bills holding. Count it in the
   Joint budget so each dollar counts where it ends?" Dismissing it is kept as the choice to leave the account out.
4. **Cover, account by account** (below). Safe to spend pools a budget's accounts, so a holding account can run dry while the
   everyday account has plenty.
5. **Forecast.** It already moves recurring transfers in order and pays a loan from the account its terms name, so the terms
   should name the holding account, and the loan's page offers that when its repayments come from one. A test in the first
   slice pins that a loan paid two steps from the pay is money out once.

## The usual route, and when it isn't followed

**The usual route is the recurring transfers,** which Prospera already suggests from linked transfers between a pair of
accounts: "each of Sam's pays: $4,200.00 to Joint everyday, $650.00 to Car pot". Nothing new is entered. `/flow` can show
"Planned" beside "What happened": the same picture drawn from the period's occurrences, and a band that was due and wasn't
seen is an outline with "Planned $650.00. Not seen", using the Due, Late and Missed states as they are.

**Will each holding account cover what is due from it?** For each budget account that has recurring money due out of it:

```
Lowest = min over each day to its next top-up (35 days when none is planned) of
         balance today + recurring in so far − recurring out so far, late ones counting today
```

Below zero is a notice on This week, the account's page and `/flow`: "Bills holding is $364.41 short for Home insurance on 14
Jan. Its next top-up is 15 Jan." It is the same schedule safe to spend uses, read for one account, and is an estimate.

**Not in the first slice.** The picture of what happened comes first; this needs holding accounts counted in the budget.

## Contract, and where it lives

- **Navigation.** "Money flow" in `AppPages`, after Transactions; under More on a phone. An account's page links to it with
  that account picked out, and so does a payment in shared spending.
- **Contract.** `FlowService.GetFlow`: a period and whose; answers the accounts (started, in, out, ended), the movements
  between them and to the ends, what was netted off as loops, what is unlinked, and the planned route. `BudgetService` gains
  the cover notices and the pass-through offers. Nothing is stored and there is **no migration**: `Flows/MoneyFlow` is pure
  arithmetic over transactions, and dismissing an offer is stored as the existing choice to leave that account out.
- **Search.** "flow", "where does my pay go", "holding" and an account's name with "flow" find the page (`SearchPlaces`).
- **Excel.** `/export/flow`: a sheet of accounts with a check column that is always nil, and a sheet of movements (from, to,
  amount, how many, planned). Values only.
- **Assistant access** (on `assistant-access`). One read, `get_money_flow`: accounts by name, with totals and movements for at
  most 12 months. No transactions, descriptions or account numbers.
- **Privacy.** No amounts or names in logs. The picture's text is escaped like any other; nothing typed reaches an attribute unescaped.

## Demo data

Invented, for the last six months of a new load (`extend` starts them today, and `catch-up` carries them on):

| Account | Kind, owners | Route |
|---|---|---|
| Loan holding | Savings, 50/50, Harbour Bank | $3,300.00 from Joint everyday on the 28th; the home loan takes it on the 1st. Counted in the Joint budget |
| Bills holding | Savings, 50/50, Harbour Bank | $1,900.00 a month from Joint everyday; pays rates, registration, insurance and energy. **Left outside the budgets**, so the offer shows |
| Car pot | Savings, Sam, Wattle Mutual | $650.00 from Sam everyday on the 15th; the car loan takes $600.00 on the 20th and the rest builds for the service. Counted in Sam's budget |

One month Sam's top-up to Car pot is missing, so the pot can't cover the loan and the notice shows. $200.00 goes from Joint
everyday to Rainy day and back within a week, for the loop. Aubrey's last contribution leaves on the last day of the month
and arrives on the 2nd.

## Slices

1. **What happened.** `/flow` for a month and a pay cycle, household: the table, the phone cards, the picture, the awkward
   shapes, the demo accounts. Worth having alone.
2. **Holding accounts count for what they pay.** The wording, the preview, the offer, the loan terms' paying account.
3. **Planned, and cover.** The usual route beside what happened; "not seen"; the cover notice.
4. **The rest.** Quarter and year, one person's view, Excel, search, assistant access.

## Testing

- **Unit:** every account balances for random households; loops removed leave every account balanced and no loop; a transfer
  across the period's end; small flows gathered; column order; the worked example to the cent; the cover figure.
- **Integration:** a holding account outside and inside the budget gives the two tables above; a loan paid two steps from the
  pay is counted once by the budget and by the forecast.
- **End to end:** the page at 390 px and on a desktop, in `PageCheckTests`; the tooltip by mouse, finger and keyboard;
  following the links down the phone cards; without scripts.

## As built

Slice 1: `/flow` for a month or a pay cycle, for the household. Where it departs from the design above, and why:

| Design | Built | Why |
|---|---|---|
| Incomes named after the pay ("Sam's pay") | By category: "Salary", "Rent received" | Every income has a category or is "not sorted yet". Only some are a recurring item |
| "Left in Sam everyday" is a band to the ends | A short hatched stub beside the box, which says "Left $143.34" or "Drew $516.20" | With seven accounts the long bands crossed everything and said nothing the box doesn't |
| A loan or savings account that only received is a box like any other | It is among the ends: "Rainy day, $600.00 left there", "Home loan, $3,300.00 repaid" | That is where the money ended |
| Bands under 1% leaving a box are drawn as one | Every band leaving a box has a line of its own for its amount. Instead, places are made one when there are too many: over 7 kinds of spending, 9 accounts that only received, 7 sources | A thin band is still named, and the picture stays a readable height |
| A box shows what the table shows | A box has the amounts one way only, without what went round and came back | Otherwise the bands into it wouldn't add up to its figure. What was left out is listed under the picture |
| The table's rows open to their movements | A table of accounts, whose names lead to one card for each account. The cards are on every screen, and the only view on a phone | One piece of markup for the movements, nothing to open, and the same links everywhere |
| The picture from 900 px | From 44rem of its own width; with ways back in it, from what it needs, 60 to 71rem. Otherwise from top to bottom | As the other charts: it fits where it is put, not the window. How small its letters get is under "Net or both ways" |
| `data-` attributes shared with `chart-tooltips` | A native `<title>` in the same words, "A to B: $3,300.00, 1 transfer, 28 Nov" | The script that came with `chart-tooltips` reads points on an axis, which this has none of. It can take the titles over |
| On a phone the cards follow each other from the top | First the whole route as a short indented list: each account after all that paid into it, with what it passed on or spent, leading to its card | Twelve full cards were a long way to scroll before the route could be seen |
| Every account has a card | One that only received money (a loan repaid, savings left alone) is one line that opens to the same table | There is one figure to say of it |
| A screen reader gets the table | The picture is `aria-hidden` and its links are out of the tab order | Everything in it is in the cards, in order, as links |
| Demo accounts in the household's own route | Four new accounts for a van, six months in the household's first year, closed at the end | Putting a holding account between the everyday accounts and the loans changes balances, linked transfers and budgets that a loaded household has. See [the demo data](2026-12-26-demo-data-design.md) |

Also decided:

- **Balancing.** Started with + in = out + interest charged inside + ended with. Only loans have the charge.
- **Any recurring income can be the pay** but interest that is nobody's, whether or not someone said whose it is. With none, the page says how to add one.
- **When a pay cycle starts** is found from the bank's transactions that match the income, not from its schedule, which often
  begins after them. The present cycle runs to today. If none had arrived by the day asked for, the page shows the month and says so.
- **The sentence at the top** counts only what is sorted as from or to outside. What isn't sorted yet is said apart, because it may be a transfer.
- **Credit cards.** What is bought on a card is spending on the day it is bought. Paying the card is a transfer, one payment
  for however many purchases. The page says so, a card's table has "Bought on the card" and "Paid to the card", and the band
  says "1 card payment".
- **The picture's columns** each have their money about the middle of its height. Moving a whole column crosses nothing.
- **A card or loan** says "Owing +$70.52" where another account says "Left" or "Drew".
- **Known limit:** money into an account that was sorted under a spending category reads "Back from Other", as a refund does. A
  loan's repayment sorted that way, from an account Prospera doesn't have, reads the same.
- **Search** finds the page already ("flow", "where does my pay go", "holding"). The rest of slice 4 waits.

Slice 2: holding accounts count for what they pay. Each account that can be in a budget has a page,
`/week/settings/accounts/{id}`, with how it counts now, how it would, every figure that changes, and the button.

| Design | Built | Why |
|---|---|---|
| The account's page has the words in place of the switch | It says which budget counts the account and links to the page above. Budget settings link there too | The preview needs room, and is only worked out when asked for |
| The preview lists the envelopes that gain and lose | Every figure that changes, in every budget: envelopes, "Not in an envelope" and contributions | One person's holding account, fed from the joint budget, changes both budgets |
| The offer is dismissed where it shows | The offer leads to the page, which has both answers | Leaving it out is for good, so what it means is read first |
| "Passed at least half of it on" | What goes back to an account in the budgets isn't passed on | Savings that are dipped into aren't a holding account |
| The demo has a holding account outside the budgets, for the offer | It doesn't. The van's accounts are closed | An open one would have to be fed from the household's accounts, which changes the budgets of one that is loaded already |

Also decided:

- **Several accounts are offered in one notice** for each budget. On `/flow` it is under the route, which comes first.
- **An account that gets its money from another holding account** is offered once that one is counted: only then does its money come from the budgets.
- **Leaving out an account that is out already** is stored in `budget_accounts` and is not in the history of changes, since nothing counts differently.
- **An envelope that names the account keeps it.** The page says that it will see no more, and links to it. It isn't changed for the person, who may want the loan or the bills there.
- **The loan's page** goes by the loan's own linked repayments of 13 weeks: the account that paid more than half. Without any, by its recurring repayment. It offers only when the terms name another.
- **Known limit:** the figures are totals since each budget started, so an old difference can outweigh a recent one.

Slice 3, the cover notice: accounts that won't hold enough for what is due from them.

| Design | Built | Why |
|---|---|---|
| For each budget account | For every open everyday, savings and offset account with transactions, in a budget or not | A holding account nobody has counted yet runs dry just the same |
| The first bill it is short for | Every bill from the day it runs dry to the day it is lowest, three by name and the rest as a number | The amount short is for all of them |
| Recurring money in counts on its day | Money in that is late, or was sent and hasn't arrived, isn't counted, and the notice says so. Money due in today counts from tomorrow | Safe to spend does the same. A missing top-up is when the notice matters most |

Also decided:

- **Its own arithmetic.** `AccountCover` is read by nothing else. Safe to spend takes a budget's accounts together, so it can't say that one is short while another has plenty.
- **This week shows its own budget's accounts**, `/flow` everyone's, and only for a period that isn't over. An account's page shows its own.
- **It opens to the sum**: what the account holds today, each payment counted, and what it is short by.
- **Old records are said.** When the account's transactions are older than usual, the notice says it may be wrong and links to the import.
- **An overdrawn account with nothing due out of it** before its top-up says nothing here: its balance says it.
- **Known limits:** only recurring items are counted, so spending from the account isn't. It looks as far as the next top-up, not at whether that top-up is enough for what follows.
  The demo household doesn't show it, for the reason it doesn't show the offer: its holding accounts are closed.

Slice 3, the planned route: `/flow?view=planned`, for the same months and pay cycles.

| Design | Built | Why |
|---|---|---|
| "Planned" beside "What happened" | A switch between them. What happened stays the first view | Settled for now: what happened matters first. Two pictures don't fit side by side |
| The usual route is the recurring transfers | Recurring pays and bills too | Without them the picture starts and ends nowhere |
| A band that was due and wasn't seen is an outline with "Planned $650.00. Not seen" | An outline in long dashes with "$650.00 not seen" beside it, and the full words in its `<title>`. One still to come is an outline in short dashes | A phone has no picture, so the words are in the list under it too |
| The accounts' cards and table | A list of each payment: what was paid, what was planned when that differs, and "Seen 16 Dec", "Not seen, 5 days late" or "Still to come". What wasn't seen is first, with "Fix" | A plan has nothing to balance, and each payment is what can be acted on |

Also decided:

- **A band of several payments** is an outline when any of them wasn't seen: "$1,300.00, 1 of 2 not seen".
- **A payment is in the period it was due in**, even when it was paid just outside. The pay a cycle goes by is in the one it arrived in, because the cycle starts that day.
- **A pay cycle that isn't over** is planned to the day before the next pay is due.
- **Skipped payments** are left out. "Missed" and "Late" both read "Not seen"; a transfer counts as seen once either account shows it, as on Bills and income.
- **Known limits:** everyday spending isn't in it, so an account it is spent from looks fuller than it will be. Nor is money that moves without a recurring item.

## One account (2026-12-28)

The same picture can be seen from one account's side: what came into it, and where that went.

`/flow?account=…`, chosen under "Account" beside "Period", or from the account's own page. `AccountPath` works it out from the same `MoneyFlow`, so nothing is
stored and every account still balances.

- **On the left** is what came into the account: its income, and each account that paid it. Those accounts are ends here, without what they did besides.
- **After it** is what it spent, by group, and each account it paid, followed on through every one its money reached.
- **An account on the way is whole:** all that left it, and "Other money into ..." for what came from elsewhere. Its money is mixed, so nothing is shared out or scaled, and a line under it says that not all of it was from the account followed, also when it only spent more than came in. A refund is where the money was spent, not money from elsewhere.
- **An account that as much came back from** isn't followed, and the page says so.
- **A card whose payments were all said to be for purchases** (`Transaction.SettledBy`) leads to exactly those, whenever they were bought. Of a purchase split between people, only the parts that the payer can have paid for count, by the rule that settles them (`PaymentSettler.CanPayFor`), and never more than was paid. What a payment has left over is "Not said what for". What was bought before the period is said in words.
- **Any other card** shows what it bought in the period, "whoever paid for it", with a line saying that a payment is often for what was bought before. The part that is known is said in words. A card is never drawn half one way and half the other.
- **Only "What happened" follows an account.** "By category" and "Planned" are always of every account: they say so, and keep the choice for the way back.
- **Transfers nobody has linked** are said for the household, as before: one of them may be why something is missing here.

## Periods that end today (2026-12-29)

A calendar month cuts through what belongs together, so the page opens on 5 weeks: long enough to hold everything that usually comes round.

| Period | Its days | In the address |
|---|---|---|
| **5 weeks** (the usual one) | The 35 that end today | `period=5-weeks&date=2026-12-29` |
| **A month to today** | From the day after the same date last month: 30 November to 29 December. Where last month has no such date, its last day | `period=to-date&date=…` |
| **28 days** | The 28 that end today | `period=28-days&date=…` |
| **From one pay to the next** | As before | `pay=…&date=…` |
| **Calendar month** | As before | `period=month&date=…` |

- **`date` is the last day** of the first three, so a link shows the same days tomorrow. An address with only a `date`, from before, is that calendar month.
- **A step is one whole period**, with no day left out and none twice, and none ends after today. Months to a date keep the day they began from: `day=31` goes
  with 28 February, so stepping back over it and on again returns to the same days (`FlowDates.UpTo`, `day_of_month`).
- **Each person's own.** The page is a way of looking, so there is no value for the home (`ProsperaSettings.FlowOpens`). A choice in the menu is posted to
  `/flow/period` and kept in a cookie for that screen, as "Show each person" is; a screen without one goes by the person's own setting. Only the kind is kept.
  Opening an address, a step and a page fetched ahead keep nothing. A pay is kept in the same cookie by its item's id. Once it has ended, is gone or is no
  pay any more (`FlowPay.past`), the page opens as if none had been chosen, and says nothing of it. In the menu such a pay is
  a link and not a button: it can be looked at, and what was remembered stays, for the switcher too.
- **Coming back from another part** shows the period that ends that day. Foyer's switcher keeps each part's last address, and links here have dates, so while a
  period isn't over the page says which address to keep instead, without them: `data-remember`, for any part's page. `js/foyer.js` uses it only when it
  is of the same part, on Foyer's own origin.
- **The menu sends no date** for a period that isn't over: the page may have been open since yesterday. Then it ends on the day it is by now.
- **Links from elsewhere.** "December so far" on Home goes to the calendar month, whose figures it shows. An account's page goes to the period this page opens on
  when that is sure to have the account's latest transaction in it, otherwise to that transaction's month.
- **By category** compares with the period before, of the same length, by its dates. A pay cycle still has nothing beside it.
- **Planned** is the coming period of the same length, from today. A step back from it ends yesterday, so what is late is there. Calendar months and pays are as before.
- A period can hold a monthly pay twice, or not at all. That is what happened, and only the "i" says so.

## Net or both ways (2026-12-29)

What goes round is left out of the picture, so nobody sees that $1,000.00 of the $1,080.00 put into savings came out again. A switch beside the period has
**Net**, as before and to begin with, and **Both ways**, where what came back is a lane of its own beside what went.

- **Two lanes.** A way back is an outline with arrowheads all along it; what goes the usual way has one where it arrives. So the direction needs neither
  colour nor the words. Its amount says "back". A circle through three or more is closed by its last step, and the tooltip names the circle.
- **Which of the two is back** is what goes against the net between them; where nothing is left over, what goes against the way from where money comes in.
- **A box shows what the table shows**, to the cent, circles and refunds included.
- **Refunds stay net in both.** They are less spent, not money that went to a shop and back. A box with some says so in its tooltip, since its bands come to less.
- **Accounts drawn as one** have a lane each way: all that went to any of them, and all that any of them sent. What moved among them is in neither, nor in the
  box's figures, and the tooltips say so.
- **On a phone** a way back past other accounts runs down the outer edge, and rows are ordered so that lanes seldom cross. There is no room beside a lane for its
  amount, so the box it leaves says "$1,000.00 back": a line for each when it goes back to two, and the sum when to more.
- **How tall it is** goes by the largest column, as in Net: a very large sum that went round makes everything else thinner, never the picture taller.
- **How small the letters get.** Both ways, never under 12 pixels from left to right. Net is from left to right from 44rem, as it always was, with letters of 11 at least; where its
  card has less room than that takes, the picture scrolls inside it. From top to bottom they are 12 on a phone 360 across, and smaller only on a narrower one. With many accounts in a row the boxes and gaps are made as narrow as their words ("All of it went on" goes first), and then the box says
  "$2,350.00 back" in place of the lane, as on a phone. With ways back it is shown from left to right only where all of its width fits, and otherwise from top to bottom.
- **Net says what it leaves out**, under the circles: "The picture leaves out the $1,400.00 that went round. Both ways shows it", and the words Both ways are the switch.
- **One account** works the same, and doesn't say what it isn't followed into, as that is drawn. Another account that isn't followed has a lane each way at the edge, and no box, as only what passed between them is known.
- **Planned** has the switch too, by the same code. By category has no accounts to go between, so it has none.
- **The table** says both ways in either view: "$1,000.00 came back" where it went, "$1,080.00 went the other way" where it came from.
- **Each person's own** (`ProsperaSettings.FlowWays`), kept as the period is: a post to `/flow/ways` and a cookie for the screen. No address chooses it.
- **From an account to itself** nothing is drawn, in either.

## For the owner to decide

1. **Whether "Planned" should be the page's first view.** For now what happened is.
2. **Whether a holding account one person owns, that pays household bills, should belong to the joint budget outright** rather
   than to that person's with its payments counted for the household.
