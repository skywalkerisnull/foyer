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
        new() { From = from, To = to, Days = days, OwedCents = owed, OffsetCents = offset, RateBp = bp, DaysInYear = 365, InterestUnits = Math.Max(0, owed - offset) * bp * days };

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
        // Not in the total: it only covers other days, and one that may be charged twice.
        var timing = Charge(On(7, 1), InterestChargeState.Timing, 116_00, 120_00, 16, Stretch(On(6, 1), On(6, 30), 30, 2_000_000, 0, 730));
        timing.Cause = new() { Kind = InterestCauseKind.OtherDays, ExpectedCents = 116_00, From = On(6, 1), To = On(6, 29) };
        var again = new InterestCharge { ChargedOn = On(7, 6), From = On(7, 1), To = On(7, 5), Days = 5, ChargedCents = 116_00, TransactionCount = 1, State = InterestChargeState.Unknown, UnknownReason = InterestUnknownReason.ExtraCharge };
        return new()
        {
            HasTotal = true, Charges = { covered, tooLittle, half, putRight, assumed, first, timing, again }, Corrections = { new InterestCorrection { Date = On(6, 5), AmountCents = 3_00 }, new InterestCorrection { Date = On(6, 6), AmountCents = -50 } },
            Gaps = { new InterestGap { From = On(6, 1), To = On(6, 30) } }, OverchargedCents = 5_00 - 12_00, CountsOwnNight = true, FirstRateFrom = On(1, 1), OffsetAccountIds = { "offset" },
        };
    }

    private static ExcelFile File(CheckLoanInterestResponse check)
    {
        var book = new Workbook();
        book.AddInterest(check, id => id == "loan" ? "=Home loan" : "Rainy offset", "loan", new(2026, 12, 26));
        return new(book.ToStream().ToArray());
    }

    [Fact]
    public void Charges_that_wait_on_an_offsets_date_have_a_sum_of_their_own()
    {
        var check = Sample();
        // $20,000 at 7.3% with $5,000 in offset is $3 a night, and the bank charged $4.
        var waiting = Charge(On(8, 1), InterestChargeState.Unknown, 124_00, 93_00, 17, Stretch(On(7, 2), On(8, 1), 31, 2_000_000, 500_000, 730));
        (waiting.UnknownReason, waiting.Cause) = (InterestUnknownReason.OffsetStart, new() { Kind = InterestCauseKind.OffsetStart, ExpectedCents = 124_00, From = On(9, 14), AccountIds = { "offset" } });
        check.Charges.Add(waiting);
        check.OffsetPeriods.Add(new OffsetPeriod { AccountId = "offset", From = On(7, 2) });

        var file = File(check);

        var row = file["Charges"].Rows[^1];
        Assert.Equal(("Waiting on an offset's date", "No", 31_00L, 0L), (row["Result"].Text, row["Count it?"].Text, row["Difference"].Cents, row["In the total"].Cents));
        Assert.StartsWith("It fits if Rainy offset became an offset on 14 September 2026.", row["Note"].Text);
        var words = string.Join("\n", Enumerable.Range(1, 40).Select(i => file["Summary"][$"A{i}"].Text));
        Assert.Contains("Waiting on an offset's date, added up and not in the total", words);
        Assert.Contains("Only the nights it was an offset count: Rainy offset since 2 July 2026.", words);
    }

    [Fact]
    public void Each_figure_is_a_formula_that_holds_what_the_check_found()
    {
        var file = File(Sample());

        Assert.Equal(["Summary", "Charges", "Working", "Corrections", "Missing charges"], file.Names);
        var working = file["Working"].Rows;
        Assert.Equal(("C5-B5+1", "MAX(0,E5-F5)*G5*D5/H5", "0.0000"), (working[1]["Days"].Formula, working[1]["Interest"].Formula, working[1]["Interest"].Text));
        Assert.Equal("0.005", working[3]["Interest"].Text.TrimEnd('0'));

        var charges = file["Charges"].Rows;
        Assert.Equal([40_00, 112_00, 1, 120_00, 120_00, null, 120_00, null], charges.Select(r => r["Should be"].Cents));
        Assert.Equal([5_00, -12_00, 0, 0, 30_00, null, -4_00, null], charges.Select(r => r["Difference"].Cents));
        Assert.Equal(["Out", "Out", "Right", "Right", "Can't be checked", "Can't be checked", "Only the days differ", "Soon after another"], charges.Select(r => r["Result"].Text));
        Assert.Equal([5_00, -12_00, 0, 0, 0, null, 0, null], charges.Select(r => r["In the total"].Cents));
        Assert.Equal(["Yes", "Yes", "Yes", "Yes", "No", "No", "No", "No"], charges.Select(r => r["Count it?"].Text));
        Assert.All(charges.Take(5), r => Assert.All(new[] { "Days", "Average rate", "Should be", "Difference", "Result", "In the total" }, c => Assert.NotNull(r[c].Formula)));
        Assert.Contains("The bank corrected it on 9 Apr 2026. It is 2 transactions on that day, added up.", charges[3]["Note"].Text);

        Assert.Contains("It is right if it covers 1 Jun 2026 to 29 Jun 2026.", charges[6]["Note"].Text);
        Assert.Equal("IF(K11=\"No\",\"Only the days differ\",IF(ABS(I11)<=J11,\"Right\",\"Out\"))", charges[6]["Result"].Formula);

        var summary = Enumerable.Range(1, 30).Select(i => (Label: file["Summary"][$"A{i}"].Text, Value: file["Summary"][$"B{i}"])).ToList();
        ExcelFile.ExcelCell Fact(string label) => summary.Single(s => s.Label == label).Value;
        Assert.Equal((-7_00, 3_00, -7_00), (Fact("Those out, added up").Cents, Fact("Given back by the bank since").Cents, Fact(InterestText.TotalLabel).Cents));
        Assert.Equal(("2", "2", "2"), (Fact("Charges that are right").Text, Fact("Charges out by more than rounding").Text, Fact("Charges that can't be checked").Text));
        Assert.Equal(("1", "1"), (Fact("Charges where only the days differ").Text, Fact("Charges soon after another").Text));
        Assert.Equal("IF($B$12>0,MAX(0,ROUND($B$12-$B$13,2)),$B$12)", Fact(InterestText.TotalLabel).Formula);
        Assert.Equal([3_00, 0], file["Corrections"].Rows.Select(r => r["Comes off the total"].Cents));
        Assert.Contains(summary, s => s.Label.StartsWith("This bank's charges fit when each one counts the night of its own day", StringComparison.Ordinal));
        Assert.All(file.Names, n => Assert.DoesNotContain("Home loan", string.Concat(file[n].Rows.Select(r => r[file[n].Headings[0]].Formula)), StringComparison.Ordinal));
    }

    [Fact]
    public void The_words_count_what_they_are_about()
    {
        var summary = File(Sample())["Summary"];
        Assert.Contains("1 charge came soon after another. It may be a second charge, or a repeated row in your records.", Enumerable.Range(1, 10).Select(i => summary[$"A{i}"].Text));

        Assert.Equal("All 8 charges that can be checked are right, 2 of them on other days", InterestText.AllRight(6, 2));
        Assert.Equal(("All 6 charges that can be checked are right", "The one charge that can be checked is right"), (InterestText.AllRight(6, 0), InterestText.AllRight(1, 0)));

        var ignored = Charge(On(2, 1), InterestChargeState.Out, 45_00, 40_00, 17, Stretch(On(1, 1), On(1, 10), 10, 2_000_000, 0, 730));
        ignored.Cause = new() { Kind = InterestCauseKind.OffsetIgnored, AccountIds = { "A", "B" } };
        Assert.Contains("if A and B weren't taken off what was owed.", InterestText.Cause(ignored, id => id), StringComparison.Ordinal);

        var quiet = Charge(On(2, 1), InterestChargeState.Unknown, 45_00, 40_00, 17, Stretch(On(1, 1), On(1, 10), 10, 2_000_000, 0, 730));
        quiet.UnknownReason = InterestUnknownReason.OffsetRecordsStop;
        quiet.QuietOffsets.Add(new InterestQuietOffset { AccountId = "A", Since = On(1, 1) });
        var check = new CheckLoanInterestResponse { Charges = { quiet } };
        Assert.Equal("If nothing has moved in the offset, this is $5.00 too much. That isn't in a total.", InterestText.IfNothingMoved(check));
        quiet.QuietOffsets.Add(new InterestQuietOffset { AccountId = "B", Since = On(1, 1) });
        Assert.Equal("If nothing has moved in the offsets, this is $5.00 too much. That isn't in a total.", InterestText.IfNothingMoved(check));
    }

    [Fact]
    public void A_rate_in_doubt_leaves_no_total_until_it_is_settled()
    {
        var check = Sample();
        (check.HasTotal, check.OverchargedCents) = (false, 0);
        check.Patterns.Add(new InterestPattern { Kind = InterestPatternKind.Rate, From = On(1, 1), To = On(4, 30), ChargeCount = 3, RateBp = 621, EnteredBp = 584, DifferenceCents = 453_47 });

        var summary = File(check)["Summary"];

        Assert.StartsWith("Check the rate first. 3 charges for 1 Jan 2026 to 30 Apr 2026 all fit 6.21%. At the 5.84% you entered, they are $453.47 too much together. Look at the bank's rate letter.", summary["A2"].Text, StringComparison.Ordinal);
        var lines = Enumerable.Range(1, 30).ToDictionary(i => i, i => summary[$"A{i}"].Text);
        var (settled, total) = (summary[$"B{lines.Single(l => l.Value == "Is the rate settled?").Key}"], summary[$"B{lines.Single(l => l.Value == InterestText.TotalLabel).Key}"]);
        Assert.Equal(("No", InterestText.NoTotal), (settled.Text, total.Text));
        Assert.EndsWith(",\"No total until the rate is settled\")", total.Formula, StringComparison.Ordinal);
    }

    [Fact]
    public void A_night_of_a_leap_year_is_divided_by_what_the_bank_does()
    {
        var check = Sample();
        // $18,300 at 0.01% for a night by 366 is exactly half a cent.
        check.Charges[2].Stretches[0].MergeFrom(new InterestStretch { DaysInYear = 366, OwedCents = 1_830_000, InterestUnits = 1_830_000 });

        var row = File(check)["Working"].Rows[3];

        Assert.Equal(("366", "0.005"), (row["Days in year"].Text, row["Interest"].Text.TrimEnd('0')));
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
