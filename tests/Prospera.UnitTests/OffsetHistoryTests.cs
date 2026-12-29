using Prospera.Contracts.V1;
using Prospera.Forecasting;
using Prospera.Forecasting.Checks;
using Prospera.Server.Loans;
using static Prospera.UnitTests.Forecasting.Sample;
using RateStep = Prospera.Forecasting.RateStep;

namespace Prospera.UnitTests;

/// <summary>A loan's offsets from its bank's notes, and beside its terms. Every number, date and amount is invented.</summary>
public sealed class OffsetHistoryTests
{
    private static readonly Guid First = new("11111111-0000-7000-8000-000000000001"), Second = new("22222222-0000-7000-8000-000000000002");
    private static readonly DateOnly Opened = D(2029, 1, 1);

    private static OffsetNote Named(string digits, DateOnly on) => new(OffsetNoteKind.Named, on, digits);

    private static OffsetNote Own(DateOnly on, OffsetNoteKind kind = OffsetNoteKind.Whole) => new(kind, on);

    private static OffsetAccount Bank(Guid id, string? digits, params OffsetNote[] notes) => new(id, digits, false, true, notes);

    private static OffsetNights Nights(Guid id, DateOnly? from = null, DateOnly? to = null) => new(id, from, to);

    private static ComparedOffset Compare(OffsetNights[] entered, NotedOffsetTime noted, params OffsetNights[] elsewhere) => Assert.Single(OffsetComparison.Of(entered, [noted], elsewhere, Opened).Lines);

    private static NotedOffsetTime Noted(DateOnly from, DateOnly? to = null) => new(First, "7301", from, from, to, default);

    [Fact]
    public void The_accounts_own_note_gives_the_first_night_and_without_one_the_loans_row_does()
    {
        var times = OffsetHistory.Of([Named("7301", D(2030, 3, 6)), Named("7302", D(2030, 3, 6))], [Bank(First, "7301", Own(D(2030, 3, 4))), Bank(Second, "7302", Own(D(2031, 3, 4)))]);

        Assert.Equal([new(First, "7301", D(2030, 3, 6), D(2030, 3, 4), null, default), new(Second, "7302", D(2030, 3, 6), D(2030, 3, 6), null, default)], times);
    }

    [Fact]
    public void Those_named_on_one_day_come_in_one_order_whatever_order_their_rows_have()
    {
        OffsetNote[] named = [Named("7302", D(2030, 3, 6)), Named("7301", D(2030, 3, 6)), Named("7303", D(2030, 3, 5))];

        Assert.All([OffsetHistory.Of(named, []), OffsetHistory.Of(named.Reverse(), [])], times => Assert.Equal(["7303", "7301", "7302"], times.Select(t => t.LastFour)));
    }

    [Fact]
    public void One_account_is_offered_only_when_no_other_fits()
    {
        var card = new OffsetAccount(Second, "7301", false, false, []);

        Assert.Equal((null, NotedOffsetReason.NotFound), Of());
        Assert.Equal((null, NotedOffsetReason.NotFound), Of(Bank(First, null)));
        Assert.Equal((null, NotedOffsetReason.Several), Of(Bank(First, "7301"), Bank(Second, "7301")));
        Assert.Equal((null, NotedOffsetReason.Several), Of(Bank(First, "7301"), Bank(Second, "7301") with { IsClosed = true }));
        Assert.Equal((First, default), Of(Bank(First, "7301"), card));
        Assert.Equal((Second, NotedOffsetReason.OtherKind), Of(card));
        Assert.Equal((First, NotedOffsetReason.Closed), Of(Bank(First, "7301") with { IsClosed = true }));
        Assert.Equal((First, NotedOffsetReason.NotWhole), Of(Bank(First, "7301", Own(D(2030, 3, 6), OffsetNoteKind.Partly))));

        static (Guid?, NotedOffsetReason) Of(params OffsetAccount[] accounts)
        {
            var one = Assert.Single(OffsetHistory.Of([Named("7301", D(2030, 3, 6))], accounts));
            return (one.Account, one.Reason);
        }
    }

    /// <summary>An account can come from an earlier loan, whose end the bank says a day before, or on the same day.</summary>
    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    public void The_end_of_an_earlier_loans_never_ends_a_later_one(int day)
    {
        var one = Assert.Single(OffsetHistory.Of([Named("7301", D(2030, 3, 6))], [Bank(First, "7301", Own(D(2030, 3, day), OffsetNoteKind.Ended))]));

        Assert.Equal((D(2030, 3, 6), null), (one.From, one.To));
    }

    [Fact]
    public void One_that_stopped_and_was_named_again_has_two_times_and_one_named_twice_has_one()
    {
        OffsetNote[] named = [Named("7301", D(2030, 3, 6)), Named("7301", D(2030, 3, 6)), Named("7301", D(2030, 11, 2))];

        Assert.Equal([(D(2030, 3, 6), D(2030, 7, 8)), (D(2030, 11, 2), null)], Of(Own(D(2030, 7, 9), OffsetNoteKind.Ended)));
        Assert.Equal([(D(2030, 3, 6), null)], Of());

        (DateOnly, DateOnly?)[] Of(params OffsetNote[] own) => [.. OffsetHistory.Of(named, [Bank(First, "7301", own)]).Select(t => (t.From, t.To))];
    }

    [Fact]
    public void One_the_loan_does_not_have_is_added_and_one_that_differs_stays_unless_it_is_chosen()
    {
        var added = OffsetComparison.Of([Nights(Second)], [Noted(D(2030, 3, 6))], [], Opened);
        Assert.Equal(NotedEffect.Added, added.Lines[0].Effect);
        Assert.Equal([Nights(First, D(2030, 3, 6)), Nights(Second)], added.Taking(added.Lines));
        Assert.Equal([Nights(Second)], added.Taking([]));

        var differs = OffsetComparison.Of([Nights(First, D(2030, 4, 1))], [Noted(D(2030, 3, 6))], [], Opened);
        Assert.Equal(NotedEffect.Differs, differs.Lines[0].Effect);
        Assert.Equal([Nights(First, D(2030, 4, 1))], differs.Lines[0].Current);
        Assert.Equal([Nights(First, D(2030, 3, 6))], differs.Taking(differs.Lines));
    }

    [Fact]
    public void One_the_loan_has_is_the_same_and_an_end_that_somebody_entered_is_kept()
    {
        Assert.Equal(NotedEffect.Same, Compare([Nights(First, D(2030, 3, 6))], Noted(D(2030, 3, 6))).Effect);
        Assert.Equal(NotedEffect.Same, Compare([Nights(First, D(2030, 3, 6), D(2030, 9, 1))], Noted(D(2030, 3, 6))).Effect);
        // Before the loan opened there is nothing to charge.
        Assert.Equal(NotedEffect.Same, Compare([Nights(First)], Noted(Opened)).Effect);
        Assert.Equal(NotedEffect.Differs, Compare([Nights(First)], Noted(D(2030, 3, 6))).Effect);
        Assert.Equal(Nights(First, D(2030, 3, 6), D(2030, 9, 1)), Compare([Nights(First, D(2030, 4, 1), D(2030, 9, 1))], Noted(D(2030, 3, 6))).Taken);
        // A time that was over before is another one, and stays.
        var before = Nights(First, D(2029, 2, 1), D(2029, 8, 1));
        var found = OffsetComparison.Of([before], [Noted(D(2030, 3, 6))], [], Opened);
        Assert.Equal([before, Nights(First, D(2030, 3, 6))], found.Taking(found.Lines));
    }

    [Fact]
    public void Only_an_entry_without_a_first_date_is_given_one()
    {
        var noted = Noted(D(2030, 3, 6));

        var one = Compare([Nights(First)], noted);
        Assert.Equal((NotedEffect.Differs, true, Nights(First, D(2030, 3, 6))), (one.Effect, one.IsFirstDate, one.Taken));
        // Its end was stated, and stays.
        one = Compare([Nights(First, null, D(2030, 9, 1))], noted);
        Assert.Equal((true, Nights(First, D(2030, 3, 6), D(2030, 9, 1))), (one.IsFirstDate, one.Taken));
        Assert.All([D(2030, 2, 1), D(2030, 4, 1)], typed => Assert.Equal((NotedEffect.Differs, false), (Compare([Nights(First, typed)], noted).Effect, Compare([Nights(First, typed)], noted).IsFirstDate)));
        Assert.Equal((NotedEffect.Same, false), (Compare([Nights(First, D(2030, 3, 6))], noted).Effect, Compare([Nights(First, D(2030, 3, 6))], noted).IsFirstDate));
        Assert.Equal((NotedEffect.Added, false), (Compare([], noted).Effect, Compare([], noted).IsFirstDate));
        // It would end one that is open now.
        Assert.False(Compare([Nights(First)], Noted(D(2030, 3, 6), D(2030, 7, 8))).IsFirstDate);
        // Named again since, it is open still, and has both times.
        var twice = OffsetComparison.Of([Nights(First)], [Noted(D(2030, 3, 6), D(2030, 7, 8)), Noted(D(2030, 11, 2))], [], Opened);
        Assert.All(twice.Lines, l => Assert.True(l.IsFirstDate));
        Assert.Equal([Nights(First, D(2030, 3, 6), D(2030, 7, 8)), Nights(First, D(2030, 11, 2))], twice.Taking(twice.Lines));
    }

    [Fact]
    public void Another_loans_offset_is_not_offered()
    {
        var one = Compare([], Noted(D(2030, 3, 6)), Nights(First, D(2030, 5, 1)));

        Assert.Equal((NotedEffect.NotOffered, NotedOffsetReason.OtherLoan), (one.Effect, one.Reason));
        Assert.Equal(NotedEffect.Added, Compare([], Noted(D(2030, 3, 6)), Nights(First, null, D(2030, 3, 5))).Effect);
    }

    [Fact]
    public void A_closed_loan_keeps_its_nights_and_gives_up_the_rest()
    {
        var (old, closed) = (Guid.NewGuid(), D(2030, 3, 14));

        var one = With([], Noted(D(2030, 3, 6)), null);
        Assert.Equal((NotedEffect.Added, Nights(First, closed)), (one.Effect, one.Taken));
        Assert.Equal([old], one.GivenUpBy);
        // Afterwards it is the same, and nothing is given up any more.
        one = With([Nights(First, closed)], Noted(D(2030, 3, 6)), D(2030, 3, 13));
        Assert.Equal(NotedEffect.Same, one.Effect);
        Assert.Empty(one.GivenUpBy);
        // Named after it closed, it begins when it was named.
        Assert.Equal(D(2030, 4, 2), With([], Noted(D(2030, 4, 2)), null).Taken.From);
        // All of it is from before the old one closed.
        Assert.Equal(NotedOffsetReason.OtherLoan, With([], Noted(D(2030, 3, 6), D(2030, 3, 12)), null).Reason);

        ComparedOffset With(OffsetNights[] entered, NotedOffsetTime noted, DateOnly? to) =>
            Assert.Single(OffsetComparison.Of(entered, [noted], [], Opened, [new(old, Nights(First, D(2030, 1, 20), to), closed)]).Lines);
    }

    /// <summary>
    /// Nine rates and five offsets from different days, one of which came from an earlier loan, one that stopped and one that was added ten
    /// months later. Each of the 19 charges is a plain sum over its nights: what was owed less what was in offset when the day closed, times
    /// that night's rate, over 365.
    /// </summary>
    [Fact]
    public void With_all_the_notes_give_every_charge_of_19_agrees_and_without_the_offsets_they_do_not()
    {
        (DateOnly From, int Bp)[] rates = [(D(2029, 1, 1), 535), (D(2029, 2, 19), 510), (D(2029, 4, 6), 485), (D(2029, 6, 15), 462), (D(2029, 9, 3), 487), (D(2029, 11, 20), 512), (D(2030, 2, 8), 537), (D(2030, 4, 22), 521), (D(2030, 7, 1), 496)];
        var held = new[]
        {
            new Held(Id(1), "7301", 31_250_00, 412_35, D(2029, 1, 1), null), new Held(Id(2), "7302", 8_400_00, -95_10, D(2029, 1, 2), null), new Held(Id(3), "7303", 1_999_99, 20_00, D(2029, 1, 2), null),
            new Held(Id(4), "7304", 15_000_00, 250_00, D(2029, 11, 11), null), new Held(Id(5), "7305", 22_222_22, 0, D(2029, 1, 1), D(2029, 9, 9)),
        };
        var (entries, charges) = Charged(rates, held);
        Assert.Equal(19, charges.Count);

        var noted = RateHistory.Of([
            BankNotes.Rate(AccountKind.Mortgage, new(Opened, 0, "PLEASE NOTE YOUR CURRENT DEBIT INTEREST RATE IS 5.35%"))!,
            .. rates[1..].Select(r => BankNotes.Rate(AccountKind.Mortgage, new(r.From.AddDays(-4), 0, FormattableString.Invariant($"PLEASE NOTE FROM {r.From:dd MMM yyyy} YOUR DEBIT INT RATE IS {r.Bp / 100}.{r.Bp % 100:00}%")))!),
        ]);
        OffsetNote On(AccountKind kind, DateOnly row, string text) => BankNotes.Offset(kind, new(row, 0, text))!;
        var named = new[] { (D(2029, 1, 1), 1), (D(2029, 1, 2), 2), (D(2029, 1, 2), 3), (D(2029, 11, 12), 4), (D(2029, 1, 1), 5) }.Select(n => On(AccountKind.Mortgage, n.Item1, $"ACCOUNT #99-000-730{n.Item2} ADDED AS OFFSET ACCOUNT"));
        OffsetAccount[] accounts =
        [
            Bank(Id(1), "7301", On(AccountKind.Transaction, D(2028, 12, 31), "FROM 31 DEC 2028, ACCOUNT NO LONGER IN AN OFFSET ARRANGEMENT"), On(AccountKind.Transaction, D(2029, 1, 3), "AS FROM 01 JAN 2029, ACCOUNT IS IN A 100% OFFSET ARRANGEMENT")),
            Bank(Id(2), "7302", On(AccountKind.Savings, D(2029, 1, 2), "AS FROM 02 JAN 2029, ACCOUNT IS IN A 100% OFFSET ARRANGEMENT")), Bank(Id(3), "7303"),
            Bank(Id(4), "7304", On(AccountKind.Offset, D(2029, 11, 14), "AS FROM 11 NOV 2029, ACCOUNT IS IN A 100% OFFSET ARRANGEMENT")),
            Bank(Id(5), "7305", On(AccountKind.Transaction, D(2029, 9, 10), "FROM 10 SEP 2029, ACCOUNT NO LONGER IN AN OFFSET ARRANGEMENT")),
        ];
        // The loan was entered with only its latest rate.
        var foundRates = RateComparison.Of([new(D(2030, 7, 1), 496)], noted, D(2030, 8, 1));
        var foundOffsets = OffsetComparison.Of([], OffsetHistory.Of(named, accounts), [], Opened);

        var (all, offsets) = (foundRates.Taking(foundRates.Lines.Where(l => l.Effect == NotedEffect.Added)), foundOffsets.Taking(foundOffsets.Lines));
        Assert.Equal(rates, all.Select(r => (r.From, r.RateBp)));
        Assert.Equal(held.Select(h => new OffsetNights(h.Id, h.From, h.To)), offsets);
        Assert.Equal(19, Agreeing(all, offsets));
        Assert.Equal(0, Agreeing(all, []));
        Assert.InRange(Agreeing(all, foundOffsets.Taking(foundOffsets.Lines.Where(l => l.Noted.LastFour != "7304"))), 1, 18);
        Assert.InRange(Agreeing(foundRates.Typed, offsets), 0, 18);

        int Agreeing(IReadOnlyList<EnteredRate> by, IReadOnlyList<OffsetNights> with) => InterestChecker.Check(new(new(Loan, Opened, -Owed, entries),
            [.. with.GroupBy(o => o.Account).Select(o => held.Single(h => h.Id == o.Key).Ledger with { Linked = [.. o.Select(t => t.Days)] })], [.. by.Select(r => new RateStep(r.From, r.RateBp))], 1, charges, [], charges[^1].On))
            .Charges.Count(c => c.State is ChargeState.Right);

        static Guid Id(int number) => new(number, 0, 0, new byte[8]);
    }

    private const long Owed = 412_345_67, Repaid = 2_650_00;

    /// <summary>An account that holds an amount when the loan begins, and the same more or less from the 20th of each month.</summary>
    private sealed record Held(Guid Id, string Digits, long Opening, long Monthly, DateOnly From, DateOnly? To)
    {
        public Ledger Ledger => new(Id, Opened, Opening, [.. Enumerable.Range(0, Monthly == 0 ? 0 : 19).Select(m => new Entry(D(2029, 1, 20).AddMonths(m), Monthly))]);

        public long On(DateOnly night) => night < From || night > To ? 0 : Opening + Ledger.Entries.Where(e => e.On <= night).Sum(e => e.Cents);
    }

    private static (List<Entry> Entries, List<Entry> Charges) Charged((DateOnly From, int Bp)[] rates, Held[] held)
    {
        var (owed, sum) = (Owed, 0m);
        var (entries, charges) = (new List<Entry>(), new List<Entry>());
        for (var day = Opened; day <= D(2030, 8, 1); day = day.AddDays(1))
        {
            if (day.Day == 1 && day > Opened)
            {
                var interest = (long)Math.Round(sum, MidpointRounding.AwayFromZero);
                (owed, sum) = (owed + interest, 0);
                charges.Add(new(day, interest));
                entries.Add(new(day, -interest));
            }

            if (day.Day == 15)
            {
                owed -= Repaid;
                entries.Add(new(day, Repaid));
            }

            sum += (owed - held.Sum(h => h.On(day))) * (rates.Last(r => r.From <= day).Bp / 10_000m) / 365;
        }

        return (entries, charges);
    }
}
