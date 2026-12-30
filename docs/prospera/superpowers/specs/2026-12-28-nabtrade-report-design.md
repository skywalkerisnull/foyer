# Shares from nabtrade's report

Shares can be brought in from a broker's report instead of typed; nabtrade's is the first supported. This replaces "A broker's file" in `2026-12-26-stocks-design.md`. Rows here and in tests are invented.

## The file

"Transactions report", an old Excel file (`.xls`), a sheet for each part, headings on the second row, footnotes below the rows.

- **Domestic Holdings**: Account, Description, Code (`ABC.ASX`), Quantity, Portfolio %, Market Price, Market Price As At, Average Price, Market Value, Gain/Loss, Gain/Loss %.
- **Domestic Portfolio Transactions**: Account, Description, Code, Date, Movement Type, Confirmation Number, Exchange Currency, Quantity, Transaction Price, Value,
  Brokerage, Other Fees, Average Price, Multiplier, Settlement Amount (AUD).
- Summary, the two international sheets, and those of income (Interest, Domestic Dividends, Domestic Interest Distributions, International Dividends) aren't read. When any but Summary has rows,
  the page says how many were left out.

Sheets are found by name and columns by heading, wherever they are, footnote marks such as `(1)` aside. A missing column that is needed is named in the refusal.
Rows end at the first without a code. A row below that with a code is listed as unreadable, and then a holding the sheet doesn't have isn't taken as sold. What is on the domestic sheets in Australian dollars comes in, whatever market its code ends in: nabtrade gives some funds another one than `.ASX`. Others are counted as left out. A description that says the name twice over is read once.

## What the person does

1. Drops it on the import page, where every file goes. It is recognised by what is in it, not its name.
2. Says which shares account it is for: the only one is chosen already, and a new one can be made there.
3. Says what a word under Movement Type means, only when Prospera doesn't know it: a buy, a sale, a dividend taken as shares, units that came or left another way, or
   leave it out. The answer is remembered for the household.
4. Sees each security: what comes in, what is here already, and whether it ends at the units the report has. Then "Bring them in". Each has a tick. It is on, but for one that needs a
   closer look, which says why and comes in only when ticked: see below. One with an unexplained word, or that can't be right, has none.

Dropped among bank files, a report waits by itself, and their pages say so. A report of several nabtrade accounts goes into the one shares account, which the page says too.

The API enforces the ticks too: confirming names those that got their yes (`agreed_codes`), and the change record says how many.

The page also says when an open shares account is kept by its recorded value, as its shares could count twice.

## Whose report it is

Two people may each have an account there, and their reports mustn't mix. A keyed print of each of the broker's account numbers is kept with a report, made as those of bank accounts are, never the
number. A report goes by itself into the account that its number went into before. When the only shares account has had another number, or the number went into another account, nobody is
assumed: the person chooses, and ticks that the account is right (`is_right_account`). A dropped or undone report's prints are deleted.

## What the report lacks

When all holdings were read, whatever the account holds on the report's day and the report doesn't name is listed, with what to do: enter the sale, or change the code there first. Nothing is done
to it. A security that is new here, with units no trade explains, isn't ticked while something is missing that has as many units, or that an earlier report brought (it may have been traded since,
so the units needn't match). It may be the same one under a new code.

## What is made of it

- **Trades** become buys and sales on the trade's date. The amount is the settlement amount; without one, the value with brokerage and other fees added to a buy or taken from a sale.
  The movement says which way it went, not the sign. One with the wrong sign is asked about: see below.
- **Already here:** the same confirmation number, kind and day in that account, or when either has no number the same security, day, kind, units and amount. Equal numbers are paired first, and each
  entry answers for one row: two equal rows in one report are two trades. One with the same number but other units or another amount stays as it is here, and the page says how they differ. A number that different trades in the report share is none.
- **The units are as at** the last day of any price or trade in the whole report. A price's own day can be before the last trades, or long ago for a suspended share, and is only the price's.
- **A tick is needed** when
  - it doesn't end at the report's units, the report doesn't say how many there are, or a row has no amount;
  - an entry here has a new row's kind, day and units and nothing else accounts for it: it may be the same trade, typed without its brokerage. Both amounts are shown;
  - a trade typed here falls between the report's first trade and its last day, and the report doesn't have it: it may be one that comes in, typed on another day. The page says which. One that a
    report brought, or that went to or came from another account here, isn't asked about, and nothing is when no entry comes in. Outside that time it is asked about
    when one of its kind and units comes in within seven days of it;
  - units here are "already own" on a day after some of what comes in, and may include it. The page says to delete that entry first;
  - units would be made up as "already own" and something speaks against it: see below;
  - it is new here, and something held here is missing from the report: see "What the report lacks";
  - a row has the wrong sign: a buy with a minus, or a sale with the sign that fewer sales of the report have. It may take an earlier one back, so it doesn't come in, and nothing is made up for it. With as many
    sales of each sign nobody can tell, so all of them are asked about. Where every row that adds units has a minus, and there are several, that is how the broker writes them and they come in. One alone, or
    more with a minus than without, doesn't say which: they stay out, and the page says to enter the ordinary ones by hand;
  - a newer report is here and this one changes how many units there are. The two can agree on the older one's day by chance, as neither has the trades between them.
- **Units from before the trades** are what the report holds less what the trades and the entries here come to.
  - In an account without the security, they are "already own" on the first trade's day, which comes before that day's trades and takes its price. With no trades, on the day of the market price, at
    that price: a report of holdings alone comes into an empty account without a question.
  - With entries here, something is missing between them and the report. They need a tick, and come on the first day the report can speak for: that of its first trade, or of the price when it has
    none, and after the last report. Only when an older trade comes in as well do they come on that trade's day, as it may have needed them: that changes the days from then on, which the tick agrees to.
  - They need a tick too when a movement was left out, when a row of it couldn't be read or isn't in Australian dollars, and when they may be of a split that isn't here: the price fell to less than
    three fifths between two trades or to the market price; next to nothing is left of the cost for them, less than a fiftieth of what they are worth now; or they are as many as 2, 3, 4, 5 or 10 for 1 or 3 for 2
    would give, and there is no average, no two prices, or a cost left that may be all rounding of the average. Entering that split later would count them twice.
  - Still missed, and so the page says under such units that a split can't always be told, with nothing to tick: a split of a share that was partly owned before the trades, where the price rose
    since, as some cost is left; and, without an average, a split in any other ratio, or one with units owned before, where the price didn't fall that far.
  - With a correction here, or a split since, nothing is worked back.
  - What they cost is worked back from the average price, and is an estimate. Where all units were sold in between it can't be, and the cost is "not known".
- **Too few units:** where the trades come to more than the report holds, a split or a movement that was left out is the likely reason. The page says so and by how many. The person
  brings that security in anyway or leaves it. Nothing is made up to close the gap.
- **Market prices** are recorded for their day, except one for a day that has a price here. One far from the last price here comes in only with a tick of its own that says it is right (`price_codes`).
- **Which security:** the one on the ASX with that code now, or else the only one that had it before. A new one is an ETF when its name has that word, otherwise a share.
- **Rows that can't be kept,** such as a trade dated after today, are listed as unreadable by sheet and row.

## Undo

As with a bank file: from the import's page, at any time. It takes out exactly the entries, prices and securities it made that nothing else uses, unless they were changed since. It is
refused, with the reason, when a later sale would then sell more than is held, and while the account is closed. A price for a day on which any account still holds units stays, and so do all of
them when some day would be left without one.

**Known limit:** going back a version of Prospera to one without reports, and forward again, an entry that was edited in between keeps its report's id. Undo then removes it with the edit.

**Two reports that overlap:** confirming records what the report has that an earlier one brought. Where it ends at the units the report has, that is every entry that makes them up, those from before its
trades included: without them its units would be wrong. Otherwise it is only the rows it has itself. When the earlier report is taken out, those entries, prices and securities become the later
one's, and go with it. Of a security left out, nothing is recorded.

## How it is kept

- `share_reports`: the file, protected as bank files are, only while it is a draft and for a day; its account, state, who and when. `holding_entries`, `security_prices` and `securities` get its id:
  without it on a security, undo couldn't tell one it made from one that was typed. A person's change to any of them takes the id off, and so it stays.
  `share_report_numbers` has the prints. `share_report_recognised` has what a
  report rests on that an earlier one brought. `movement_words` keeps the answers. One migration, which adds only.
- Confirming works the plan out again with the account and securities locked. A token of the plan that was looked at goes with it, and another plan is refused as stale.
- Its own service, `ShareReportService`, not `ImportService`: nothing of a bank line's rules, balances or matching applies.
- `ExcelDataReader` (MIT, no dependencies) reads the file: an old Excel file is a file system inside a file, not worth writing a reader for. It never runs macros or formulas.
  Limits: 8 MB, 20,000 rows a sheet, 60 columns, 50 sheets, of which only the five named above are read.
- Excel keeps numbers in floating point. Each is turned into its shortest text and read from that as a whole number of cents, millionths or hundred-millionths, so none is ever added up as floating point.
- Logs say how many rows, never codes, units or amounts. No assistant can read any of it.
