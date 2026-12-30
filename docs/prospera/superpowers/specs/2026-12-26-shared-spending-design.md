# Shared spending: whose a purchase is, card payments, and settling up

**Date:** 2026-12-26. **Parent:** [the budget](2026-12-26-budget-design.md). **Beside it:** [money flow](2026-12-26-money-flow-design.md).
**Status:** slices 1 to 3 are built. The rest is design. [What the build does differently](#what-the-build-does-differently) is at the end.

Two people may share an everyday account and each have a card that is often used for the household. The transfer that pays such a card back must
count the spending once: not twice, and not never. One transfer may pay back several purchases, so the last 14 days' purchases are tried in
combination to find those that add up to it. When several combinations fit, a person chooses.

Lines marked **(decided)** were decided at design time, and any can be changed.

**Since 2026-12-29** a home can choose how far apart the two sides of a transfer can be, what is a fee, and how far back a card payment's purchases are looked for: `src/Modules/Prospera/ProsperaSettings.Planning.cs` has
each with its bounds. The figures below are the usual ones, which hold until somebody chooses otherwise.

## What is wrong today

Checked in `BudgetScheme`, `BudgetLines`, `TransferMatcher` and `NetWorthGrpcService.GetMoneyInOut`:

1. **A card payment counts as nothing only once its two sides are linked.** Until someone confirms the suggestion both sides are
   "Not yet sorted", and a side that was given a category is counted: as spending where it left, and as money back on the card.
2. **Linking needs one amount out, the same amount in, within three days, and a person's tap.** One payment for two cards, a
   payment in two parts, a surcharge, or a card whose file isn't imported yet finds no pair. A side whose other account has
   transactions of its own can't be marked at all (`MarkTransferToAccount` takes only accounts kept by values).
3. **A budget is chosen by who owns the account.** Household groceries on Sam's own card are Sam's spending. When Joint everyday
   pays that card, it is a contribution going back to Sam. Joint envelopes look under-spent, Sam's over-spent, and Joint's safe
   to spend doesn't know that money is already owed to a card. Making the card joint fixes it only when everything on it is
   household, and it changes whose debt it is.

The budget design ruled out a "count this as joint" switch "because it would make the two views disagree with the bank". This
design overturns that **(decided)** and removes the reason: each budget still agrees with its own accounts to the cent, because what
one budget's account paid for another is a line in both, and so is paying it back (see "Each budget still agrees with the bank").

## Outcome

- A purchase counts in the budget of whoever it was **for**, wherever it was paid. Household totals never change by that choice.
- Card payments are recognised without a tap when that is certain, and the budget says so plainly when they may be distorting it.
- A payment from Joint to a person's card for particular purchases finds those purchases and marks them household by itself,
  when only one set fits.
- One running figure for each person: "The household owes Sam $240.00", or the other way round.
- Nothing changes on the day it is released. Someone turns it on, from a Monday they choose, after seeing what would move.

**Not in it:** moving money (Prospera never pays anyone), splitting interest between household and personal debt on one card,
income that landed in the wrong person's account, more than one household.

## Whose a purchase is

On screen the word is **For**: "For: Household", "For: Sam". In the code and contract it is `for_budget_id`: the joint budget or a
person's. Everything that isn't income or a transfer between budget accounts has one. The first that says so decides:

| # | Says so | Set where | Example |
|---|---|---|---|
| 1 | The purchase itself, or one part of a split | One tap on the row; or a payment that settled it (below); or a rule | The one dinner on Sam's card that was a family birthday |
| 2 | Its category | Categories: "Counts for: whoever's account it is / Household / a person" | Groceries is always household; "Sam's hobbies" is always Sam's |
| 3 | Its account | The account's page: "What is bought here is usually for" | Sam's card: Sam. A card kept only for the house: Household |
| 4 | Nothing | | The budget that owns the account, as today |

- **The three kinds of card** need nothing more. *All household:* the account says Household. *All personal:* nothing is set.
  *Mixed:* the account says whichever is more common, the household's categories say Household, and the odd one is one tap.
- **One tap.** With shared spending on, each row on a budget account shows its For as a small button beside the category. On a
  person's account it switches between that person and Household; on a joint account it offers Household and each person. It is
  a plain form post that also works by htmx. Several ticked rows change together. A split's parts each have one.
- **A rule can say it too.** A category rule gains an optional For beside its category, so "HALCYON CAFE on Sam's card" is Sam's
  lunch from then on. Like a rule's category, a person's own choice is never replaced by it.
- **Learning is an offer, never silent (decided).** When someone has set the same For three times running for the same shop's words
  on the same account, and never the other way, the answer to the third says "Always count HALCYON CAFE on Sam's card for Sam?"
  One tap makes the rule. Nothing is remembered about an offer that is ignored; it is made again after the next such correction.
- **A payment is the best evidence.** A purchase that Joint paid a card for is household. See "A payment for particular purchases".
- **Income stays with its account.** So does a transfer between two budget accounts. Interest and fees are ordinary spending and
  go by the same four steps, which normally ends at the card's own setting: a card's interest is its owner's unless someone says
  otherwise. Prospera can't know which part of a debt earned the interest, and doesn't pretend to.
- **Before the start nothing has a For.** A purchase dated before shared spending's start (below) counts for its account's budget,
  whatever is set.

## How it counts

For a transaction, or a part of one, on a budget account of budget **A**, that is for budget **F**. The first rule that fits:

| # | It is | In F | In A, when A isn't F |
|---|---|---|---|
| 1 | A transfer between two budget accounts of one budget | Nothing | |
| 2 | A transfer between accounts of two budgets | **Paid back**, as far as one owes the other that way that day; the rest a **Contribution**, as today | The same, with the other sign |
| 3 | A transfer to or from an account outside every budget. What the account is usually for doesn't apply when the same people own both | Spending of the envelope that names that account, otherwise Not in an envelope | **Paid for** F |
| 4 | In an income category | Income, in A always | |
| 5 | In a spending category, each part of a split by itself | Spending of F's envelope that names the category, otherwise Not in an envelope. A refund reduces it | **Paid for** F. A refund reduces it |
| 6 | Without a category | Not yet sorted | **Paid for** F |
| 7 | What a transfer's two sides differ by (a surcharge) | As 5 or 6, by the category given to it | As 5 or 6 |

A line counts in F on its bank date, as now. In F it also shows as **Paid by** A, so that F's page can say where the money came
from. "Paid for", "Paid by" and "Paid back" are never spending and never a contribution.

### What one budget owes another

For each pair of budgets Prospera keeps one running figure. It is worked out, not stored (`Owing`, in `Budgets/`):

```
Owes(F → A, d) = what F owed A when shared spending started
               + Σ lines for F on A's accounts − Σ lines for A on F's accounts          (refunds reduce them)
               − Σ paid back by F to A + Σ paid back by A to F,                          all up to day d
```

Days are taken in order; within a day purchases come first, then transfers. A transfer from F's account to A's:

```
Paid back    = min(the transfer, what F owes A just before it)      (nothing when F owes A nothing)
Contribution = the rest, counted exactly as rule 2 counts it today
```

So Joint paying Sam's card pays back what the household owes Sam; anything more is Joint paying for Sam's own spending, which
is Sam having contributed that much less, as it is today. When Sam owes the household instead (a refund for household shopping
landed on his card, or he used the joint card for himself), his next transfer to Joint pays that back first and the rest is
his contribution. The figure is the true position between them on every day, whatever order things were imported in, because
nothing about it is stored.

### Everywhere it shows

| Place | What changes | What doesn't |
|---|---|---|
| Envelopes (`EnvelopeLedger`) | Spent, Left and every carry-over count the lines for the budget, from the start date | Weekly amounts, moves, day parts |
| Budget against actual | Three new lines between Contributions and the envelopes: "Paid by Sam's accounts", "Paid for Sam", "Paid back" | Planned figures. A contribution is still planned in full |
| Contributions | The part of a transfer that pays back is no longer a contribution | The occurrence is still Paid (`OccurrenceMatcher` matches transactions, not what they count as) |
| Not yet sorted | An unsorted purchase is listed in the budget it is for | It still isn't in any envelope |
| Safe to spend, both kinds | `Cash = Σ balances − what this budget owes others + what others owe it`. A due transfer to or from another budget counts only as far as it is more than what is owed today and what will be bought until it is due, so paying a card isn't taken off twice. The second part is an estimate: see "Decided while building" | The window, Held, the reserve for living costs |
| Keeping up, "Short by" | Follows Left | |
| Money in and out, household | Nothing | Each line is there once, as now |
| Money in and out, one person | A line for a person is wholly theirs. A line for the household on a person's own account is divided equally between the people **(decided)**, where today it is all the card owner's | Lines on joint accounts go by the account's shares, as now |
| Net worth, balances | Nothing. A card's debt is its owners'. The account page adds "of which the household owes $1,240.00" | |
| Goals on an account or debt | Nothing: they measure the bank's balance. A goal to clear Sam's card adds the same sentence | |
| Goals on an envelope, "Your plan" | Follow the envelope's Left | |
| Forecast | Each spending line still lands on the account its spending really uses. A card's payment is taken from the account its terms name, and on the same day what the household's lines put on it is moved from the joint budget's main account to that account. Today's owed figure is paid on the next due day. Without card terms the line is taken straight from the joint account, as a card without terms is today | Household money in, money out and net worth are the same to the cent. Only which account holds the cash moves |
| What if | A change to an envelope changes its line wherever that line lands. No new kind of change | Goals on envelopes stay as they are |
| Excel | This week gains the three lines. Transactions gains a "For" column and "Settled by". A new sheet, "Settling up", has the running figure line by line | Values only; nothing typed goes in a formula |

### Each budget still agrees with the bank

For any budget and any period:

```
Income + Contributions in − Contributions out − Spending (in and out of envelopes, and unsorted)
       + Paid by others − Paid for others ± Paid back      =  change in the balances of its accounts
```

And for the household: every line is spending in exactly one budget; Paid by and Paid for are the same amounts in two budgets
with opposite signs; so is Paid back; so is a contribution. **So household spending is the sum of the lines, whatever anyone
chooses for For.** Both identities are tests.

## Worked examples

The joint budget started on Monday 2 November 2026. Sam's card (Sam's alone) has its statement on the 28th and is due on the
14th. From 2 to 28 November it took:

| | For | Amount |
|---|---|---:|
| Groceries | Household, by the category | $820.00 |
| Fuel | Household, by the category | $260.00 |
| Eating out, two family dinners | Household, by a tap each | $160.00 |
| Hobbies | Sam, by the card | $255.00 |
| Lunches | Sam, by the card | $120.00 |
| **The bill** | | **$1,615.00** |

$1,240.00 is household and $375.00 is Sam's. Nothing else for the household went on the card before it was paid on Monday 14 December.

| Case | Joint spent | Sam spent | Household | Paid back | Sam's contribution | Household owes Sam after |
|---|---:|---:|---:|---:|---:|---:|
| Today's rules, Joint pays $1,615.00 | $0.00 | $1,615.00 | $1,615.00 | | $1,615.00 less | |
| **(a)** Joint pays it in full, $1,615.00 | $1,240.00 | $375.00 | $1,615.00 | $1,240.00 | $375.00 less | $0.00 |
| **(b)** Joint pays $1,000.00, Sam everyday $615.00 | $1,240.00 | $375.00 | $1,615.00 | $1,000.00 | unchanged | $240.00 |
| **(c)** Joint pays more, a round $2,000.00 | $1,240.00 | $375.00 | $1,615.00 | $1,240.00 | $760.00 less | $0.00 |
| **(d)** Read by month | Nov $1,240.00, Dec $0.00 | Nov $375.00 | $1,615.00 | Dec | | $1,240.00 on 30 Nov |
| **(e)** (a), then $60.00 of groceries refunded to the card on 18 Dec | $1,180.00 | $375.00 | $1,555.00 | $1,240.00 | $375.00 less | −$60.00: Sam owes the household |
| **(f)** (a), and the card charges $18.40 interest and a $9.00 late fee | $1,240.00 | $402.40 | $1,642.40 | $1,240.00 | $375.00 less | $0.00 |
| **(g)** (a), and Sam takes a $200.00 cash advance with a $6.00 fee | $1,240.00 | $581.00 | $1,821.00 | $1,240.00 | $375.00 less | $0.00 |
| **(h)** The bill also held $95.00 of groceries from 30 October; Joint pays $1,710.00 | $1,240.00 | $375.00 | $1,615.00 | $1,335.00 | $375.00 less | $0.00 |

- **(a)** is also Joint paying more than the household bought: the $375.00 is Sam's own spending, paid by Joint, and counts as
  Sam having contributed $3,825.00 of his $4,200.00 that month. The transfer's row says "$1,240.00 paid Sam back. $375.00 counts
  as less contributed by Sam."
- **(b)** Sam's own payment is a transfer inside his budget and counts as nothing. Joint's safe to spend stays $240.00 lower
  until it pays, and Sam's $240.00 higher.
- **(d)** The purchases are November's spending and the payment is nobody's spending in December. On 30 November Joint's
  accounts hold $5,000.00, so its cash counts as $3,760.00. Sam has $2,100.00 and owes $1,615.00 on the card, $485.00, which
  counts as $1,725.00. Together $5,485.00 both ways.
- **(e)** The refund reduces Groceries in Joint, where the purchase was. Sam's contribution of $4,200.00 on 15 January pays the
  $60.00 back first: $4,140.00 contributed. Under today's rules household spending would also be $1,555.00.
- **(f)** and **(g)** go by the card unless someone taps them over to Household; the total is the same either way. A cash
  advance is a purchase like any other, in whatever category it is given.
- **(h)** Nothing dated before the budget began is anyone's spending, as now. The $95.00 is in the figure only as what the
  household owed Sam on the day shared spending started, which the form that turns it on works out and offers. Left at nothing,
  the payment pays back $1,240.00 and takes $470.00 off Sam's contribution, $95.00 too much.

In every row "Household" is the same as under today's rules for the same events. Joint's side of (a) against the bank:
−$1,240.00 spent + $1,240.00 paid by Sam's card − $1,240.00 paid back − $375.00 contribution = −$1,615.00, which is what left
Joint everyday.

## Settling up

`/settle`, "Settling up", says for each person: **"The household owes Sam $240.00"** or "Sam owes the household $60.00", with the
lines behind it month by month (bought for the household on Sam's accounts, bought for Sam on joint accounts, paid back), each
opening its transactions. Overview and This week carry the sentence.

**When a card is due.** For a card with a statement day and due day (the forecast's card terms), This week's "what is due" and
the card's page say:

```
The bill           = what the card owed at the end of its statement day, less payments to it since
Household's part   = min(the bill, what the household owed that person at the end of the statement day, less paid back since)
```

"Sam's card is due on 14 December: $1,615.00. **$1,240.00 of this bill is household.**" When the household owes more than the
bill, it says how much more. Paying is done at the bank; Prospera then recognises it.

**When it can't be known,** the figure stays and says what is missing, in this order:

- The card has no statement day: only the running figure is shown, with "Add the statement day to see each bill".
- The card's records are old (`AccountRecords`): "Sam's card was last imported on 3 December. Purchases since aren't in this."
- Purchases with no category whose For comes only from the card's own setting: "12 purchases aren't sorted. $310.00 could be either."
- A payment that isn't linked, or whose purchases are waiting to be chosen: "This may be $200.00 too high."
- Shared spending started with nothing entered for what was owed then.

## Recognising payments

A transfer becomes **a group**: one or more amounts out and one or more in, in different accounts, sharing a transfer id. Two
sides, as now, is the usual case.

**Linked by itself, when certain.** At the end of an import, and when a transaction is added by hand. Certain means all of:

1. One out and one in, the same amount, at most three days apart, and neither could pair with anything else (today's "unambiguous").
2. Neither has a category a person chose, and neither is split.
3. There is evidence beyond the amount: the pair pays an occurrence of a recurring transfer between those two accounts; or a
   person has linked those two accounts before with the same words on both sides, digits aside; or a person named the other
   account when only one side was there (below).

The first payment between two accounts is therefore a suggestion, one tap; after that it links by itself. An $89.00 bill
leaving Joint and an $89.00 refund reaching a card in the same week never link by themselves.

**Suggested, otherwise.** `/transfers` keeps its suggestions and gains:

| Shape | What is offered |
|---|---|
| One payment for two cards; a payment that arrives in two parts | Up to three amounts on one side that total the other side exactly, within five days. Always a suggestion |
| A surcharge | A pair that differs by at most 3% and $50.00, the side that left being the larger. The difference is spending (rule 7), unsorted until it is given a category. Always a suggestion |
| A missing side | "The other side isn't here yet": the person names the account, even one with transactions of its own. It counts at once, by rules 1 and 2. That account's balance isn't touched. When its file brings the matching amount within ten days, the two link by themselves |
| The same, from a recurring transfer | An unsorted transaction that pays an occurrence of a recurring transfer is marked as waiting for the other account by itself |

**Seen and undone.** Every row linked or marked by Prospera says "Linked by Prospera" and why ("pays Card payment, due 14 Dec";
"as on 14 Nov"). `/transfers` lists them, newest first, each with Undo. The import's result says "3 transfers linked. See them".
Undo is one tap, is in the change log, and that group is never linked by itself again.

**The warning.** A budget's page, and the overview in short, say when unlinked payments may be distorting it:
"3 payments to cards aren't linked ($2,430.00). $1,615.00 of it is counted as spending in Joint." It counts money into a card
or loan that isn't a transfer and wasn't given a category by a person, and either side of any suggestion. It names how much is
counted as spending or money back now and how much is only unsorted, and links to `/transfers`. It goes when they are linked or sorted.

## A payment for particular purchases

When a payment reaches a card from an account of another budget, Prospera looks for the purchases it was for. It only labels:
it sets those purchases' For to the paying budget and records which payment settled them. It never moves money or changes an amount.

**Candidates** are that card's purchases dated in the 14 days up to the payment, not settled by an earlier payment, and not
marked by a person as someone else's. A refund is a negative candidate. A split counts by the parts not marked as someone
else's. **Fourteen days is not a setting (decided):** a longer window only makes more sets fit; older purchases are reached by hand.

**The search** is done in whole cents, on a table of the totals the candidates can make, not by trying each set. It takes the
newest 40 candidates and payments up to $20,000.00, so its work has a fixed ceiling. It counts the sets that total the payment
exactly, and stops counting at 100.

**It settles by itself only when** all of these hold:

1. Exactly one set fits.
2. Chance is an unlikely explanation: of the totals the candidates can make, those within 20% either side of the payment are
   fewer than 1 in 100 of the cent amounts in that range **(decided)**.
3. The payment isn't a whole number of ten dollars. A round $500.00 is more often "something off the card" than a sum.
4. There were no more than 40 candidates, and none is dated after the payment.

*Example.* On 11 December $212.47 goes from Joint everyday to Sam's card. Six purchases are unsettled: $86.20, $64.90, $61.37,
$18.50, $42.00 and $129.95. Only $86.20 + $64.90 + $61.37 makes $212.47. The six can make 63 totals, of which 19 are between
$169.98 and $254.96, a range of 8,499 cent amounts: about 1 in 450. It settles, and those three purchases become household.
With fifteen unsettled purchases the range is crowded with totals they can make, and the payment waits for a person. Purchases settled earlier
drop out, which is what keeps the candidates few for a household that pays this way.

**When more than one set fits, the person chooses.** Nothing settles and nothing is ticked in advance.
The payment is already a linked transfer, so nothing is counted twice; the purchases stay as they were. `/settle` lists these
under "Payments waiting for you to say what they paid for", and This week counts them. For each payment:

- Up to five sets that fit, labelled "Suggestion", likeliest first, each with its purchases. What every set shares is shown
  once, and each set then shows only what differs: "the same, with Fuel $64.90 on 7 Dec instead of Chemist $64.90 on 3 Dec".
  When there are more: "and 7 more", or "more than 100".
- The order: more purchases already household by category, rule or tap; then purchases next to each other on the statement;
  then fewer purchases; then categories this account has had settled before. The order is a guess and says so.
- **Choosing by hand:** the card's purchases with tick boxes and a running total against the payment ("$151.10 of $212.47;
  $61.37 to go"), which also works without scripts by posting the ticks. "Show older" goes back 60 days, and up to 3 days after.
- A set that doesn't reach the total can still be accepted. What is left over is simply paid back or contributed by the rule
  above, and the row says "$3.20 of this payment isn't for a purchase here". That covers a fee, a cent of rounding and a
  purchase the file doesn't have yet. Only an exact total ever settles by itself.
- "It wasn't for particular purchases" takes it off the list.

**Other shapes.** One payment across two cards is a group; each card's side is matched to that card's purchases. Two payments
to one card within three days that fit nothing singly are tried together, as a suggestion only. A payment for a purchase
older than 14 days is chosen by hand.

**Seen and undone.** `/settle` lists every payment Prospera settled, with its purchases and the reason in words ("the only 3
purchases in 14 days that total $212.47; about 1 in 450 by chance"). Undo is one tap: the purchases go back to what they were
for, the payment joins the waiting list, and it never settles by itself again. Each purchase's row says "Household: paid from
Joint everyday on 11 Dec". A person's own tap on a purchase always wins over a payment's label.

## Following the money

A payment's row opens `/transfers/{id}`: the accounts it went between, in order, with dates and amounts, and then what it paid for.

- **Settled purchases** are listed as fact: a person or the one fitting set chose them.
- **Otherwise it says what is true and no more:** "This payment took Sam's card from $1,615.00 owed to $0.00. The bill it
  cleared was made of these purchases", by For and category, each opening its transactions. When it didn't clear a bill: "A
  payment pays a card down, not particular purchases. Since the card was last clear it has taken these."

Where the money came from before the paying account, and on through holding accounts to loans and savings, is the
[money flow](2026-12-26-money-flow-design.md) page, which this links to with the payment's accounts picked out.

## Turning it on

**On release day nothing changes.** No account, category or purchase has a For, there is no start date, so every line counts
for its account's budget and every transfer between budgets is a contribution. Linking certain payments by itself is the one
thing that starts at once: it moves no spending, it removes double counting, and every one is listed with Undo.

`/settle` says "Shared spending is off: each purchase counts for whoever's account paid for it", with one form:

1. **From which Monday.** This week by default; any Monday back to the joint budget's start. Nothing earlier ever changes.
2. **Each person's card:** all household, all theirs, or a mix.
3. **Categories to count as household**, offered where a joint envelope names the category and it was bought on a person's
   account: "Groceries: $820.00 on Sam's card since 2 Nov".
4. **What the household owed each person that day**, offered as the household purchases on their cards before it that Joint
   hadn't paid.

Before saving it shows what would move: "$1,240.00 of spending since 2 November moves from Sam's budget to Joint's. Groceries:
$420.65 left becomes −$399.35." Turning it off puts every figure back; the choices are kept.

## Contract, tables and the rest

**One migration, `AddSharedSpending`, columns only:**

| Table | Column | For |
|---|---|---|
| `accounts` | `for_budget_id` | What is bought here is usually for |
| `categories`, `category_rules` | `for_budget_id` | The category's, the rule's |
| `transactions` | `for_budget_id`, `for_chosen_by` (none, rule, payment, person) | The purchase's own |
| `transaction_splits` | `for_budget_id` | A part's own |
| `transactions` | `settled_by` (a transfer id) | Which payment a purchase was settled by |
| `transactions` | `linked_by` (none, person, prospera, undone), `settling` (none, prospera, person, left) | How a transfer's row was linked; how a payment's purchases were chosen |
| `budgets` | `shared_from` on the joint row; `owed_opening_cents` on each person's | The start, and what was owed then |

`transfer_account_id` may name any account. The check that a transfer has no category allows one on the side that left, for
the difference. The running figure, the fitting sets and every warning are worked out when read.

**Contract** (`buf breaking` stays clean: fields, enum values and RPCs are only added). `Account`, `Category`, `Rule`,
`Transaction` and its parts gain `for_budget_id`; a transaction also says what it resolved to and why. `LineKind` gains
`PAID_FOR`, `PAID_BY`, `PAID_BACK`; a line names the other budget. `TransactionService`: `SetFor` (several ids), `LinkGroup`,
`ListPaymentFits`, `SettlePurchases`, `UndoSettling`; `MarkTransferToAccount` takes any account. `BudgetService`: `GetOwing`,
`GetCardBill`, `PreviewSharing`, `SetSharing`. Safe to spend names what is owed each way. Errors never quote names or amounts typed.

**Change log.** Every For set, on anything; each link, group, mark, settling and undo, with `by: prospera` and the reason when
Prospera did it, under the person whose import or entry caused it; the start date and what was owed then.

**Search.** "settle", "owe", "household", "card payment" and "paid back" find Settling up and Transfers (`SearchPlaces`). The
transactions search takes `for:` and "not settled", by post like the rest.

**Import.** On confirm: rules give category and For; certain transfers link; waiting sides complete; payments look for their
purchases. The result page says what each did, with links. Removing an import dissolves its groups and settlings; a side that
is left goes back to waiting for the account that was removed from, so it counts the same.

**Assistant access** (its design is on `assistant-access`). `get_budget` gains the three lines and what is owed, field by
field. One new read, `get_settling_up`: each person's figure by month. No purchases, no For of any one purchase, nothing that changes anything.

## Demo data

Invented, added by `load` and `extend`, with shared spending on from the budgets' start:

- **Sam's card**, Wattle Mutual, ending 7741, Sam's alone, a mix. Statement on the 28th, due the 14th. Some of the grocery
  shops, fuel and Sam's hobbies and lunches go on it; Groceries and Fuel count as household.
- Most months Joint everyday pays it in full, so part comes off Sam's contribution. One month Sam pays $615.00 himself. One
  payment arrives as $1,000.00 and the rest a day later. One transfer pays the Rewards card and Sam's card together.
- **Aubrey's card**, Harbour Bank, ending 3306, paid from Joint a few purchases at a time: one payment that only one set fits
  (settled by Prospera), one that two sets fit (waiting), and a round $200.00 (waiting). Built so far: these three, as "Weekend card", paid from an
  account of its own, "Card money". `extend` adds them once shared spending is on.
- A $60.00 grocery refund after its bill was paid; $18.40 interest and a $9.00 late fee once; a $200.00 cash advance.
- Three lunches for Aubrey on the joint Rewards card, corrected by hand, so the offer to make a rule has just been made.
- The latest payment to Sam's card has left Joint, and the card's file isn't imported: it is waiting for its other side.

## Slices

Each can be released alone.

1. **Card payments stop distorting the budget.** The migration. Certain transfers link by themselves, with the list and Undo;
   the missing side; the warning on the budget. Needs no setting up, and is the most relief for the least: it ends the double count.
2. **For, and what is owed.** The four steps, the one tap, the counting rules, the three lines, the running figure, safe to
   spend, turning it on with its preview, Excel's columns. This ends the under count.
3. **A payment for particular purchases.** The search, settling by itself, the waiting list with its sets and ticking by hand.
4. **The card's bill and following a payment.** "$1,240.00 of this bill is household", `/transfers/{id}`, when it can't be known.
5. **Payments that aren't one to one.** Groups, parts, two cards, surcharges.
6. **The rest.** Forecast and what-if, the offer to make a rule, search, assistant access, the demo household.

## Testing

- **Unit:** the four steps; each counting rule; the running figure with each worked example to the cent, in any import order;
  the two identities over random households; the search's ceiling, its count and the 1 in 100 rule; certain against not certain.
- **Integration:** nothing moves on upgrade; turning on from a Monday leaves earlier weeks alone; undo of a link and of a settling.
- **End to end:** turn it on, tap a purchase over, import a payment and see it settle; choose between two sets; without scripts.

## For the owner to decide

1. **How a household purchase on one person's card is divided in each person's own "money in and out":** equally here.
2. **Whether 1 in 100 is cautious enough** for a payment to settle by itself, and whether round amounts should always wait.
3. **Whether interest on a mixed card is ever the household's by default.** Here it is the card owner's unless tapped over.

## What the build does differently

**The migration** holds the columns of slices 1 to 3, with these beside what is listed above:

| Column | Why |
|---|---|
| `transactions.linked_reason` | The row shows why. Working it out again when read could give another answer than the one Prospera acted on |
| `transactions.settled_for`, and `for_chosen_by` without "payment" | A payment's label is kept apart from a rule's or a person's For, so undoing a settling puts back exactly what was there |
| `transactions.settled_by` is the id of the payment's transaction on the card, not a transfer id | A payment whose other side isn't here yet has no transfer id |

**Slice 1:**

- Only a pair that includes a newly imported or added transaction is linked by itself. Nothing already stored is touched on the day of release.
- Linking runs in its own database transaction, after the import is saved, with every account locked. Two imports at once take turns.
- A mark on a side whose other side is already there links the two at once, by the same rule as when it arrives later.
- A recurring transfer marks a side as waiting only when the bank's words hold the item's words. An amount alone doesn't.
- A waiting side links only when it and what arrived fit nothing else: within three days, as for any pair, and failing that within ten.
  What fits one is never linked to anything else by itself either.
- A payment that two recurring transfers to different accounts could be, by words and amount, isn't marked as waiting for either.
- Only a transaction without a category links by itself. What may be a refund never does by the pattern of a recurring transfer or a waiting side: it says so,
  or shares a word with something bought earlier from that account, and no person has linked its words there before. A refund with words
  never seen, that says nothing of being one, on the amount and in the days of a due payment, can't be told from it.
- When something else on the account fits a waiting side anywhere in the ten days, a person says which, unless that is as clearly another waiting side's.
- A transfer whose other side should be here is named, with its amount, on the budget and on Transfers: once the other account has
  records from more than three days later, or is closed, or after ten days. A transfer to an account is refused after the day it closed.
- Undo gives back the category a person's link took off. The change record keeps it, so links made before this have nothing to give back.
- A person's word beats a mark Prospera made: a side it marked can be linked to another account's transaction, and one within three days
  is suggested. Confirming a pair Prospera has linked meanwhile changes nothing.
- What a person undid is still offered under "Check these yourself", with why, but "confirm all" leaves it out. The money flow, the
  forecast and the warning no longer take it for a transfer. Removing both files and importing them again forgets it, as it does categories.
- The warning also leaves out a pair whose two sides a person gave categories.
- Money flow and the budgets count unlinked payments by one rule and say so in the same words. The budget's count adds money into a card
  that has no pair. A side waiting for its other is called "not in its records yet" everywhere.
- Adding a transaction while reconciling links like adding one by hand.
- A waiting side can be linked by hand: it is offered under "Find its other half" and in the suggestions.
- The warning counts payments dated since the budget started, and says nothing about a link a person undid.


**Slice 2:**

- Whom something was for is one or two buttons on each row, pressed or not: "Household" on one person's account, each person on a joint one. No
  menu. A split purchase has it for each part in the split form. Ticked rows can all be set at once.
- Purchases before the start can be tapped too; it counts for nothing until the start is moved back.
- What accounts and categories are usually for is on "Settling up", not spread over the account and category pages.
- Shared spending is one resource, `/v1/sharing`, with its preview. The contract's kinds are paid for, paid by and paid back, with the other budget's id.
- A budget's lines, those three included, always total what its accounts changed by, and spending is the same in all as before, whomever it was for.
- Turned off, what was said of purchases, categories and accounts is kept and does nothing.
- What was owed on the first day is offered from the newest purchases that make up each card's balance, at most 62 days back.
- Safe to spend counts what is owed at once, both ways. A planned payment to that budget takes off only what it is over. This alone took the next
  card payment off twice: $250.00 a week of groceries and the $1,000.00 that pays them back. So the payment also pays back first what the envelopes will
  have put on that budget's accounts by then. Nobody knows that yet. It is taken as the least they put there in any of the last four full weeks, for as
  long as the envelopes are reserved before the payment, and of no envelope more than its share of what that one reserves, by what was bought from it on each budget's accounts. With under four full weeks nothing is taken as paid back, which
  can only be too low, and the page says so. A payment that comes in is taken to pay back the most bought in a week. If someone stops using
  the card and still pays the planned amount, the figure is too high by that part; the page says what it assumed.
- What is marked as a transfer on both accounts is one payment (`BothSides`, the only place that decides it, for what is owed and the forecast alike). It
  arrives at most ten days after it left, or a day before. Equal amounts are paired first, in date order, then nearly equal ones: at most a 33rd that
  didn't arrive is a fee and pays nothing back. The rest is shared out so that as much as possible of what arrived belongs to something that left. A payment
  can also reach other accounts than it was marked for, once something may have reached that one. What is still missing counts, and Transfers says how much.
  An arrival of which less than half has left is another payment.
- Paying a person's card for the household from someone else's savings, in no budget, moves what is owed to them, whether the card or a tap says it is for it. The household's spending stays.
- A transfer counts from the first day either bank shows it. One on its way when shared spending starts is taken off what was owed then.
- What was owed at a start, between every two budgets, is kept for each start there was (`owed_openings`). Moving it later works it out from the start before;
  moving it back finds what was saved for that day; before any start it goes by the cards. A start later than the one chosen is forgotten.
  When it starts again on a day it started before and the cards say something else, because older history came in, the page shows both.
- What the page shows before saving is what is saved. When an amount for the first day is changed, the page shows the new figures first.
- A split's parts each say whom they are for. Splitting copies what the whole was for into them, and saying it of the whole says it of each part.
- An account in no budget that passes money from one budget to another is named before shared spending is turned on, with a link to count it in one.
- A person's money in and out has all of what was for them, and an equal part of what was for the household on a person's own account.
- The forecast's recent weeks go by whom purchases were for, and leave out what only paid back. What is owed today isn't in the forecast's
  opening balances as a payment to come.
- A rule can say whom its purchases are for. One made from a transaction's offer doesn't ask; that and the search are slice 6.
- Assistants aren't told whom a purchase was for, or what is owed. The totals they read, such as safe to spend, are those the pages show.

**Slice 3:**

- The four rules above decide what settles by itself. The first release of this went without the second and third, and a payment that was for no set at all then settled 9 to 24 times in 100 at 14 to 16 purchases.
- The second has a part more, because prices end alike: of the amounts near the payment that end in its own cents, fewer than 1 in 50 may be another total that can be made. Without it, whole-dollar purchases settle wrongly up to 25 times in 100. A test tries 1,200 invented payments at each of 6 to 40 purchases, and fewer than 1 in 100 may settle.
- More that is left to a person: a payment that paid back exactly all that was owed, when the set is something else; a set with money in it that nothing says is a refund, by the rule that linking goes by, since it may be a payment that isn't linked yet; and days that reach back to purchases from before the start.
- One set that isn't settled waits as a suggestion, says why it asks, and is confirmed with one tap from the list. There is no "confirm all".
- A purchase from before the start stays whose card it was on, so it is never offered, and the payment's page says so.
- What a payment settled is owed no later than the day the payment left, so it pays it back even when the card shows the purchase later. In the months on Settling up it counts in the payment's month then.
- A payment that left before the start was for what was owed then, whenever the card shows it. It settles nothing new and isn't offered. What one had settled already stays, also after the start moves to a day in between: what it paid of the days since is paid too, so it isn't owed again, and the opening by the cards doesn't take that part off the older purchases. It is still listed, and can be undone. The saved opening doesn't change with an undo.
- Money in that shares a word with a purchase on the card may be a refund, but not when the word is what banks call payments, fees and interest: "Payment received" after a "Late payment fee" is a payment. This is the linker's rule too.
- Only payments of the last 90 days are asked about, and the newest 20 of them are searched.
- When a waiting payment's other side is linked and came from where it was said to, what a person chose or took back stays.
- Prospera settles only what the household pays to a person's own card. Between two people it suggests. What a person pays off a joint card is never for particular purchases.
- Turning sharing on, or moving its start, settles nothing by itself. Those payments wait with their suggestions, until something new near them on any account has them looked at again.
- Of a split, a part said to be another's isn't counted, and the rest goes with the payment. A refund counts against the set.
- Sets are ordered by how much of each is for the payer already, then by how few purchases lie between its first and last. That never decides.
- A set may come to less than the payment, never to more. Refunds alone aren't a set.
- Changing the date or amount of a payment or of one of its purchases, deleting one, unlinking the payment or removing the card's import takes the settling back. After Undo Prospera doesn't choose for that payment again.
- A purchase imported later that makes a second set fit doesn't take back what was settled.
- What is found is looked for among the 14 days before the payment, also when older purchases are shown for ticking.
