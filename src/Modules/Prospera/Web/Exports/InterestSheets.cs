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
        Yes = "Yes", No = "No", Right = "Right", Out = "Out", Unknown = InterestText.Unknown, GivenBack = "Given back", ComesOff = "Comes off the total", DaysInYear = "Days in year";

    public static void AddInterest(this Workbook book, CheckLoanInterestResponse check, Func<string, string> accountName, string loanId, DateOnly today)
    {
        var offsets = AccountText.List([.. check.OffsetAccountIds.Select(accountName)]);
        var rateInDoubt = check.Patterns.Any(p => p.Kind == InterestPatternKind.Rate);
        var summary = book.AddSheet("Summary", $"Interest check, {accountName(loanId)}",
            [.. check.Patterns.Select(p => $"{InterestText.Heading(p)}. {InterestText.Pattern(p)} {InterestText.NextStep(p)}"), .. NeedYou(check, "The notes on the Charges sheet say", accountName), $"Exported on {DayText.Short(today)}. Every sum is a formula. Change a rate or a balance on the Working sheet, and the total here follows.",
             "A difference is a strong hint, not proof. The loan contract decides how interest is worked out, and the bank can show how it got a charge."], new Column("How it is worked out"));
        var charges = book.AddSheet("Charges", "Each interest charge, and what it should have been",
            ["Below zero is too little. A charge that is out by no more than rounding isn't in the total. Nor is one with No under Count it?, which you can change.",
             "The notes are what Prospera found when it made this file. They don't change with the sums."],
            new(Charged), new("First night"), new("Last night"), new(Days), new("Average rate"), new(BankCharged), new(Corrected), new(ShouldBe), new(Difference), new(Allowed), new(Count), new(Result), new(InTotal, Total: true), new("Note"));
        var working = book.AddSheet("Working", "Nights in a row with the same balances and rate",
            ["Interest is what was owed less what was in offset, never below zero, times the yearly rate, times the days, over the days in the year. It isn't rounded here. A new row belongs between two others."],
            new(Charged), new("From"), new("To"), new(Days), new(Owed), new(InOffset), new(Rate), new(DaysInYear), new(Interest));

        foreach (var charge in check.Charges)
        {
            foreach (var stretch in charge.Stretches)
            {
                var row = working.NextRow;
                string At(string column) => working.At(column, row);
                working.AddRow(Day(charge.ChargedOn), Day(stretch.From), Day(stretch.To), Cell.Formula($"{At("To")}-{At("From")}+1", Cell.Number(stretch.Days)), Cell.Money(stretch.OwedCents),
                    Cell.Money(stretch.OffsetCents), Cell.Rate(stretch.RateBp), Cell.Number(stretch.DaysInYear),
                    Cell.Formula($"MAX(0,{At(Owed)}-{At(InOffset)})*{At(Rate)}*{At(Days)}/{At(DaysInYear)}", Cell.Exact(stretch.InterestUnits, 100 * 10_000 * stretch.DaysInYear)));
            }
        }

        foreach (var charge in check.Charges) AddCharge(charges, working, charge, check.FirstRateFrom, accountName);
        charges.AddTotals();

        if (check.Charges.Count > 0) summary.AddFact("Interest charged from", Cell.Text(InterestText.Days(check.Charges[0].ChargedOn, check.Charges[^1].ChargedOn)));
        foreach (var (label, result) in new[]
                 {
                     ("Charges that are right", Right), ("Charges out by more than rounding", Out), ("Charges where only the days differ", InterestText.DaysDiffer), ("Charges soon after another", InterestText.SoonAfter),
                     ("Charges waiting on the rate", InterestText.WaitingOnRate), ("Charges waiting on an offset's records", InterestText.WaitingOnOffset), ("Charges waiting on an offset's date", InterestText.WaitingOnStart), ("Charges that can't be checked", Unknown),
                 })
        {
            var found = check.Charges.Count(c => ResultOf(c) == result);
            if (found == 0 && result is InterestText.DaysDiffer or InterestText.SoonAfter or InterestText.WaitingOnRate or InterestText.WaitingOnOffset or InterestText.WaitingOnStart) continue;
            summary.AddFact(label, charges.RowCount == 0 ? Cell.Number(found) : Cell.Formula($"COUNTIF({charges.FromElsewhere(charges.Range(Result))},\"{result}\")", Cell.Number(found)));
        }

        // A new rate changes what every charge should be, so there is no total until someone has settled it.
        var settled = rateInDoubt ? summary.AddFact("Is the rate settled?", Cell.Text(No)) : null;
        var isOut = check.Charges.Where(c => c.State == InterestChargeState.Out).ToList();
        var outBy = isOut.Sum(c => c.DifferenceCents);
        var sum = summary.AddFact("Those out, added up", charges.RowCount == 0 ? Cell.Money(0) : Cell.Formula($"ROUND(SUM({charges.FromElsewhere(charges.Range(InTotal))}),2)", Cell.Money(outBy)));
        foreach (var result in new[] { InterestText.WaitingOnOffset, InterestText.WaitingOnStart })
        {
            if (check.Charges.Where(c => ResultOf(c) == result).ToList() is not { Count: > 0 } waiting) continue;
            summary.AddFact($"{result}, added up and not in the total",
                Cell.Formula($"ROUND(SUMIF({charges.FromElsewhere(charges.Range(Result))},\"{result}\",{charges.FromElsewhere(charges.Range(Difference))}),2)", Cell.Money(waiting.Sum(c => c.DifferenceCents))));
        }

        var total = sum;
        if (check.Corrections.Count > 0)
        {
            var corrections = book.AddSheet("Corrections", "Interest the bank gave back that doesn't put one charge right",
                ["Below zero is what it took. Money back comes off the total when a charge before it is out, and never takes the total below zero."], new("Date"), new(GivenBack, Total: true), new(ComesOff, Total: true));
            var comesOff = 0L;
            foreach (var correction in check.Corrections)
            {
                var row = corrections.NextRow;
                var (date, given) = (corrections.At("Date", row), corrections.At(GivenBack, row));
                var off = correction.AmountCents > 0 && isOut.Exists(c => c.ChargedOn.ToDay() <= correction.Date.ToDay()) ? correction.AmountCents : 0;
                comesOff += off;
                var before = charges.RowCount == 0 ? "0"
                    : $"COUNTIFS({charges.FromElsewhere(charges.Range(Result, fixedInPlace: true))},\"{Out}\",{charges.FromElsewhere(charges.Range(Charged, fixedInPlace: true))},\"<=\"&{date})";
                corrections.AddRow(Day(correction.Date), Cell.Money(correction.AmountCents), Cell.Formula($"IF(AND({given}>0,{before}>0),{given},0)", Cell.Money(off)));
            }

            corrections.AddTotals();
            var back = summary.AddFact("Given back by the bank since", Cell.Formula($"ROUND(SUM({corrections.FromElsewhere(corrections.Range(ComesOff))}),2)", Cell.Money(comesOff)));
            total = $"IF({sum}>0,MAX(0,ROUND({sum}-{back},2)),{sum})";
        }

        summary.AddFact(InterestText.TotalLabel, settled is null ? Cell.Formula(total, Cell.Money(check.OverchargedCents)) : Cell.Formula($"IF({settled}=\"{Yes}\",{total},\"{InterestText.NoTotal}\")", Cell.Text(InterestText.NoTotal)));

        if (settled is not null) summary.AddRow(Cell.Text(InterestText.AtRateEntered));
        if (settled is not null) summary.AddRow(Cell.Text("To settle the rate: put the right one on the Working sheet, put Yes under Count it? for those charges on the Charges sheet, and Yes beside \"Is the rate settled?\"."));
        summary.AddRow(Cell.Text(InterestText.CheckBalances));
        summary.AddRow(Cell.Text("Below zero means that too little was charged."));
        summary.AddRow(Cell.Text($"Each night's interest is what was owed when the day closed{(offsets.Length > 0 ? $", less what was in {offsets}," : "")} times the yearly rate, over 365 days."));
        if (InterestText.OffsetDays(check, accountName, today) is { } offsetDays) summary.AddRow(Cell.Text(offsetDays));
        if (InterestText.LeapYears(check) is { } leap) summary.AddRow(Cell.Text(leap));
        summary.AddRow(Cell.Text(check.CountsOwnNight ? "This bank's charges fit when each one counts the night of its own day, and not the night of the charge before it."
            : "A charge covers the nights from the day of the charge before it to the night before its own."));
        summary.AddRow(Cell.Text("The nights are added up and rounded once, half a cent up. The formula clears the last places of the cents first, because a computer's sums can leave a trace there that would tip half a cent the wrong way."));
        summary.AddRow(Cell.Text("Up to half a cent a day, rounded up, and one cent more counts as rounding, for a bank that rounds every day."));
        summary.AddRow(Cell.Text("Charges that can't be checked, wait on the rate or an offset's records or date, came soon after another or only differ in their days aren't in the total. Their notes say why."));
        summary.AddRow(Cell.Text("Each charge is checked on the balance as it was, so interest on an earlier mistake isn't in the total."));

        if (check.Gaps.Count == 0) return;
        var gaps = book.AddSheet("Missing charges", "Days without an interest charge", ["A file may be missing, or the bank calls it something else. These aren't in the total."], new("From"), new("To"));
        foreach (var gap in check.Gaps) gaps.AddRow(Day(gap.From), Day(gap.To));
    }

    /// <summary>What the page says when charges don't fit for want of something, and what those that wait on an offset come to.</summary>
    private static IEnumerable<string> NeedYou(CheckLoanInterestResponse check, string whereItSays, Func<string, string> accountName)
    {
        if (check.Charges.Count(InterestText.NeedsYou) is > 0 and var count) yield return $"{InterestText.NeedYou(count)}. {whereItSays} what.";
        foreach (var (_, _, words) in InterestText.Starts(check, accountName)) yield return words;
        if (InterestText.IfNothingMoved(check) is { } sum) yield return sum;
        if (check.Charges.Count(c => c.UnknownReason == InterestUnknownReason.ExtraCharge) is > 0 and var extra)
            yield return $"{InterestText.CameSoonAfter(extra)}. {(extra == 1 ? "It may be a second charge, or a repeated row" : "They may be second charges, or repeated rows")} in your records.";
        if (InterestText.First(check) is { } first) yield return first;
    }

    /// <summary>Loans in one table, a row for each.</summary>
    public static void AddInterestSummary(this Workbook book, IReadOnlyList<(Account Loan, CheckLoanInterestResponse Check)> loans, Func<string, string> accountName)
    {
        var sheet = book.AddSheet("Loan interest", "Interest charged on loans, checked", ["A strong hint, not proof: the loan contract decides. The working is in the file from a loan's Interest check page. Below zero is too little. The differences are only right if your records and rates are complete."],
            new("Loan"), new(Right), new("Out by more than rounding"), new(InterestText.DaysDiffer), new(InterestText.SoonAfter), new(InterestText.WaitingOnRate), new(InterestText.WaitingOnOffset), new(InterestText.WaitingOnStart), new(Unknown), new("Differences found", Total: true), new("Note"));
        foreach (var (loan, check) in loans)
        {
            var name = Cell.Text(loan.Name);
            if (check.Block != InterestCheckBlock.Unspecified) sheet.AddRow(name, Cell.Blank, Cell.Blank, Cell.Blank, Cell.Blank, Cell.Blank, Cell.Blank, Cell.Blank, Cell.Blank, Cell.Blank, Cell.Text(InterestText.Blocked(check.Block)));
            else sheet.AddRow(name, In(Right), In(Out), In(InterestText.DaysDiffer), In(InterestText.SoonAfter), In(InterestText.WaitingOnRate), In(InterestText.WaitingOnOffset), In(InterestText.WaitingOnStart), In(Unknown), check.Patterns.Any(p => p.Kind == InterestPatternKind.Rate) ? Cell.Blank : Cell.Money(check.OverchargedCents),
                Cell.Text(string.Join(" ", check.Patterns.Select(p => $"{InterestText.Pattern(p)} {InterestText.NextStep(p)}")
                    .Concat(NeedYou(check, "The loan's Interest check page says", accountName)))));

            Cell In(string result) => Cell.Number(check.Charges.Count(c => ResultOf(c) == result));
        }

        sheet.AddTotals();
    }

    /// <summary>The page's word for how a charge compares.</summary>
    private static string ResultOf(InterestCharge charge) => charge.State switch
    {
        InterestChargeState.Right => Right,
        InterestChargeState.Out => Out,
        InterestChargeState.Timing => InterestText.DaysDiffer,
        _ => charge.UnknownReason switch { InterestUnknownReason.ExtraCharge => InterestText.SoonAfter, InterestUnknownReason.RateDoubtful => InterestText.WaitingOnRate, InterestUnknownReason.OffsetRecordsStop => InterestText.WaitingOnOffset, InterestUnknownReason.OffsetStart => InterestText.WaitingOnStart, _ => Unknown },
    };

    private static void AddCharge(Sheet charges, Sheet working, InterestCharge charge, Google.Type.Date firstRate, Func<string, string> accountName)
    {
        var (date, bank, corrected) = (Day(charge.ChargedOn), Cell.Money(charge.ChargedCents), Cell.Money(charge.CorrectedCents == 0 ? null : charge.CorrectedCents));
        var note = Cell.Text(Note(charge, firstRate, accountName));
        if (!charge.HasExpected || charge.Stretches.Count == 0)
        {
            // Nothing to work out: which nights it covers, or their balances, aren't known.
            charges.AddRow(date, Cell.Blank, Cell.Blank, Cell.Blank, Cell.Blank, bank, corrected, Cell.Blank, Cell.Blank, Cell.Blank, Cell.Text(No), Cell.Text(ResultOf(charge)), Cell.Blank, note);
            return;
        }

        var row = charges.NextRow;
        string At(string column) => charges.At(column, row);
        // By the charge's date and not by row, so that sorting the working changes nothing.
        string All(string column) => working.FromElsewhere(working.Range(column, fixedInPlace: true));
        string Sum(string column) => $"SUMIF({All(Charged)},{At(Charged)},{All(column)})";
        // What it is called when it isn't counted. Those that are counted go by their sums.
        var (counted, uncounted) = charge.State is InterestChargeState.Right or InterestChargeState.Out ? (Yes, Unknown) : (No, ResultOf(charge));
        var (days, isOut) = (charge.Stretches.Sum(s => (long)s.Days), charge.State == InterestChargeState.Out);
        charges.AddRow(date, Day(charge.From), Day(charge.To),
            Cell.Formula(Sum(Days), Cell.Number(days)),
            Cell.Formula($"SUMPRODUCT(({All(Charged)}={At(Charged)})*{All(Days)}*{All(Rate)})/{At(Days)}", Cell.Rate(charge.Stretches.Sum(s => (long)s.Days * s.RateBp), 10_000 * days)),
            bank, corrected,
            Cell.Formula(Rounded(Sum(Interest)), Cell.Money(charge.ExpectedCents)),
            Cell.Formula($"ROUND({At(BankCharged)}-{At(Corrected)}-{At(ShouldBe)},2)", Cell.Money(charge.DifferenceCents)),
            Cell.Formula($"ROUND((ROUNDUP({At(Days)}/2,0)+1)/100,2)", Cell.Money(charge.ToleranceCents)),
            Cell.Text(counted),
            Cell.Formula($"IF({At(Count)}=\"{No}\",\"{uncounted}\",IF(ABS({At(Difference)})<={At(Allowed)},\"{Right}\",\"{Out}\"))", Cell.Text(ResultOf(charge))),
            Cell.Formula($"IF({At(Result)}=\"{Out}\",{At(Difference)},0)", Cell.Money(isOut ? charge.DifferenceCents : 0)),
            note);
    }

    /// <summary>
    /// Dollars to the nearest cent, half a cent up, the same as <see cref="Rates.Interest"/>. Exact interest that isn't on half a cent
    /// is at least 1/3,660,000 of a cent from it, so seven places clear what floating point leaves over and never reach it. (One charge
    /// with nights by 365 and by 366 can come closer, and could then be a cent out, about once in ten million.) After that
    /// a half is exact, and so is what INT cuts off.
    /// </summary>
    internal static string Rounded(string dollars) => $"INT(ROUND(100*{dollars},7)+0.5)/100";

    private static string Note(InterestCharge charge, Google.Type.Date firstRate, Func<string, string> accountName)
    {
        var notes = new List<string>();
        if (charge.State == InterestChargeState.Unknown) notes.Add(InterestText.Reason(charge, firstRate, accountName));
        else if (charge.State == InterestChargeState.Timing) notes.Add(InterestText.Timing(charge));
        else if (charge.State == InterestChargeState.Out) notes.Add(InterestText.Cause(charge, accountName));
        if (charge.RateAssumed && charge.State != InterestChargeState.Unknown) notes.Add($"No rate is entered for before {DayText.Short(firstRate)}, so that day's rate was assumed.");
        if (charge.CorrectedOn is { } corrected) notes.Add($"The bank corrected it on {DayText.Short(corrected)}.");
        if (charge.TransactionCount > 1) notes.Add($"It is {charge.TransactionCount} transactions on that day, added up.");
        return string.Join(" ", notes);
    }

    private static Cell Day(Google.Type.Date date) => Cell.Date(date.ToDay());
}
