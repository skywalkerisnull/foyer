using Prospera.Contracts.V1;
using Prospera.Forecasting;
using Prospera.Server.Loans;
using Prospera.UnitTests.Forecasting;
using static Prospera.UnitTests.Forecasting.Sample;
using Frequency = Prospera.Forecasting.Frequency;
using RepaymentType = Prospera.Forecasting.RepaymentType;

namespace Prospera.UnitTests;

/// <summary>A loan's rates from its bank's notes, and beside its terms. Every rate and date is invented.</summary>
public sealed class RateHistoryTests
{
    private static readonly DateOnly KnownTo = D(2031, 12, 31);

    private static RateNote Change(DateOnly from, int bp, DateOnly? row = null) => new(from, bp, row ?? from, false);

    private static RateNote Confirmed(DateOnly on, int bp) => new(on, bp, on, true);

    private static EnteredRate Rate(DateOnly from, int bp) => new(from, bp);

    private static (DateOnly, int)[] Steps(params RateNote[] notes) => [.. RateHistory.Of(notes).Select(s => (s.From, s.RateBp))];

    private static RateComparison Compare(EnteredRate[] entered, params RateNote[] notes) => RateComparison.Of(entered, RateHistory.Of(notes), KnownTo);

    [Fact]
    public void A_rate_that_goes_down_and_up_again_has_every_step()
    {
        Assert.Equal([(D(2030, 2, 3), 510), (D(2030, 6, 9), 485), (D(2031, 1, 7), 510)],
            Steps(Change(D(2031, 1, 7), 510), Change(D(2030, 2, 3), 510), Change(D(2030, 6, 9), 485)));
    }

    [Fact]
    public void The_same_rate_again_is_no_change()
    {
        Assert.Equal([(D(2030, 2, 3), 510), (D(2031, 1, 7), 485)], Steps(Change(D(2030, 2, 3), 510), Change(D(2030, 6, 9), 510), Change(D(2031, 1, 7), 485)));
    }

    [Fact]
    public void Notes_imported_twice_count_once()
    {
        RateNote[] once = [Change(D(2030, 2, 3), 510), Change(D(2030, 6, 9), 485)];

        Assert.Equal(Steps(once), Steps([.. once, .. once]));
        Assert.All(RateHistory.Of([.. once, .. once]), s => Assert.Empty(s.Others));
    }

    [Fact]
    public void Without_the_rows_of_an_import_their_rates_are_gone()
    {
        RateNote[] first = [Change(D(2030, 2, 3), 510)], second = [Change(D(2030, 6, 9), 485)];

        Assert.Equal(2, Steps([.. first, .. second]).Length);
        Assert.Equal([(D(2030, 2, 3), 510)], Steps(first));
        // What was accepted from it stays, and isn't said to differ from what the rest say.
        Assert.Equal([Rate(D(2030, 2, 3), 510), Rate(D(2030, 6, 9), 485)], Compare([Rate(D(2030, 2, 3), 510), Rate(D(2030, 6, 9), 485)], first).Keeping());
    }

    [Fact]
    public void Of_two_notes_for_one_date_the_later_row_holds_and_the_other_is_told()
    {
        var (early, late) = (Change(D(2030, 6, 9), 485, D(2030, 5, 20)), Change(D(2030, 6, 9), 475, D(2030, 6, 1)));

        Assert.All([RateHistory.Of([early, late]), RateHistory.Of([late, early])], steps =>
        {
            var step = Assert.Single(steps);
            Assert.Equal((475, 485), (step.RateBp, Assert.Single(step.Others)));
        });
        // From one day, the later in the list is the later row.
        Assert.Equal(485, Assert.Single(RateHistory.Of([late with { RowDate = early.RowDate }, early])).RateBp);
        Assert.Equal([485], Assert.Single(Compare([], early, late).Lines).Others);
    }

    [Fact]
    public void A_confirmation_counts_only_before_the_first_change()
    {
        Assert.Equal([(D(2030, 1, 5), 530), (D(2030, 2, 3), 510)], Steps(Confirmed(D(2030, 1, 5), 530), Change(D(2030, 2, 3), 510), Confirmed(D(2031, 1, 5), 499)));
        Assert.Equal([(D(2030, 2, 3), 510)], Steps(Change(D(2030, 2, 3), 510), Confirmed(D(2030, 2, 3), 499)));
        Assert.Equal([(D(2030, 1, 5), 530)], Steps(Confirmed(D(2030, 1, 5), 530), Confirmed(D(2031, 1, 5), 530)));
        Assert.True(Assert.Single(RateHistory.Of([Confirmed(D(2030, 1, 5), 530)])).ByThen);
        // The first change's date counts, not the day its row came.
        Assert.Equal([(D(2030, 2, 3), 510)], Steps(Change(D(2030, 2, 3), 510, D(2030, 2, 20)), Confirmed(D(2030, 2, 10), 530)));
        Assert.Empty(RateHistory.Of([]));
    }

    [Fact]
    public void Earlier_rates_are_added_and_the_same_one_typed_later_goes()
    {
        var found = Compare([Rate(D(2031, 2, 1), 510)], Change(D(2030, 2, 3), 535), Change(D(2031, 1, 7), 510));

        Assert.Equal([Rate(D(2030, 2, 3), 535), Rate(D(2031, 1, 7), 510)], found.Keeping());
        Assert.Equal(found.Keeping(), found.Replacing());
        // The one typed applied to every day before it too, which is what the page shows beside the new.
        Assert.Equal([(D(2030, 2, 3), 510, 535, NotedEffect.Added), (D(2031, 1, 7), 510, 510, NotedEffect.Added), (D(2031, 2, 1), 510, 510, NotedEffect.Joined)],
            found.Lines.Select(l => (l.From, l.CurrentBp!.Value, l.NotedBp, l.Effect)));
        Assert.True(found.HasOffer());
    }

    [Fact]
    public void A_typed_rate_that_differs_stays_unless_the_banks_is_chosen()
    {
        // One on the note's own date, and one between two notes.
        var found = Compare([Rate(D(2030, 2, 3), 540), Rate(D(2030, 9, 1), 460)], Change(D(2030, 2, 3), 535), Change(D(2030, 6, 9), 485), Change(D(2031, 1, 7), 510));

        Assert.Equal([Rate(D(2030, 2, 3), 540), Rate(D(2030, 6, 9), 485), Rate(D(2030, 9, 1), 460), Rate(D(2031, 1, 7), 510)], found.Keeping());
        Assert.Equal([Rate(D(2030, 2, 3), 535), Rate(D(2030, 6, 9), 485), Rate(D(2031, 1, 7), 510)], found.Replacing());
        Assert.Equal([(D(2030, 2, 3), 540, 535), (D(2030, 9, 1), 460, 485)],
            found.Lines.Where(l => l.Effect == NotedEffect.Differs).Select(l => (l.From, l.CurrentBp!.Value, l.NotedBp)));
    }

    [Fact]
    public void Nothing_is_offered_once_the_terms_have_it_all()
    {
        RateNote[] notes = [Change(D(2030, 2, 3), 535), Change(D(2031, 1, 7), 510)];
        var accepted = Compare([Rate(D(2031, 2, 1), 510)], notes).Keeping();

        var again = Compare([.. accepted], notes);

        Assert.False(again.HasOffer());
        Assert.Equal(accepted, again.Keeping());
        Assert.All(again.Lines, l => Assert.Equal(NotedEffect.Same, l.Effect));
        Assert.False(Compare([Rate(D(2029, 1, 1), 535)], Change(D(2030, 2, 3), 535)).HasOffer());
        Assert.False(Compare([Rate(D(2029, 1, 1), 535)]).HasOffer());
    }

    [Fact]
    public void Two_typed_in_a_row_with_one_rate_stay_as_they_are()
    {
        EnteredRate[] typed = [Rate(D(2030, 2, 3), 535), Rate(D(2030, 8, 1), 535)];

        var found = Compare(typed, Change(D(2030, 2, 3), 535));

        Assert.Equal(typed, found.Keeping());
        Assert.False(found.HasOffer());
    }

    [Fact]
    public void A_typed_rate_that_notes_say_nothing_of_does_not_differ()
    {
        // From before the first note, and from after the last transaction there is.
        EnteredRate[] typed = [Rate(D(2029, 5, 1), 600), Rate(D(2032, 2, 1), 470)];
        var found = Compare(typed, Change(D(2030, 2, 3), 535));

        Assert.Equal([typed[0], Rate(D(2030, 2, 3), 535), typed[1]], found.Keeping());
        Assert.Equal(found.Keeping(), found.Replacing());
        Assert.DoesNotContain(found.Lines, l => l.Effect == NotedEffect.Differs);
    }

    [Fact]
    public void A_typed_date_before_the_bank_confirmed_the_same_rate_does_not_differ()
    {
        var found = Compare([Rate(D(2030, 9, 1), 510)], Confirmed(D(2030, 1, 5), 530), Confirmed(D(2031, 1, 5), 510));

        Assert.Equal([Rate(D(2030, 1, 5), 530), Rate(D(2030, 9, 1), 510)], found.Keeping());
        Assert.Equal([NotedEffect.Added, NotedEffect.Same], found.Lines.Select(l => l.Effect));
    }

    [Fact]
    public void A_loan_without_rates_gets_all_of_them()
    {
        var found = Compare([], Change(D(2030, 2, 3), 535), Change(D(2031, 1, 7), 510));

        Assert.Equal([Rate(D(2030, 2, 3), 535), Rate(D(2031, 1, 7), 510)], found.Keeping());
        Assert.All(found.Lines, l => Assert.Null(l.CurrentBp));
    }

    /// <summary>The forecast starts today, so only the rate that holds today and later ones count in it.</summary>
    [Fact]
    public void Older_rates_leave_the_forecast_as_it_was()
    {
        EnteredRate[] typed = [Rate(D(2031, 2, 1), 510)];
        var added = Compare(typed, Change(D(2030, 2, 3), 535), Change(D(2030, 6, 9), 485), Change(D(2031, 1, 7), 510)).Keeping();
        Assert.Equal(3, added.Count);

        var (before, after, other) = (Forecast(typed), Forecast(added), Forecast([Rate(D(2031, 2, 1), 511)]));

        Assert.NotEmpty(before.Events);
        Assert.Equal(before.Events, after.Events);
        Assert.NotEqual(before.Events, other.Events);
    }

    private static ForecastResult Forecast(IEnumerable<EnteredRate> rates)
    {
        var terms = new Prospera.Forecasting.LoanTerms([.. rates.Select(r => new Prospera.Forecasting.RateStep(r.From, r.RateBp))], RepaymentType.PrincipalAndInterest, null, D(2055, 1, 1),
            new(Frequency.Monthly, D(2031, 6, 15)), 0, Cash, []);
        // A rise that everyone expects, on top of the loan's own rate.
        return Forecaster.Run(Of(D(2031, 6, 1), D(2036, 6, 1), Account(Cash, AccountType.Cash, 900_000_00), Account(Loan, AccountType.Loan, -321_000_00, terms)) with
        {
            Assumptions = new(July, RateShifts: [new(D(2031, 9, 1), Prospera.Forecasting.RateScope.Both, 25)]),
        });
    }
}

/// <summary>A comparison with only what is missing accepted, and with everything.</summary>
file static class Accepting
{
    public static bool HasOffer(this RateComparison found) => found.Lines.Any(l => l.Effect is NotedEffect.Added or NotedEffect.Differs);

    public static IReadOnlyList<EnteredRate> Keeping(this RateComparison found) => found.Taking(found.Lines.Where(l => l.Effect == NotedEffect.Added));

    public static IReadOnlyList<EnteredRate> Replacing(this RateComparison found) => found.Taking(found.Lines.Where(l => l.Effect is NotedEffect.Added or NotedEffect.Differs));
}
