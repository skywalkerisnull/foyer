# What if: the budget first

The budget matters more here than net worth, so each choice on `/whatif` and on a what-if's own page is answered in
this order: week-to-week money, accounts that run out, goals, then loans and net worth. The cash chart comes before the net worth chart.
The charts now come before the words: see [What if: graphs first](2026-12-26-what-if-graphs-design.md).

## Week-to-week money

**Left over** is money in less money out as the forecast page counts them: bills, spending and loan repayments are out, and transfers
between the household's own everyday, offset and savings accounts are neither. One average over the whole period would mislead, so three
things are told apart (`DailyMoney`, `MoneyChange` in the engine):

- **The weeks**, in stretches. A new stretch begins where the two runs can start to differ by another amount: a bill, pay, spending line or
  rate that only one of them has begins or ends, or a debt is cleared more than a month apart. Neighbours within $5 a week are one stretch.
  Under eight weeks there is no average, only the whole amount, because one pay more or less would decide it. From two years on, the first
  and last years' averages are given too, for a difference that grows.
- **What moves once**: deposits, buying costs, a bonus, a lump sum. A new stretch begins on its day too, because interest is lost or earned from
  then on. It is told by day, and leads the answer when ten years of the weekly
  difference wouldn't add up to it. Moving it into something the household owns isn't a cost, so the words are "out of your cash".
- **Tax time**: refunds less bills. A refund for months without pay comes after them, and isn't "more a week" then.

The three add up to the difference in the forecast's own money in, less money out, and one-off. Tests hold them to that, for the household
and for each person. A person's part is their share of the accounts, as on the forecast page.

### To spend or save

A repayment that takes more of an envelope leaves the envelope less to spend. Left over then hardly changes, or even grows, though the
household has less. So the headline, the table, each person's part and the test for whether anything differs all use **to spend or save**
(`to_use_cents`): the difference in what is left over, less what envelopes give up. Both parts are told beneath it. A smaller envelope that
the household chose is counted as money to use, and the page says that the figure counts on spending less.

### Which figure leads

**When two true readings exist, the headline takes the more cautious one**, and the other is told beneath it. In this order:

1. **A twentieth.** A loss that is less than a twentieth of the gain beside it is told, but never leads. This holds for stretches, for one
   year of a stretch, and for money that moves once.
2. **A stretch's figure** is its average week, or the whole amount when it is short. When its first or last year costs at least twice the
   average, that year's figure stands for it and says so, and any average beside it is called one.
3. **The stretch that leads** is a worse one if there is any: the one with least left over, of those at least half as bad as the worst. A short
   one leads if ten years of that wouldn't add up to it. With none worse, the stretch that brings most in all leads.
4. **Money that moves once** counts as the furthest it has them below today's plan at one time, with the day all of it is back: "$50,000 out of
   your cash, until 1 Mar 2029". When it never has them below, because a sale paid for what was bought, it is what it all comes to. It leads if ten years of the stretch that leads wouldn't add up to it, but money in
   never leads over a worse stretch.
5. **The whole amount** leads when the weeks are better but the period as a whole costs more, with what moves once and tax time counted:
   "$7,200 less in all".
6. **The comparison** under the charts shows the headline, and whatever is worse besides it.

### After the period shown

The page also has thirty years at hand, and says what they have that the period doesn't, with a link to a period that shows it.

1. When the period has no difference yet, or only a few good days before a loss, the headline is "No change yet", with the day it starts.
2. Otherwise a stretch after the period is told when it is worse than any in it. One that begins in the period's last eight weeks counts as
   after it.
3. Money out once, an account that runs out, and an interest-only time that ends are told too.
4. So is tax, which is settled long after what it is on. The amount is given for something that has ended. For what goes on, the page only
   says that tax comes, or more of it when the period has some already, when it is $100 a year or more.

## Accounts below zero

Each everyday, offset or savings account that closes a day below zero, with the first day, the lowest balance and its day, and the number of
days. The page compares it with today's plan: runs short, worse, better, mixed, or no change. It is
better only when neither the depth, the first day nor the number of days is worse.

## Goals

The first month end at which the forecast has each goal, with the choice and without, ten years ahead whatever the period. Whether that is in
time goes by the wanted day itself (`in_time`), as on the goals page. `GoalLines` works
out where each goal lies on its account and is shared with the goals page. A goal that is reached and then falls short again, because the
savings were spent, says so. Its `AccountOf` is the only place that reads a goal's account: a goal without one
can't be forecast here, which the page says, and it is left out when the page says that no goal changes.
A goal that is there at the end on today's plan but not with the choice (`kept`) is out of reach, whatever the days before that.
Goals go on filling while another account is below zero, because the forecast doesn't stop transfers, and the page says that.

## API

`ScenarioSummary` has `week_to_week`, `below_zero` and `goals`, for the baseline too. The page only puts them into words (`BudgetAnswer`).
Nothing is stored.

## Not in it

The page has no view for one person, only each person's part of the weekly difference. A transfer from one's own account to the joint one isn't
money out, so it doesn't show there. Goals on set aside envelopes aren't forecast.
