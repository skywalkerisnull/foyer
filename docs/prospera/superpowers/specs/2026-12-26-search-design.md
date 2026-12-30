# Search

One place to find anything the household has entered, and to get to any page.

## The API

`SearchService.Search` (`POST /v1/search`) takes text and answers groups, the best first: accounts, shares held, transactions, bills and
income, envelopes, categories, goals, what-ifs and people. A group has its total and up to five hits (the newest five
transactions). It is a post, though it changes nothing, so that the text is in no address and reaches no log.

- Every word must match, in any order, ignoring case. At most 100 characters.
- A word that reads as money (`42.50`, `$1,200`, `4821`) also matches transactions and bills of that size, in or out.
- A holding is found by its code, a code it had before, or its name, and by `shares`, `stocks`, `ticker` or `etf`. An entry is found by its amount.
- Kind words find their kind: `mortgage`, `home loan`, `credit card`, `super`, `bill`, `goal`. A kind's word is meant when
  typed whole, or from its fourth letter.
- Ranks: exactly the name, then its start or its kind named ("loan" leads with the loans), then the starts of its words,
  then anywhere. Closed accounts and ended bills
  come last in their group. Equal groups keep the order above.
- A household has few of everything but transactions, so those others are read whole and matched in memory. Transactions are
  matched by the database (`TransactionSearch`), with `%` and `_` taken as themselves. There is no new index.
- `ListTransactions` has `search`, which uses the same matching, so "See all N" shows exactly those N.

The forecast is not run for a search: running it costs far more than the rest together. "paid off", "warnings" and the like
lead to the forecast's pages.

## Pages and things to do

`SearchPlaces` is the one table: every link in `AppPages`, and actions such as "Add a loan" or "Theme", each with other
words for it. An entry shows only once its page exists. They lead the results when the text is a name of one, or its
start; otherwise they follow.

## On screen

- `/search`: a field, results in groups with counts, each row one link to the thing. A transaction opens
  `/transactions/{id}`. What has a panel opens it over the results.
- Wide screens have a field at the top of every page, over its title; `/` focuses it. Phones have a bar over every page of `MainLayout`
  with the brand, search and your profile, which is no longer under More.
- Results come 250 ms after typing stops (`POST /search/results`, with the antiforgery token). The count is said to screen
  readers. Down and up move through the results.
- Without a script, Enter posts to `/search/show`. `/search?q=` also works.

## What is typed

It is never logged by the server. With a script it is in no address: the field at the top swaps in `/search` and fills it there
(`js/app.js`), and keeps the text in memory so that back from a result shows the results again. The one exception is "See
all N", which leads to `/transactions?search=`, as that page's filters are its address.

A form with `data-changes-nothing` posts without `js/pages.js` treating it as a change.
