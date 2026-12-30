# Loans

A loan was an account among many, set up in three places. Now it has a page and one form.

## /loans

Under Goals in the navigation. The total owed, then a panel for each open loan: home loans first, then car loans, then the rest, the
most owed first. Each shows what is owed, the rate and whether it is fixed, the repayment from Bills and income, offsets and the
amount interest is charged on, when it is paid off, and the interest check in a few words. What a loan lacks is said, with where to add
it. Closed loans are under a link. `/export/loans` has the same as a sheet. The page stores nothing and adds no RPC for reading: it
uses terms, recurring items and the interest check, and runs the forecast once, 30 years ahead. A loan's account page shows the same
facts at its top, with a form for a change of rate.

Interest is charged on what is owed less what is in the linked offsets, never below zero. It is paid off at the first month end after
the last that owes anything.

## /loans/new

One form, one RPC, `LoanService.CreateLoan`, one transaction. The account, its terms and the repayment are each checked and saved by
the service that owns them, so there are no second rules. All their field errors are gathered first (the account's failing, a stand-in
account lets the rest be checked), and then nothing is kept.

- "What is it for" chooses the kind: home and investment property are both a mortgage.
- The balance comes from transactions, so a file can be imported and the interest checked.
- The one rate is from the date of the amount owed.
- The forecast's terms need how often, the next date, the paying account and the end of the term. The amount is optional: left out, no
  recurring transfer is added and the forecast repays the minimum.
- With the rate, amount, dates and account all left empty, only the account is added.
- Offsets are asked for home loans only, each with an optional first day ([offset dates](2026-12-26-offset-dates-design.md)).
