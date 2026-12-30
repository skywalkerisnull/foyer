# Demo data

**Date:** 2026-12-26. **Parent:** [overall design](2026-12-25-prospera-design.md).

Lines marked **(decided)** were decided at design time, and any can be changed.

## Outcome

One command fills an empty Prospera that uses the mock sign-in, on this machine or the owner's test deployment, with a believable, fully invented household: about 18 months of history ending today,
every kind of account, budgets, recurring items and scenarios. It is there so the owner can see every page with real-looking
figures and graphs. Every person other than those already present, every bank, merchant and figure is invented.

## The tool: `tools/Prospera.DemoData`

A console program beside the solution. It references `Prospera.Contracts` for the message types and nothing else of Prospera.

```
dotnet run --project tools/Prospera.DemoData -- load   [--server http://localhost:8093] [--authority http://localhost:8092/prospera]
                                                       --as NAME [--yes] [--seed 20261225] [--today 2026-12-25] [--out demo-import]
dotnet run --project tools/Prospera.DemoData -- extend  [--server ...] [--authority ...] --as NAME [--yes]
dotnet run --project tools/Prospera.DemoData -- catch-up [--server ...] [--authority ...] --as NAME [--yes]
dotnet run --project tools/Prospera.DemoData -- plan    (prints what it would create; calls nothing)
```

### It only uses the public API

- Everything is created through `/v1` with a bearer token, exactly as any client would. **The app gains no endpoint, flag,
  role or configuration for this.** The tool never touches the database.
- The token comes from the mock sign-in's token endpoint, for the sign-in name given by `--as`, as the tests get theirs.
- Because it is an ordinary member, the change record shows the demo data as made by that person. That is correct and stays.

### When it refuses

It checks all of these before it writes anything, and stops with one plain sentence saying which failed:

1. **Not the mock provider.** Proved by what it does, not by its host name, because the owner's test deployment has its mock
   sign-in on an ordinary one. All of these must hold, and there is no override:
   - The discovery document's issuer is exactly the authority given, and its token endpoint is on the same host.
   - The token endpoint gives a token to a client with a name and a secret made up that moment. No real provider does.
   - The server accepts that token at `GET /v1/me`, and says it belongs to nobody. A server on Entra ID or any other real
     provider refuses it, so the tool cannot write to one even if pointed at it.
   - Any address that isn't `localhost` or a loopback address uses https. Redirects are never followed.
2. **The sign-in has no person.** `GET /v1/me` must return a person. The tool does not link sign-ins; the owner signs in once
   in the browser first.
3. **Accounts already exist.** `load` stops if `GET /v1/accounts?include_closed=true` returns anything.
4. **More than two people.** The demo household is two people.
5. **A server elsewhere, without `--yes`.** The tool prints the server's address and the person's name first. Writing to a
   server that isn't on this machine needs `--yes`; without it, the tool makes every other check and stops.

It also stops before writing when `--today` is after the server's date (Prospera refuses future dates), when a category it uses
is archived, and when another file is already where the bank file goes.

It never deletes or overwrites anything, and has no command that does. To start again, the owner empties the local database
themselves (the Aspire volume `prospera-dev-pg`).

**If a load stops half-way** (the network fails, say) the tool says which steps finished and that a fresh, empty database is
needed. It can't go on from there, and nothing it loaded is taken out.

### Stages

The budget and forecast are still being built, so the tool loads in stages and each can arrive later.

| Stage | Needs | Runs when |
|---|---|---|
| 1. History | Release 1 | `load`: no accounts exist |
| 2. Budget | `BudgetService`, `RecurringService` | `load`, or `extend` when the demo accounts are found by name and no envelope exists. Recurring items may exist |
| 3. Forecast details | `ForecastService` | `load`, or `extend` always: each detail is entered only where there is none |
| 4. What-ifs | `ScenarioService` | `load`, or `extend` always: one that has the name of an existing scenario is left alone |
| 5. Goals | `GoalService` | `load`, or `extend` always: one that has the name of an existing goal is left alone |
| 6. Shares | `ShareService` | `load`, or `extend` when "Index funds" has no entries and nothing else is held: see [the shares design](2026-12-26-stocks-design.md#as-built) |
| 7. Two old loans | `LoanInterestService` | `load`, or `extend`: each when no account, open or closed, is called "Old car loan" or "Old renovation loan" |
| 8. Holding accounts | `FlowService` | `load`, or `extend` when no account, open or closed, has one of its four names |
| 9. Reconciliations | `ReconciliationService` | `load`, or `extend` when nothing has been reconciled: the joint account to the month before last, and last month under way, out by one ticked transaction |

`load` runs every stage the server offers and says which it skipped. `extend` adds the missing later stages to a household
the tool loaded earlier, each by itself. The budget is skipped, and nothing in it changed, when any envelope exists. Recurring items
and forecast details someone entered stay as they are and only the missing ones are added. Every check of every stage is made
before the first of them writes, and `extend` says what it added, what it left alone and what it left out.

`extend` works on a household the owner has been using since it was loaded, perhaps for days:

- It finds the demo accounts by name, and before writing stops with one message naming every one that is missing, renamed or
  closed. **The names of the accounts, categories and rules of stage 1 are therefore fixed.**
- It goes by the server's date, not the load's, and adds no history but the two old loans'. So it takes no `--today`, `--seed` or `--out`.
- It also stops, naming each, when a category it needs is missing, renamed or archived, when the everyday accounts' owners have
  changed, and when a budget no longer has the accounts it started with. A category moved to another group is still found.
- Prospera makes the empty budgets the first time anyone asks for them. `extend` asks only after every other check, `--yes`
  included, so an interrupted run can leave empty budgets behind, as opening the budget page does.
- An item is **already there** when it is on the same account, of the same kind, and its text would find the same transactions. For
  a transfer, the same two accounts are enough, either way round. It is left alone, and the tool says which ones were.
- If it stops half-way before the first envelope, it can be run again. After that the budget is skipped, and it says to add
  the rest by hand.
- It expects nothing else to be as it was: balances, categories, transfers and the draft may all have changed.

### Catching up

Nothing new is ever imported into an invented household, so after a few days its pay is late and safe to spend falls.
`catch-up` adds what the household would have done since, up to the server's today, with the same proofs and refusals as
`extend`. It finds the household by the same names; a loan, card or savings account closed since is passed over.

- **Which days.** For each account, those after its latest transaction, whoever added it. The days of a bank file still
  waiting on the import page are left to that file. A last transaction entered by hand can leave earlier days without
  anything, and the tool says so. A year is the most it makes up.
- **What is due** comes from the recurring items as they are: their amounts, dates and accounts now, and not what is ended,
  skipped or paid already. Each is worded as the bank worded its last payment. A transfer has both sides on one day, up to
  six days late when the other account has later transactions; otherwise it is left out, and the tool says so. So is
  anything to do with an account the tool didn't make.
- **Interest** is worked out from the balances and the terms entered, by the forecast's rule. The unit loan's payment is what
  was charged. The card is paid what it owed the night before.
- **Everyday spending** depends only on the date, so catching up daily or all at once comes to the same transactions.
- **How.** One bank file for each account, through the import API. Every preview is checked before the first is confirmed,
  and the files are discarded if one is wrong. What the owner's rules don't know gets the category that shop had last time.
- **Left for the owner** in each fortnight: two shops no rule knows. Regular transfers are linked by Prospera itself as
  the files come in, and the tool links the rest.
- Run again on the same day, it adds nothing. If it stops half-way, it says which files to undo first.

Values (homes, super, the car), share buys and prices are not added: they show as old, as they would.

### Deterministic

- All variation comes from one generator, SplitMix64, written in the tool and seeded by `--seed`. `System.Random` is not used:
  its sequence is not promised across .NET versions.
- The same seed and the same `--today` give the same transactions, to the cent and the day. Ids differ; they are the server's.
- `--today` defaults to today in `Australia/Sydney`. History starts on the first day of the month 18 months earlier
  (1 June 2025 for 25 December 2026).
- Any day can be today. Bills, tax refunds and December follow the calendar. What happens once (the trips, repairs, the rate cut,
  valuations) is so many months after the start; the dates below are for 25 December 2026. The pay rise is on the last 1 July.

## The household

**People.** The tool uses the people already there. The first is the one signed in ("Aubrey" below). **If
there is only one person it adds a second, "Sam"** ("Robin" if the first is a Sam), without a sign-in; if there are two it uses both and adds nobody. Below,
"Aubrey" and "Sam" stand for the first and second person whatever their names.

**Institutions** are invented: Harbour Bank, Wattle Mutual, Banksia Super, Kestrel Super, Tallow Street Invest.

### Accounts

| Account | Kind | Owners | Opening, 1 Jun 2025 | Notes |
|---|---|---|---:|---|
| Joint everyday | Transaction | 50/50 | $3,850.00 | Harbour Bank, ending 4821. Shared costs |
| Aubrey everyday | Transaction | Aubrey | $2,140.00 | Harbour Bank, ending 1178 |
| Sam everyday | Transaction | Sam | $1,620.00 | Wattle Mutual, ending 5530 |
| Rainy day | Savings | 50/50 | $9,200.00 | Harbour Bank. $200 a month in; interest monthly |
| Rewards card | Credit card | 50/50 | −$1,480.00 | Harbour Bank, ending 9002. Paid in full from Joint everyday on the 14th |
| Home loan | Mortgage, from transactions | 50/50 | −$512,400.00 | Principal and interest, 6.09% then 5.84% from 1 Mar 2026, term to 1 Jun 2052. $3,300.00 on the 1st (the minimum is $3,226.16) |
| Home offset | Offset | 50/50 | $31,500.00 | $1,000 a month in from the second month; no interest of its own |
| Home | Property, values | 50/50 | | $905,000 at 1 Jun 2025; $930,000 at 14 Feb 2026; **$948,000 at 1 Sep 2026 (stale)** |
| Unit, 4/18 Carrow Street | Property, values | 50/50 | | $520,000 at 1 Jun 2025; **$535,000 at 15 Jun 2026 (stale)**. The investment property |
| Unit loan | Mortgage, from transactions | 50/50 | −$416,000.00 | Interest only to 1 Jul 2028, 6.40% then 6.15% from 1 Mar 2026, term to 1 Jul 2053. Interest paid from Joint everyday on the 1st |
| Sam's car | Vehicle, values | Sam | | $31,000 at 1 Jun 2025; $27,500 at 1 Jul 2026 |
| Car loan | Car loan, from transactions | Sam | −$24,600.00 | 7.49%, term to 1 Jun 2029. $600.00 on the 15th from Sam everyday (the minimum is $594.69) |
| Aubrey's super | Super, values | Aubrey | | Banksia Super. A value each quarter end, from $148,300; the latest 30 Sep 2026 |
| Sam's super | Super, values | Sam | | Kestrel Super. From $96,750; **the latest 30 Jun 2026 (stale)** |
| Index funds | Shares, values until the shares stage, then what it holds | Aubrey | | Tallow Street Invest. $42,000 at 1 Jun 2025; $500 a month bought; **the latest value 20 Aug 2026 (stale)** |

Loan interest is charged monthly on the 1st by the forecast's own rule (daily on the balance less the offset, 365 days), so
the forecast continues smoothly from the history. With these figures the home loan is about $494,700 owing and the offset
about $49,500 on 25 December 2026.

### Money in

| What | Into | When | Amount |
|---|---|---|---|
| Aubrey's pay, "HALCYON SYSTEMS PAYROLL" | Aubrey everyday | Fortnightly, Thursdays | $3,380.20; $3,450.77 from July 2026 ($118,000 a year) |
| Sam's pay, "NORTHSHORE HEALTH SALARY" | Sam everyday | Monthly, the 15th (the Friday before on a weekend) | $5,905.40; $6,003.34 from July 2026 ($92,000 a year) |
| Rent, "BRAY AND LOWE RENT 4/18 CARROW" | Joint everyday | Monthly, about the 3rd | $560 a week less a 7.7% fee: $2,239.81; two weeks' vacancy in January 2026 halves that payment |
| Savings interest | Rainy day | Month end | 4.60% a year on the daily balance |
| Tax refunds | Each everyday account | August 2025 and August 2026 | $1,180 to $2,460 each |
| Dividends | Aubrey everyday | March and September | About $640 each |

### Money out

| Group | Detail |
|---|---|
| Contributions | Aubrey $2,300 each payday and Sam $4,200 each month (arriving the next day) to Joint everyday. These are the planned transfers. When Joint everyday would close under $700, more is moved in from Aubrey everyday, or from Rainy day |
| Loans | Home loan, unit loan interest, car loan, as above |
| Unit costs, from Joint | Council rates $520 quarterly; strata $1,150 quarterly; water $210 quarterly; landlord insurance $480 each March; a $1,260 hot water repair in October 2025 |
| Home bills, from Joint | Council rates $610 quarterly; electricity and gas quarterly, $410 to $640 with the season; water $240 to $310 quarterly; internet $89 monthly; two mobiles $45 monthly each; home insurance $2,150 each January; health insurance $368 monthly; car insurance $1,380 each May; registration $890 each November; streaming $16.99 and $13.99 monthly |
| Groceries | Two or three shops a week on the Rewards card, $55 to $190, at three invented supermarkets; about $285 a week |
| Other weekly | Fuel $60 to $95 every 8 to 12 days; eating out and coffee, 3 to 6 a week from $4.80 to $140; chemist; hardware; public transport top-ups of $40 |
| Personal, each | Gym $34.95 fortnightly; lunches, clothing, hobbies and gifts from their own everyday account; cash out $100 now and then |
| Holidays | A week away in September 2025 (flights $1,240 in June, stay $1,890, spending away) and ten days in April 2026 (about $5,200 in all), on the card and from Joint |
| Irregular | A dentist bill of $640; car service $485 and tyres $920; a new fridge $1,699; Christmas spending in both Decembers; vet $310; a wedding gift; a parking fine |
| Savings | $200 a month Joint to Rainy day; $1,000 a month Joint to Home offset; $500 a month Aubrey to Index funds (marked as a transfer to that account) |

About 2,600 transactions in all. Roughly $15,000 to $18,700 a month comes in and $10,000 to $13,000 goes out before savings.

### Deliberately untidy

| What | How |
|---|---|
| Uncategorised | Rules cover the regular merchants. About 30 rows (20 to 50) from the last six weeks are left without a category, from merchants no rule knows, plus cash withdrawals. Older ones were categorised by hand |
| A possible duplicate to import | A manual entry "Plumber, blocked drain" for −$285.00 four days ago on Joint everyday. The file `joint-everyday-latest.csv` holds "TAP DOCTOR PLUMBING" for −$285.00 two days ago, three rows that were already imported, and six new rows: the bills of the last three days, topped up with small purchases. The tool **uploads it as a draft and stops**, and also writes it to `--out`, so the owner sees the preview with all three states and decides |
| Unconfirmed transfers | The last fortnight's contributions and the latest card repayment are left as suggestions. One pair is ambiguous: two $200.00 movements two days apart |
| Stale valuations | Marked above: older than 90 days |
| A statement that does not match | The last but one quarter-end balance on Sam everyday is recorded $20.00 out, to show the check |
| A closed account | "Old saver", Wattle Mutual, closed in August 2025 after its balance moved to Rainy day |

### Budget (stage 2)

Budgets start on the Monday of the week eight weeks before today's.

| Budget | Envelopes (weekly) |
|---|---|
| Joint | Spending: Groceries $290, Eating out $120, Fuel and transport $85, Household $60. Set aside: Home loan (names the Home loan; $762), Unit (names the Unit loan and its costs; $655), Bills (rates, insurance and subscriptions; $105), Utilities (energy, water, internet and phones; $105), Car costs ($55), Health ($100), Holidays ($120) |
| Aubrey | Spending: Everyday $130, Clothing $35. Set aside: Fitness $18, Investing (names Index funds; $116), New kitchen ($250) |
| Sam | Spending: Everyday $130, Clothing $35. Set aside: Fitness $18, Car loan (names the Car loan; $139), Next car ($100) |

- Recurring items for every pay, contribution, loan repayment, savings transfer, bill and gym above, each at its latest real amount.
  Two likely ones are **left for Prospera to suggest**: the streaming subscriptions.
- Rainy day and offset savings are in no envelope: they show as not in one.
- **Opening amounts are worked out from what was really spent since the budgets started**, so the page is right whenever it is run
  and whatever has been changed by hand:
  - A spending envelope ends today a little above nothing. Its weekly amount is lowered, to no less than 60%, where less is spent.
  - A set aside envelope never went below nothing on the way, and keeps up with its bills for the next year.
- New kitchen and Next car hold the pay that built up in each person's everyday account. They are added last, opening with what
  leaves about $850 safe to spend in that budget; without them it would show their whole savings. One is left out when there
  isn't enough. So stage 2 needs a Prospera with safe to spend, and refuses an older one.
- Joint has about $2,300 safe to spend on 25 December 2026. When `extend` is run several weeks after the last imported
  transaction, Joint shows a negative figure: the pay and bills since then were never recorded, and the tool adds no history.
- Eating out is over today by about $35, and $25 was moved from Groceries to Household this week, so the page shows both states.
- Bills is short by $230 to $240 for January's home insurance, when that is due within 70 days. Later in the year nothing is short.

### Forecast (stage 3)

- **Terms** for every loan, the card and the savings account, from the same figures the history was made with. Before they are
  entered, the latest interest each loan was charged is worked out again from its balances; more than 2% out, and `extend`
  refuses. The card is paid in full on the 14th as it stood on the 13th. The car loan is fixed to its end.
- **Growth** near what each has done: Home 3.5%, the unit 2.75%, the car -11%, Index funds 4% with 2.5% paid to the first person's
  account. Super goes by the assumptions.
- **Pay details** for both pays: what is entered as after tax is the recurring item's own amount. One that has been changed by
  more than 5% is left out, because its pay before tax isn't known.
- **Rental details** for the unit: its loan, rent and costs, capital works $5,200 a year, losses reduce other income (it was
  bought before 12 May 2026). $1,450 of deductions a year for the first person.
- **Assumptions** stay at the defaults, except that tax is settled on 19 August, when the household's refunds have come.
- **Two new recurring transfers to Joint everyday**, $400 a month from the first person and $200 from the second. The planned
  contributions fall about $400 a month short of the envelopes and the $1,200 that goes to savings and the offset. In the history
  the first person covered that by sending more whenever the account ran low; a forecast moves nothing by itself. They are left
  out when there is a second transfer already, or when the contribution has been changed.

### What-ifs (stage 4)

They start on the first of a month, so many months after today's. Each names the household's own accounts and items. One is left
out, and the tool says so, when what it is about isn't there.

| What-if | From | Changes |
|---|---|---|
| Spend less, pay off the home loan | 2 months | Eating out to 60%, Groceries to 85% and Holidays to 75%, and the monthly repayment up by four weeks of what that saves (about $470). Paying more without spending less changes nothing, because the money would otherwise sit in the offset |
| Rates up 1% | 3 months | Variable loans and savings +1.00. The car loan is fixed |
| Sam takes six months off | 3 months | No pay and no contributions for six months; the same amount comes out of the home offset each month instead |
| A newer car for Sam | 6 months | $42,000, $7,000 deposit from Rainy day, 8.50% over 60 months, paid from Sam everyday, losing 15% a year. The present car is kept: a sale can't be forecast yet |

After adding them the tool compares each with the baseline over five years, prints the differences, and reports any change the
forecast had to leave out as a failure.

### Old car loan (stage 7)

A closed loan with two mistakes for the interest check to find. $12,000 from Tidewater Finance on the household's first day, 8.99% and
7.99% from three months later. Interest is charged on each 1st, $1,000 repaid on each 15th, and the rest a year after it began, when
it is closed. The fourth charge is still at 8.99%, $7.15 too much, and the ninth is $4.35 too much for no reason: $11.50 in all.

It belongs to the first person and was repaid from an account elsewhere that Prospera never had, so **only the loan's own side is
there** and no other account has a transaction for it. A loan isn't in any budget, so its repayments are nobody's spending. Balances
today, safe to spend, budgets, goals, the forecast and the what-ifs stay exactly as they were. Net worth in the past is lower by what
was owed: $11,000.00 at the first month's end down to $535.06 at the twelfth, and nothing from the day it closed.

### Old renovation loan (stage 7)

A closed loan whose offset began part-way. $24,000 at 6.99% from the same first day, $1,500 repaid on each 15th and the rest a year later.
"Old savings" has $6,000 in it all that time and became the loan's offset on the 14th of the sixth month. All twelve charges are right, and the
first six only because the account isn't taken off before that day. Like the car loan it is the first person's, stands by itself and changes
nothing from the day it closed. It is a loan of its own so that `extend` needn't change a charge or a link that is there.

### Holding accounts (stage 8)

Six months of weekend work with a van, for money flow to show, in the second half of the household's first year. The pay lands in
"Van work", goes to "Van loan holding" and "Van bills holding", and from there to "Van loan" and the van's bills. In the fourth month
$200.00 goes round and comes back, registration takes more from the bills than came in, and a top-up leaves on the last day and
arrives in the next month. Then the van is sold: the loan is paid out, and every account is empty and closed.

All four are new, of Tidewater Finance, and the first person's. **No account that was there before is touched**: a holding account
between the everyday accounts and the loans would change balances, linked transfers, budgets and the forecast of a household that is
already in use. So today's balances, safe to spend, budgets, goals and the forecast stay as they were. Net worth differs only at
the month ends while the van was there. The tool prints the address of the month to look at.

## Plausible and reconciled

The tool builds the whole history in memory first and checks it before anything is written. If a check fails it stops and
writes nothing.

- No everyday account goes below $150, and no savings or offset account below zero, on any day.
- The card never owes more than $6,000, and is cleared by each payment.
- Every transfer has two sides with equal and opposite amounts on dates no more than one day apart.
- Each loan's interest equals the forecast rule's figure for its balance, offset, rate and days.
- Totals by category in each month stay inside stated bands (groceries $1,000 to $1,450, for example).

After loading, it reads back and checks, and reports any difference as a failure:

- Each transaction account's balance equals the tool's own closing balance, to the cent.
- Each quarter-end statement balance it recorded shows no difference, apart from the one made wrong on purpose.
- Each import's preview said the file's balance column matched before it was confirmed. (Prospera gives no file balance when all
  the rows are on one day and cancel out; then only its own balance after the import is compared.)
- Household net worth from `GetNetWorth` equals the sum of the tool's balances and latest values.

History reaches the server as it would in life: one CSV per transaction account per quarter through the import API, with a
balance column, so imports, rules and the change record all look real. Manual entries, values, transfers, categories and rules
go through their own methods.

## Build

Four tasks, each small. D1 can start once release 1's import and transfer tasks are merged; D2 and D3 follow the budget and
forecast APIs. None changes the server.

| Task | Makes | Tests |
|---|---|---|
| D1 | The project, the refusals, SplitMix64, the in-memory household and its checks, stage 1, `plan` | Unit: the same seed gives the same first 20 transactions (literal list fixed when written, from `plan`); a different seed differs; every pre-check on its own; every plausibility check on days all over the calendar. Integration (real server and mock sign-in): `Loads_a_household_that_reads_back_as_meant` (balances, transfers and the draft's three states included), `Uses_both_people_when_there_are_two`, `Refuses_when_a_closed_account_exists_and_writes_nothing`, `Refuses_a_sign_in_without_a_person`, `Refuses_a_server_that_rejects_the_mock_token`, `Says_what_was_loaded_when_the_connection_fails_half_way` |
| D2 | Stage 2 and `extend` | Unit: the history pays every item on each date it is due; which items count as already there. Integration: `This_week_shows_an_overspent_envelope_a_move_and_a_bill_it_is_short_for`, `Days_later_it_adds_what_is_missing_to_a_household_changed_by_hand` (five days), and each refusal, writing nothing |
| D3 | Stage 3 | `The_forecast_carries_on_from_the_history`, `Refuses_when_a_loan_was_not_charged_its_rate_and_writes_nothing`, `Skips_the_budget_when_an_envelope_exists_even_an_archived_one`; what someone entered is left alone in the days later test |
| D4 | Stage 4 | `Each_what_if_changes_the_forecast_and_one_with_its_name_is_left_alone` |

The tool is not in the server's image and is never deployed; it runs from a checkout.
