# Forecast graphs by person

"Show each person" on `/forecast` shows each person's part of the household's figures in their colour. It is for the Household view of a
household of two or three. With one person chosen, their graphs are in their own colour and the choice isn't shown.

## Whose is what

- A person's part is what the person view already showed: their share of each account, by `Shares.Split`. An event's part is how far it
  moves their share of the balance, so parts add up to the household's to the cent, in every month and for every account.
- Money in or out of a joint account is divided by what each person owns of it, whoever earned or spent it. The page says so.
- Transfers between the everyday, offset and savings accounts are nobody's money in or out, whoever owns the two accounts. That is
  the household's rule, and the person view's too, so a stack is as high as the household's column. The balances do show such a transfer.
- Nothing is shown as "Joint": every account's owners add up to 100%, so everything can be divided.
- The page rounds to the dollar, so parts can look $1 out. The Excel file has the cents.

## The graphs

| Graph | By person |
|---|---|
| Cash flow | Two stacks a month: money in solid, money out hatched, each in the person's colour |
| Account balances | A band for each owner, with an amount for each. All owners of one account are above zero or below it together, so bands are true |
| Net worth | The household's line and one for each person. Not bands: one person can be below zero while another is above |
| Debts | All debts together, a band for each person. Each debt and each person at once would be too many lines; the table has each debt |

People also differ by shape (`OwnerLabel`), by dashes, and by order: the first is nearest zero. The colours pass the dataviz validator in
that order, light and dark. The first and third are close when they touch, which needs three people and a month without the second.

With the choice off, every graph is the household's alone. The net worth graph used to show each person always.

## How it works

- `RunForecastRequest.by_person` gives `RunForecastResponse.people`: each person's points, from the same run. The page asks once.
- The choice is `people=1` or `people=0` in the address, and a cookie, `prospera.each-person`, as the theme is. The address wins.
  Choosing is a form post, because opening a page changes nothing.
- The Excel export follows the address. It adds each person's columns after the household's on "Forecast by month" and "Forecast balances".
- In CSS, `.of-p1` to `.of-p3` give everything within them that person's colour.
