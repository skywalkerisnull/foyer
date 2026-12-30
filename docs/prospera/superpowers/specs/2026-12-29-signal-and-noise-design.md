# Telling the signal from the noise

29 December 2026. A forecast made from few records takes one unusual payment for a trend. This finds what is usual, and says what isn't.

## What it is for

Where nobody entered a plan, the forecast goes by the records. It should go by what is usual, notice when that changed, leave out what
happened once, say all of this in a sentence each, and be put right by a tap. It should also say how far off it tends to be.

Not in this: warnings about a bill that jumped or a double charge. The same parts can do it later, in Needs a look. A detector that nags
about ordinary spending is worse than none, so the forecast shows first how good it is.

## Approaches

1. **Plain statistics on each flow (chosen).** Medians, a search for where the level changed, months of the year. Every decision has a reason in words, it works
   from a few months of records, and it runs in the server in milliseconds.
2. **A learnt model.** Two people's records are too few to train one, nobody could say why it left something out, and it would need a new library.
3. **Better fixed limits.** What there is now ($1,000, 4 weeks). They are wrong for small flows and for large ones, and nothing says how wrong.

## Words

- **Flow:** what one average is made of now, split finer: one budget's spending in one category, its money in by category, or what moved one way between two
  accounts. What recurring items stand for is never in one.
- **Payment, week, records:** as in `RecentPayments` and `Weeks`.

## The parts

All of 1 to 4 are pure, in `Forecasts/Signals/`, over whole cents and dates, with no database, clock or random number. `PlanBuilder` hands them the payments.

### 1. How well it does (`Hindsight`)

Built first, since it decides whether the rest is worth having.

- For a flow, stand at a past Monday, use only payments before it, estimate, and compare with what came in the next 13 weeks. Do so every 4 weeks, as far back as leaves
  13 weeks to learn from, 26 times at most.
- The error is the distance between estimate and fact, summed over the household's flows, as a part of the money that moved. A payment that turned out to be a one-off is in
  the facts: nobody could have known it. Every way is judged on the same facts.
- An estimator is `Estimate(payments, records, weeks) -> GoingOn`. The ones compared are the plain average of 13 weeks, `RecentPayments` with
  #113's rule for transfers, and each step below. Ordinary averages stay at 13 weeks: over a year, what was replaced counts beside what replaced it, and a new job at a quarter.
- **A step is used for a household only where it does no worse there.** With too few records to judge (fewer than 4 stands) the steps that are safe on short
  records are used (2). The time of year (4) asks for two years by itself.
- **It doesn't flip.** A step that isn't used begins only when it is better by a tenth, and one that is used stops only when it is worse by a tenth. What was used last is worked out again from
  the stands themselves, oldest first, so nothing is stored and the same records always give the same choice. The page says since when a step is used, and why.
- Payments imported late weren't known on that day, and some had another category. The records don't keep that, so it goes by each payment's own date and today's category, and the page says so.

### 2. What is usual (`Usual size`)

- Payments of a flow are grouped as `RecentPayments` does: the same words, about the same size. A payment is unusual for its flow when it is more than the median and
  three times the usual spread above it. The spread is the median distance from the median, times 1.4826, and at least a quarter of the median, so ten equal payments don't
  make an eleventh of 5% more unusual. It must also be worth at least two weeks of the flow, or $200 if that is more, or it changes nothing. In a flow with many payments the two weeks decide, so the home's caution goes for them too.
- What is usual goes by the last 52 weeks, and the flow needs 26 weeks of records, or a quarterly bill would be a one-off. A refund the other way goes by the same limit.
- Several weeks paid at once are ordinary: two weeks' leave with the pay before it, or rent paid ahead or late. So one isn't unusual when the time to the payment before or after it is longer than usual by about as many times as it is
  larger. Spending and pay must have the same words. Of spending and pay, the last there is counts until the next comes, or was due for all that it could be for,
  if it is a whole number of the usual ones, within a twentieth of it all, and no more than six. A transfer has no words, so one just made has no such doubt.
- The rule from before this had the same fault with four weeks or more at once, a one-off to it, and with pay for the same leave each year, which counted for a quarter. So `RecentPayments` itself changed there, turned on or off:
  what would be a one-off or count for less goes by the same gaps (`IsSeveralAtOnce`).
- What a recurring item stands for is no sign that something like a payment came before, whenever the item begins: rent entered as a bill from January has a year of payments behind it, and they would make a larger one to the same agent a habit.
  An item stands for one payment a day, before the recent weeks as in them.
- `RecentPayments` still judges a budget's whole spending or income at once, as before, and each category takes its own part of the answer. So where nothing is unusual the figure is today's, to the cent.
- An unusual one that something like it came before goes by how often it comes, as now. One that nothing is like is left out.
- With fewer than 8 payments the rule there is now decides.

### 3. Where it changed: not done

A rent, a pay or savings that rose or fell for good would count from the week it changed, and not a thirteenth more each week. It was built, measured and left out, because **a rise that passes after ten weeks and one that stays are the same records until week 10.**
What is gained on one is lost on the other, and half pay for some weeks, overtime and a dearer rent for a while are ordinary. Dollars a week from the truth on 30 seeds kept aside, equal amounts, over the 16 weeks after:

| Up by | Passes after ten weeks: the worst week, more than without | Stays: summed over 16 weeks, without and with |
|---|---|---|
| pay, a half | 467 | 3,907 and 2,907 |
| rent, a half | 167 | 1,583 and 885 |
| savings, doubled | 138 | 1,507 and 814 |

- Waiting nine weeks before believing it, the worst weeks are 467, 103 and 62, and what is gained 13, 9 and 10 in 100. Waiting eleven, they are 467, 103 and 28, and 5, 3 and 3 in 100. The bar was that no week is clearly worse.
- What began or stopped was worse still: a pay that is three weeks late, one that is lost, a leave and lessons in the holidays look the same for weeks. A main pay went to nothing after three missed fortnights.
- So the 13-week average goes on after any change, and moves to the new level by a thirteenth a week. A recurring item says a new rent or pay at once.

### 4. Time of year (`Seasons`)

- For spending, by category. It takes two full years, back from today, of the records of every account that has a tenth or more of the category's money: an account that opened later would read as months of nothing. Three years at most.
- For each year, what a day of each month had of a day of that year, without what is unusual for the category. **A month only counts when every year has it on the same side**, by a quarter or more, and by several times what a usual month
  differs between the years: four times with two years, three times with three. Then it counts for the least that any year shows. The other months share exactly what those leave of the year.
- **It has to come back down.** A month, or a run of them, only counts when spending went up into it and back by about as much, each time that both sides of it are known. Food that is 40% dearer from each December on is a new price, not a dear December.
- **Fortnightly payments are spread** over the days to the next one, from $200 up. A month has three of them where another has two, and the same month can for years.
- The recent weeks can be dear or cheap ones themselves, so their average is divided by what their days have of the year. **It goes by the last twelve full months instead** where that would be wrong: when they have less than two fifths of a usual
  day (a yearly bill in March, asked in December), when a payment in them was spread over the year already, when they have only part of a dear month, and with fewer payments than weeks. Each month is in those twelve once. What is large and like nothing else isn't in them.
  Before, a yearly $1,900 was spread twice after it was paid, and was nothing in the days before it.
- **Something regular that ended or began within the year** (`Turned`), such as childcare beside a yearly school fee: the twelve months would go on having it, or have it for some months only. Of the twelve whole months back from the day, without the dear ones, the best
  place to part them in an older and a newer level is looked for, with one month between that may have some of both. It counts when two levels tell the months apart 20 times better than chance would (their F, and twice that with only one month of the newer), and differ
  by a quarter. Then the year has the new level all through, and a dear month what it had over the level of its time. Not when the same months a year before were like that too, when one payment is most of the only new month, or when the file of an account with a tenth of
  the money is old. Any number from 12 to 30 did about as well as 20. Leaving the season out instead, whenever the last two ordinary months were under half or over twice the first three, left 2,346 and 2,447 of the table's misses, and 9 and 4% far worse.
- **A bill that is a recurring item isn't in here too** (`InItsCategory`): of one that comes up to four times a year, an older payment in the item's own category, within 31 days of one of its dates and a quarter of its amount, is the item's under any words, as after a change of
  insurer; with its words, from a third of the amount to three times.
- The forecast's details name the categories that go by the last twelve months and not by the average of the weeks, and say of one where something ended or began that it is as if that had been so all year. A one-off that looks like an item's is told as that, with the way to mend it.
- What this said at first, the mean of two years pulled halfway to an even twelfth, was worse than no season at all where there is none: one odd month last year is in it, and it left the average of a December in the recent weeks as it was.
- The engine's spending lines have twelve optional parts, in ten-thousandths. A what-if that changes spending changes the amount, never the parts.
- It is a choice of its own, "Expect dear months". With it off and leaving out what is unusual on, the forecast isn't to the cent what it was before any of this: what is older and a recurring item's is still taken out of what a payment can be like, which is nearer the truth. What a person said was a one-off makes no month dear, and what will happen again isn't left out of one.
- The forecast's details say so, with the dearest month and what a week of it comes to, and for the three categories it matters most in what that month came to in past years and what a usual one does. An envelope is the same in every month, and so is money in.

How far off the worst month of the next year was, in hundredths of a mean month, and the year as a whole in hundredths, from every month the same to this (120 seeds that no number was chosen by):

| Household | 2 years: worst month | the year | 3 years: worst month | the year |
|---|---|---|---|---|
| December twice as dear | 66 to 31 | 11.7 to 8.2 | 67 to 39 | 10.9 to 7.6 |
| December dearer, by another amount each year | 59 to 47 | 11.0 to 9.4 | 60 to 52 | 10.3 to 9.0 |
| December a third dearer | 25.5 to 24.4 | 7.8, the same | 25.7 to 25.6 | 7.0 to 6.9 |
| dear winter power | 16.5 to 12.1 | 7.1 to 6.2 | 15.9 to 12.9 | 6.5 to 5.7 |
| school terms | 26 to 20 | 6.4 to 5.0 | 26 to 21 | 6.3 to 4.3 |
| yearly and quarterly bills that aren't recurring items | 94 to 18 | 8.8 to 6.3 | 94 to 16 | 8.8 to 5.0 |
| no season | 10.7 to 10.8 | 7.0, the same | 9.8, the same | 6.3, the same |
| no season, uneven spending | 14.3 to 14.4 | 11.7, the same | 14.6, the same | 12.0, the same |
| one odd month last year | 17.6 to 17.8 | 13.4 to 13.5 | 16.7, the same | 12.7, the same |
| a holiday in another month each year | 82.4 to 82.7 | 15.4 to 15.2 | 82.5, the same | 14.4, the same |
| large one-offs | 24.1 to 27.0 | 22.1 to 21.2 | 21.6 to 22.4 | 19.7 to 19.9 |

Two unlike large payments in one month of both years look like a season, which is what large one-offs lose. Three years gain less for a December than two, as it goes by the least of three.

What 52 weeks come to, asked on every Monday of 2027 and against what they are, in dollars a year off on the mean:

| Paid | The same each month | With this |
|---|---|---|
| $1,900 each 28 March | 1,463 | 42 |
| the same, and $20 a day | 1,476 | 42 |
| $950 each half-year, and $20 a day | 989 | 24 |
| $475 each quarter, and $20 a day | 15 | 15 |
| December twice as dear | 425 | 2 |
| dear winter power | 1,056 | 33 |
| each fortnight, or no season | 0 | 0 |
| 40% more from each December | 1,724 | 1,724 |

For these it is on no Monday more than $60 a year further off than without, and `SeasonTests` holds it to a fiftieth of the year on each of them. A bill that rises can be further off: a yearly $1,900 that is 12% dearer each year by up to $227, as the last year
has the old price.

Something regular that ended or began 1 to 11 months ago, beside a yearly bill in the same category: how far off the year was on the mean, in dollars (1,500 categories, $40 to $350 a week and a bill of $500 to $3,500):

| | The same each month | The last twelve months as they were | With the new level | More than $3,000 a year worse than the first |
|---|---|---|---|---|
| ended | 1,769 | 3,312 | 964 | 0.3% (was 21.9%) |
| began | 2,253 | 3,661 | 849 | 0.3% (was 19.5%) |
| went on | 1,514 | 125 | 125 | none |

### 5. The likely range (`Likely`)

What the household can spend from is **the money at hand**: its everyday, offset and savings accounts, less what its cards owe. The forecast's Cash view has it as a line for the next 12 months, with a pale band behind it for between
which amounts it is likely to be: about eight times in ten. It isn't on net worth, where a house makes the same band a hair: with $900,000 of house, $600,000 of loan and $60,000 of savings nobody could see it on a phone.

- **Where it comes from.** Stand on past Mondays four weeks apart, and hold what the way that is used said of the next 4, 13, 26 and 52 weeks against what came, over all flows together. Half the width at each distance is 1.45 times the usual miss
  there (the root mean square). Between them it goes in a straight line, before the first by the root of the time from nothing, and it never gets narrower. With fewer than 8 stands for a distance it goes by the longest that has them, wider as the time is longer.
- **Not by the root of the time** past four weeks, as this said at first. That holds when each week strays by itself. An average that is wrong stays wrong, so what it is off grows with the time itself: a band made at 13 weeks and widened by the root held
  85% at a month and 59% at a year.
- **The width counts from the last day that is known,** not from today. With an old file the days since are filled in with the averages, and are as unknown as what is still to come. Of several accounts the oldest file decides, unless a tenth of the money or
  less goes through it, by each account's own last 13 weeks (`Likely.Through`). One that the others seem to have taken over from counts too, as that is a guess: after a real change of bank the range is wider for nine weeks than it need be.
  When the account that decides has fewer than four full weeks in the averages, about ten weeks after its last payment, or nothing is filled in any more, there is no range: "Import a newer file for Card to see the likely range, or close it if you don't use it any more."
  After 13 weeks an account is taken to be used no more, for the range as for the line.
- **What it takes for granted it says.** When the accounts that are taken to be used no more, or to have been replaced, had more than a tenth of the money together, the line below the graph has the condition: "In 12 months, likely $40,000 to $64,000, if Card is no
  longer used: about eight times in ten, going by your own past. Its records end on 14 September. Import a newer file, or close it." If so it holds 91, 89, 85 and 84, and if not 0, 8, 17 and 21 (the reader's households). It names two accounts at most, and stops a year after the last payment.
- **A file from this week** lacks a few days that aren't filled in, and the line stays as it is. What the averages say of those days lowers the low side only, or raises the high one where more comes in than goes out. Transfers that go by averages aren't in it.
- **The first four weeks go by the root of the time,** as there each day strays by itself.
- **Only after a year and a half of records,** of whoever in the household has the shortest. A budget that a tenth of the money or less moves in, such as a child's new account, doesn't decide. Until then one line says when it comes, and whose records it
  waits for when the others' are long enough. A budget with envelopes and no transactions is told of too.
- **A recurring item's payments from before its amount changed** are the item's (`LikeItems`), so a pay rise doesn't look like other income that stopped.
- **What is in it:** week-to-week spending, money in that isn't recurring, and transfers that go by averages and leave the money at hand, such as those to shares or off a loan. Recurring items, interest rates and prices aren't, and the note at the
  heading says so. What a person said was a one-off is in neither the average nor the range.
- **With envelopes** the line follows the plan, and the range goes by how far all spending strayed, that of the envelopes' categories too. It doesn't make up for envelopes that have too little in them.
- 80% isn't a choice: the 1.45 is what was measured for it. Each person can hide the band, and the line stays.
- The band is in the graph's tooltip ("Likely $41,000 to $63,000"), its table and one line below it. None with a what-if, for one person's part, or for an assistant.

How often what really came was within it, in a hundred, at 1, 3, 6 and 12 months (480 seeds that no number was chosen by; pays are recurring items):

| Household | By the root, 2 years | 1.5 years | 2 years | 3 years |
|---|---|---|---|---|
| steady | 85 77 69 59 | 85 81 82 84 | 83 80 79 80 | 84 81 83 81 |
| uneven spending | 88 80 73 56 | 87 78 77 83 | 86 82 80 76 | 87 85 80 79 |
| one-offs | 88 78 71 56 | 87 79 74 80 | 88 80 79 77 | 87 83 78 76 |
| spending rose last year | 89 79 74 62 | 84 90 93 94 | 82 84 90 86 | 78 80 84 81 |
| December twice as dear | 90 78 69 65 | 89 81 81 92 | 88 78 80 81 | 87 80 80 81 |

| Other households, 2 years of records | |
|---|---|
| uneven money to shares and off a loan | 85 to 89, 81 to 85, 79 to 82, 78 to 82 |
| the same, and $20,000 at once about every second year | 89 to 92, 80 to 85, 72 to 79, 71 to 76 |
| an envelope for groceries, kept as the last year was | 78 to 98, 79 to 100, 79 to 100, 74 to 99 |
| envelopes for all spending, kept as the last year was | 75 to 99, 75 to 100, 72 to 100, 63 to 100 |
| envelopes a fifth lower than what is spent | 4 to 90, 0 to 96, 0 to 98, 0 to 86 |

The lowest with envelopes are households whose spending rose, so that last year's amounts are too little by now. Nobody can foresee a $20,000 move, and what falls outside a plan that is too low is the plan's doing: both show and neither widens it.
With an old file, and 2 years of records before its end (480 other seeds, `LikelyTests` with `PROSPERA_LIKELY`):

| The file ends | 2 weeks ago | 4 weeks ago | 8 weeks ago |
|---|---|---|---|
| steady | 84 82 80 78 | 82 82 81 80 | 81 81 79 78 |
| the same, not filled in and counted from today | 10 50 68 71 | 0 9 41 63 | 0 0 7 28 |
| uneven spending | 82 83 80 78 | 80 83 83 79 | 81 79 80 76 |
| one-offs | 86 78 77 76 | 82 79 81 80 | 82 78 79 75 |
| spending rose last year | 84 86 89 81 | 82 88 87 80 | 78 80 79 72 |
| December twice as dear | 85 79 81 79 | 82 79 80 78 | 79 82 79 79 |

In the first weeks, and with a file from this week (300 other seeds, 2 years of records; the averages and the range without a database):

| The file ends | 3 days ahead | 7 days | 14 days | 1, 3, 6 and 12 months |
|---|---|---|---|---|
| steady, today | 53 | 92 | 91 | 85 83 78 78 |
| steady, 3 days ago | 63 | 93 | 90 | 88 85 82 81 |
| steady, 5 days ago | 56 | 86 | 86 | 86 84 83 81 |
| steady, 7 days ago | 75 | 92 | 90 | 89 85 84 82 |
| uneven spending, 7 days ago | 84 | 93 | 90 | 87 84 81 79 |
| one-offs, 7 days ago | 91 | 94 | 91 | 90 84 79 78 |

An old account beside a fresh one, at 1, 3, 6 and 12 months:

| Its file ends | 4 weeks ago | 8 weeks | 9 weeks | 10 to 13 weeks |
|---|---|---|---|---|
| a card with 20% of the money | 89 87 81 77 | 84 81 79 71 | 81 80 76 70 | no range |
| a card with half | 84 83 77 74 | 76 72 67 63 | 76 72 68 61 | no range |
| four cards of 8% each | 75 74 70 71 | 63 60 60 56 | 59 57 54 50 | no range |

Where it holds less often than it says:

- **Several small old cards,** as the last row shows: some are taken as moved by chance, so the line lacks what they spend.
- **A card with just under a tenth of the money** doesn't decide. With 9% spent evenly it holds 55, 69, 72 and 71 at ten weeks and 44, 64, 69 and 70 at twelve. With large payments now and then it is 60, 69, 72 and 74, and 58, 66, 69 and 72.
- **A regular income that stopped lately** and isn't a recurring item is still partly in the averages: 62, 55, 49 and 44. The note at the heading says that it still counts.
- **After 13 weeks,** when the account was still used after all: the line lacks its spending and so does the range. That is why it says the condition.
- **The first few days,** 26 to 89 at three days with fresh files, by household.

Uneven large transfers make the band wide, and then it says little. `LikelyTests` holds a few of these households to it on every run.

## Putting it right

- What is left out is listed under "Make this more accurate", as now, each with a button: **Will happen again**. A transaction's own panel has that and **One-off**, from $200 up. Nothing is asked: they are there to be used.
  What was answered in the recent weeks stands under "What was said" with **Undo**, and in the transaction's panel. They are plain forms, so they work without scripts. The Excel file of the forecast has them among its assumptions.
- **One-off** takes the payment out of everything before any rule is asked, whatever its age: it is in no average, is no sign of a habit, and isn't listed as left out.
- **Will happen again** changes nothing where the payment counts already, in part or whole. Where a rule left it out, it counts as one that others were like: as often as those like it came, or once in the time there are records for when there are none, a year at most.
  So $900 with a year of records counts for a quarter, $17.31 a week of the 13 weeks it is in, and with half a year for a half. It never counts for more than itself.
- It decides with "leave out what's unusual" turned off too, over the rule for the very largest and for a few large transfers a year.
- The answer is stored: `payment_answers` (transaction_id, primary key and foreign key with cascade; answer, `OneOff` or `Again`; xmin as its version). No row is no answer. It always wins, over the rules and over `Hindsight`.
- **Both sides of a transfer.** An answer about two linked transactions is on both rows, and so is taking it back. Then either keeps it when they are unlinked, or when the other's import is removed.
  Two sides that are only marked, or look like a transfer, keep an answer each, and the forecast tells the one it went by with that transaction's id: taking it back there takes back that one, and if the other has one too, that then holds, and the page says so.
  Linking and unlinking change no answer. Where two that are linked later don't say the same, the side that the money left decides, or the only one that says anything. Whichever is answered from, the next answer is on both.
- **An undone import** takes its payments' answers, as it takes a category chosen by hand, a note and a split, and it says how many before it is done (`ImportRemoval.answered`). Imported again they are new rows and nothing is
  remembered of them. A row that another import has too stays as it is, with its answer. The other side of a transfer keeps its own, so once the file links it again the answer holds as before.
- **How much nearer it is.** A first $900 in a flow of $60 a week, that comes again each so many weeks. Dollars a week from the truth, the mean over the 13 weeks after it, and over all weeks until it comes again:

  | Comes each | Records | 13 weeks: no answer | Will happen again | Until it comes again: no answer | Will happen again | If it counted in every week |
  |---|---|---|---|---|---|---|
  | 26 weeks | 26 weeks | 34.62 | 6.09 | 34.62 | 20.35 | 10.29 |
  | 26 weeks | a year or two | 34.62 | 17.31 | 34.62 | 25.96 | 17.31 |
  | 52 weeks | 26 weeks | 17.31 | 11.22 | 17.31 | 15.79 | 3.51 |
  | 52 weeks | a year or two | 17.31 | 0.00 | 17.31 | 12.98 | 0.00 |
  | 104 weeks | 26 weeks | 8.65 | 19.87 | 8.65 | 10.06 | 10.41 |
  | 104 weeks | a year or two | 8.65 | 8.66 | 8.65 | 8.65 | 8.65 |

  Like any payment it counts only while it is in the 13 weeks. So for a yearly one it mends a quarter of the year's error, and a recurring item, which is offered beside it, all of it.
- **One payment, one answer.** A transfer that reached two accounts of one budget is one payment, dated the first day either bank has it, and in the records whole or not at all. What it paid back comes off it and no other. A payment split over several categories is listed for each it is left out of, with buttons at the first: the answer is about all of it.
- **When the records are too short to tell** (they begin less than 13 weeks before the weeks averaged, or for a transfer less than two months ago) a payment far bigger than the rest counts, and the average it is in names it with its date and
  both buttons (`ForecastGap.unsure`). Whoever paid it knows what the records don't, so that is asked for before older files are. "One-off" takes it out, and "Will happen again" leaves it as it is and ends the question. An assistant gets none of it.
- **Closed accounts.** An answer is refused only when every account the payment is on is closed.
- **Two at once.** The version is sent with the answer, 0 for none, and the accounts it is on are locked. The second is told that it changed meanwhile (`RpcErrors.Stale()`) and sees the first one's. Asking for what is already so is
  never refused.
- **Whose.** Someone sees and answers only for payments of accounts they may see. Today that is every member; when children are let in by account, both calls go by the same check as the transactions list.
- It is in each payment's history like any other change. Start again and undoing an import take it along. `HouseholdVersion` moves on, so forecasts are worked out again.

## What anyone sees and may do

- `GetPaymentAnswer` and `SetPaymentAnswer` in `TransactionService`, for members; the second needs `prospera.change`. What was answered in the recent weeks is in `RunForecastResponse.answered`. **Not for assistants** (ADR-0004): neither is marked `[AssistantMayRead]`, and
  an assistant's forecast has no range and no list, only better figures. Of each gap it has the kind, the name and the average, and the message is empty for every kind, those there were before this too:
  the sentences have single payments in them, with why they count or don't. A test goes through every kind there is.
- The messages name amounts and dates and never quote a description, as now. The list shows the payment itself, from the API, to a signed-in member. Nothing of it is logged.

## What the home can choose (ADR-0019)

- **Forecasts leave out what's unusual** (`prospera.leave_out_unusual`): yes or no. No is `RecentPayments` alone, with dear months as chosen below: only large one-offs are left out, and nothing is said of how well it would have done. It isn't what a forecast said before all of this to the cent, because `RecentPayments` itself changed for several weeks paid at once (in 2). A test holds the two against each other over 8,000 awkward households, to the cent.
- **Which payments forecasts leave out** (`prospera.unusual_caution`): only what is plainly a one-off, what is probably one, or anything that may be. In the code that is four, three or two and a half spreads.
- **A large one-off is from** (`prospera.one_off_size`): $1,000, from $200 to $20,000. It is `RecentPayments`' limit for a payment that is far bigger than all the rest, and for large transfers of a few a year, on past days too. It decides
  most with "leave out what's unusual" turned off, since usual sizes go by the flow and not by a fixed size. Never less than $200: a smaller one counts as it is, and has no buttons to put it back. That $200 isn't a setting.
- **Expect dear months** (`prospera.expect_dear_months`): yes or no. No is the same amount in every month, whatever is chosen above.
- **Show the likely range of money at hand** (`prospera.likely_range`): yes or no, each person's own, with a switch under the graph for that screen, as "Show each person" has.

The other numbers stay in the code, each with its reason beside it.

## Order

Each is a pull request that is useful by itself, on top of #113:

1. `Hindsight`, and usual sizes, chosen by it. "How well this would have done" in the forecast's details.
2. Answers and their buttons. The only migration.
3. Time of year, and the likely range.

## Tests

- Invented households whose truth is known, made from a fixed seed in the tests: steady; steady with a car, a holiday and a refund; a rise in rent; a new job; an old job that ended;
  a quarterly and a yearly bill; the rent that moved to another agent five weeks ago; savings raised; four weeks of leave; an account that went quiet; a card whose records begin late; $4,000 each June and $7,000 each December;
  a bill whose price rose by more than 5%, or that was paid early, beside its recurring item; December twice as dear; six weeks of records; nothing at all. For each: which are left out, and that the error is no more than the plain average's. Several weeks paid at once, early and late,
  count whole, and a car of twice a usual sum in an ordinary week is still found.
- Noise alone (100 seeds): an unusual payment in at most 5 of them.
- Turned off, it is `RecentPayments` to the cent, over 8,000 awkward households.
- An answer changes that payment and nothing else, over 3,000 awkward households, turned on and off. Without one every figure is as it was, to the cent.
- Order of payments never matters; adding a cent to one never moves the estimate by more than its share; all amounts far from overflow.
- 25,000 payments: under two seconds for all of it, since every forecast waits for it once.
- Integration: an answer changes the forecast and comes back after Start again's put back; a transfer's answer holds for both sides; an assistant sees none of it.
- Browser: the buttons on a phone, with scripts and without, and the range in the tooltip.

## Measured

Dollars a week from the truth, over all flows, mean of 50 seeds that no number was chosen by (`MeasureSignals`, with `SIGNALS_REPORT` and `SIGNALS_ASIDE=1`). About $37 of each is a fortnightly pay and the noise of the rest, which nothing here can take away.

| Household | Plain | `RecentPayments` | Usual sizes |
|---|---|---|---|
| steady | 137.16 | 36.91 | 36.91 |
| car, holiday, refund | 2,276.08 | 275.28 | 51.60 |
| rent rose | 145.13 | 44.88 | 44.88 |
| new job | 187.77 | 65.14 | 65.14 |
| old job ended | 158.28 | 58.04 | 58.04 |
| quarterly and yearly bill | 196.97 | 69.09 | 69.09 |
| December twice as dear | 181.95 | 68.66 | 68.63 |
| six weeks | 57.59 | 58.00 | 58.00 |
| rent elsewhere for 5 weeks | 199.33 | 99.56 | 100.11 |
| savings raised | 145.70 | 45.45 | 45.45 |
| holiday withdrawals | 206.39 | 106.14 | 106.14 |
| monthly job for 3 months | 37.16 | 36.91 | 36.91 |
| account quiet since July | 137.16 | 36.91 | 36.91 |
| card from 13 weeks ago | 148.07 | 48.32 | 48.87 |
| transfers twice a year | 464.09 | 39.39 | 39.39 |
| middling one-offs | 201.15 | 100.91 | 65.15 |
| monthly rent elsewhere | 145.62 | 45.37 | 45.37 |
| groceries dearer | 155.94 | 58.75 | 58.75 |
| several large one-offs | 248.86 | 60.98 | 60.98 |

- Usual sizes help where there are one-offs and do nothing elsewhere. What a household gets is the last column, but for middling one-offs: 2 of 50 don't use it, and it comes to 66.59.

## Known weak spots

Each has a test that says what happens now, so that a change to it is noticed.

- **Answers that change nothing:** for a payment into a loan without terms, one in a category that an envelope covers, and one that a recurring item stands for. The forecast doesn't go by the average there, and a line under the buttons says so. "Will happen again" does nothing for one older than the recent weeks.
- **Two sides that aren't linked but both marked as a transfer** can have an answer each. The forecast goes by either, and each panel shows its own.
- **A bill with the same words as a weekly payment** can be taken for several weeks at once, and counts whole until the next weekly one comes: rent of $500 and a bill of $3,000 from the same agent is $731 for that week. On average it is a gain, though:
  $131 a week from the truth, where it was $172.
- **A yearly bill beside something that ended more than about five months ago** isn't found: the two years are too unlike. It goes by the recent weeks, as without any of this, so the bill isn't in the forecast until it is a recurring item.
- **"How well this would have done" is of the averages alone.** It doesn't say what the time of year adds, which is only judged for the likely range.
- **Another card two years ago or less** takes a category's time of year away until the card has two years, even where the old card's records are here.
- **A first pay or rent can look like a one-off.** The first payment from a new employer, when the old one stopped months before, is far bigger than the rest and like nothing in the records, so it is left out until the second comes. When the old pays
  stopped only a fortnight before, it counts at once. "Will happen again" counts it in part, and entering the pay as recurring puts it right.

## How it is read

The payments summed are read in one query, as far back as anything here looks: a year before the first of the days stood on, about three years and four months. Older ones are only read to know whether something like a payment ever came before, as they already were.

It takes time by how many payments are summed: about 190 ms for 27,000 and 610 ms for 90,000 on a quiet machine, twice that on a busy one, where the rule alone takes 45 and 165. No more than those three years and four months are
summed, so ten years of 9,000 a year are about 30,000. Every forecast waits for it once. What reading them adds isn't measured yet (`ForecastSignalSpeedTests`).

The likely range asks again for past days that the choice already asked for, so what was said is kept while a forecast is made. The tests hold the time against a quarter of the same household and not against a clock.

## Settled here, and could be changed

- 13 weeks as the distance judged.
- Three times the spread: fewer false one-offs, at the price of a middling one-off that stays in the average.
