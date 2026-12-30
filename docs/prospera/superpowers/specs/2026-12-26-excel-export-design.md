# Excel export

Every page of figures can be taken away as an Excel file, and **Export** (Set up) puts everything in one.

## What is in the files

| Page | File |
|---|---|
| Transactions | Every transaction the filters find, on every page. A split one has a row for each part, so amounts add up by category |
| This week, This month | Each envelope: carried in, budget, spent, moved, left. Planned against actual. For a month, its weeks |
| Forecast | Every month for the years and person shown: money in and out, repayments, interest, debts, net worth, each account's balance; each person's part of these when the page shows it. Tax years with their working. "Worth a look": everything it warns of, in the page's words. The assumptions, and what the forecast lacks |
| Goals | Each goal's figures, and its past, pace and forecast by month |
| Shares | What is held with worth, cost and the gain over the period shown; every entry; dividends by financial year; the prices entered |
| Overview | Net worth for the range shown, by person |
| Accounts | Accounts with their balance and each person's part, closed ones too. The person, assets or debts, and the grouping, as shown: a Group column, and by goals how each one is going |
| A loan's Interest check | A summary, each charge, and the working with live formulas: see [below](#the-interest-workbook) |
| Export | All of these, for everyone and for today, with recorded values, bills and income, and categories. Loan interest has one row for each loan, not its working. It says that the file isn't protected |

- With a category filter, only the parts of a split transaction in that category are in the file. "Whole transaction" has the full amount.
- With a person filter, joint transactions are in full, as on the page.
- Not in it: what-ifs, the change history, account terms, category rules and imports. It isn't a back-up.

## How it works

- A page's file is at `/export` and the page's own address: `/export/week?view=month` for `/week?view=month`. `ExportLink` makes
  the link, `ExportEndpoints` answers, and `ExportSheets` fills the sheets from what `ProsperaApiClient` gives.
- It takes the same sign-in as the page. When the API refuses, the browser goes to the page, which says why.
- Files are made in memory for each request and never kept. The answer is `no-store`. A new export is one `MapExport` line.
- **One at a time.** Ten large ones together took almost all of the container's 1 GB. `ExportTurn` lets one run, and the others wait up to
  30 seconds. After that the answer is 503 with a page that says to try again. A cancelled or refused request gives its turn back.
- **Names that repeat are told apart**, because nothing stops two people, accounts, envelopes or goals having one name. `ToldApart` gives
  "Everyday (ends 1234)" when the last digits tell, or else "Trip (1)" and "Trip (2)" in the order they were added. A name that is
  used once stays as it is. The interest workbook is about one loan and doesn't do this.
- The link has no `download` attribute: with it, a sign-in page that comes back instead would be saved as the file.
- `ListTransactions` has a `page_size` of up to 1,000, so 20,000 transactions take 20 calls rather than 400.
- **A transaction whose date changes between two of those calls** can be missed or come twice. `ListAllTransactionsAsync` compares what came
  with `total_count` on every page, and reads all of them again when they differ, three times at most. If they still do, it keeps the newer
  copy of any that came twice, and the file says that one may be missing.

## The interest workbook

For the owner or their bank to follow and change, from `/accounts/{id}/interest`. `InterestSheets` makes it from `CheckLoanInterest`.

| Sheet | What is in it |
|---|---|
| Summary | What to check first, and how many charges need something from the owner, if the check says so. How many charges are right, out, timing only, soon after another, waiting on the rate or on an offset's records, and can't be checked; the total by formula; how it is worked out, in words |
| Charges | Days, average rate, what the bank charged and later put right, what it should be, the difference, what is allowed for rounding, the result, and the likely cause or what is missing |
| Working | Each run of nights with the same balances and rate. Its days and interest are formulas; balances and rates are there to change |
| Corrections, Missing charges | Only when there are some |

- **Every change flows through:** Working to Charges by the charge's date, whatever order the rows are in, then to the total. A charge
  that a changed rate makes wrong joins the total, and one it puts right leaves it. The notes are words and don't change.
- **Its words are the page's**, from `InterestText`.
- **Count it?** is No for a charge that couldn't be checked, came soon after another, waits on the rate or an offset's records, or only differs in its days, so it isn't in the total. Someone who fills in its real rate can change
  that to Yes. One whose nights or balances aren't known has no sums at all.
- **More in offset than owed** bears no interest: `MAX(0, owed - offset)`. Money back that belongs to no
  charge comes off when a charge before it is out, and not below zero, on a line of its own. A charge that counts its own night has the nights the API gives, and the summary says so.
- **Waiting on an offset's records**, and on **an offset's date**, each has its own sum, by formula, outside the total. Yes under Count it? moves a charge from it to the total.
- **Is the rate settled?** is there, with No, when the check says to compare the rate first. The total is then words until it is Yes.
- **Rounding is the server's.** `Rates.Interest` rounds whole numbers, half a cent up. A spreadsheet has floating point, where half a
  cent can come out a trace below. The formula is `INT(ROUND(100 * sum, 7) + 0.5) / 100`. Interest is a whole number of 1/3,650,000 of
  a cent (1/3,660,000 by 366), so what isn't on a half is at least 0.00000027 of a cent from it: seven places clear the trace and can't move anything
  across. After that a half is exact in binary. Tested up to $100,000 of interest in a charge. One charge with nights
  by 365 and by 366 can come closer, and could be a cent out about once in ten million. Interest is never
  below zero, and differences are of whole cents, so no negative number is ever rounded at a half.
- It was recalculated in LibreOffice with the stored values taken out, and gave them all again. It hasn't been opened in Excel.

## The writer

`Workbook`, `Sheet` and `Cell` in `src/Prospera.Server/Excel` ([ADR-0003](../../adr/0003-own-excel-writer.md)). A sheet has, from the
top: a title, notes, facts (a name in A, a value in B) and one table. Each is a line, so addresses are known as they are written.

```csharp
var book = new Workbook();
var loan = book.AddSheet("Home loan", "Interest on the home loan", ["An estimate, not advice."],
    new("Month"), new("Owed"), new("Interest", Total: true));
var rate = loan.AddFact("Rate a year", Cell.Rate(600));                    // "$B$3"; facts come before rows
foreach (var month in months)
{
    var row = loan.NextRow;                                                // the row about to be added
    loan.AddRow(Cell.Date(month.End), Cell.Money(month.OwedCents),
        Cell.Formula($"ROUND({loan.At("Owed", row)}*{rate}/12,2)", Cell.Money(month.InterestCents)));
}
var interest = loan.Range("Interest");                                     // "C5:C16"; there must be a row
loan.AddTotals();                                                          // the columns marked Total

var summary = book.AddSheet("Summary", "Summary", []);                     // no columns: only notes and facts
summary.AddFact("Interest this year", Cell.Formula($"SUM({loan.FromElsewhere(interest)})", Cell.Money(yearCents)));

return Results.File(book.ToStream(), Workbook.ContentType, "home-loan-2026-12-26.xlsx");
```

**Cells.** `Text`, `Money` (cents), `Date`, `Number` (whole), `Rate` (basis points: 584 is 5.84%, and 0.0584 in a formula; or a
fraction), `Exact` (dollars as a fraction, for working that isn't rounded yet; shows four decimals), `Blank`, and `Formula`. `Money(null)` and `Date(null)` are blank.

**Formulas**
- `Cell.Formula(expression, cached)`: the expression is in English, with commas and no equals sign. A mistake throws where it can be seen.
- `cached` is what the formula comes to, worked out in Prospera. Its kind gives the format. Previews on phones show it; Excel works
  the formula out again on opening. Test that both agree: Excel rounds only where the formula says `ROUND`.
- `At(heading, row)`, `Range(heading)` (with dollar signs if `fixedInPlace`), `AddFact`'s result and `FromElsewhere(address)` give addresses. Don't write them by hand.
- **Never put text that a person typed or a bank sent in an expression.** Put it in a text cell and refer to that.

**What it takes care of**
- Cents become dollars digit by digit. Text is stored as text, whatever it starts with, and stays so when edited.
- Characters that XML doesn't allow are dropped, and text is cut to Excel's 32,767 characters.
- Sheet names lose characters Excel refuses, are cut to 31 and made different from each other. `Sheet.Name` is the result.
- Headings are made different from each other too, with a number. Totals go by the column's place, not its heading. `At` and `Range`
  refuse a heading that was given to two columns.
- Headings are bold, filter the table and repeat on printed pages. They stay in view, unless there are more than 7 lines above them:
  put a long list of facts on a sheet of its own.
- Widths come from what is in the columns. Totals follow Excel's filter.
