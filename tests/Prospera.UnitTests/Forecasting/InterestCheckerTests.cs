using Prospera.Forecasting;
using Prospera.Forecasting.Checks;
using static Prospera.UnitTests.Forecasting.Sample;

namespace Prospera.UnitTests.Forecasting;

/// <summary>
/// A loan of $500,000 on 1 January 2026, charged and repaid $3,300 on each 1st, with an offset account of $40,000 that gains $1,000
/// on each 22nd. 6.09%, and 5.84% from 1 July. The charges come from docs/prospera/superpowers/plans/2026-12-26-interest-check-figures.py, which adds stretches of days up as exact fractions,
/// not night by night; January by hand is (460,000 × 21 + 459,000 × 10) × 6.09% ÷ 365 = $2,377.60.
/// </summary>
public class InterestCheckerTests
{
    private static readonly Guid Saved = Guid.NewGuid();
    private static readonly long[] Correct = [237760, 213887, 235648, 227085, 233593, 225086, 222014, 220982, 212861, 218868, 210805];
    private static readonly RateStep[] Rates = [new(D(2026, 1, 1), 609), new(D(2026, 7, 1), 584)];

    /// <summary>The first of the months from February.</summary>
    private static DateOnly First(int index) => D(2026, 2, 1).AddMonths(index);

    private static InterestRecords Records(long[] charged, long repaid = 330000, long owed = 50000000) => Records([.. charged.Select((c, i) => new Entry(First(i), c))], repaid, owed);

    private static InterestRecords Records(Entry[] charges, long repaid = 330000, long owed = 50000000)
    {
        var offset = new Ledger(Saved, D(2026, 1, 1), 4000000, [.. Enumerable.Range(1, 12).Select(m => new Entry(D(2026, m, 22), 100000))]);
        var entries = charges.Select(c => c with { Cents = -c.Cents }).Concat(Enumerable.Range(0, 11).Select(i => new Entry(First(i), repaid)));
        return new(new(Loan, D(2026, 1, 1), -owed, [.. entries]), [offset], Rates, 1, charges, [], charges[^1].On);
    }

    /// <summary>The one charge that is out, when every other is right.</summary>
    private static CheckedCharge OnlyOut(InterestCheck check, int index)
    {
        Assert.Equal([.. check.Charges.Select((_, i) => i == index ? ChargeState.Out : ChargeState.Right)], check.Charges.Select(c => c.State));
        Assert.Equal(check.Charges[index].DifferenceCents, check.OverchargedCents);
        return check.Charges[index];
    }

    [Fact]
    public void Every_charge_of_a_correct_run_is_right_to_the_cent()
    {
        var check = InterestChecker.Check(Records(Correct));

        Assert.Equal(Correct, check.Charges.Select(c => c.ExpectedCents!.Value));
        Assert.All(check.Charges, c => Assert.Equal((ChargeState.Right, 0L, false), (c.State, c.DifferenceCents, c.RateAssumed)));
        Assert.Equal((0L, false), (check.OverchargedCents, check.CountsOwnNight));
        Assert.Empty(check.Gaps);

        var january = check.Charges[0];
        Assert.Equal((D(2026, 1, 1), 31), (january.From, january.Days));
        Assert.Equal([new(D(2026, 1, 1), D(2026, 1, 21), 21, 50000000, 4000000, 609, 365, 46000000L * 609 * 21), new(D(2026, 1, 22), D(2026, 1, 31), 10, 50000000, 4100000, 609, 365, 45900000L * 609 * 10)],
            january.Stretches);
    }

    [Fact]
    public void Another_rate_for_one_month_is_found()
    {
        var charge = OnlyOut(InterestChecker.Check(Records([237760, 213887, 235648, 236407, 233642, 225133, 222060, 221029, 212907, 218916, 210851])), 3);

        Assert.Equal((227085L, 9322L, 634), (charge.ExpectedCents, charge.DifferenceCents, charge.ImpliedRateBp));
        Assert.Equal((CauseKind.OtherRate, 634, 236407L), (charge.Cause!.Kind, charge.Cause.RateBp, charge.Cause.ExpectedCents));
    }

    [Fact]
    public void A_cut_that_came_late_is_found_with_its_date()
    {
        var charge = OnlyOut(InterestChecker.Check(Records([237760, 213887, 235648, 227085, 233593, 225086, 224775, 220996, 212874, 218882, 210819])), 6);

        Assert.Equal(222014, charge.ExpectedCents);
        Assert.Equal((CauseKind.RateDate, 584, D(2026, 7, 10)), (charge.Cause!.Kind, charge.Cause.RateBp, charge.Cause.From));
    }

    [Fact]
    public void An_offset_that_was_not_counted_is_found()
    {
        var charge = OnlyOut(InterestChecker.Check(Records([237760, 213887, 235648, 227085, 256518, 225201, 222128, 221097, 212973, 218984, 210918])), 4);

        Assert.Equal((233593L, 22925L), (charge.ExpectedCents, charge.DifferenceCents));
        Assert.Equal(CauseKind.OffsetIgnored, charge.Cause!.Kind);
        Assert.Equal([Saved], charge.Cause.Accounts!);
    }

    [Fact]
    public void A_night_left_out_is_found()
    {
        var charge = OnlyOut(InterestChecker.Check(Records([237760, 213887, 235648, 227085, 226053, 225049, 221976, 220944, 212824, 218830, 210768])), 4);

        Assert.Equal(-7540, charge.DifferenceCents);
        Assert.Equal((CauseKind.OtherDays, D(2026, 5, 2), D(2026, 5, 31)), (charge.Cause!.Kind, charge.Cause.From, charge.Cause.To));
    }

    [Fact]
    public void A_deposit_counted_a_day_late_is_found()
    {
        // $20,000 on 10 May, whose night's interest is 20,000 × 6.09% ÷ 365 = $3.34.
        long[] charged = BigDeposit;
        var records = Records(charged);
        var offset = records.Offsets[0] with { Entries = [new(D(2026, 5, 10), 2000000)] };

        var charge = OnlyOut(InterestChecker.Check(records with { Offsets = [offset] }), 4);

        Assert.Equal(334, charge.DifferenceCents);
        Assert.Equal((CauseKind.TransactionDay, new Entry(D(2026, 5, 10), 2000000), 1), (charge.Cause!.Kind, charge.Cause.Moved, charge.Cause.Days));
    }

    [Fact]
    public void No_cause_is_made_up_for_a_few_dollars()
    {
        var charge = OnlyOut(InterestChecker.Check(Records([237760, 213887, 235648, 227085, 233963, 225088, 222015, 220984, 212863, 218870, 210807])), 4);

        Assert.Equal((370L, null), (charge.DifferenceCents, charge.Cause));
        Assert.Equal(610, charge.ImpliedRateBp);
    }

    [Theory]
    [InlineData(17, ChargeState.Right)]
    [InlineData(18, ChargeState.Out)]
    [InlineData(-17, ChargeState.Right)]
    [InlineData(-18, ChargeState.Out)]
    public void Rounding_is_half_a_cent_a_day_and_a_cent(long more, ChargeState state)
    {
        // The last one, so no later balance changes.
        long[] charged = [.. Correct[..4], Correct[4] + more];
        Assert.Equal(state, InterestChecker.Check(Records(charged)).Charges[^1].State);
    }

    [Fact]
    public void A_bank_that_counts_the_night_it_charges_is_not_wrong()
    {
        var check = InterestChecker.Check(Records(OwnNight));

        Assert.True(check.CountsOwnNight);
        Assert.All(check.Charges, c => Assert.Equal((ChargeState.Right, 0L), (c.State, c.DifferenceCents)));
        Assert.Equal((D(2026, 2, 2), 28), (check.Charges[1].From, check.Charges[1].Days));
    }

    [Fact]
    public void A_car_loan_without_offsets_is_checked_the_same_way()
    {
        Entry[] charges = [.. Car.Select((c, i) => new Entry(First(i), c))];
        var entries = charges.Select(c => c with { Cents = -c.Cents }).Concat(Enumerable.Range(1, 12).Select(m => new Entry(D(2026, m, 15), 60000)));

        var check = InterestChecker.Check(new(new(Loan, D(2026, 1, 1), -2000000, [.. entries]), [], [new(D(2026, 1, 1), 749)], 1, charges, [], D(2026, 7, 1)));

        Assert.Equal(Car, check.Charges.Select(c => c.ExpectedCents!.Value));
        Assert.All(check.Charges, c => Assert.Equal(ChargeState.Right, c.State));
    }

    [Fact]
    public void A_small_loan_gets_no_rate_or_days_that_any_figure_would_fit()
    {
        // Half a dollar is about 5 basis points of $20,000 for a month: no evidence of a rate.
        Entry[] charges = [new(D(2026, 2, 1), 12723), new(D(2026, 3, 1), 11600 + 50)];
        var records = new InterestRecords(new(Loan, D(2026, 1, 1), -2000000, [new(D(2026, 2, 1), -12723), new(D(2026, 2, 1), 12723)]), [], [new(D(2026, 1, 1), 749)], 1, charges, [], D(2026, 3, 1));

        // 20,000 × 7.49% × 28 ÷ 365 = $114.92.
        var charge = InterestChecker.Check(records).Charges[1];
        Assert.Equal((ChargeState.Out, 11492L, 158L, null), (charge.State, charge.ExpectedCents, charge.DifferenceCents, charge.Cause));
    }

    [Fact]
    public void Days_before_the_records_cannot_be_checked()
    {
        var records = Records(Correct);
        var from = D(2026, 1, 12);
        var check = InterestChecker.Check(records with { Loan = records.Loan with { Opened = from }, Offsets = [records.Offsets[0] with { Opened = from }] });

        Assert.Equal((ChargeState.Unknown, UnknownReason.BeforeRecords, null), (check.Charges[0].State, check.Charges[0].Reason, check.Charges[0].ExpectedCents));
        Assert.All(check.Charges.Skip(1), c => Assert.NotEqual(ChargeState.Unknown, c.State));
    }

    [Fact]
    public void The_first_charge_is_never_called_wrong()
    {
        var check = InterestChecker.Check(Records([Correct[0] - 50000, .. Correct[1..]]));

        Assert.Equal((ChargeState.Unknown, UnknownReason.FirstCharge, -500_00L), (check.Charges[0].State, check.Charges[0].Reason, check.Charges[0].DifferenceCents));
        Assert.Equal((false, 0L), (check.HasTotal, check.OverchargedCents));
    }

    [Fact]
    public void A_missing_charge_is_a_gap_and_not_an_error()
    {
        // April's is left out of what was found, and still in the balance.
        var records = Records(Correct);
        var check = InterestChecker.Check(records with { Charges = [.. records.Charges.Where(c => c.On != D(2026, 5, 1))] });

        Assert.Equal([new ChargeGap(D(2026, 4, 1), D(2026, 4, 30))], check.Gaps);
        Assert.Equal((0L, 10), (check.OverchargedCents, check.Charges.Count));
        Assert.All(check.Charges, c => Assert.Equal((ChargeState.Right, 0L), (c.State, c.DifferenceCents)));

        // And one that is wrong after a gap can't be told from one for other days.
        var wrong = InterestChecker.Check(records with { Charges = [.. records.Charges.Where(c => c.On != D(2026, 5, 1)).Select(c => c.On == D(2026, 6, 1) ? c with { Cents = 300000 } : c)] });
        Assert.Equal(UnknownReason.ChargeMissing, wrong.Charges[3].Reason);
    }

    [Fact]
    public void Nothing_charged_lately_is_a_gap()
    {
        var records = Records(Correct[..5]) with { Through = D(2026, 8, 1) };

        Assert.Equal([new ChargeGap(D(2026, 6, 1), D(2026, 8, 1))], InterestChecker.Check(records).Gaps);
        Assert.Empty(InterestChecker.Check(records with { Through = D(2026, 7, 5) }).Gaps);
    }

    [Fact]
    public void An_offset_without_records_for_the_days_leaves_a_charge_unknown()
    {
        var records = Records(Correct);
        var opened = InterestChecker.Check(records with { Offsets = [new(Saved, D(2026, 4, 10), 4300000, [.. records.Offsets[0].Entries.Where(e => e.On > D(2026, 4, 10))])] });
        Assert.Equal([.. Enumerable.Repeat<UnknownReason?>(UnknownReason.OffsetBeforeRecords, 3).Prepend(UnknownReason.FirstCharge)], opened.Charges.Take(4).Select(c => c.Reason));
        Assert.All(opened.Charges.Skip(4), c => Assert.Equal(ChargeState.Right, c.State));

        // Its file stops in August, and the bank knows what came after.
        var stops = InterestChecker.Check(records with { Offsets = [records.Offsets[0] with { Entries = [.. records.Offsets[0].Entries.Where(e => e.On < D(2026, 8, 1)), new(D(2026, 9, 2), 1)], QuietUntil = D(2026, 9, 9) }] });
        Assert.Equal((UnknownReason.OffsetRecordsStop, new QuietOffset(Saved, D(2026, 9, 9))), (stops.Charges[^1].Reason, Assert.Single(stops.Charges[^1].QuietOffsets)));
        Assert.DoesNotContain(stops.Charges.Skip(9), c => c.State == ChargeState.Out);
    }

    [Fact]
    public void A_rate_that_was_not_entered_is_assumed_and_said_to_be()
    {
        var check = InterestChecker.Check(Records(Correct) with { Rates = [new(D(2026, 7, 1), 584)] });

        // June is the last at the old rate, charged on 1 July. The first has no charge before it either, which matters more.
        Assert.Equal(UnknownReason.FirstCharge, check.Charges[0].Reason);
        Assert.All(check.Charges.Take(1..6), c => Assert.Equal((ChargeState.Unknown, UnknownReason.NoRate, true, 609), (c.State, c.Reason, c.RateAssumed, c.ImpliedRateBp)));
        Assert.All(check.Charges.Skip(6), c => Assert.Equal((ChargeState.Right, false), (c.State, c.RateAssumed)));
        Assert.Equal(0, check.OverchargedCents);
        Assert.NotNull(check.Charges[1].ExpectedCents);

        // One that comes out right at the assumed rate says so too.
        Assert.All(InterestChecker.Check(Records(Correct[..5]) with { Rates = [new(D(2026, 12, 1), 609)] }).Charges, c => Assert.Equal((ChargeState.Right, true), (c.State, c.RateAssumed)));
    }

    [Fact]
    public void A_charge_soon_after_another_is_left_alone()
    {
        // $15 of something on 5 June, which the bank also calls interest.
        Entry[] charges = [.. Correct[..5].Select((c, i) => new Entry(First(i), c)), new(D(2026, 6, 5), 1500), new(D(2026, 7, 1), 225086)];
        var check = InterestChecker.Check(Records(charges));

        Assert.Equal((ChargeState.Unknown, UnknownReason.ExtraCharge), (check.Charges[5].State, check.Charges[5].Reason));
        Assert.Equal((ChargeState.Right, D(2026, 6, 1), 30), (check.Charges[6].State, check.Charges[6].From, check.Charges[6].Days));
        Assert.Equal(0, check.OverchargedCents);
    }

    [Fact]
    public void Two_charges_on_one_day_are_one()
    {
        Entry[] charges = [.. Correct[..4].Select((c, i) => new Entry(First(i), c)), new(D(2026, 6, 1), 200000), new(D(2026, 6, 1), 33593)];

        var charge = InterestChecker.Check(Records(charges)).Charges[4];

        Assert.Equal((ChargeState.Right, 2, 233593L), (charge.State, charge.Count, charge.ChargedCents));
    }

    [Fact]
    public void A_reversal_and_a_new_charge_are_one_charge_put_right()
    {
        // $3,000 charged on 1 June, reversed on the 3rd and charged again as it should have been.
        Entry[] charges = [.. Correct[..4].Select((c, i) => new Entry(First(i), c)), new(D(2026, 6, 1), 300000), new(D(2026, 6, 3), 233593)];
        var records = Records(charges);
        Entry reversal = new(D(2026, 6, 3), 300000);

        var check = InterestChecker.Check(records with { Corrections = [reversal], Loan = records.Loan with { Entries = [.. records.Loan.Entries, reversal] } });

        Assert.Equal(5, check.Charges.Count);
        Assert.Equal((ChargeState.Right, 300000L, 66407L, D(2026, 6, 3)), (check.Charges[4].State, check.Charges[4].ChargedCents, check.Charges[4].CorrectedCents, check.Charges[4].CorrectedOn));
        Assert.Empty(check.Corrections);
    }

    [Fact]
    public void Money_back_goes_to_the_charge_it_puts_right_and_otherwise_stands_alone()
    {
        var records = Records([237760, 213887, 235648, 227085, 233963, 225088, 222015, 220984, 212863, 218870, 210807]);

        var fixedLater = InterestChecker.Check(records with { Corrections = [new(D(2026, 12, 15), 370)] });
        Assert.All(fixedLater.Charges, c => Assert.Equal(ChargeState.Right, c.State));
        Assert.Equal((370L, 0L, 0L), (fixedLater.Charges[4].CorrectedCents, fixedLater.Charges[4].DifferenceCents, fixedLater.OverchargedCents));

        var other = InterestChecker.Check(records with { Corrections = [new(D(2026, 12, 15), 200)] });
        Assert.Equal((170L, 1), (other.OverchargedCents, other.Corrections.Count));
    }

    [Fact]
    public void A_debt_that_the_offset_covers_owes_no_interest()
    {
        Entry[] charges = [new(D(2026, 2, 1), 500)];
        var records = new InterestRecords(new(Loan, D(2026, 1, 1), -3000000, []), [new(Saved, D(2026, 1, 1), 4000000, [])], Rates, 1, charges, [], D(2026, 12, 1));

        var check = InterestChecker.Check(records with { Loan = records.Loan with { Entries = [new(D(2026, 2, 1), -500)] } });

        Assert.Empty(check.Gaps);
        Assert.Null(check.Charges[0].ImpliedRateBp);
    }

    [Fact]
    public void Without_charges_or_rates_there_is_nothing_to_say()
    {
        var records = Records(Correct);
        Assert.Empty(InterestChecker.Check(records with { Rates = [] }).Charges);
        Assert.Empty(InterestChecker.Check(records with { Charges = [], Loan = records.Loan with { Entries = [] } }).Charges);
    }

    /// <summary>The same loan from 1 October 2027 at 6.09% throughout, so 2028's nights are in a leap year.</summary>
    private static InterestRecords LeapRecords(params long[] charged)
    {
        Entry[] charges = [.. charged.Select((c, i) => new Entry(D(2027, 11, 1).AddMonths(i), c))];
        var offset = new Ledger(Saved, D(2027, 10, 1), 4000000, [.. Enumerable.Range(0, 15).Select(m => new Entry(D(2027, 10, 22).AddMonths(m), 100000))]);
        var entries = charges.SelectMany(c => new[] { c with { Cents = -c.Cents }, c with { Cents = 330000 } });
        return new(new(Loan, D(2027, 10, 1), -50000000, [.. entries]), [offset], [new(D(2027, 10, 1), 609)], 1, charges, [], charges[^1].On);
    }

    [Fact]
    public void A_bank_that_divides_a_leap_year_by_366_is_not_wrong()
    {
        var check = InterestChecker.Check(LeapRecords(237760, 229140, 235727, 234081, 218056, 231977, 223517, 229891, 221487));

        Assert.Equal((true, false), (check.CountsLeapYears, check.CountsOwnNight));
        Assert.All(check.Charges, c => Assert.Equal((ChargeState.Right, 0L), (c.State, c.DifferenceCents)));
        Assert.All(check.Charges, c => Assert.All(c.Stretches, s => Assert.Equal(s.From.Year == 2028 ? 366 : 365, s.DaysInYear)));

        // One that counts its own night too has a charge with nights in both years.
        var both = InterestChecker.Check(LeapRecords(237689, 229068, 235634, 234008, 217983, 231904, 223443, 229816, 221412));
        Assert.Equal((true, true), (both.CountsLeapYears, both.CountsOwnNight));
        Assert.All(both.Charges, c => Assert.Equal((ChargeState.Right, 0L), (c.State, c.DifferenceCents)));
        Assert.Equal([365, 366], both.Charges[2].Stretches.Select(s => s.DaysInYear).Distinct());
    }

    [Fact]
    public void A_bank_that_divides_a_leap_year_by_365_is_right_as_ever()
    {
        var check = InterestChecker.Check(LeapRecords(237760, 229140, 235727, 234722, 218657, 232619, 224138, 230533, 222110));

        Assert.False(check.CountsLeapYears);
        Assert.All(check.Charges, c => Assert.Equal((ChargeState.Right, 0L), (c.State, c.DifferenceCents)));
    }

    [Fact]
    public void Too_few_charges_to_tell_a_way_by_give_it_as_the_cause()
    {
        var check = InterestChecker.Check(LeapRecords(237760, 229140, 235727, 234081, 218056));

        Assert.False(check.CountsLeapYears);
        Assert.Equal([(234722L, -641L), (218653L, -597L)], check.Charges.Skip(3).Select(c => (c.ExpectedCents!.Value, c.DifferenceCents!.Value)));
        Assert.All(check.Charges.Skip(3), c => Assert.Equal((CauseKind.LeapYear, 366, c.ChargedCents), (c.Cause!.Kind, c.Cause.DaysInYear, c.Cause.ExpectedCents)));

        // March alone by 365, when the others are by 366.
        var one = InterestChecker.Check(LeapRecords(237760, 229140, 235727, 234081, 218056, 232613, 223520, 229894, 221490, 227786, 226743, 218425));
        Assert.True(one.CountsLeapYears);
        var march = OnlyOut(one, 5);
        Assert.Equal((CauseKind.LeapYear, 365, 232613L), (march.Cause!.Kind, march.Cause.DaysInYear, march.Cause.ExpectedCents));
    }

    private static readonly long[] OwnNight = [237689, 213815, 235576, 227012, 233520, 224707, 221941, 220909, 212788, 218795, 210732];
    private static readonly long[] BigDeposit = [237927, 214472, 236853, 228747, 228840, 217723, 215187, 214618, 207141, 213436, 205992];
    private static readonly long[] Car = [12513, 11046, 11900, 11226, 11284, 10625];
}
