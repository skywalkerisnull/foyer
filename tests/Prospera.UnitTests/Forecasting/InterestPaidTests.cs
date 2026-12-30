using Prospera.Forecasting;
using Prospera.Forecasting.Checks;
using static Prospera.UnitTests.Forecasting.Sample;

namespace Prospera.UnitTests.Forecasting;

/// <summary>What rate an account's interest shows, by a sum of the tests' own (<see cref="InventedSavings"/>), and when it shows none. By hand: $20,000 at 4.75% for the 31 nights of January is $80.68, and $500 more for the last 12 of them $0.78.</summary>
public sealed class InterestPaidTests
{
    private static RateStep[] At(int bp, params (DateOnly From, int Bp)[] later) => [new(InventedSavings.Opened, bp), .. later.Select(l => new RateStep(l.From, l.Bp))];

    /// <summary>$20,000 with money in and out.</summary>
    private static InventedSavings Savings(RateStep[] rates, PaidOn on = PaidOn.First, long opening = 20_000_00, Entry[]? moves = null) =>
        new(on, opening, rates, moves ?? [new(D(2026, 1, 20), 500_00), new(D(2026, 3, 9), -2_000_00), new(D(2026, 5, 28), 1_250_00), new(D(2026, 7, 30), 700_00)]);

    [Theory]
    [InlineData(PaidOn.First), InlineData(PaidOn.LastNightIncluded), InlineData(PaidOn.LastWeekday), InlineData(PaidOn.FirstWeekday), InlineData(PaidOn.Fifteenth)]
    public void A_steady_rate_is_told_however_the_bank_counts_its_nights(PaidOn on)
    {
        var account = Savings(At(475), on).Run();
        if (on == PaidOn.First) Assert.Equal(81_47, account.Paid[0].Cents);

        var rate = InterestChecker.Paid(account.Records())!;

        Assert.Equal((475, 7, 0), (rate.RateBp, rate.Agreeing, rate.Less));
        Assert.Empty(rate.Earlier);
        Assert.All(rate.Periods, p => Assert.Equal(PaidState.Agrees, p.State));
        Assert.True(rate.Periods[0].LowestBp <= 475 && rate.Periods[0].HighestBp >= 475);
    }

    [Fact]
    public void The_nights_are_from_one_payment_to_the_day_before_the_next()
    {
        var rate = InterestChecker.Paid(Savings(At(475)).Run().Records())!;

        // January's own payment has none before it, so nothing says which nights it is for.
        Assert.Equal((D(2026, 2, 1), D(2026, 8, 31)), (rate.From, rate.Through));
        Assert.Equal((D(2026, 3, 1), D(2026, 2, 1), D(2026, 2, 28)), (rate.Periods[0].On, rate.Periods[0].From, rate.Periods[0].To));
    }

    [Theory]
    [InlineData(false), InlineData(true)]
    public void A_bonus_with_the_interest_or_apart_is_one_rate_and_a_month_without_it_is_passed_over(bool apart)
    {
        var rate = InterestChecker.Paid((Savings(At(50)) with { BonusBp = 425, Missed = [4], BonusApart = apart }).Run().Records())!;

        Assert.Equal((475, 6, 1), (rate.RateBp, rate.Agreeing, rate.Less));
        Assert.Equal(PaidState.Less, Assert.Single(rate.Periods, p => p.State != PaidState.Agrees).State);
        Assert.Empty(rate.Earlier);
    }

    [Fact]
    public void The_bonus_a_day_after_the_interest_is_one_payment_with_it()
    {
        var account = (Savings(At(50), PaidOn.LastNightIncluded, moves: []) with { BonusBp = 425, BonusApart = true }).Run();
        var records = account.Records();
        // Paid as two rows of one day; the second, the bonus, goes to the next.
        Entry Late(Entry e, int i) => i % 2 == 1 ? e with { On = e.On.AddDays(1) } : e;
        var paid = account.Paid.Select(Late).ToList();

        var rate = InterestChecker.Paid(records with { Paid = paid, Account = records.Account with { Entries = paid } })!;

        Assert.InRange(rate.RateBp, 474, 476);
        Assert.Equal(7, rate.Periods.Count);
    }

    [Fact]
    public void A_last_month_without_the_bonus_is_only_that_where_such_months_came_and_went_before()
    {
        var before = InterestChecker.Paid((Savings(At(50)) with { BonusBp = 425, Missed = [3, 7] }).Run().Records())!;
        Assert.Equal((475, 5, 2), (before.RateBp, before.Agreeing, before.Less));

        // The first time, it could as well be a rate that fell.
        Assert.Null(InterestChecker.Paid((Savings(At(50)) with { BonusBp = 425, Missed = [7] }).Run().Records()));
    }

    [Theory]
    [InlineData(3, false), InlineData(4, true)]
    public void Far_less_is_the_rate_only_after_four_months_of_it(int months, bool told)
    {
        var rate = InterestChecker.Paid((Savings(At(50)) with { BonusBp = 425, Missed = [.. Enumerable.Range(8 - months, months)] }).Run().Records());

        Assert.Equal(told, rate is not null);
        if (rate is not null) Assert.Equal((50, 475), (rate.RateBp, Assert.Single(rate.Earlier).RateBp));
    }

    [Fact]
    public void A_change_on_the_first_of_a_month_is_told_with_its_date()
    {
        var rate = InterestChecker.Paid(Savings(At(500, (D(2026, 6, 1), 475)), moves: []).Run().Records())!;

        Assert.Equal((475, D(2026, 6, 1), 3), (rate.RateBp, rate.From, rate.Agreeing));
        Assert.Equal([new(D(2026, 2, 1), 500)], rate.Earlier);
    }

    [Fact]
    public void A_change_part_way_through_a_month_leaves_that_month_out_of_both()
    {
        var rate = InterestChecker.Paid(Savings(At(500, (D(2026, 5, 14), 475)), moves: []).Run().Records())!;

        Assert.Equal((475, D(2026, 6, 1)), (rate.RateBp, rate.From));
        Assert.Equal([new(D(2026, 2, 1), 500)], rate.Earlier);
        Assert.Equal(PaidState.Other, rate.Periods.Single(p => p.From == D(2026, 5, 1)).State);
    }

    [Fact]
    public void Right_after_a_change_it_is_the_last_month_alone_and_two_later_it_stays()
    {
        var whole = InterestChecker.Paid(Savings(At(500, (D(2026, 8, 1), 475))).Run().Records())!;
        Assert.Equal((475, 1), (whole.RateBp, whole.Agreeing));
        Assert.Equal([new(D(2026, 2, 1), 500, false), new(D(2026, 8, 1), 475, false)], whole.Moving);

        // Ten nights at 5% and 21 at 4.75%.
        Assert.InRange(InterestChecker.Paid(Savings(At(500, (D(2026, 8, 11), 475))).Run().Records())!.RateBp, 482, 484);
        Assert.Empty(InterestChecker.Paid(Savings(At(500, (D(2026, 7, 1), 475))).Run().Records())!.Moving);
    }

    [Fact]
    public void Where_less_is_paid_above_a_balance_that_moves_it_is_what_the_last_month_earned()
    {
        Entry[] grows = [.. Enumerable.Range(1, 8).Select(m => new Entry(D(2026, m, 5), 4_000_00))];
        var account = (Savings(At(500), moves: grows) with { CapCents = 15_000_00, AboveBp = 100 }).Run();

        var rate = InterestChecker.Paid(account.Records())!;

        Assert.InRange(rate.RateBp, account.TrueBp - 5, account.TrueBp + 5);
        Assert.Equal(1, rate.Agreeing);
    }

    [Fact]
    public void Where_less_is_paid_above_a_balance_that_stays_it_is_what_that_balance_earns()
    {
        var account = (Savings(At(500), moves: []) with { CapCents = 15_000_00, AboveBp = 100 }).Run();

        Assert.InRange(InterestChecker.Paid(account.Records())!.RateBp, account.TrueBp - 5, account.TrueBp + 5);
    }

    [Fact]
    public void A_rate_that_moved_when_the_balance_did_has_no_history()
    {
        var account = (Savings(At(500), moves: [new(D(2026, 5, 1), 30_000_00)]) with { CapCents = 20_500_00, AboveBp = 200 }).Run();

        var rate = InterestChecker.Paid(account.Records())!;

        Assert.InRange(rate.RateBp, 320, 326);
        Assert.Empty(rate.Earlier);
    }

    [Fact]
    public void A_small_balance_says_too_little() => Assert.Null(InterestChecker.Paid(Savings(At(475), opening: 300_00, moves: []).Run().Records()));

    [Fact]
    public void A_rate_is_proven_only_by_a_balance_of_the_banks_that_agrees_from_its_first_night_on()
    {
        var account = Savings(At(500, (D(2026, 6, 1), 475))).Run();
        bool IsProven(PaidRecords records) => InterestChecker.Paid(records)!.IsProven;

        Assert.False(IsProven(account.Records(banks: [])));
        Assert.True(IsProven(account.Records(banks: [account.BankOn(D(2026, 6, 30))])));
        // One from before the months that show it says nothing of what has been left out since.
        Assert.False(IsProven(account.Records(banks: [account.BankOn(D(2026, 5, 31))])));
        // An opening that is out by a tenth makes the rate as wrong, though every month agrees.
        Assert.False(IsProven(Savings(At(475), moves: []).Run().Records(wrongBy: 2_000_00)));
    }

    [Fact]
    public void A_balance_from_weeks_after_the_last_interest_proves_it_just_as_well()
    {
        var account = Savings(At(475)).Run();
        var (last, records) = (account.Paid[^1].On, account.Records());
        var (deposit, bank) = (new Entry(last.AddDays(12), 100_00), account.BankOn(last.AddDays(20)));
        records = records with { Today = last.AddDays(25), Account = records.Account with { Entries = [.. records.Account.Entries, deposit] } };
        bool IsProven(Entry balance) => InterestChecker.Paid(records with { Banks = [balance] })!.IsProven;
        var held = records.Account.OpeningCents + records.Account.Entries.Sum(e => e.Cents);

        Assert.True(IsProven(bank with { Cents = held }));
        Assert.False(IsProven(bank with { Cents = held - deposit.Cents }));
        // A day that hasn't been says nothing.
        Assert.False(IsProven(new(records.Today.AddDays(1), held)));
    }

    [Fact]
    public void While_it_moves_nearly_every_month_the_last_one_is_told_with_those_before()
    {
        var rate = InterestChecker.Paid(Savings(At(450, (D(2026, 6, 1), 465), (D(2026, 7, 12), 485), (D(2026, 8, 1), 490))).Run().Records())!;

        // July is 11 nights at 4.65% and 20 at 4.85%: 4.78%, which the bank never paid.
        Assert.Equal((490, D(2026, 8, 1), D(2026, 8, 31), 1), (rate.RateBp, rate.From, rate.Through, rate.Agreeing));
        Assert.Equal([new(D(2026, 2, 1), 450, false), new(D(2026, 6, 1), 465, true), new(D(2026, 7, 1), 478, true), new(D(2026, 8, 1), 490, false)], rate.Moving);
        Assert.Empty(rate.Earlier);
        Assert.True(rate.IsProven);
    }

    [Fact]
    public void A_slow_slide_is_a_change_and_a_bonus_missed_on_the_way_is_no_part_of_it()
    {
        RateStep[] slide = At(250, (D(2026, 4, 9), 225), (D(2026, 5, 9), 200), (D(2026, 6, 9), 175), (D(2026, 7, 9), 150), (D(2026, 8, 9), 125));
        var account = Savings(slide) with { BonusBp = 250 };

        var rate = InterestChecker.Paid((account with { Missed = [5] }).Run().Records())!;
        Assert.InRange(rate.RateBp, 375, 385);
        Assert.All(rate.Moving, m => Assert.InRange(m.RateBp, 375, 500));
        Assert.Equal(PaidState.Less, rate.Periods.Single(p => p.From == D(2026, 6, 1)).State);

        // Missed in the last month, that month is no rate, and neither is one that is earned again after three without.
        Assert.Null(InterestChecker.Paid((account with { Missed = [7] }).Run().Records()));
        Assert.Null(InterestChecker.Paid((account with { Missed = [4, 5, 6] }).Run().Records()));
        // Nor are months without it while its base moves.
        Assert.Null(InterestChecker.Paid((account with { Missed = [5, 6, 7] }).Run().Records()));
    }

    [Fact]
    public void A_statement_that_differs_leaves_nothing_told_until_one_agrees()
    {
        var account = Savings(At(475), moves: []).Run();
        long On(DateOnly day) => 20_000_00 + account.Paid.Where(p => p.On <= day).Sum(p => p.Cents);

        Assert.Null(InterestChecker.Paid(account.Records(stated: [new(D(2026, 8, 20), On(D(2026, 8, 20)) + 1_000_00)])));
        var mended = InterestChecker.Paid(account.Records(stated: [new(D(2026, 3, 20), 1), new(D(2026, 4, 20), On(D(2026, 4, 20)))]))!;
        Assert.Equal((475, D(2026, 5, 1)), (mended.RateBp, mended.From));
    }

    [Fact]
    public void After_a_month_that_is_missing_only_a_statement_shows_the_balance()
    {
        var account = Savings(At(475), moves: [new(D(2026, 5, 12), 3_000_00)]).Run();
        var all = account.Records();
        bool Stays(Entry e) => e.On.Month != 5;
        PaidRecords Without(params Entry[] stated) => all with { Paid = [.. all.Paid.Where(Stays)], Account = all.Account with { Entries = [.. all.Account.Entries.Where(Stays)], Stated = stated } };

        Assert.Null(InterestChecker.Paid(Without()));
        Assert.Null(InterestChecker.Paid(Without(new Entry(D(2026, 7, 20), 23_000_00))));
    }

    [Fact]
    public void Tax_taken_out_leaves_nothing_told()
    {
        var account = Savings(At(475)).Run();

        Assert.Null(InterestChecker.Paid(account.Records(doubtful: [.. account.Paid.Select(p => p.On)])));
        // A correction is for the payment before it.
        var rate = InterestChecker.Paid(account.Records(doubtful: [D(2026, 4, 12)]))!;
        Assert.Equal(PaidState.Unknown, rate.Periods.Single(p => p.On == D(2026, 4, 1)).State);
        Assert.Equal((475, 6), (rate.RateBp, rate.Agreeing));
    }

    [Fact]
    public void An_old_file_or_interest_that_stopped_says_nothing_of_now()
    {
        var records = Savings(At(475)).Run().Records();
        Assert.NotNull(InterestChecker.Paid(records));

        Assert.Null(InterestChecker.Paid(records with { Today = D(2026, 12, 25) }));
        // The rows go on and the interest doesn't.
        Assert.Null(InterestChecker.Paid(records with { Today = D(2026, 10, 25), Account = records.Account with { Entries = [.. records.Account.Entries, new(D(2026, 10, 20), -1_00)] } }));
    }

    [Fact]
    public void No_interest_is_no_rate_and_not_a_rate_of_nothing()
    {
        Assert.Null(InterestChecker.Paid(new(new(Cash, D(2026, 1, 1), 20_000_00, [new(D(2026, 3, 1), 5_00)]), [], [], D(2026, 9, 3), [])));
        Assert.Null(InterestChecker.Paid(new(new(Cash, D(2026, 1, 1), 20_000_00, []), [], [], D(2026, 9, 3), [])));
    }

    [Fact]
    public void Months_as_a_loans_offset_say_nothing_and_are_no_gap()
    {
        var all = Savings(At(475)).Run().Records();
        // The row of 1 May stays, as money of another kind, so that the balance is right.
        var linked = all with { Paid = [.. all.Paid.Where(p => p.On != D(2026, 5, 1))], Unpaid = [new(D(2026, 4, 1), D(2026, 4, 30))] };

        var rate = InterestChecker.Paid(linked)!;

        Assert.Equal(475, rate.RateBp);
        Assert.All(rate.Periods.Where(p => p.From <= D(2026, 4, 30) && p.To >= D(2026, 4, 1)), p => Assert.Equal(PaidState.Unknown, p.State));
        Assert.Null(InterestChecker.Paid(all with { Unpaid = [DaySpan.Always] }));
    }

    [Fact]
    public void A_night_overdrawn_leaves_its_month_out()
    {
        var rate = InterestChecker.Paid(Savings(At(475), moves: [new(D(2026, 3, 5), -21_000_00), new(D(2026, 3, 9), 21_000_00)]).Run().Records())!;

        Assert.Equal(PaidState.Unknown, rate.Periods.Single(p => p.From == D(2026, 3, 1)).State);
        Assert.Equal(475, rate.RateBp);
    }

    [Fact]
    public void Interest_every_quarter_is_told_too()
    {
        // $20,000 at 4% for the 90, 91, 92 and 92 nights of 2026's quarters, with what was paid before.
        var (balance, paid) = (20_000_00m, new List<Entry>());
        foreach (var (on, nights) in new[] { (D(2026, 4, 1), 90), (D(2026, 7, 1), 91), (D(2026, 10, 1), 92), (D(2027, 1, 1), 92) })
        {
            paid.Add(new(on, (long)decimal.Round(balance * 400 * nights / 3_650_000, MidpointRounding.AwayFromZero)));
            balance += paid[^1].Cents;
        }

        Assert.Equal(400, InterestChecker.Paid(new(new(Cash, D(2026, 1, 1), 20_000_00, paid), paid, [], D(2027, 1, 3), []))!.RateBp);
    }
}
