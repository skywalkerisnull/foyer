using Prospera.Forecasting;
using Prospera.Forecasting.Checks;
using static Prospera.UnitTests.Forecasting.Sample;

namespace Prospera.UnitTests.Forecasting;

/// <summary>
/// Whom the interest check blames. A bank with accounts of its own charges a loan of $500,000 from 1 January 2025 for 22 months;
/// the household's records then differ from the bank's, or the bank makes a mistake. The bank here is a separate night by night
/// sum, held to the figures of InterestCheckerTests by the first test.
/// </summary>
public class InterestBlameTests
{
    private static readonly Guid Saved = Guid.NewGuid();
    private static readonly DateOnly Start = D(2025, 1, 1);

    private sealed class Bank
    {
        public DateOnly Opened { get; init; } = Start;
        public long Owed { get; init; } = 50_000_000;
        public long Held { get; init; } = 4_000_000;
        public int Months { get; init; } = 22;
        public (DateOnly From, int Bp)[] Rates { get; init; } = [(Start, 609)];
        public List<Entry> Deposits { get; init; } = [];
        public Func<int, long>? Extra { get; init; }
        public Func<int, DateOnly, int, int>? RateOf { get; init; }
        /// <summary>The day charge i is posted, and the first night it doesn't cover.</summary>
        public Func<DateOnly, (DateOnly On, DateOnly Until)> Posts { get; init; } = due => (due, due);
        public Func<Entry, DateOnly> Counted { get; init; } = e => e.On;

        public (List<Entry> Charges, List<Entry> Loan) Run(Func<int, bool>? ignoresOffset = null)
        {
            var (charges, loan, from) = (new List<Entry>(), new List<Entry>(), Opened);
            for (var i = 0; i < Months; i++)
            {
                var due = Opened.AddMonths(i + 1);
                var (on, until) = Posts(due);
                loan.Add(new(due, 330_000));
                decimal sum = 0;
                for (var night = from; night < until; night = night.AddDays(1))
                {
                    var owed = Owed - loan.Where(e => e.On <= night).Sum(e => e.Cents);
                    var held = ignoresOffset?.Invoke(i) == true ? 0 : Held + Deposits.Where(e => Counted(e) <= night).Sum(e => e.Cents);
                    var bp = Rates.Last(r => r.From <= night).Bp;
                    sum += Math.Max(0, owed - held) * (decimal)(RateOf?.Invoke(i, night, bp) ?? bp);
                }

                var cents = (long)Math.Round(sum / 3_650_000m, MidpointRounding.AwayFromZero) + (Extra?.Invoke(i) ?? 0);
                charges.Add(new(on, cents));
                loan.Add(new(on, -cents));
                from = until;
            }

            return (charges, loan);
        }

        public InterestRecords Records(Func<int, bool>? ignoresOffset = null)
        {
            var (charges, loan) = Run(ignoresOffset);
            return new(new(Loan, Opened, -Owed, loan), [new(Saved, Opened, Held, Deposits)], [.. Rates.Select(r => new RateStep(r.From, r.Bp))], 1, charges, [], charges[^1].On);
        }
    }

    private static List<Entry> Monthly(long cents, int day = 22) => [.. Enumerable.Range(0, 22).Select(m => new Entry(new DateOnly(2025, 1, day).AddMonths(m), cents))];

    private static void NobodyIsBlamed(InterestCheck check)
    {
        Assert.DoesNotContain(check.Charges, c => c.State == ChargeState.Out);
        Assert.Equal((0L, false), (check.OverchargedCents, check.HasTotal));
    }

    [Fact]
    public void The_bank_here_charges_what_the_script_does()
    {
        var bank = new Bank { Opened = D(2026, 1, 1), Months = 11, Rates = [(D(2026, 1, 1), 609), (D(2026, 7, 1), 584)], Deposits = [.. Enumerable.Range(1, 12).Select(m => new Entry(D(2026, m, 22), 100_000))] };
        Assert.Equal([237760, 213887, 235648, 227085, 233593, 225086, 222014, 220982, 212861, 218868, 210805], bank.Run().Charges.Select(c => c.Cents));
    }

    [Fact]
    public void An_offset_that_does_not_count_while_the_rate_is_fixed_is_not_a_mistake()
    {
        var records = new Bank { Held = 6_000_000 }.Records(i => i < 12) with { FixedUntil = D(2025, 12, 31) };

        var check = InterestChecker.Check(records);

        NobodyIsBlamed(check);
        Assert.All(check.Charges.Take(1..12), c => Assert.Equal((ChargeState.Unknown, UnknownReason.FixedRate), (c.State, c.Reason)));
        Assert.All(check.Charges.Skip(12), c => Assert.Equal(ChargeState.Right, c.State));

        // Once it has ended, it is one.
        var after = InterestChecker.Check(new Bank { Held = 6_000_000 }.Records(i => i is < 12 or 15) with { FixedUntil = D(2025, 12, 31) });
        Assert.Equal(CauseKind.OffsetIgnored, Assert.Single(after.Charges, c => c.State == ChargeState.Out).Cause!.Kind);
    }

    [Fact]
    public void A_month_missing_from_the_loans_file_is_not_the_banks_mistake()
    {
        var records = new Bank().Records();
        var (from, to) = (D(2025, 8, 1), D(2025, 8, 31));
        bool Kept(Entry e) => e.On < from || e.On > to;
        var lost = records.Loan.Entries.Where(e => !Kept(e)).Sum(e => e.Cents);

        var check = InterestChecker.Check(records with { Loan = records.Loan with { Entries = [.. records.Loan.Entries.Where(Kept)] }, Charges = [.. records.Charges.Where(Kept)] });

        NobodyIsBlamed(check);
        Assert.Single(check.Gaps);
        var pattern = Assert.Single(check.Patterns);
        Assert.Equal(PatternKind.RecordsOut, pattern.Kind);
        // What was repaid less the interest, which the bank has and the records don't.
        Assert.InRange(pattern.BalanceCents, -lost - 1_000, -lost + 1_000);
        Assert.All(check.Charges.Skip(7), c => Assert.Equal(UnknownReason.RecordsOut, c.Reason));

        // Too few to see it by: still nobody's mistake until one comes out right again.
        var few = InterestChecker.Check(new Bank { Months = 9 }.Records() is var short9 ? short9 with { Loan = short9.Loan with { Entries = [.. short9.Loan.Entries.Where(Kept)] }, Charges = [.. short9.Charges.Where(Kept)] } : null!);
        NobodyIsBlamed(few);
        Assert.Equal([UnknownReason.ChargeMissing, UnknownReason.RecordsIncomplete], few.Charges.Skip(6).Select(c => c.Reason));
    }

    [Fact]
    public void One_error_after_a_gap_is_found_once_the_charges_come_out_right_again()
    {
        // April's charge is in the balance, and wasn't recognised as interest.
        var records = new Bank { Extra = i => i == 9 ? 5_000 : 0 }.Records();

        var check = InterestChecker.Check(records with { Charges = [.. records.Charges.Where(c => c.On != D(2025, 5, 1))] });

        Assert.Equal(D(2025, 11, 1), Assert.Single(check.Charges, c => c.State == ChargeState.Out).On);
        Assert.Equal((5_000L, true), (check.OverchargedCents, check.HasTotal));
    }

    [Fact]
    public void A_month_missing_from_the_offsets_file_is_not_the_banks_mistake()
    {
        var bank = new Bank { Deposits = [.. Enumerable.Range(0, 90).Select(w => new Entry(Start.AddDays(5 + (w * 7)), w % 4 == 3 ? -120_000 : 65_000))] };
        var records = bank.Records();
        bool Kept(Entry e) => (e.On.Year, e.On.Month) != (2025, 6);
        var lost = bank.Deposits.Where(e => !Kept(e)).Sum(e => e.Cents);

        var check = InterestChecker.Check(records with { Offsets = [records.Offsets[0] with { Entries = [.. bank.Deposits.Where(Kept)] }] });

        NobodyIsBlamed(check);
        var pattern = Assert.Single(check.Patterns);
        Assert.InRange(pattern.BalanceCents, -lost - 1_000, -lost + 1_000);
        Assert.Equal(D(2025, 6, 1), pattern.From);
    }

    [Theory]
    // A repayment recorded twice, an opening balance $1,000 low, and one that has the first day's repayment in it already.
    [InlineData(330_000, 5, 330_000)]
    [InlineData(100_000, 0, 100_000)]
    [InlineData(330_000, 0, 330_000)]
    [InlineData(-330_000, 5, -330_000)]
    public void A_balance_that_is_out_all_along_is_not_the_banks_mistake(long more, int month, long owedMore)
    {
        var records = new Bank().Records();
        var on = Start.AddMonths(month);

        var check = InterestChecker.Check(records with { Loan = records.Loan with { Entries = [.. records.Loan.Entries, new(on, more)] } });

        NobodyIsBlamed(check);
        var pattern = Assert.Single(check.Patterns);
        Assert.Equal((PatternKind.RecordsOut, D(2026, 10, 31)), (pattern.Kind, pattern.To));
        Assert.InRange(pattern.BalanceCents, owedMore - 1_000, owedMore + 1_000);
    }

    [Fact]
    public void A_statement_that_differs_leaves_the_charges_around_it_unknown()
    {
        // $10,000 into the offset on 10 June that its file lacks, and out again on 10 July.
        var bank = new Bank { Deposits = [new(D(2025, 6, 10), 1_000_000), new(D(2025, 7, 10), -1_000_000)] };
        var records = bank.Records();
        var bare = records.Offsets[0] with { Entries = [] };

        var check = InterestChecker.Check(records with { Offsets = [bare with { Stated = [new(D(2025, 5, 31), 4_000_000), new(D(2025, 6, 30), 5_000_000), new(D(2025, 9, 30), 4_000_000)] }] });

        NobodyIsBlamed(check);
        Assert.Equal([D(2025, 7, 1), D(2025, 8, 1)], check.Charges.Where(c => c.Reason == UnknownReason.StatementDiffers).Select(c => c.On));

        // With statements that agree, the records are right and the bank isn't.
        Assert.Equal(2, InterestChecker.Check(records with { Offsets = [bare] }).Charges.Count(c => c.State == ChargeState.Out));
    }

    [Fact]
    public void Statements_that_agree_rule_out_a_balance_that_is_out()
    {
        var records = new Bank { Extra = i => i >= 10 ? 1_000 : 0 }.Records();
        var stated = new Entry(D(2026, 5, 31), -50_000_000 + records.Loan.Entries.Where(e => e.On <= D(2026, 5, 31)).Sum(e => e.Cents));

        Assert.Equal(PatternKind.RecordsOut, Assert.Single(InterestChecker.Check(records).Patterns).Kind);
        var check = InterestChecker.Check(records with { Loan = records.Loan with { Stated = [stated] }, Offsets = [records.Offsets[0] with { Stated = [new(D(2026, 5, 31), 4_000_000)] }] });
        Assert.Empty(check.Patterns);
        Assert.Equal((12, 12_000L), (check.Charges.Count(c => c.State == ChargeState.Out), check.OverchargedCents));
    }

    [Fact]
    public void A_rate_typed_wrong_is_one_question_and_not_a_bill()
    {
        var records = new Bank { Rates = [(Start, 621)], Deposits = Monthly(100_000) }.Records();

        var check = InterestChecker.Check(records with { Rates = [new(Start, 584)] });

        NobodyIsBlamed(check);
        var pattern = Assert.Single(check.Patterns);
        Assert.Equal((PatternKind.Rate, 621, 21), (pattern.Kind, pattern.RateBp, pattern.Charges));
        Assert.All(check.Charges.Skip(1), c => Assert.Equal(UnknownReason.RateDoubtful, c.Reason));
    }

    [Fact]
    public void A_rate_typed_wrong_is_told_from_a_balance_even_when_the_debt_never_changes()
    {
        // $20,000, interest only: $4 a day at 7.3%, which is what $39,459 would bear at 3.7%.
        Entry[] charges = [new(D(2025, 2, 1), 12_400), new(D(2025, 3, 1), 11_200), new(D(2025, 4, 1), 12_400), new(D(2025, 5, 1), 12_000)];
        var loan = new Ledger(Loan, Start, -2_000_000, [.. charges.SelectMany(c => new[] { c, c with { Cents = -c.Cents } })]);

        var pattern = Assert.Single(InterestChecker.Check(new(loan, [], [new(Start, 370)], 1, charges, [], D(2025, 5, 1))).Patterns);

        Assert.Equal((PatternKind.Rate, 730, 3), (pattern.Kind, pattern.RateBp, pattern.Charges));
    }

    [Fact]
    public void A_rise_that_was_not_entered_is_one_question()
    {
        var records = new Bank { Rates = [(Start, 609), (D(2025, 6, 17), 634)] }.Records();

        var check = InterestChecker.Check(records with { Rates = [new(Start, 609)] });

        NobodyIsBlamed(check);
        // June's is at both rates.
        Assert.Equal((634, D(2025, 6, 1)), (Assert.Single(check.Patterns).RateBp, check.Patterns[0].From));
        Assert.All(check.Charges.Take(5), c => Assert.Equal(ChargeState.Right, c.State));

        // Two missed changes are two.
        var two = new Bank { Rates = [(Start, 609), (D(2025, 6, 17), 634), (D(2026, 2, 1), 612)] }.Records();
        Assert.Equal([634, 612], InterestChecker.Check(two with { Rates = [new(Start, 609)] }).Patterns.Select(p => p.RateBp));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void A_month_or_two_at_another_rate_is_still_the_banks(int months)
    {
        var check = InterestChecker.Check(new Bank { RateOf = (i, _, bp) => i >= 10 && i < 10 + months ? 634 : bp }.Records());

        Assert.Empty(check.Patterns);
        Assert.True(check.HasTotal);
        Assert.Equal(months, check.Charges.Count(c => c.State == ChargeState.Out && c.Cause is { Kind: CauseKind.OtherRate, RateBp: 634 }));
    }

    [Fact]
    public void An_offset_ignored_for_months_is_still_the_banks()
    {
        var check = InterestChecker.Check(new Bank { Deposits = Monthly(100_000) }.Records(i => i is >= 8 and < 13));

        Assert.Equal((5, true), (check.Charges.Count(c => c.State == ChargeState.Out && c.Cause?.Kind == CauseKind.OffsetIgnored), check.HasTotal));
        Assert.Empty(check.Patterns);
    }

    [Fact]
    public void A_refund_on_its_own_is_no_undercharge()
    {
        var right = InterestChecker.Check(new Bank().Records() with { Corrections = [new(D(2025, 9, 10), 5_000)] });
        NobodyIsBlamed(right);
        Assert.Single(right.Corrections);

        // More money back than was charged too much doesn't go below nothing, and what came before the mistake isn't for it.
        var records = new Bank { Extra = i => i == 9 ? 3_000 : 0 }.Records();
        Assert.Equal(0, InterestChecker.Check(records with { Corrections = [new(D(2025, 12, 10), 5_000)] }).OverchargedCents);
        Assert.Equal(3_000, InterestChecker.Check(records with { Corrections = [new(D(2025, 3, 10), 5_000)] }).OverchargedCents);
    }

    [Fact]
    public void With_two_charges_a_way_of_counting_cannot_be_told_from_a_mistake()
    {
        // A loan drawn in the records, by a bank that counts the night of the day it charges.
        Bank Counting(int months) => new() { Months = months, Posts = due => (due, due.AddDays(1)) };

        var check = InterestChecker.Check(Counting(2).Records());
        NobodyIsBlamed(check);
        Assert.Equal(UnknownReason.CountingUndecided, check.Charges[1].Reason);

        Assert.All(InterestChecker.Check(Counting(8).Records()).Charges.Skip(1), c => Assert.Equal(ChargeState.Right, c.State));
    }

    [Fact]
    public void Charges_posted_late_for_days_up_to_when_they_were_due_are_timing()
    {
        // Posted on the Monday when the 1st is on a weekend.
        static DateOnly Workday(DateOnly day) => day.DayOfWeek switch { DayOfWeek.Saturday => day.AddDays(2), DayOfWeek.Sunday => day.AddDays(1), _ => day };
        var check = InterestChecker.Check(new Bank { Posts = due => (Workday(due), due) }.Records());

        NobodyIsBlamed(check);
        Assert.Empty(check.Patterns);
        var timing = check.Charges.Where(c => c.State == ChargeState.Timing).ToList();
        Assert.True(timing.Count >= 8);
        Assert.All(timing, c => Assert.Equal(CauseKind.OtherDays, c.Cause!.Kind));
        // But for what the first charge, whose days can't be told, and the next one after the last make up.
        Assert.InRange(timing.Where(c => c.On > D(2025, 4, 1) && c.On < D(2026, 11, 1)).Sum(c => c.DifferenceCents!.Value), -200, 200);
    }

    [Fact]
    public void A_charge_on_the_last_business_day_for_the_whole_month_is_timing()
    {
        static DateOnly LastWorkday(DateOnly first)
        {
            var day = first.AddDays(-1);
            while (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) day = day.AddDays(-1);
            return day;
        }

        NobodyIsBlamed(InterestChecker.Check(new Bank { Posts = due => (LastWorkday(due), due) }.Records()));
        NobodyIsBlamed(InterestChecker.Check(new Bank { Posts = due => (LastWorkday(due), LastWorkday(due)) }.Records()));
    }

    [Fact]
    public void Weekend_money_counted_on_the_monday_is_timing()
    {
        // $1,500 on every Saturday and a little less out on Wednesdays.
        var deposits = Enumerable.Range(0, 95).SelectMany(w => new Entry[] { new(D(2025, 1, 4).AddDays(w * 7), 150_000), new(D(2025, 1, 8).AddDays(w * 7), -140_000) }).ToList();
        var check = InterestChecker.Check(new Bank { Deposits = deposits, Counted = e => e.On.DayOfWeek == DayOfWeek.Saturday ? e.On.AddDays(2) : e.On }.Records());

        NobodyIsBlamed(check);
        Assert.Equal([CauseKind.Weekend], check.Charges.Where(c => c.State == ChargeState.Timing).Select(c => c.Cause!.Kind).Distinct());
        Assert.True(check.Charges.Count(c => c.State == ChargeState.Timing) >= 3);
    }

    [Fact]
    public void A_night_charged_twice_is_not_timing()
    {
        // About $74 more on one, and every other right.
        var check = InterestChecker.Check(new Bank { Extra = i => i == 10 ? 7_400 : 0 }.Records());
        Assert.Contains(check.Charges, c => c.State == ChargeState.Out && c.DifferenceCents > 7_000);
    }

    [Fact]
    public void A_month_charged_twice_is_in_no_total_and_is_kept_apart()
    {
        var records = new Bank { Months = 8 }.Records();
        var again = records.Charges[5] with { On = records.Charges[5].On.AddDays(6) };

        var check = InterestChecker.Check(records with { Charges = [.. records.Charges, again], Loan = records.Loan with { Entries = [.. records.Loan.Entries, again with { Cents = -again.Cents }] } });

        Assert.Equal(UnknownReason.ExtraCharge, Assert.Single(check.Charges, c => c.On == again.On).Reason);
        Assert.Equal(0, check.OverchargedCents);
    }

    public enum Way
    {
        /// <summary>On the 1st, for the nights before it.</summary>
        First,
        /// <summary>On the 1st, that night counted.</summary>
        OwnNight,
        /// <summary>On the last business day, that night counted.</summary>
        LastBusinessDay,
    }

    public static TheoryData<Way> Ways => [Way.First, Way.OwnNight, Way.LastBusinessDay];

    private static Func<DateOnly, (DateOnly On, DateOnly Until)> Posting(Way way) => due =>
    {
        var on = way == Way.LastBusinessDay ? due.AddDays(-1) : due;
        while (way == Way.LastBusinessDay && on.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday && on < due) on = on.AddDays(-1);
        return (on, way == Way.First ? on : on.AddDays(1));
    };

    [Theory]
    [MemberData(nameof(Ways))]
    public void A_rate_typed_wrong_is_seen_however_the_bank_counts(Way way)
    {
        foreach (var (typed, real) in new[] { (589, 609), (584, 621) })
        {
            var check = InterestChecker.Check(new Bank { Rates = [(Start, real)], Posts = Posting(way) }.Records() with { Rates = [new(Start, typed)] });

            NobodyIsBlamed(check);
            Assert.Equal((PatternKind.Rate, real, typed), (Assert.Single(check.Patterns).Kind, check.Patterns[0].RateBp, check.Patterns[0].EnteredBp));
        }
    }

    [Theory]
    [MemberData(nameof(Ways))]
    public void An_opening_balance_that_is_out_is_seen_however_the_bank_counts(Way way)
    {
        var records = new Bank { Posts = Posting(way) }.Records();

        var check = InterestChecker.Check(records with { Loan = records.Loan with { OpeningCents = records.Loan.OpeningCents + 100_000 } });

        NobodyIsBlamed(check);
        Assert.InRange(Assert.Single(check.Patterns).BalanceCents, 99_000, 101_000);
    }

    [Theory]
    [MemberData(nameof(Ways))]
    public void An_offset_that_is_never_counted_is_seen_however_the_bank_counts(Way way)
    {
        var records = new Bank { Held = 6_000_000, Posts = Posting(way) }.Records(_ => true);

        NobodyIsBlamed(InterestChecker.Check(records with { FixedUntil = D(2027, 1, 1) }));

        var check = InterestChecker.Check(records);
        Assert.True(check.HasTotal);
        Assert.InRange(check.Charges.Count(c => c.State == ChargeState.Out && c.Cause?.Kind == CauseKind.OffsetIgnored), 21, 22);
    }

    [Theory]
    [MemberData(nameof(Ways))]
    public void Weekend_money_is_timing_however_the_bank_counts(Way way)
    {
        // Pay of $2,500 every second Saturday and spending through the week, Sundays among it.
        var deposits = Enumerable.Range(0, 670).Select(d => Start.AddDays(d)).SelectMany(d => d.DayOfWeek switch
        {
            DayOfWeek.Saturday when d.DayNumber / 7 % 2 == 0 => new Entry[] { new(d, 250_000) },
            DayOfWeek.Sunday => [new(d, -30_000 - (d.Day * 500))],
            DayOfWeek.Wednesday => [new(d, -75_000)],
            _ => [],
        }).ToList();
        static DateOnly Monday(Entry e) => e.On.DayOfWeek switch { DayOfWeek.Saturday => e.On.AddDays(2), DayOfWeek.Sunday => e.On.AddDays(1), _ => e.On };

        var check = InterestChecker.Check(new Bank { Deposits = deposits, Counted = Monday, Posts = Posting(way) }.Records());

        NobodyIsBlamed(check);
        Assert.Empty(check.Patterns);
    }

    [Theory]
    [MemberData(nameof(Ways))]
    public void A_correct_bank_is_right_however_it_counts(Way way) =>
        Assert.All(InterestChecker.Check(new Bank { Deposits = Monthly(100_000), Posts = Posting(way) }.Records()).Charges.Skip(1), c => Assert.Equal(ChargeState.Right, c.State));

    [Fact]
    public void A_cut_that_was_never_applied_has_its_amount()
    {
        var records = new Bank { RateOf = (i, _, _) => i < 14 ? 609 : 584 }.Records() with { Rates = [new(Start, 609), new(D(2025, 9, 1), 584)] };

        var check = InterestChecker.Check(records);

        NobodyIsBlamed(check);
        var pattern = Assert.Single(check.Patterns);
        Assert.Equal((609, 584, 6), (pattern.RateBp, pattern.EnteredBp, pattern.Charges));
        // About $455,000 for 181 nights at 0.25%.
        Assert.InRange(pattern.DifferenceCents, 55_000, 57_500);
        Assert.Equal(pattern.DifferenceCents, check.Charges.Where(c => c.Reason == UnknownReason.RateDoubtful).Sum(c => c.DifferenceCents!.Value));
    }

    [Fact]
    public void An_error_beside_a_run_keeps_its_own_amount()
    {
        // $45 for nothing in the month before four at another rate.
        var check = InterestChecker.Check(new Bank { Extra = i => i == 7 ? 4_500 : 0, RateOf = (i, _, bp) => i is >= 8 and < 12 ? 634 : bp }.Records());

        Assert.Equal((634, 4), (Assert.Single(check.Patterns).RateBp, check.Patterns[0].Charges));
        Assert.Equal(4_500, Assert.Single(check.Charges, c => c.State == ChargeState.Out).DifferenceCents);
        Assert.False(check.HasTotal);

        // And in the middle of a run.
        var inside = InterestChecker.Check(new Bank { Extra = i => i == 12 ? 4_500 : 0, Rates = [(Start, 621)] }.Records() with { Rates = [new(Start, 609)] });
        Assert.Equal(D(2026, 2, 1), Assert.Single(inside.Charges, c => c.State == ChargeState.Out).On);
        Assert.Single(inside.Patterns);

        // Beside a balance that is out.
        var records = new Bank { Extra = i => i == 7 ? 4_500 : 0 }.Records();
        var balance = InterestChecker.Check(records with { Loan = records.Loan with { Entries = [.. records.Loan.Entries, new(D(2025, 9, 1), 330_000)] } });
        Assert.Equal(4_500, Assert.Single(balance.Charges, c => c.State == ChargeState.Out).DifferenceCents);
        Assert.Equal(PatternKind.RecordsOut, Assert.Single(balance.Patterns).Kind);
    }

    [Theory]
    [InlineData(749)]
    [InlineData(789)]
    [InlineData(849)]
    public void The_demo_loans_odd_charge_is_still_seen_when_its_later_rate_is_mistyped(int typed)
    {
        // The figures are from the script named in InterestCheckerTests.
        long[] charged = [8473, 8045, 7343, 6432, 5262, 4480, 3971, 3320, 2870, 2004, 1306, 670];
        Entry[] charges = [.. charged.Select((c, i) => new Entry(D(2025, 7, 1).AddMonths(i), c))];
        var loan = new Ledger(Loan, D(2025, 6, 1), -1_200_000, [.. charges.Select(c => c with { Cents = -c.Cents }), .. Enumerable.Range(0, 12).Select(m => new Entry(D(2025, 6, 15).AddMonths(m), 100_000)), new(D(2026, 6, 1), 54_176)]);

        var check = InterestChecker.Check(new(loan, [], [new(D(2025, 6, 1), 899), new(D(2025, 9, 1), typed)], 1, charges, [], D(2026, 6, 1)));

        var odd = check.Charges[8];
        Assert.Equal((ChargeState.Out, D(2026, 3, 1)), (odd.State, odd.On));
        Assert.InRange(odd.DifferenceCents!.Value, 2_50, 6_00);
    }

    [Theory]
    [InlineData(19)]
    [InlineData(20)]
    public void A_recent_change_that_was_not_entered_is_the_likely_cause_of_its_own_month(int month)
    {
        var from = Start.AddMonths(month).AddDays(12);
        var check = InterestChecker.Check(new Bank { Rates = [(Start, 609), (from, 634)] }.Records() with { Rates = [new(Start, 609)] });

        var changed = check.Charges[month].Cause;
        Assert.Equal((CauseKind.RateDate, 634, from), (changed?.Kind, changed?.RateBp, changed?.From));
        Assert.All(check.Charges.Skip(month + 1), c => Assert.Equal((CauseKind.OtherRate, 634), (c.Cause!.Kind, c.Cause.RateBp)));
    }

    [Theory]
    [MemberData(nameof(Ways))]
    public void An_offset_file_missing_across_two_charges_blames_neither(Way way)
    {
        // Some in and out each week, and one with only a transfer or two.
        Entry[][] files =
        [
            [.. Enumerable.Range(0, 90).Select(w => new Entry(Start.AddDays(5 + (w * 7)), w % 4 == 3 ? -120_000 : 95_000))],
            [.. Enumerable.Range(0, 44).Select(w => new Entry(Start.AddDays(5 + (w * 14)), w % 2 == 0 ? 340_000 : -130_000))],
            [.. Monthly(300_000, 15)],
        ];
        foreach (var file in files)
        {
            var records = new Bank { Deposits = [.. file], Posts = Posting(way) }.Records();
            var check = InterestChecker.Check(records with { Offsets = [records.Offsets[0] with { Entries = [.. file.Where(e => e.On < D(2025, 8, 10) || e.On > D(2025, 9, 9))] }] });

            NobodyIsBlamed(check);
            Assert.Single(check.Patterns);
        }
    }

    [Theory]
    [InlineData(6)]
    [InlineData(17)]
    public void A_second_charge_for_the_same_month_is_shown_whole(int later)
    {
        var bank = new Bank { Months = 12 }.Records();
        var again = bank.Charges[5] with { On = bank.Charges[5].On.AddDays(later) };

        var check = InterestChecker.Check(bank with { Charges = [.. bank.Charges, again], Loan = bank.Loan with { Entries = [.. bank.Loan.Entries, again with { Cents = -again.Cents }] } });

        Assert.Equal((UnknownReason.ExtraCharge, again.Cents), (check.Charges[6].Reason, check.Charges[6].ChargedCents));
        NobodyIsBlamed(check);
    }

    /// <summary>With a second offset account of $50,000 that never moves, as its records have it: nothing since the first day.</summary>
    private static InterestRecords WithQuiet(InterestRecords records) => records with { Offsets = [.. records.Offsets, new(Quiet, Start, 5_000_000, [], Start)] };

    private static readonly Guid Quiet = Guid.NewGuid();

    [Theory]
    [MemberData(nameof(Ways))]
    public void What_a_quiet_offset_leaves_open_has_its_amount(Way way)
    {
        var records = new Bank { Held = 5_000_000, Posts = Posting(way) }.Records(i => i is >= 8 and < 14);
        records = records with { Offsets = [records.Offsets[0] with { QuietUntil = Start }] };

        var check = InterestChecker.Check(records);

        NobodyIsBlamed(check);
        Assert.Empty(check.Patterns);
        var open = check.Charges.Where(c => c.Reason == UnknownReason.OffsetRecordsStop).ToList();
        Assert.Equal(6, open.Count);
        // $50,000 at 6.09% for six months.
        Assert.InRange(open.Sum(c => c.DifferenceCents ?? 0), 1_500_00, 1_545_00);

        // A statement that agrees settles it, whenever it is from.
        var stated = InterestChecker.Check(records with { Offsets = [records.Offsets[0] with { QuietUntil = D(2027, 1, 1), Stated = [new(D(2027, 1, 1), 5_000_000)] }] });
        Assert.Equal(6, stated.Charges.Count(c => c.State == ChargeState.Out && c.Cause?.Kind == CauseKind.OffsetIgnored));
    }

    [Fact]
    public void A_quiet_offset_does_not_hide_what_a_busy_one_shows()
    {
        // The bank ignores the busy one for six months, and always counts the quiet one, which is as good as owing less.
        var bank = new Bank { Owed = 45_000_000, Held = 4_000_000, Deposits = Monthly(100_000) }.Records(i => i is >= 8 and < 14);
        var records = WithQuiet(bank with { Loan = bank.Loan with { OpeningCents = -50_000_000 } });

        var open = InterestChecker.Check(records).Charges.Where(c => c.Reason == UnknownReason.OffsetRecordsStop).ToList();

        Assert.Equal(6, open.Count);
        Assert.All(open, c => Assert.InRange(c.DifferenceCents!.Value, 200_00, 350_00));
        Assert.All(open, c => Assert.Equal([new(Quiet, Start)], c.QuietOffsets));

        // The busy one's records stop in the middle of the last of them, so it is named for that one alone.
        var stop = open[^1].From.AddDays(10);
        var both = InterestChecker.Check(records with { Offsets = [records.Offsets[0] with { QuietUntil = stop }, records.Offsets[1]] }).Charges;
        Assert.Equal([new(records.Offsets[0].Id, stop), new(Quiet, Start)], both.Single(c => c.On == open[^1].On).QuietOffsets);
        Assert.Equal([new(Quiet, Start)], both.Single(c => c.On == open[^2].On).QuietOffsets);
    }

    [Fact]
    public void A_quiet_offset_leaves_what_has_another_explanation_alone()
    {
        // The rate typed wrong, the offset not counted while it is fixed, and charges posted late.
        var typed = WithQuiet(new Bank { Owed = 45_000_000, Rates = [(Start, 621)] }.Records()) with { Rates = [new(Start, 584)] };
        Assert.Equal(621, Assert.Single(InterestChecker.Check(typed with { Loan = typed.Loan with { OpeningCents = -50_000_000 } }).Patterns).RateBp);

        var records = new Bank { Held = 5_000_000 }.Records(_ => true);
        var check = InterestChecker.Check(records with { FixedUntil = D(2027, 1, 1), Offsets = [records.Offsets[0] with { QuietUntil = Start }] });
        Assert.All(check.Charges.Skip(1), c => Assert.Equal(UnknownReason.FixedRate, c.Reason));
    }
}
