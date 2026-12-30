# What if: graphs first

The What if page had too much text at the top, and now leads with the graphs. This changes only the two pages; the
figures, their wording and the API are as in [What if: the budget first](2026-12-26-what-if-budget-design.md).

## Order

- `/whatif`: a small picker, the cash chart, the net worth chart, one short comparison, the words folded away, "Start another".
- `/whatif/{id}`: the headline in one line, the charts, the short comparison, the words folded away, then the changes.

The charts are stacked at every width. Side by side, each would be under 36rem on a common desktop and take the phone drawing.

## The picker

A chip for each what-if: a tick box with its line in the chart, and its name, which opens its page. What each changes is told only
there. The form sends `chosen=true`, so an address with nothing ticked compares nothing, while `/whatif` by itself compares the first
three that change something.

## The comparison

A table, a row for today's plan and one for each what-if: to spend or save and from when, least cash, what goes below zero, net worth
against today's plan, and the loan-free date. Net worth itself and interest charged are in the folded words.

## What is never only folded away

A badge in words with an icon, under the what-if's name (`BudgetAnswer.Badges`): an account running out, or going below zero
sooner, further or for longer than on today's plan; cash running out; what the what-if brings that today's plan doesn't have,
within the period or after it; changes left out; and a goal no longer there by the date it is wanted. Worse times besides the
headline stay in the "To spend or save" cell.
