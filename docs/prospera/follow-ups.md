# Prospera: what is still to do

Nothing here is tried out on real data.

## Waiting for a design or an answer

- Children by account: what a child sees is only what an adult gives them. A design first, after guests'.

## Can follow

- **What a savings account pays:** interest from a term deposit that is paid into another account with only "Interest" in its words is taken for that account's own. Where it happens to look like one rate, that rate is offered. A transfer
  link or other words ("term deposit") keep it out.
- **A bank file's own balance proves a savings account's only from imports confirmed since 30 December 2026.** Those from before didn't keep it, so their accounts show what they pay after a newer file or a finished statement. A single
  file with nothing new can't be confirmed on its own page, so its balance is lost: only one confirmed together with others is kept. A bank feed's balance isn't counted yet: it goes in `Savings/BankBalances.cs`.
- **A bonus and the base in two figures** aren't worked out from the payments: what is offered is the two together, less the bonus that was entered.
- **A savings account's own notes of its rate** aren't read: no bank's public papers show the words. See [the design](superpowers/specs/2026-12-30-savings-rates-design.md).
- **An everyday account that earns interest** has its rate told, but the forecast takes a rate for savings and offset accounts only.
- **A savings account that was a loan's offset for a time** stays an offset account by kind after it. Its interest counts again by itself, but its kind is for somebody to change.
- **Two bills with the same words**, such as two alike policies, aren't told apart: their payments look like one uneven bill, so neither is found, and "last time" on one can be the other's payment. Adding
  each by hand, with a text of its own where the bank gives one, is the way round it.
- **"Was this it?" has no "No"**. A second phone at $90 a month from the same company as a $120 bill has that bill's reminder ask, or say "unless the payment on 5 January was for it", every month. A no would end
  it, and would have to be stored.
- **A better payment that arrives after the question**, nearer the bill's amount, isn't asked about: the question is asked once for a date. The last reminder does name the better one.
- "1 transaction was saved" is said again on coming back from another area, because the switcher remembers `?saved=1` (`foyer.js`, `remember`).
- **Money flow both ways, with many accounts in a row,** one after another, five or more, has no room from left to right at 1280 with letters of 12 pixels (four do, below $100,000.00 each), so it is drawn from top to bottom there, as on a phone:
  with fewer small accounts apart, and no links in the picture.
- After a restart, a form sent again is answered with its own page, not where it first went. Keeping the address with the row in `sent_forms` would settle it.

- **An opening left behind before December 2026's mend.** Until then, removing an import that had moved an account's opening left the moved one there when somebody had corrected the balance since. The
  balance is as they said, but the account opens earlier than it did. Nothing puts that right by itself: change the opening on the account's page.
- **A balance corrected before that mend** isn't written down on the import that moved the opening, so removing that import leaves the moved opening, as before.
- **A request that reads, and only then begins its transaction,** is refused after a clear only if the transaction began before it: what it read may be from the other household.
- **An import cut off before that mend** isn't linked again by itself, as nothing says which they were. Transfers still asks about the pairs.
- **Passed straight through:** where a recurring transfer is set up after its money in was zeroed out, the other end that arrives later is asked about, not linked by the recurring item. The demo household has none of these pairs yet.
  See [the design](superpowers/specs/2026-12-29-straight-through-design.md).
- **A transaction added by hand, or while reconciling,** is linked after its own save too, and a cut-off there leaves it for Transfers to ask about.
- **An opening whose date a person changed** after an import moved it stays when that import is removed, and the page says so.

## To say on the forecast

- What stopped for some weeks and goes on, such as lessons in the holidays, fades from the forecast and comes back by itself. An answer is about one payment, so none can say "It goes on" of what isn't there: a recurring item does.
- A budget's money is all counted on its main account (`PlanBuilder.Spending`, `OneEverydayAccount`), so another account of that budget that is linked to a loan keeps today's balance in the forecast,
  and the interest it saves neither grows nor falls.
- Large transfers of a few a year (`RecentPayments.ByYear`), all rare:
  - When the oldest is 65 weeks ago and only one earlier one is left, the 13 weeks decide again and the figure jumps ($72 a week to $192). Fading towards the 13 weeks' figure would mend it.
  - A habit of each six weeks that paused for 28 weeks isn't seen as begun again ($173 a week for $250).
  - The page says "as often as they came in the last year" for one that began part-way through it too.
- Someone who takes something large from savings a few times a year has 10 to 20% too little of it in the forecast on average, since in weeks with none of them nothing is counted (`RecentPayments.ByYear`).
- "Large" is $1,000 or more there until the home chooses another size ("A large one-off is from"), so two of $900 lately are still taken for eight a year.
- In the week that a loan without terms is cleared, whoever pays it pays a whole week's average though less is owed, so up to one week's repayment vanishes, once (`Standing`, `PaidDownAsync`).
- HELP debt, Division 293, franking credits, capital gains and the family Medicare rules aren't modelled.
  - How big HELP can be: for 2026-27 nothing is repaid on repayment income up to $69,528; then 15c for each dollar over that to $129,717; then $9,028 and 17c for each
    dollar over $129,717 to $186,050; above that, 10% of all of it. So $4,571 a year on $100,000, and $18,605 on $186,050. Source, read through a search engine's copy because
    the ATO's site refused to be read directly, so check it there: <https://www.ato.gov.au/tax-rates-and-codes/study-and-training-support-loans-rates-and-repayment-thresholds>.
  - Part of a pay worked in a what-if keeps the same share of what the payslip took. At 60% of $100,000 it goes on taking $2,743 a year when nothing is owed. The most it can be
    out is about $6,950 a year, when higher pay falls to just under $69,528. Take-home pay then looks lower than it would be, and the page says it isn't worked out again.
  - Another salary in a what-if is estimated without a study loan, so take-home pay looks higher by the whole repayment. No page says so yet.

- An account with no records for more than 13 weeks is taken to be used no more, so on the 92nd day the forecast jumps back to its old balance, with nothing filled in (`MissingDays.Most`). The page names it and asks for a
  newer file. On the eighth day it steps too, when the first week is filled in.
  Beside a fresh account, one of 64 to 91 days has under four full weeks in the averages, so nothing is filled in for it either and there is no likely range. Filling it in from its own last 13 weeks would mend both.
- What a file from this week lacks is counted from each account's own last payment (`Records.Lately`), so a card used once a week lowers the low side of the likely range a little even with today's file. It errs on the careful side.
- A bill of a varying amount that moved to another account is still taken to have been paid on its old one while that has no newer records, and is in the averages as well: without an amount to go by, its words alone could be
  someone else's bill (`PlanBuilder.OnAnotherAccount`).

## Importing

- **The day a file goes up to isn't stored** (`ImportEntity`), so a file with nothing new in it says nothing of an account that is only quiet: the forecast goes by the account's own usual gap, or by a balance that was
  recorded or reconciled since (`MissingDays`). OFX files say the day (`DTEND`, `DTASOF`) and the reader drops it; CSV files never do. Proposed: a nullable `covers_to` on imports, from OFX only. The day of the upload won't do, as
  an old file can be imported today.
  It beats guessing: on invented households the forecast missed by $242 on the mean over quiet accounts and not by $294, and by $427 and not by $634 for those alone whose file is really old. For CSV, a quiet card
  imported together with a busy account that runs to Sunday is a good hint that it is up to date, and no proof.

- A balance can settle a repeat wrongly by chance. With the same amounts over and over and purchases the bank dates again, about 2,100 of the outcomes of 40,000 invented ledgers were settled so (December 2026).
  The page says that the balance settled it, and the balance comes out, but a day or a purchase can be the wrong one. It was so before the settings; only repeats more than three days apart are always asked about.
- How far apart repeats are asked about can't be less than three days: a purchase that the bank dated again would be saved twice without a word where a file has no balance.
- Some banks tell an everyday account's overdraft rate in the words it uses for a loan's. Nothing keeps an overdraft's rate, so those rows are left alone.
- A yearly bill whose date moved by more than 31 days is counted twice in the forecast: its item has the new date, and what was paid on the old one is in the average (`PlanBuilder.AtAnotherAmount`).
- A bill paid at a new price a few days before a date that is still to come is paid again on that date in the forecast. One whose date has passed isn't.
- A pay that differs each time (overtime), entered at another amount, stays in the average besides its item once the same employer paid something extra in the 13 weeks: $123 to 190 a week too much, and $2,040
  when it moved to another bank too. It was no less before the item stood for other amounts (`PlanBuilder.Steady`).
- A council's fee, with the words of its rates and half to one and a half times as much, hides rates that are really late when it was paid around their date (`PlanBuilder.PaidAtAnotherAmountAsync`).
- When a pay goes from an account with old records to a new one with a rise of over 5%, it is still filled in on the old one as well (`PlanBuilder.CatchUp`, `CameElsewhere`). The averages go up to half.

- **Dear months** (`Seasons`): a yearly bill that slides over a month's end, 2 April and then 29 March, is in the last twelve full months twice, or never. With an old file and a yearly bill in the recent weeks a year is said $200 to $600 too high,
  as the bill is stretched over the missing weeks too (`Added` in `PlanBuilder.Spending`). And "in each of the last 2 years" can have one year's amount beside it, when the first of those months is only partly in the records.
- **An old card is sometimes taken as replaced by chance** (`MissingDays.Of`), 26% of the time in invented households where nothing had moved. The miss is then $2,317 over 13 weeks and not $2,127, and $6,640 a year and not $6,259 (all cards on the mean; worst for a
  card with a fifth of the money and a file nine weeks old: $2,696 and not $2,047). Without the rule a card that really was replaced costs far more: $3,792 and not $2,103, and $10,199 and not $6,207.
  Asking that the others' rise also be 1.5 times what their own weeks vary by brings 26% to 8%, but gains only while under about a third of old cards were really replaced, so it stays. What to try is the shops' names: whether the others now pay where the card did.
- **A payment in the last 13 weeks that its item doesn't recognise,** as its words are others, counts beside the item until the weeks have passed: only what is older is told by its category (`PlanBuilder.InItsCategory`). That is in 9% of asks, $161 a year on the mean
  (without that rule 100%, $1,671).
- **Something short that began and ended,** such as one term of lessons, or a garden each summer, can be taken to go on all year (`Seasons.Turned`): in 6 and 3% of asks, and then the year is $4,500 to $5,800 off, where the average alone is $2,500 to $2,900.
- **A new item with no older bill of its own** takes a like bill of the same category in the same month for its own past. It is no worse than without the rule.

## Bank feeds

- **Pending payments in the week's budget, and in safe to spend.** Not built. They change and vanish, so a week's figure would move back and forth without anybody having done anything, and one typed in by hand as well would count twice. They have no category until they settle, so no envelope could be said to have less.
  Safe to spend is what somebody decides by, though, and it doesn't know of them: a line under it that says how much is pending on its accounts would be a start, once it's seen how good the banks' lists are.
- **A payment typed in with another amount, or on a day more than a week off**, is saved beside the bank's without a word: $42.00 by hand and $42.35 from the bank are two payments. The first fetch's page says to look for those. It could offer a hand-typed payment that no bank's payment took within a few
  days beside a new one with a near amount, but only as a question, and only once it's seen how often it happens.
- **A loan's rate from the charge, in one tap.** The interest check works out the rate that a charge comes to (`ImpliedRateBp`), and the loan's interest page says "If that was your rate then, add it to the loan's rates", but nothing there does it: somebody goes to the rates
  and types both the day and the rate. It would take a link under that sentence, as there is for an offset's start (`InterestCharges.razor`), to the form that adds a rate with the day and the rate already in it. The day is the hard part: a charge says what the rate was over its days, not when it
  began, so the form has to be looked at before it's saved, and the link belongs only where no rate was entered for those days. It matters most if the banks don't send their notes of no money through a feed.
- **A deleted payment whose id and words both change** at the same provider comes as a new one, since it's known there by the bank's day, amount and words. It could be asked about by its amount within some days, as one from another provider is, but then an equal payment that is really new would be asked
  about too.
- **A loan's own rate from Redbark** (`GET /accounts/{id}/details`, with the same `data:read`): the product's name, deposit and lending rates, fees, features and what the bank says of the loan, for Australian banks. BankSync has nothing like it. The interface would get a member of its own for it, and
  a rate from there would be offered as a bank's note is. Whether it is this customer's rate or the product's published one has to be seen with a real key first.

## Later

- The shell's look, and the shared side panel.
- Assistant tools.
