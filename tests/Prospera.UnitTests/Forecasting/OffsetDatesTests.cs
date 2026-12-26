using Prospera.Forecasting;
using Prospera.Forecasting.Checks;
using static Prospera.UnitTests.Forecasting.Sample;

namespace Prospera.UnitTests.Forecasting;

/// <summary>
/// Offset accounts that weren't always one. $500,000 is owed all through 2025 at 6%, because each charge is repaid on its day, the
/// 1st. A night is $82.1918, or $75.6164 with $40,000 in offset: 500,000 and 460,000 x 6% / 365. So 31 nights are $2,547.95 or
/// $2,344.11, and each charge here is so many nights of the one and so many of the other, added up by hand.
/// </summary>
public class OffsetDatesTests
{
    private static readonly Guid Saved = Id(50);
    private static readonly Guid Second = Id(51);
    private static readonly DateOnly Start = D(2025, 1, 1);

    private static long Nights(int without, int with, long inOffset = 4_000_000) =>
        (long)Math.Round(((50_000_000m * without) + ((50_000_000m - inOffset) * with)) * 0.06m / 365, MidpointRounding.AwayFromZero);

    /// <summary>What a bank charges for each month when this much is in offset on each night.</summary>
    private static long[] Charged(Func<DateOnly, long> inOffset, int months = 12) => [.. Enumerable.Range(0, months).Select(m =>
    {
        var (from, to) = (Start.AddMonths(m), Start.AddMonths(m + 1));
        return (long)Math.Round(Enumerable.Range(0, to.DayNumber - from.DayNumber).Sum(n => 50_000_000m - inOffset(from.AddDays(n))) * 0.06m / 365, MidpointRounding.AwayFromZero);
    })];

    private static Ledger Offset(IReadOnlyList<DaySpan>? linked, Guid? id = null, long held = 4_000_000, DateOnly? opened = null) => new(id ?? Saved, opened ?? Start, held, [], Linked: linked);

    private static InterestRecords Records(long[] charged, params Ledger[] offsets)
    {
        List<Entry> charges = [.. charged.Select((c, i) => new Entry(Start.AddMonths(i + 1), c))];
        return new(new(Loan, Start, -50_000_000, [.. charges.SelectMany(c => new[] { c, c with { Cents = -c.Cents } })]), offsets, [new(Start, 600)], 1, charges, [], charges[^1].On);
    }

    private static void AllRight(InterestCheck check) => Assert.All(check.Charges, c => Assert.Equal((ChargeState.Right, 0L), (c.State, c.DifferenceCents)));

    [Fact]
    public void It_counts_from_the_night_of_its_first_day()
    {
        // 1 to 13 March without it, 14 to 31 March with it.
        long[] charged = [Nights(31, 0), Nights(28, 0), Nights(13, 18), Nights(0, 30)];
        Assert.Equal([254_795, 230_137, 242_959, 226_849], charged);

        var check = InterestChecker.Check(Records(charged, Offset([new(D(2025, 3, 14), null)])));

        AllRight(check);
        Assert.Equal([(D(2025, 3, 1), D(2025, 3, 13), 0L), (D(2025, 3, 14), D(2025, 3, 31), 4_000_000L)], check.Charges[2].Stretches.Select(s => (s.From, s.To, s.OffsetCents)));
    }

    [Fact]
    public void It_counts_up_to_the_night_of_its_last_day()
    {
        var check = InterestChecker.Check(Records([Nights(0, 31), Nights(8, 20), Nights(31, 0)], Offset([new(null, D(2025, 2, 20))])));

        AllRight(check);
        Assert.Equal([(D(2025, 2, 1), D(2025, 2, 20), 4_000_000L), (D(2025, 2, 21), D(2025, 2, 28), 0L)], check.Charges[1].Stretches.Select(s => (s.From, s.To, s.OffsetCents)));
    }

    [Theory]
    [InlineData(1, 1, 30, 1)]     // the first night alone
    [InlineData(31, 31, 30, 1)]   // the last night alone
    [InlineData(1, 31, 0, 31)]
    [InlineData(10, 12, 28, 3)]
    public void A_time_inside_one_charge(int first, int last, int without, int with) =>
        AllRight(InterestChecker.Check(Records([Nights(31, 0), Nights(28, 0), Nights(without, with), Nights(30, 0)], Offset([new(D(2025, 3, first), D(2025, 3, last))]))));

    [Fact]
    public void Two_times_as_an_offset()
    {
        // Until 20 February, and again from 11 May.
        var check = InterestChecker.Check(Records([Nights(0, 31), Nights(8, 20), Nights(31, 0), Nights(30, 0), Nights(10, 21), Nights(0, 30)],
            Offset([new(null, D(2025, 2, 20)), new(D(2025, 5, 11), null)])));

        AllRight(check);
    }

    [Fact]
    public void One_that_moved_to_another_loan_counts_against_each_in_its_time()
    {
        var moved = D(2025, 3, 14);
        var before = InterestChecker.Check(Records([Nights(0, 31), Nights(0, 28), Nights(18, 13), Nights(30, 0)], Offset([new(null, moved.AddDays(-1))]) with { Elsewhere = [new(moved, null)] }));
        var after = InterestChecker.Check(Records([Nights(31, 0), Nights(28, 0), Nights(13, 18), Nights(0, 30)], Offset([new(moved, null)]) with { Elsewhere = [new(null, moved.AddDays(-1))] }));

        AllRight(before);
        AllRight(after);
        // Every night counts once: the two together are what one loan of each kind comes to.
        foreach (var (a, b) in before.Charges.Zip(after.Charges)) Assert.InRange(a.ExpectedCents!.Value + b.ExpectedCents!.Value - Nights(a.Days, a.Days), -1, 1);
    }

    [Fact]
    public void Records_that_are_missing_only_matter_while_it_was_an_offset()
    {
        // Out by $5 in February and in May. Its records begin on 10 March and stop on 20 April.
        long[] charged = [Nights(31, 0), Nights(28, 0) + 500, Nights(31, 0), Nights(30, 0), Nights(31, 0) + 500, Nights(30, 0)];
        var ledger = Offset(null, opened: D(2025, 3, 10)) with { QuietUntil = D(2025, 4, 20) };

        var inside = InterestChecker.Check(Records(charged, ledger with { Linked = [] })).Charges;
        Assert.Equal([ChargeState.Out, ChargeState.Out], new[] { inside[1].State, inside[4].State });

        // An offset from before its records begin, and to after they stop.
        var from = InterestChecker.Check(Records(charged, ledger with { Linked = [new(D(2025, 2, 28), D(2025, 2, 28))] })).Charges;
        Assert.Equal((UnknownReason.OffsetBeforeRecords, ChargeState.Out), (from[1].Reason, from[4].State));
        var to = InterestChecker.Check(Records(charged, ledger with { Linked = [new(D(2025, 5, 31), D(2025, 5, 31))] })).Charges;
        Assert.Equal((ChargeState.Out, UnknownReason.OffsetRecordsStop), (to[1].State, to[4].Reason));
        Assert.Equal([new(Saved, D(2025, 4, 20))], to[4].QuietOffsets);
    }

    [Fact]
    public void A_statement_that_differs_only_matters_while_it_was_an_offset()
    {
        var charged = Charged(_ => 0, 5);
        charged[3] += 500;
        var ledger = Offset([new(D(2025, 1, 1), D(2025, 1, 31))]) with { Stated = [new(D(2025, 4, 15), 3_900_000)] };
        charged[0] = Nights(0, 31);

        Assert.Equal(ChargeState.Out, InterestChecker.Check(Records(charged, ledger)).Charges[3].State);
        Assert.Equal(UnknownReason.StatementDiffers, InterestChecker.Check(Records(charged, ledger with { Linked = [.. ledger.Linked!, new(D(2025, 4, 30), D(2025, 4, 30))] })).Charges[3].Reason);
    }

    private static void Suggests(InterestCheck check, DateOnly day, int charges, Guid? account = null)
    {
        var waiting = check.Charges.Where(c => c.Reason == UnknownReason.OffsetStart).ToList();
        Assert.Equal(charges, waiting.Count);
        Assert.All(waiting, c => Assert.Equal((CauseKind.OffsetStart, (DateOnly?)day, account ?? Saved, c.ChargedCents), (c.Cause!.Kind, c.Cause.From, Assert.Single(c.Cause.Accounts!), c.Cause.ExpectedCents)));
        Assert.All(waiting, c => Assert.NotNull(c.ExpectedCents));
        Assert.All(check.Charges.Except(waiting), c => Assert.Equal(ChargeState.Right, c.State));
        Assert.Equal((false, 0L), (check.HasTotal, check.OverchargedCents));
        Assert.Empty(check.Patterns);
    }

    [Theory]
    [InlineData(3, 14, 3)]    // in the middle of a charge
    [InlineData(3, 1, 2)]     // where one begins
    [InlineData(8, 31, 8)]    // on the last night of one
    [InlineData(2, 2, 2)]
    public void A_day_that_several_charges_agree_on_is_suggested(int month, int day, int charges)
    {
        var from = D(2025, month, day);
        var charged = Charged(night => night >= from ? 4_000_000 : 0);

        Suggests(InterestChecker.Check(Records(charged, Offset(null))), from, charges);
        AllRight(InterestChecker.Check(Records(charged, Offset([new(from, null)]))));
    }

    [Fact]
    public void A_day_that_was_entered_too_early_or_too_late_is_put_right()
    {
        var charged = Charged(night => night >= D(2025, 5, 20) ? 4_000_000 : 0);

        // February to May, less the nights of February before it: those charges are too much.
        Suggests(InterestChecker.Check(Records(charged, Offset([new(D(2025, 2, 10), null)]))), D(2025, 5, 20), 4);
        // May to August are too little, and a balance that is out by $40,000 would explain them as well.
        Suggests(InterestChecker.Check(Records(charged, Offset([new(D(2025, 8, 5), null)]))), D(2025, 5, 20), 4);
    }

    [Fact]
    public void The_day_is_found_whichever_night_a_charge_counts_and_with_money_moving()
    {
        var from = D(2025, 6, 17);
        long Held(DateOnly night) => 2_000_000 + (Enumerable.Range(1, 12).Count(m => D(2025, m, 22) <= night) * 100_000L);
        var ledger = Offset(null, held: 2_000_000) with { Entries = [.. Enumerable.Range(1, 12).Select(m => new Entry(D(2025, m, 22), 100_000))] };
        Suggests(InterestChecker.Check(Records(Charged(night => night >= from ? Held(night) : 0), ledger)), from, 6);

        // By a bank that counts the night of the day it charges. Nothing here shows that, so the day comes out one early.
        Assert.All(ByOwnNight(ledger, Held).Charges.Where(c => c.Reason == UnknownReason.OffsetStart), c => Assert.Equal(from.AddDays(-1), c.Cause!.From));
        // With $10,000 put in on each 1st, the charges after it do.
        long OnTheFirst(DateOnly night) => 2_000_000 + (night.Month * 1_000_000L);
        var check = ByOwnNight(ledger with { Entries = [.. Enumerable.Range(1, 12).Select(m => new Entry(D(2025, m, 1), 1_000_000))] }, night => night.Year == 2025 ? OnTheFirst(night) : OnTheFirst(D(2025, 12, 1)));
        Assert.True(check.OwnNight);
        Assert.Equal([from], check.Charges.Where(c => c.Reason == UnknownReason.OffsetStart).Select(c => c.Cause!.From!.Value).Distinct());

        InterestCheck ByOwnNight(Ledger offset, Func<DateOnly, long> held) => InterestChecker.Check(Records([.. Enumerable.Range(0, 12).Select(m => (long)Math.Round(
            Enumerable.Range(1, Start.AddMonths(m + 1).DayNumber - Start.AddMonths(m).DayNumber).Select(n => Start.AddMonths(m).AddDays(n)).Sum(night => 50_000_000m - (night >= from ? held(night) : 0)) * 0.06m / 365,
            MidpointRounding.AwayFromZero))], offset));
    }

    [Fact]
    public void A_time_that_ended_can_have_begun_on_another_day()
    {
        var charged = Charged(night => night >= D(2025, 4, 9) && night <= D(2025, 9, 12) ? 4_000_000 : 0);

        Suggests(InterestChecker.Check(Records(charged, Offset([new(null, D(2025, 9, 12))]))), D(2025, 4, 9), 4);
    }

    [Fact]
    public void The_day_suggested_is_never_one_that_it_was_another_loans()
    {
        var charged = Charged(night => night >= D(2025, 4, 9) ? 4_000_000 : 0);
        var typed = Offset([new(D(2025, 8, 1), null)]);

        Suggests(InterestChecker.Check(Records(charged, typed with { Elsewhere = [new(null, D(2025, 4, 8))] })), D(2025, 4, 9), 4);
        Assert.DoesNotContain(InterestChecker.Check(Records(charged, typed with { Elsewhere = [new(null, D(2025, 6, 30))] })).Charges, c => c.Reason == UnknownReason.OffsetStart);
    }

    [Fact]
    public void One_charge_alone_stays_out_with_the_day_as_its_cause()
    {
        // Entered as 1 February, and it was the 20th.
        var charge = InterestChecker.Check(Records(Charged(night => night >= D(2025, 2, 20) ? 4_000_000 : 0), Offset([new(D(2025, 2, 1), null)]))).Charges[1];

        Assert.Equal((ChargeState.Out, CauseKind.OffsetStart, (DateOnly?)D(2025, 2, 20)), (charge.State, charge.Cause!.Kind, charge.Cause.From));
        // 19 nights of $40,000 at 6%.
        Assert.Equal(12_493, charge.DifferenceCents);
    }

    [Fact]
    public void No_day_is_suggested_that_leaves_something_unsaid()
    {
        // Never counted: it may begin on any day after the last charge, or not at all.
        Nothing(InterestChecker.Check(Records(Charged(_ => 0), Offset(null))));
        // Counted, then not, then counted again: no first day explains it.
        Nothing(InterestChecker.Check(Records(Charged(night => night.Month is 5 or 6 or 7 ? 0 : 4_000_000), Offset(null))));
        // With $300 in it a night is 5 cents, so several days fit.
        Nothing(InterestChecker.Check(Records(Charged(night => night >= D(2025, 6, 14) ? 30_000 : 0), Offset(null, held: 30_000))));
        // Two accounts with the same in them: it may be either.
        Nothing(InterestChecker.Check(Records(Charged(night => night >= D(2025, 6, 14) ? 8_000_000 : 4_000_000), Offset(null), Offset(null, Second))));

        static void Nothing(InterestCheck check) => Assert.DoesNotContain(check.Charges, c => c.Reason == UnknownReason.OffsetStart || c.Cause?.Kind == CauseKind.OffsetStart);
    }

    [Fact]
    public void Of_two_accounts_the_one_that_began_late_is_named_and_another_mistake_keeps_its_own_difference()
    {
        var charged = Charged(night => 4_000_000 + (night >= D(2025, 6, 14) ? 1_500_000 : 0));
        Suggests(InterestChecker.Check(Records(charged, Offset(null), Offset(null, Second, 1_500_000))), D(2025, 6, 14), 6, Second);

        charged[2] += 777;
        var check = InterestChecker.Check(Records(charged, Offset(null), Offset(null, Second, 1_500_000)));
        Assert.Equal(5, check.Charges.Count(c => c.Reason == UnknownReason.OffsetStart));
        Assert.Equal(charged[2], Assert.Single(check.Charges, c => c.State == ChargeState.Out).ChargedCents);
    }

    private static LoanTerms Terms(params OffsetDays[] days) =>
        new([new(D(2026, 1, 1), 600)], RepaymentType.InterestOnly, null, D(2056, 1, 1), Monthly(D(2027, 2, 1)), 0, Cash, [.. days.Select(d => d.Account).Distinct()], OffsetDays: days);

    private static IEnumerable<long> Interest(Guid loan, params PlanAccount[] loans) => Forecaster.Run(Of(D(2027, 1, 1), D(2027, 5, 1),
        [Account(Cash, AccountType.Cash, 10_000_000), Account(Saved, AccountType.Offset, 4_000_000), .. loans])).Amounts(EventKind.InterestCharged, loan).Select(c => -c);

    [Fact]
    public void The_forecast_waits_for_a_first_day_and_stops_after_a_last_one()
    {
        // January's charge covers its 31 nights, and so on. The one on the first day is none.
        long[] from = [Nights(31, 0), Nights(28, 0), Nights(13, 18), Nights(0, 30)];
        long[] to = [Nights(0, 31), Nights(0, 28), Nights(18, 13), Nights(30, 0)];
        var (start, stop) = (Terms(new OffsetDays(Saved, new(D(2027, 3, 14), null))), Terms(new OffsetDays(Saved, new(null, D(2027, 3, 13)))));

        Assert.Equal(from, Interest(Loan, Account(Loan, AccountType.Loan, -50_000_000, start)).TakeLast(4));
        Assert.Equal(to, Interest(Loan, Account(Loan, AccountType.Loan, -50_000_000, stop)).TakeLast(4));
        // One that moves is each loan's in its time.
        PlanAccount[] both = [Account(Loan, AccountType.Loan, -50_000_000, start), Account(Other, AccountType.Loan, -50_000_000, stop)];
        Assert.Equal(from, Interest(Loan, both).TakeLast(4));
        Assert.Equal(to, Interest(Other, both).TakeLast(4));
    }

    [Fact]
    public void Two_loans_cannot_have_it_on_one_night()
    {
        var (one, two) = (Terms(new OffsetDays(Saved, new(null, D(2027, 3, 14)))), Terms(new OffsetDays(Saved, new(D(2027, 3, 14), null))));

        Assert.Contains("It can only be one loan's", Assert.Throws<ArgumentException>(() => Interest(Loan, Account(Loan, AccountType.Loan, -50_000_000, one), Account(Other, AccountType.Loan, -50_000_000, two))).Message);
    }
}
