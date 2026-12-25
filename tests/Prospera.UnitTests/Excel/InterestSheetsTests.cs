using Prospera.Contracts.V1;
using Prospera.Forecasting;
using Prospera.Server.Excel;
using Prospera.Server.Web;
using Prospera.Tests.Excel;
using Date = Google.Type.Date;

namespace Prospera.UnitTests.Excel;

/// <summary>The workbook of an interest check that has one of everything, with figures worked out by hand.</summary>
public class InterestSheetsTests
{
    private static Date On(int month, int day) => new() { Year = 2026, Month = month, Day = day };

    private static InterestStretch Stretch(Date from, Date to, int days, long owed, long offset, int bp) =>
        new() { From = from, To = to, Days = days, OwedCents = owed, OffsetCents = offset, RateBp = bp, InterestUnits = Math.Max(0, owed - offset) * bp * days };

    private static InterestCharge Charge(Date on, InterestChargeState state, long charged, long expected, long tolerance, params InterestStretch[] stretches) => new()
    {
        ChargedOn = on, From = stretches[0].From, To = stretches[^1].To, Days = stretches.Sum(s => s.Days), ChargedCents = charged, TransactionCount = 1, State = state,
        HasExpected = true, ExpectedCents = expected, DifferenceCents = charged - expected, ToleranceCents = tolerance, Stretches = { stretches },
    };

    private static CheckLoanInterestResponse Sample()
    {
        // $20,000 at 7.3% is $4 a night. More in offset than owed bears nothing, and never less than nothing.
        var covered = Charge(On(2, 1), InterestChargeState.Out, 45_00, 40_00, 17, Stretch(On(1, 1), On(1, 10), 10, 2_000_000, 0, 730), Stretch(On(1, 11), On(1, 31), 21, 2_000_000, 2_500_000, 730));
        var tooLittle = Charge(On(3, 1), InterestChargeState.Out, 100_00, 112_00, 15, Stretch(On(2, 1), On(2, 28), 28, 2_000_000, 0, 730));
        // $18,250 at 0.01% for a night is exactly half a cent.
        var half = Charge(On(3, 2), InterestChargeState.Right, 1, 1, 2, Stretch(On(3, 1), On(3, 1), 1, 1_825_000, 0, 1));
        var putRight = Charge(On(4, 1), InterestChargeState.Right, 140_00, 120_00, 16, Stretch(On(3, 2), On(3, 31), 30, 2_000_000, 0, 730));
        (putRight.CorrectedCents, putRight.CorrectedOn, putRight.DifferenceCents, putRight.TransactionCount) = (20_00, On(4, 9), 0, 2);
        var assumed = Charge(On(5, 1), InterestChargeState.Unknown, 150_00, 120_00, 16, Stretch(On(4, 1), On(4, 30), 30, 2_000_000, 0, 730));
        (assumed.UnknownReason, assumed.RateAssumed) = (InterestUnknownReason.NoRate, true);
        var first = new InterestCharge { ChargedOn = On(6, 1), From = On(5, 1), To = On(5, 31), Days = 31, ChargedCents = 99_00, TransactionCount = 1, State = InterestChargeState.Unknown, UnknownReason = InterestUnknownReason.OffsetBeforeRecords };
        return new()
        {
            Charges = { covered, tooLittle, half, putRight, assumed, first }, Corrections = { new InterestCorrection { Date = On(6, 5), AmountCents = 3_00 }, new InterestCorrection { Date = On(6, 6), AmountCents = -50 } },
            Gaps = { new InterestGap { From = On(6, 1), To = On(6, 30) } }, OverchargedCents = 5_00 - 12_00 - 2_50, CountsOwnNight = true, FirstRateFrom = On(1, 1), OffsetAccountIds = { "offset" },
        };
    }

    private static Workbook Book()
    {
        var book = new Workbook();
        book.AddInterest(Sample(), id => id == "loan" ? "=Home loan" : "Rainy offset", "loan", new(2026, 12, 26));
        return book;
    }

    [Fact]
    public void Each_figure_is_a_formula_that_holds_what_the_check_found()
    {
        var file = new ExcelFile(Book().ToStream().ToArray());

        Assert.Equal(["Summary", "Charges", "Working", "Corrections", "Missing charges"], file.Names);
        var working = file["Working"].Rows;
        Assert.Equal(("C5-B5+1", "MAX(0,E5-F5)*G5*D5/365", "0.0000"), (working[1]["Days"].Formula, working[1]["Interest"].Formula, working[1]["Interest"].Text));
        Assert.Equal("0.005", working[3]["Interest"].Text.TrimEnd('0'));

        var charges = file["Charges"].Rows;
        Assert.Equal([40_00, 112_00, 1, 120_00, 120_00, null], charges.Select(r => r["Should be"].Cents));
        Assert.Equal([5_00, -12_00, 0, 0, 30_00, null], charges.Select(r => r["Difference"].Cents));
        Assert.Equal(["Out", "Out", "Right", "Right", "Can't be checked", "Can't be checked"], charges.Select(r => r["Result"].Text));
        Assert.Equal([5_00, -12_00, 0, 0, 0, null], charges.Select(r => r["In the total"].Cents));
        Assert.Equal(["Yes", "Yes", "Yes", "Yes", "No", "No"], charges.Select(r => r["Count it?"].Text));
        Assert.All(charges.Take(5), r => Assert.All(new[] { "Days", "Average rate", "Should be", "Difference", "Result", "In the total" }, c => Assert.NotNull(r[c].Formula)));
        Assert.Contains("The bank corrected it on 9 Apr 2026. It is 2 transactions on that day, added up.", charges[3]["Note"].Text);

        var summary = Enumerable.Range(1, 30).Select(i => (Label: file["Summary"][$"A{i}"].Text, Value: file["Summary"][$"B{i}"])).ToList();
        ExcelFile.ExcelCell Fact(string label) => summary.Single(s => s.Label == label).Value;
        Assert.Equal((-7_00, 2_50, -9_50), (Fact("Those out, added up").Cents, Fact("Given back by the bank besides").Cents, Fact("Overcharged in all").Cents));
        Assert.Equal(("2", "2", "2"), (Fact("Charges that are right").Text, Fact("Charges out by more than rounding").Text, Fact("Charges that can't be checked").Text));
        Assert.Contains(summary, s => s.Label.StartsWith("This bank's charges fit when each one counts the night of its own day", StringComparison.Ordinal));
        Assert.All(file.Names, n => Assert.DoesNotContain("Home loan", string.Concat(file[n].Rows.Select(r => r[file[n].Headings[0]].Formula)), StringComparison.Ordinal));
    }

    /// <summary>
    /// The formula's own steps in floating point, against the server's whole numbers, at half a cent and at the nearest interest there
    /// is on each side of it: from nothing to $100,000 of interest, in one piece and in 31 with parts that floating point can't hold.
    /// </summary>
    [Fact]
    public void The_formula_rounds_as_the_server_does()
    {
        foreach (var cents in new long[] { 0, 1, 2, 100, 104, 237_760, 999_999, 1_000_000, 10_000_000 })
        {
            foreach (var near in new long[] { -1, 0, 1 })
            {
                var units = cents * Rates.UnitsPerCent + Rates.UnitsPerCent / 2 + near;
                foreach (var pieces in new[] { 1, 31 })
                {
                    var each = units / pieces;
                    var dollars = (double)(units - each * (pieces - 1)) / 100 / 10_000 / 365;
                    for (var i = 1; i < pieces; i++) dollars += (double)each / 100 / 10_000 / 365;

                    var rounded = Math.Floor(Math.Round(100 * dollars, 7) + 0.5) / 100;

                    Assert.Equal(cents + (near < 0 ? 0 : 1), Rates.Interest(units));
                    Assert.Equal(Rates.Interest(units) / 100.0, rounded);
                }
            }
        }


        Assert.Equal("INT(ROUND(100*A1,7)+0.5)/100", InterestSheets.Rounded("A1"));
    }
}
