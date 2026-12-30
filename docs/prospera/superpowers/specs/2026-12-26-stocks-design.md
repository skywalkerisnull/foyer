# Shares: what is held and how it is doing

**Date:** 2026-12-26. **Parent:** [overall design](2026-12-25-prospera-design.md). **Status:** slices 1 and 2 are built, with the
Excel, search and demo data of slice 3. [As built](#as-built) says where that differs. Not built: linking entries to bank transactions,
a broker's file, fetched prices and US securities.

A household that holds shares wants to see what it holds and how that is doing. Today a shares account has only values typed in by date. Nothing knows what is held, what was paid or what a share
is worth.

Every decision here was made at design time. The owner can
overturn any of them. Two things only the owner can settle are under [Left to the owner](#left-to-the-owner).

**Nothing here is financial or tax advice. Prospera never buys, sells or moves anything: it records what the household did.**

## Outcome

A **Shares** page lists every holding with its price, the day's change, units, worth, gain and dividends, for the household and for
each person. A strip on the overview gives the same at a glance. The household enters what it bought, or imports its broker's file.
Prices are typed, pasted, or, once the owner turns it on, fetched once a day. The account's balance is worked out from the holdings,
so net worth, goals and the forecast all read the one figure.

## Words

- **Security**: something with a code that can be held: a share, an exchange-traded fund, or an unlisted fund. One row for the household.
- **Holding**: one security in one shares account. It is not stored: it is what that account's entries add up to.
- **Entry**: one thing that happened to a holding: a buy, a sale, a dividend and so on.
- **Price**: one security's closing price on one date.

The page is called **Shares**, as the account kind is; search also finds it by "stocks", "ticker", "portfolio" and "ETF".

## Whole numbers only

Money stays `long` cents. Two things here are not money and need finer steps. Both are still whole numbers.

| What | Held as | Named | Why that step |
|---|---|---|---|
| Units | `long`, hundred-millionths of a unit | `units_e8` | Brokers that sell parts of a US share record four or more places; eight covers them. Up to 92 billion units |
| A price for one unit | `long`, millionths of a dollar, in the security's currency | `price_micros` | Prices under a cent, and brokers' averages to six places |
| US dollars for one Australian dollar | `long`, millionths | `usd_per_aud_micros` | The Reserve Bank publishes four places |

- **Money that changed hands is entered and stored in cents, and is the truth.** A buy records the units and what was paid in all. Its
  price per unit is worked out for display only, so cost is never units times a rounded price.
- **Worth** is the only place units meet a price: `units_e8 × price_micros ÷ 10¹²` gives cents. For a US security that is then
  `× 1,000,000 ÷ usd_per_aud_micros`. The sum is done whole in `Int128` and rounded **once**, to the cent, halves away from zero.
  120.5 units at $98.765 is 12,050,000,000 × 98,765,000 ÷ 10¹² = 1,190,118.25, so $11,901.18.
- Worth is rounded for each holding. Totals add the rounded holdings, so a column always adds up to its foot.
- A person's part is split by `OwnershipShares`, as every balance is, so the parts make up the whole.
- A percentage is basis points, rounded halves away from zero. No money figure is ever worked out from a percentage.
- No `decimal`, `double` or `float` anywhere in this, the yearly rate below excepted, which says so.

## One truth for the account

`BalanceSource` gains **`BALANCE_SOURCE_HOLDINGS`**, for shares accounts only. Its balance on any day is the worth of its holdings:
the units held at that day's end, at the last usable price on or before that day. `AccountBalances` and `AccountHistory` work it
out, so everything that reads a balance gets it without knowing about shares: net worth and its history, goals, the forecast's
starting point, the accounts list, the Excel sheets.

- Nothing is written to recorded values. No total is stored, so correcting an old entry corrects every past figure.
- **Changing over.** An account with typed values becomes a holdings account with "Track what this holds". Its typed values stay
  as its history up to the day before its first entry; from then on the holdings decide, and values can no longer be typed. This is
  the one case where `UpdateAccount` lets the source change on an account with values. It changes back only once it has no entries.
- A shares account may stay on typed values for ever. Super stays on values.
- **Cash is not in it.** A broker's cash account is an ordinary transaction account, entered or imported as any bank account is.
- The balance's date (`value_date`) is the oldest price date among its holdings, so an old price shows the account as old, as now.
- The forecast keeps its own terms: yearly growth and income yield, as typed. The account page shows beside them what the last twelve
  months' dividends came to as a share of worth, as a hint. It changes nothing by itself.

## What they see

### The overview

A panel, **Shares**, below the budget glances and above net worth, because budgeting leads. One line of totals (worth, the day's
change in dollars and percent, as at which close), then one row a holding, biggest first, eight at most and "See all 11". It does not
scroll or move by itself: a moving strip can't be read by everyone and can't be paused without script. It is absent until
something is held.

### /shares

In the navigation after Loans, under More on phones. From the top:

1. **Totals**: worth, the day's change, gain over the chosen period, dividends in the last twelve months. Household, then a column each.
2. **Period**: `.segmented` links for 1 month, 3 months, 6 months, 1 year, This financial year, All. The period is in the address.
3. **Worth against what was put in**: one chart, two lines. The gap between them is the gain. Its data table is under it, as for every chart.
4. **Holdings**, grouped by account, the account's owners and their shares in the group's head:

   | Column | What |
   |---|---|
   | Code and name | `VAS` Vanguard Australian Shares; opens the holding |
   | Price | The last close, with its date when it isn't the last weekday |
   | Day | That close against the one before: percent, and dollars for these units |
   | Units | To as many places as are held, no more |
   | Worth | Units at that price |
   | Gain | Dollars and percent over the period chosen |
   | Dividends | Paid in the last twelve months |

   A column for each person appears in the person's view, as on Accounts: their part of worth, gain and dividends.
5. **How it is spread**: a bar for each holding's part of the total. Bar widths only, as the CSP allows.
6. **Sold**: holdings with no units left, under a link, with what they made in the end.
7. Links: Add a buy, Record a dividend, Import a broker's file, Prices.

### A holding: /shares/{accountId}/{securityId}

The figures above for one holding; a chart of its price with a diamond at each buy and sale; a chart of its worth against what was
put in; its entries, newest first, each editable; its dividends by financial year; and the working of its gain in three lines: on
what is still held, on what was sold, and dividends.

A shares account's own page shows its holdings at its top and links here, as a loan's page shows its loan.

### At 390 px

The holdings table becomes a list. Each row is two lines and one link, at least 44 px high:

```
VAS                         $11,901.18
120.5 at $98.77 · +0.6% · up $1,204.10
```

Totals stack. Charts use their narrow drawing. The period links wrap to two rows of three. Nothing scrolls sideways.

### "How they are doing"

It means one thing, said the same way everywhere: **what you have now, plus what it has paid you, less what you put in.**

- **Gain in dollars** over a period = worth at the end − worth at the start − what was paid for buys in between (brokerage included)
  + what sales brought in (after brokerage) + dividends paid out in cash. For "All" the start is nothing, so it is simply worth now,
  plus sales and dividends, less everything ever paid. It needs no choice of which shares were sold.
- **Gain in percent** = that gain ÷ the money that was at work: worth at the start, plus each amount put in during the period counted
  for the part of the period it was there, less each amount taken out likewise. A buy half-way through a year counts as half its
  size. (This is the modified Dietz method; the page calls it "return on the money you had in it".) All of it is whole numbers of
  cents and days.
- **A year**, shown only when the period is longer than a year: the yearly rate that, compounded, gives that percent. This one
  figure is worked out with `double` and rounded to a basis point; it is a rate, and nothing is worked out from it.
- **The day's change** is one close against the one before, for the units held now. It names its date. It is never called "today"
  unless the price is today's.
- A dividend that was reinvested is both paid to you and put back in, so it changes units and worth but not what you put in.
- **Cost of what is held** is the average: a sale takes away cost in proportion to the units sold, rounded once, and the rest stays.
  So gain on what is held, gain on what was sold and dividends add up exactly to the gain above. **This is not the capital gain for tax.**
- When a holding's cost isn't known, gain since the start is "cost not known", with a link to add it. Every period that starts
  after it arrived still works, because the worth at a period's start is known from a price.

Every panel with these figures says the prices' date and, where one was fetched, "Prices from (the provider)".

## What they enter

One form for each, a `RevealForm` with `Field`s named after the proto fields, each also a plain post.

| Entry | Asks | Does |
|---|---|---|
| **Already own** | Code, units, the date they are counted from (today by default), what they cost in all (may be left empty), the price then (needed only when no cost is given) | The smallest start: "I own 120 of VAS, bought for about $10,000". Cost is marked as an estimate, or as not known |
| **Buy** | Date of the trade, units, paid in all, brokerage within that | Adds units and cost |
| **Sell** | Date, units, received in all after brokerage, brokerage | Takes units; refused if more than are held that day |
| **Dividend** | Date paid, cash amount; optional franking credit, franked and unfranked parts, tax withheld abroad | Counts as paid out. Changes no units |
| **Dividend reinvested** | The same, plus units received and any cents carried forward by the plan | A dividend and a buy of the same amount in one |
| **Transfer in / out** | Date, units, cost if known (in), or the other shares account | Units arrive or leave with their cost. Nothing is gained or lost |
| **Split or consolidation** | On the security: date, new units for old (2 for 1; 1 for 10) | Every holding's units from that date; cost unchanged |
| **Correct units** | Date, the units the statement says | The difference, at no cost: for rounding after a split or a plan's leftovers |

- The date is the trade's date, not the day the money moved. The settlement date may be added.
- A security is made on first use: code, exchange (ASX, US or Not listed), name and kind. "Not listed" is for unlisted funds, which
  are priced by hand and never asked of a provider.
- An entry dated before a later sale is checked again: units may never go below zero on any day.
- Options, short sales, margin loans and rights issues are out. A takeover paid in shares is a transfer out and a transfer in.

### The money leaving the bank

A buy is money moving from a bank account into shares. It is not spending, and must not be counted twice.

- The bank transaction is **a transfer to the shares account**, by the rule that exists (`MarkTransferToAccount`): it loses its
  category and is no envelope's spending. The shares account's balance never comes from transactions, so the money is counted once:
  the bank falls by what was paid, and shares rise by what the units are worth, which is about the same less brokerage.
- An entry may point at that bank transaction (`transaction_id`). Prospera suggests one when exactly one unlinked transaction, on
  any account, has the entry's amount and is dated from the trade's day to five days after. A person accepts it; one button links all
  that are unambiguous, as for transfers. Linking marks the transfer. A sale is the same with money coming in.
- A **dividend paid in cash** is income, not a transfer: the bank transaction keeps a category and counts as money in. The dividend
  entry only remembers it for the return. It may point at the bank transaction so the page can say which dividends have arrived.
- Deleting an entry leaves the bank transaction as it is.

### A broker's file

`ImportService` learns a second kind of draft, for a holdings account: rows are trades, not bank lines. The steps are the ones the
household knows: upload, map columns, preview, confirm, undo.

- **CSV by mapping**: date, code, buy or sell, units, price, amount, brokerage, reference. The mapping is remembered for the
  account. When a row has an amount, the amount wins; otherwise units × price is rounded to the cent by the rule above.
- No broker's layout is built in at first. The research could not confirm any broker's columns from its own pages, so presets are
  added one at a time from an invented file in that broker's layout, once the owner names the broker.
- A row is already imported when its reference matches, or its date, code, direction, units and amount all do.
- A row that would sell more than is held is a problem row and is never saved; the preview says which earlier trades seem missing.
- Unknown codes are listed in the preview and made on confirming.
- The file is gone once confirmed, discarded or a day old, as now. Entries remember their import. **Undo removes exactly them** and the
  securities it made that nothing else uses; it is refused if a later entry would then sell more than is held.

## Where prices come from

Three sources, in this order of trust for any one day: **typed or pasted** by a person, then **fetched**, then **the price of the
household's own trade** that day. A typed price is never overwritten by a fetched one.

### Always there: by hand

- **Type** a price and date for a security, on the Prices page or the holding.
- **Paste** many at once: lines of `code, date, price` (or code and price, meaning today), copied from a broker's holdings page or a
  spreadsheet. It previews before saving, and goes by post.
- **Every buy and sale gives a price** for its day, so a holding is never without one.

This is all of slice 1 and needs no account anywhere. The household can stay on it for good.

### Fetched: what was found

Read on **2026-12-26**, from each provider's own pages. What they would not show is said.

| Provider | ASX end of day | US | Cost | Key | Terms that matter here |
|---|---|---|---|---|---|
| **EODHD** | Yes; "Bulk download for all ASX tickers" | Yes | Free: 20 calls a day, 1 year, no bulk. "EOD Historical Data: All World" US$19.99 a month or US$199 a year: 100,000 calls a day, 30+ years, bulk, splits and dividends | Yes | Storing: "Non-Professional users may store, manipulate and analyse the data for private, non-commercial purposes", and may keep it after cancelling. But: "A personal subscription is for one person"; no "sharing your account or API key with anyone, including family members"; "displaying the data to anyone else, for example ... in an app used by others ... is not permitted"; "use by several people" is commercial |
| **Twelve Data** | An add-on, "from $120/year", on an eligible paid plan; Grow is US$29 a month | Free plan: US, 800 calls a day | US$29 + add-on | Yes | "Licensed for personal or internal use: the data stays with you or your own company". Terms: no storing "beyond permitted timeframes", and delete all data within 30 days of ending |
| **Alpha Vantage** | **Not in its documentation.** Old reports of a `.AUS` suffix; unconfirmed | Yes; raw daily closes | Free: 25 calls a day. Paid from US$49.99 a month | Yes | "For personal, non-commercial use". Commercial means a business, or "commercial activity that allows individuals or entities other than User to access information". Says nothing about storing |
| **Marketstack** | Not named on its pages; its ticker list showed US exchanges only | Yes | Free: 100 calls a month, non-commercial. US$9.99 a month: 10,000 | Yes | Terms could not be read: its link leads to an index of its owner's documents |
| **Tiingo** | Not stated | Yes | Free: 1,000 calls a day | Yes | "You may not display or share the data with another person" |
| Financial Modeling Prep, Finnhub, Stooq | Could not be read (refused or empty) | | | | Not considered |
| **Yahoo Finance** | No API is offered | | | | Its terms forbid automated collection "without our express, prior permission". **Not used** |
| **The ASX's site** | No public API; data is sold | | | | Its terms forbid scrapers and allow personal viewing only. **Not used** |
| Google Finance | Only inside Google Sheets | | | | Not a source for a server |

Sources: [EODHD pricing](https://eodhd.com/pricing), [personal use](https://eodhd.com/help/personal-use),
[commercial use](https://eodhd.com/help/commercial), [storage](https://eodhd.com/help/storage),
[terms](https://eodhd.com/financial-apis/terms-conditions), [ASX data](https://eodhd.com/asx-data),
[bulk API](https://eodhd.com/financial-apis/bulk-api-eod-splits-dividends);
[Twelve Data pricing](https://twelvedata.com/pricing), [terms](https://twelvedata.com/terms);
[Alpha Vantage terms](https://www.alphavantage.co/terms_of_service/), [documentation](https://www.alphavantage.co/documentation/),
[premium](https://www.alphavantage.co/premium/); [Marketstack pricing](https://marketstack.com/pricing);
[Tiingo pricing](https://www.tiingo.com/about/pricing); [Yahoo terms](https://legal.yahoo.com/us/en/yahoo/terms/otos/index.html);
[ASX terms of use](https://www.asx.com.au/content/asx/home/legals/terms-of-use.html);
[RBA exchange rates](https://www.rba.gov.au/statistics/frequency/exchange-rates.html), [RBA copyright](https://www.rba.gov.au/copyright/).

### The choice

- **First choice: EODHD, the All World personal plan, US$19.99 a month.** It is the only one found that states ASX end-of-day prices,
  US prices, splits, a whole exchange in one request, and the right to store prices and keep them. **Its personal plan is for one
  person, and Prospera shows prices to two.** On its own words that is not covered. So it is used only once EODHD has agreed in
  writing that two partners in one household, on their own server, are within the plan, or has quoted a licence that is. It tells
  people to ask `sales@eodhistoricaldata.com` and to say what is used, how, and who sees it. Until there is an answer, prices are by hand.
- **Fallback: Alpha Vantage's free key, for US codes**, whose terms turn on the use being private and not commercial and don't
  mention one person. Whether it carries ASX codes must be tried with a well-known code before it is relied on for them. Twelve Data
  is the documented ASX alternative, at about twice the cost, and it requires deleting the prices when the plan ends.
- **Never**: Yahoo, the ASX's site, or any page whose terms forbid automated reading.
- Providers sit behind one interface, `IPriceSource`: "closes for this exchange on this date" and "splits for this exchange on this
  date". Changing provider is one class and one setting.
- Reaching an outside service is new for Prospera, so slice 5 starts with an ADR for it.

### The Australian dollar

The Reserve Bank's daily rate, from its feed (`https://www.rba.gov.au/rss/rss-cb-exchange-rates.xml`). No key. It is published "daily
except on public and bank holidays observed in New South Wales", under Creative Commons Attribution 4.0, so the Prices page says
"Source: RBA". A rate can be typed, like a price. The request names no security.

## Privacy

Asking for a price tells the provider which codes this house watches, from which address, under which account.

- **What is sent:** an exchange code, a date and the key. **Never** units, amounts, names, people or accounts. There is nothing else in
  the request: no cookie, no referrer, and a user agent that says only `Prospera`.
- **Blunted by asking for everything.** Prospera asks for the whole exchange's closes for the day and keeps only the codes it holds,
  discarding the rest unread. The provider learns that this key wants "the ASX", and nothing about which codes. History for a new
  code is filled the same way, a day at a time (a year is about 25,000 of the 100,000 calls a day). A provider that can't serve a
  whole exchange is asked for held codes one by one, and the Prices page says so before it is turned on.
- **Off until turned on, twice.** The server must have the key (`Prices:Provider`, `Prices:ApiKey`, in the server's environment file
  beside its other secrets; never in the database, on a page, in a log or in an export). And a person must turn on "Fetch prices" on
  the Prices page, which says what is sent and to whom. Either person can turn it off; turning it on or off is in the change log.
- The key goes in the request's address, as the provider requires, over TLS. Request addresses are not logged
  (`System.Net.Http.HttpClient` stays at Warning), and failures are logged without their messages (`SafeFailures`).
- Logs and traces say how many prices came and whether it worked. Never a code, a price or a count of units.
- The browser never talks to the provider. The CSP is unchanged.
- The account with the provider is the owner's own, under an address they choose.
- The demo household's securities are all "Not listed", so they are never asked of anyone.

The research for this design sent nothing about the household: only general terms and well-known codes.

## Schedule and failure

- **When.** A hosted service runs at 07:30 and 19:30 in the household's time zone. The evening run follows the ASX close; the
  morning one catches what was late, and the US close. Each asks for the days since the last price it has, a week at most. "Fetch now"
  on the Prices page does the same, at most once in ten minutes. Nothing is fetched when a page is opened, because pages are
  fetched ahead and opening one must change nothing.
- **Holidays and weekends.** No calendar is kept. A day without trading has no price, and the last one stands with its date. The
  date is the provider's, never assumed.
- **Old.** A price is shown with its date whenever it isn't the last weekday's. It is marked old (`.stale`) when more than five days
  old, which outlasts Easter and Christmas. The account's balance carries the oldest date among its holdings.
- **Late or missing.** The run notes what it got. After three days with nothing for a held code, the Prices page and the holding say
  "No price since 18 Dec", with a link to type one. A failed run is shown on the Prices page; nothing else stops working.
- **Absurd.** A fetched close that is zero, negative, or more than 40% from the close before is kept but **held**: not used for worth
  or charts until a person chooses "Use it", "It was a split" (which asks the ratio) or "Leave it out". A typed price is believed.
- **Splits.** Stored prices are closes as traded, never adjusted ones, which change after the fact and fold dividends in. A split
  the provider reports is offered for a person to accept, never applied by itself.
- **A code changes.** The security's code is edited; its entries and prices stay with it. The old code is kept as a past code so that
  search and imports still find it.
- **Delisted or taken over.** "No longer trades from" a date, with a final price typed (often nothing). It is not asked for again.
- **US securities.** Price and dividends are in US dollars. Worth uses the last Reserve Bank rate on or before the price's date. A
  buy records the Australian dollars that left, which is its cost, and may also record the US dollars. The rate's date is shown
  when it is old.
- **Corrections.** A later run replaces a fetched close for the same day if the provider changed it. Typed prices are left alone.

## Tax

**Out of the first version:** capital gains by parcel, the twelve-month discount, losses carried forward, franking credits in the
tax estimate, foreign income tax offsets, and the cost base changes in a fund's yearly tax statement. The gain shown is by average cost
and is labelled "not the gain for tax". The forecast's tax model stays as it is.

**Recorded now, so that none of it has to be asked again:**

- Every buy as its own entry with its **trade date**, units, amount and **brokerage apart**: these are the parcels.
- Every sale with its trade date, units, proceeds and brokerage. Which parcels it sold is a choice made at tax time, so a later
  version adds a table for that choice and nothing here changes.
- Reinvested dividends as parcels at what the dividend was.
- On a dividend, when the statement is to hand: franking credit, franked and unfranked amounts, and tax withheld abroad. All optional.
- Whether a cost is exact, an estimate or not known.
- Splits, with their dates and ratios. Transfers that carry cost with them.
- For US securities, both currencies where given, and the rate of the day.
- Who owned the account, in what shares: already kept.

## Contract and tables

### Contract

`accounts.proto`: `BALANCE_SOURCE_HOLDINGS = 3`. `imports.proto`: a kind on a draft, trade rows, and a trade mapping. A new
`shares.proto`, `ShareService`, every message, field and RPC commented, REST under `/v1`:

| RPC | Does |
|---|---|
| `ListHoldings` | Holdings for a period, with totals and each person's part. Changes nothing |
| `GetHolding`, `GetHoldingHistory` | One holding and its working; its daily worth, put in and price |
| `ListEntries`, `CreateEntry`, `UpdateEntry`, `DeleteEntry` | Entries. `ABORTED` on an older version; `FAILED_PRECONDITION` when units would go below zero |
| `LinkEntry`, `UnlinkEntry`, `ListEntryLinkSuggestions`, `LinkUnambiguousEntries` | An entry and its bank transaction |
| `ListSecurities`, `CreateSecurity`, `UpdateSecurity`, `DeleteSecurity` | Securities; deleting only when unused |
| `RecordSplit`, `DeleteSplit` | Splits on a security |
| `ListPrices`, `RecordPrice`, `DeletePrice`, `RecordPrices`, `ResolveHeldPrice` | Prices by hand, many at once, and the held ones |
| `GetPriceSettings`, `SetPriceFetching`, `FetchPricesNow` | Whether fetching is on, the last runs, and a run now |

Errors come from `RpcErrors` and quote nothing typed. A code, like a name, is never in an error or a log.

### Tables

Each with its `IEntityTypeConfiguration`; editable ones map `Version` to `xmin`. One forward-only migration a slice. No JSON columns.

| Table | Holds |
|---|---|
| `securities` | id, exchange, code, name, kind, currency, no longer trades from; unique on exchange and code |
| `security_past_codes` | security, code, until |
| `security_splits` | security, date, new units, old units |
| `security_prices` | security, date, `price_micros`, source (typed, fetched, trade), held, when fetched; one a security a day and source |
| `exchange_rates` | currency, date, `usd_per_aud_micros`, source |
| `holding_entries` | id, account, security, kind, trade date, settlement date, `units_e8` (signed), `amount_cents`, `brokerage_cents`, cost known / estimate / not known, `franking_credit_cents`, `franked_cents`, `unfranked_cents`, `withheld_cents`, `carried_forward_cents`, `foreign_amount_cents`, the other account of a transfer, reference, bank transaction, import |
| `price_settings` | one row: fetching on, by whom, when |
| `price_runs` | when, which exchange, how many prices, outcome; kept 90 days |

### Where it meets the rest

- **Change log.** `record_type` gains `"security"` (its splits and typed prices too), `"holding_entry"` and `"price_settings"`. Fetched
  prices are not changes by a person and are not logged one by one; `price_runs` is their record.
- **Excel.** `/export/shares`: sheets Holdings, Entries, Dividends by financial year, and Prices for what is held. The account's
  balance is already in the net worth and accounts files. Codes and names go in as text, never formulas. Units are numbers with
  their own format; no cell holds a floating money figure the page doesn't show.
- **Search.** A group **Shares**: a holding by its code, past code or name, leading to its page. Kind words `shares`, `stocks`, `etf`
  and `dividend`. A money word also finds entries of that amount. `SearchPlaces` gains the page and "Add a buy", "Record a
  dividend", "Import a broker's file", "Prices".
- **Import removal.** As above: undo takes out exactly what the import saved, or is refused with the reason.
- **Goals.** A goal on a shares account reads its balance as before. Its recent pace uses day-end worth.
- **Net worth.** Unchanged, through the balance. Its history becomes daily for these accounts where it was stepped.
- **Assistant access.** Nothing new reaches an assistant by itself: answers there are written field by field. `list_accounts`
  already gives the account's balance. A later `list_holdings` may give code, name (as outside text, cut to 100 characters), worth,
  gain and dividends for a period, and owners. Worth less gain is the cost, which is one trade when there was only one: settle that
  first (see the assistant access design). `list_accounts` leaves out the price's date for these accounts. **Never** single entries, references, notes, the broker, the price settings or the
  key. **And never a provider's prices**: handing them to the company behind an assistant is passing them on, which the terms read
  above forbid. Whether worth worked out from fetched prices may go is asked of the provider with the question above; until it
  is answered, `list_holdings` waits.
- **Demo data.** The "Index funds" account becomes a holdings account at Tallow Street Invest with invented, **Not listed**
  securities whose codes can't be mistaken for real ones: `TSAU1` Tallow Street Australian Index, `TSWD1` Tallow Street World Index,
  `KSTR1` Kestrel Infrastructure. An "already own" entry on 1 June 2025, a $500 buy each month linked to the bank transfer that
  exists, half-yearly dividends (one fund reinvests), one 2 for 1 split. Prices are a seeded walk from the tool's SplitMix64, one a
  weekday until 20 August 2026 and none after, so the account shows as old, as it does now. The same seed gives the same prices.
  `extend` adds this to an earlier load.
- **Tests.** Invented data only. The price source is a fake behind `IPriceSource`; no test reaches a provider. `PageCheckTests`
  gets lines for `/shares`, a holding and Prices. Unit tests pin the rounding with the sums in this design.

## Slices

Each is worth releasing by itself. The first four need no provider, key or outside request.

1. **Holdings by hand.** Securities, "already own", buys and sales, typed prices, the new balance source with changing over,
   `/shares` as a table with worth and gain since the start, the account page, the change log.
2. **How they are doing.** Dividends, reinvestment, splits, transfers and corrections; periods; the percent and yearly figures; the
   charts; a holding's page; the overview panel; pasting prices; the 390 px list.
3. **Around it.** Linking entries to bank transactions; Excel; search; demo data.
4. **A broker's file.** Trade drafts in `ImportService`, mapping, preview, undo.
5. **Fetched prices.** The ADR, `IPriceSource`, EODHD by whole exchange, the switch and its page, the schedule, held prices, old and
   missing prices. Only after the owner has the provider's answer.
6. **US securities.** Currency on a security, the Reserve Bank's rate, both currencies on an entry, tax withheld.
7. **Later, each with its own design:** capital gains by parcel and franking (with release 4, Fuller tax); `list_holdings` for
   assistants; codes that are watched but not held.

## As built

Slices 1 and 2, and of slice 3 the Excel file, search and demo data. No request goes to any outside service, and nothing on a page suggests one. Where this
differs from the design above, this section is what holds.

- **A trade's price isn't stored.** It is worked out from the day's entries each time, so correcting a buy corrects the price with it. A price a person
  entered for that day wins. What "already own" or a transfer in cost gives a price for its day only while no entered or trade price is there up to
  that day: it may be from years ago, and a price counts for everyone's units. It has a source of its own, and pages say so. A reinvestment plan's
  price isn't used, as it is often discounted.
- **A price far from the last one is refused until it is said to be right:** more than double or less than half, after any split between. Most are a slip or a split
  not entered yet. The API's `far_is_right` says so; pages show a tick for it, and the last price beside each new one. `CheckPrices` compares without saving, for pasted
  lines. What units cost is nothing to compare with.
- **The recorded values count until the first day that ends with units held**, not until the first entry. So a dividend from before then doesn't wipe the account's history.
- **To the forecast a holdings account is complete to the day before it starts**, however old its prices: money already put in isn't put in again. Until a buy is
  entered, money moved to pay for it is in neither account's balance.
- **The other side of a transfer isn't stored.** A transfer between two accounts here is one entry on the account the units left, and both accounts
  show it. So its cost follows when an older buy is corrected.
- **Order in a day:** a split, then units that came, then transfers between accounts, then sales and dividends, then corrections. A price dated on a split's
  day is for the new units.
- **All time counts units that came or went without a trade at their cost**, so that gain is held + sold + dividends to the cent. Any other period
  counts them at that day's worth, which needs no cost.
- **The percentage leaves out days with nothing held**, from the period and from how long each amount was there. Money that came out and went back in later wasn't at
  work between. Cash dividends are what the money made, not money taken out. The yearly rate needs more than 366 days held.
- **The yearly rate is in whole numbers too**, not `double` as designed: powers are compared by logarithms worked out bit by bit. So nothing here is floating point.
- **A correction keeps the units the statement gave**, not how far off they were. So an entry added before it later, or a split, doesn't change what there were on that
  day. How far off it is now is worked out for the page.
- **A correction to no units** turns the cost that is left into a loss on what was sold. Cents a plan carries forward are recorded and not counted.
- **Each person's part** is split over the running total of the account, not holding by holding. So the parts add up both across a holding
  and down to that person's part of the account, which is what net worth shows.
- **The day's change is called "Last move"**, because prices are typed, and may not be a day apart. It is only told when the price before the last is within a week
  of it. The total is of the holdings priced on the latest date.
- **An old price** is one more than 5 days old unless the home chose otherwise, which outlasts Easter and Christmas. What no longer trades is never old. The account and the overview still use 90 days.
- **The lower line of the chart** is what was put in less what came out, where dividends in cash came out too. Otherwise the gap wouldn't be the gain.
- **Trades on the price chart** are marked with words, at up to three of the latest that are far enough apart, not diamonds: the chart's diamond means "an account was added", and monthly buys would cover the line.
  A security under $10 is charted as the price of 100 or 10,000 units, as the chart's smallest step is a dollar.
- **Entries have a page**, `/shares/add?kind=buy`, not a form in place for each of eight kinds. Search can then lead to "Add a buy". An entry is edited on the holding's page.
- **A new shares account is made on /shares** and starts with holdings. On an account's own form a shares account still goes by values, and "Track what this holds" changes it over.
  Net worth can't move on changing over: until the first entry's day, the recorded values still count.
- **No `CreateSecurity`**: a security is made by its first entry. Deleting one is in the API only.
- **The person view** has no chart; the chart is the household's.
- **Dividend yield** beside the forecast's terms is only shown once the account has held something for a year.
- **An entry is found by its amount** in search only when its holding isn't in the results already.
- **Demo data:** the buys and cash dividends are read from the household's bank history, so both sides agree. Two funds have a price for every weekday; Kestrel's stop on the day of the
  last recorded value, so both a fresh and an old price can be seen. `extend` adds this to an earlier load. `catch-up` moves the money and doesn't add a buy.
- **One migration**, `AddHoldings`, for both slices. Columns for bank transactions, imports, fetched and held prices and US dollars come with their own slices.

Known limits: every figure is worked out on each request from all entries and prices, which is quick for a household's few holdings. A gain over a period needs a price near its start;
the last one before it is used, however old. Entries hold one amount in Australian dollars.

## Left to the owner

1. **The provider's answer.** Write to EODHD as above, or decide to stay with prices by hand. Nothing else in the design waits on it.
   If the answer is no and fetching is still wanted, the choices are a licence at their quoted price, or Twelve Data with its ASX add-on.
2. **Which broker**, so that its file's layout can be a preset. An invented file in that layout is enough; no real one is needed.

## Left to the builder

Class structure, indexes, exact wording, the charts' drawing within the design reference, and the times of the two daily runs.
