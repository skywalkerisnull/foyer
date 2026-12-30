# Goals

Savings goals, with the trend towards each. A goal says how much, where and, if wanted, by when.
Prospera says how much is there, where the recent pace leads and what the forecast, or the envelope's plan, expects.

## What a goal is

- A name, an account or a set aside envelope (exactly one of them), an amount and an optional date up to ten years ahead. There can be 50. Property and vehicles can't have one.
- On a debt, the amount is what may still be owed: 0 clears it. Progress counts from the most that was ever owed, by the balance at each day's end,
  so a debt that grew before it was paid down isn't at 0%. The page says "from the most owed".
- **Goals that save in the same account or envelope fill in order.** The first takes the balance until it is reached, then the next, so two of
  them never count the same money. "Fill before" changes the order. Debts' goals are each measured on what is owed.
- **A goal on an account and one on an envelope can count the same money**, because an envelope's money is held in its budget's accounts.
  No one account holds a particular envelope, so nothing is taken off. Instead a goal on an account that a budget spends from says what
  that budget's set aside envelopes hold in all (`set_aside_cents`), envelopes that are over left out.
- **An account with a goal keeps its side.** Changing its kind between money and debt, or to property or a vehicle, is refused on the
  kind's field until the goal is deleted.
- **An edit is stale only when the goal's own name, amount or date has changed.** The version is worked out from those, not from the row,
  whose version also moves with the order. Someone who changes a goal and changes it back leaves an open edit valid, which does no harm.
- Only the goal is stored. Everything below is worked out when it is read (`GoalLine`, `GoalGrpcService.Progress.cs`).

## What is worked out

| Figure | How |
|---|---|
| Now | The account's balance, less what earlier goals on it take; or what is owed |
| Recent pace | The account's change over three months, as an average month. A newer account starts from the end of its first day with money in it: a first deposit isn't a pace. None with less than four weeks. It is the whole account's |
| Pace from recorded values | Between the latest value and the last one at least three months before it, with both dates said. None without two such values |
| Date at that pace | The first day it has enough; nothing beyond ten years |
| Forecast date | The first month end at which the forecast without what-ifs has it, said as "by the end of" |
| On track or behind | The forecast at the end of the wanted day itself |
| Reached | It is there now and, when a later date is wanted, then too. Otherwise it "Falls short": "There now, but $175 short on 30 Jun 2027" |
| Reached, then short again | The first day it is there and the first after that when it isn't, day by day |
| More a week | What is short, spread over the weeks left, without interest, rounded up |

- When a goal is met and then spent before its date, the page says "It gets there in February 2027, but what is due after that takes it
  below again", and the overview gives no date for it. The export's date is empty then too.
- On the wanted day itself a goal that isn't there is "Due today"; from the next day it is "Date passed".
- Without a forecast nothing is said about one. What is short is rounded up to the dollar.

The pace is what has happened. The forecast is what is planned: recurring items, interest and envelopes. They differ when recent
saving isn't a regular transfer yet, which is worth seeing, so the chart has both, with the amount wanted as a third line.

## On an envelope

| Figure | How |
|---|---|
| Now | What the envelope's page says is left this week. Nothing while it is over, which is said |
| Past | What its page says for each month's end, from the same ledger |
| Recent pace | Its gain over thirteen of its weeks, or all since it started, up to the end of this one. What it opened with isn't a gain. None with less than four weeks |
| **Your plan** | What is left now, plus each later week's amount on its Monday, with changes already entered, less its unpaid bills as they fall due (late ones today). Nothing from the week it stops |
| On track or behind | The plan on the wanted date itself |
| More a week | What is short, spread over the weeks from this one to the date, rounded up |

The line ahead is called "Your plan" and not the forecast, and has fields of its own in the contract (`plan`, `plan_date`). The
forecast takes a set aside envelope's money as spent week by week, so it has no such line. The plan counts as the "Short by"
warning on This week does, and takes its bills from there (`BudgetGrpcService.Courses.cs`, `EnvelopePlan`). Spending that isn't a
known bill isn't in it, and the page says so.

- When it is behind, the page says what the budget has a week that isn't given a job, if a pay or contribution is known, and has a
  form that raises the weekly amount from this week on. When a change is entered for a later week, or the envelope hasn't started,
  one amount isn't enough, so it links to the envelope instead.
- **Stopping an envelope** is allowed, and the form says that its goal stays. The goal then shows "Stopped", as one on a closed
  account has no forecast, and goes on if the envelope is brought back. A stop that is still to come leaves nothing by a later date.
- **Making it a spending envelope** is refused until the goal is deleted. Envelopes are never deleted.

## Where

`/goals` has each goal with its chart. Overview shows up to four, after safe to spend. An envelope's page has its goals, or a link to
set one, and This week names the one it is filling. API: `GoalService`, `/v1/goals`.

## Not in it

Goals on spending envelopes, moving a goal to another account or envelope, retirement. What a what-if does to goals is in
[its own design](2026-12-26-what-if-budget-design.md); it leaves goals on envelopes as they are.
