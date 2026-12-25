using Prospera.Contracts.V1;
using Prospera.Forecasting;
using Prospera.Server.Excel;

namespace Prospera.Server.Web;

/// <summary>
/// A loan's interest check with live formulas, to follow and to change. The design's "The interest workbook" says how its sums stay
/// equal to the server's.
/// </summary>
internal static class InterestSheets
{
    private const string Charged = "Charged on", Days = "Days", Rate = "Rate", Owed = "Owed", InOffset = "In offset", Interest = "Interest", BankCharged = "Bank charged",
        Corrected = "Put right later", ShouldBe = "Should be", Difference = "Difference", Allowed = "Allowed for rounding", Count = "Count it?", Result = "Result", InTotal = "In the total",
        Yes = "Yes", No = "No", Right = "Right", Out = "Out", Unknown = "Can't be checked", GivenBack = "Given back";

    /// <summary>Units ÷ this are dollars.</summary>
    private const long UnitsPerDollar = 100 * Rates.UnitsPerCent;

    public static void AddInterest(this Workbook book, CheckLoanInterestResponse check, Func<string, string> accountName, string loanId, DateOnly today)
    {
        var offsets = AccountText.List([.. check.OffsetAccountIds.Select(accountName)]);
        var summary = book.AddSheet("Summary", $"Interest check, {accountName(loanId)}",
            [$"Exported on {DayText.Short(today)}. Every sum is a formula. Change a rate or a balance on the Working sheet, and the total here follows.",
             "A difference is a strong hint, not proof. The loan contract decides how interest is worked out, and the bank can show how it got a charge."], new Column("How it is worked out"));
        var charges = book.AddSheet("Charges", "Each interest charge, and what it should have been",
            ["Below zero is too little. A charge that is out by no more than rounding isn't in the total. Nor is one with No under Count it?, which you can change.",
             "The notes are what Prospera found when it made this file. They don't change with the sums."],
            new(Charged), new("First night"), new("Last night"), new(Days), new("Average rate"), new(BankCharged), new(Corrected), new(ShouldBe), new(Difference), new(Allowed), new(Count), new(Result), new(InTotal, Total: true), new("Note"));
        var working = book.AddSheet("Working", "Nights in a row with the same balances and rate",
            ["Interest is what was owed less what was in offset, never below zero, times the yearly rate, times the days, over 365. It isn't rounded here. A new row belongs between two others."],
            new(Charged), new("From"), new("To"), new(Days), new(Owed), new(InOffset), new(Rate), new(Interest));

        foreach (var charge in check.Charges)
        {
            foreach (var stretch in charge.Stretches)
            {
                var row = working.NextRow;
                string At(string column) => working.At(column, row);
                working.AddRow(Day(charge.ChargedOn), Day(stretch.From), Day(stretch.To), Cell.Formula($"{At("To")}-{At("From")}+1", Cell.Number(stretch.Days)), Cell.Money(stretch.OwedCents),
                    Cell.Money(stretch.OffsetCents), Cell.Rate(stretch.RateBp), Cell.Formula($"MAX(0,{At(Owed)}-{At(InOffset)})*{At(Rate)}*{At(Days)}/365", Cell.Exact(stretch.InterestUnits, UnitsPerDollar)));
            }
        }

        foreach (var charge in check.Charges) AddCharge(charges, working, charge, check.FirstRateFrom, accountName);
        charges.AddTotals();

        if (check.Charges.Count > 0) summary.AddFact("Interest charged from", Cell.Text(InterestText.Days(check.Charges[0].ChargedOn, check.Charges[^1].ChargedOn)));
        foreach (var (label, result, state) in new[] { ("Charges that are right", Right, InterestChargeState.Right), ("Charges out by more than rounding", Out, InterestChargeState.Out), ("Charges that can't be checked", Unknown, InterestChargeState.Unknown) })
        {
            var count = Cell.Number(check.Charges.Count(c => c.State == state));
            summary.AddFact(label, charges.RowCount == 0 ? count : Cell.Formula($"COUNTIF({charges.FromElsewhere(charges.Range(Result))},\"{result}\")", count));
        }

        var outBy = check.Charges.Where(c => c.State == InterestChargeState.Out).Sum(c => c.DifferenceCents);
        var total = summary.AddFact("Those out, added up", charges.RowCount == 0 ? Cell.Money(0) : Cell.Formula($"ROUND(SUM({charges.FromElsewhere(charges.Range(InTotal))}),2)", Cell.Money(outBy)));
        if (check.Corrections.Count > 0)
        {
            var corrections = book.AddSheet("Corrections", "Interest the bank gave back that doesn't put one charge right", ["Below zero is what it took. The total is less these."], new("Date"), new(GivenBack, Total: true));
            foreach (var correction in check.Corrections) corrections.AddRow(Day(correction.Date), Cell.Money(correction.AmountCents));
            corrections.AddTotals();
            var back = summary.AddFact("Given back by the bank besides", Cell.Formula($"ROUND(SUM({corrections.FromElsewhere(corrections.Range(GivenBack))}),2)", Cell.Money(check.Corrections.Sum(c => c.AmountCents))));
            summary.AddFact("Overcharged in all", Cell.Formula($"ROUND({total}-{back},2)", Cell.Money(check.OverchargedCents)));
        }
        else
        {
            summary.AddFact("Overcharged in all", Cell.Formula(total, Cell.Money(check.OverchargedCents)));
        }

        summary.AddRow(Cell.Text("Overcharged below zero means that too little was charged."));
        summary.AddRow(Cell.Text($"Each night's interest is what was owed when the day closed{(offsets.Length > 0 ? $", less what was in {offsets}," : "")} times the yearly rate, over 365 days."));
        summary.AddRow(Cell.Text(check.CountsOwnNight ? "This bank's charges fit when each one counts the night of its own day, and not the night of the charge before it."
            : "A charge covers the nights from the day of the charge before it to the night before its own."));
        summary.AddRow(Cell.Text("The nights are added up and rounded once, half a cent up. The formula clears the last places of the cents first, because a computer's sums can leave a trace there that would tip half a cent the wrong way."));
        summary.AddRow(Cell.Text("Up to half a cent a day, rounded up, and one cent more counts as rounding, for a bank that rounds every day."));
        summary.AddRow(Cell.Text("Charges that can't be checked aren't in the total. Their notes say what is missing."));
        summary.AddRow(Cell.Text("Each charge is checked on the balance as it was, so interest on an earlier mistake isn't in the total."));

        if (check.Gaps.Count == 0) return;
        var gaps = book.AddSheet("Missing charges", "Days without an interest charge", ["A file may be missing, or the bank calls it something else. These aren't in the total."], new("From"), new("To"));
        foreach (var gap in check.Gaps) gaps.AddRow(Day(gap.From), Day(gap.To));
    }

    /// <summary>Loans in one table, a row for each.</summary>
    public static void AddInterestSummary(this Workbook book, IReadOnlyList<(Account Loan, CheckLoanInterestResponse Check)> loans)
    {
        var sheet = book.AddSheet("Loan interest", "Interest charged on loans, checked", ["A strong hint, not proof: the loan contract decides. The working is in the file from a loan's Interest check page. Below zero is too little."],
            new("Loan"), new(Right), new("Out by more than rounding"), new(Unknown), new("Overcharged in all", Total: true), new("Note"));
        foreach (var (loan, check) in loans)
        {
            var name = Cell.Text(loan.Name);
            if (check.Block != InterestCheckBlock.Unspecified) sheet.AddRow(name, Cell.Blank, Cell.Blank, Cell.Blank, Cell.Blank, Cell.Text(InterestText.Blocked(check.Block)));
            else sheet.AddRow(name, In(InterestChargeState.Right), In(InterestChargeState.Out), In(InterestChargeState.Unknown), Cell.Money(check.OverchargedCents));

            Cell In(InterestChargeState state) => Cell.Number(check.Charges.Count(c => c.State == state));
        }

        sheet.AddTotals();
    }

    private static void AddCharge(Sheet charges, Sheet working, InterestCharge charge, Google.Type.Date firstRate, Func<string, string> accountName)
    {
        var (date, bank, corrected) = (Day(charge.ChargedOn), Cell.Money(charge.ChargedCents), Cell.Money(charge.CorrectedCents == 0 ? null : charge.CorrectedCents));
        var note = Cell.Text(Note(charge, firstRate, accountName));
        if (!charge.HasExpected || charge.Stretches.Count == 0)
        {
            // Nothing to work out: which nights it covers, or their balances, aren't known.
            charges.AddRow(date, Cell.Blank, Cell.Blank, Cell.Blank, Cell.Blank, bank, corrected, Cell.Blank, Cell.Blank, Cell.Blank, Cell.Text(No), Cell.Text(Unknown), Cell.Blank, note);
            return;
        }

        var row = charges.NextRow;
        string At(string column) => charges.At(column, row);
        // By the charge's date and not by row, so that sorting the working changes nothing.
        string All(string column) => working.FromElsewhere(working.Range(column, fixedInPlace: true));
        string Sum(string column) => $"SUMIF({All(Charged)},{At(Charged)},{All(column)})";
        var (days, isOut) = (charge.Stretches.Sum(s => (long)s.Days), charge.State == InterestChargeState.Out);
        charges.AddRow(date, Day(charge.From), Day(charge.To),
            Cell.Formula(Sum(Days), Cell.Number(days)),
            Cell.Formula($"SUMPRODUCT(({All(Charged)}={At(Charged)})*{All(Days)}*{All(Rate)})/{At(Days)}", Cell.Rate(charge.Stretches.Sum(s => (long)s.Days * s.RateBp), 10_000 * days)),
            bank, corrected,
            Cell.Formula(Rounded(Sum(Interest)), Cell.Money(charge.ExpectedCents)),
            Cell.Formula($"ROUND({At(BankCharged)}-{At(Corrected)}-{At(ShouldBe)},2)", Cell.Money(charge.DifferenceCents)),
            Cell.Formula($"ROUND((ROUNDUP({At(Days)}/2,0)+1)/100,2)", Cell.Money(charge.ToleranceCents)),
            Cell.Text(charge.State == InterestChargeState.Unknown ? No : Yes),
            Cell.Formula($"IF({At(Count)}=\"{No}\",\"{Unknown}\",IF(ABS({At(Difference)})<={At(Allowed)},\"{Right}\",\"{Out}\"))",
                Cell.Text(charge.State switch { InterestChargeState.Unknown => Unknown, InterestChargeState.Out => Out, _ => Right })),
            Cell.Formula($"IF({At(Result)}=\"{Out}\",{At(Difference)},0)", Cell.Money(isOut ? charge.DifferenceCents : 0)),
            note);
    }

    /// <summary>
    /// Dollars to the nearest cent, half a cent up, the same as <see cref="Rates.Interest"/>. Exact interest that isn't on half a cent
    /// is at least 1/3,650,000 of a cent from it, so seven places clear what floating point leaves over and never reach it. After that
    /// a half is exact, and so is what INT cuts off.
    /// </summary>
    internal static string Rounded(string dollars) => $"INT(ROUND(100*{dollars},7)+0.5)/100";

    private static string Note(InterestCharge charge, Google.Type.Date firstRate, Func<string, string> accountName)
    {
        var notes = new List<string>();
        if (charge.State == InterestChargeState.Unknown) notes.Add(InterestText.Reason(charge, firstRate));
        else if (charge.State == InterestChargeState.Out) notes.Add(InterestText.Cause(charge, accountName));
        if (charge.RateAssumed && charge.State != InterestChargeState.Unknown) notes.Add($"No rate is entered for before {DayText.Short(firstRate)}, so that day's rate was assumed.");
        if (charge.CorrectedOn is { } corrected) notes.Add($"The bank corrected it on {DayText.Short(corrected)}.");
        if (charge.TransactionCount > 1) notes.Add($"It is {charge.TransactionCount} transactions on that day, added up.");
        return string.Join(" ", notes);
    }

    private static Cell Day(Google.Type.Date date) => Cell.Date(date.ToDay());
}
