# Grouping the accounts

`/accounts` can be listed by five things. Each account is in exactly one group, so the totals always add up to the same amount.

| Group by | Groups | Rows |
|---|---|---|
| Kind (the usual one) | Everyday and savings, Super and shares, Property and vehicles, Other assets, Debts | By name |
| Bank | By name, ignoring case and stray spaces, in the spelling used most. "No bank given" is last | By kind |
| Type | Each kind of account, debts last | By name |
| Own or owe | What you own, What you owe: by the balance now, or by the kind when it is zero or not known | Biggest first |
| Goals | Behind, On track, No date or forecast, Reached, No goal | In the order of the goals |

- **Standing** is `GoalProgress.status` from `ListGoalProgress`, which the goals page shows too, so the two can't disagree. An account with
  several goals goes by the first of those groups that one of them has, and lists them all. "No date or forecast" is for goals that the goals
  page doesn't judge either. Goals on envelopes aren't on an account, and the page says so.
- **How far** ("$1,200 short of $15,000") is the balance now, so a goal can be on track and short. Goals in one account fill in order, as
  everywhere. It is about the whole account, also when one person is chosen.
- `ListGoalProgress` runs the forecast, so it is called only for this grouping.
- **The choice** is a list of buttons that opens in place. It fits a phone, needs no script, and works with a keyboard, where a select that
  applies at once would leave at the first arrow key.
- **Remembering.** The grouping is `by` in the address: `/accounts?by=bank`. Pressing a choice posts to `/accounts/group`, which keeps it in the
  cookie `prospera.accounts-by` for a year and goes to the address that says it. An address without `by` uses the cookie. Opening a page
  never sets it, because pages are fetched ahead.
- The Excel file follows the page: a Group column, and by goals a column that says how each goal is going. Closed accounts are last.

`AccountGroups` does the sorting, and `AccountsAddress` the address and the cookie. There is no change to the API or the database.
