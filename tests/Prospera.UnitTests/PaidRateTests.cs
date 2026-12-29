using Foyer;
using Prospera.Contracts.V1;
using Prospera.Forecasting.Checks;
using Prospera.Server;
using Prospera.Server.Loans;
using Prospera.Server.Savings;
using Prospera.Server.Web;
using Prospera.Server.Web.Components.Savings;
using PaidRate = Prospera.Forecasting.Checks.PaidRate;
using RateStep = Prospera.Forecasting.RateStep;

namespace Prospera.UnitTests;

/// <summary>Which rows are interest that was paid, and how the rate they show stands beside the one entered.</summary>
public sealed class PaidRateTests
{
    private static readonly DateOnly Day = new(2026, 6, 1);
    private static readonly DateOnly October = new(2026, 10, 1), LastNight = new(2026, 11, 30);

    private static LoanLine Whole(string text, long cents, string? category = null) => new(Guid.NewGuid(), false, Day, cents, text, category);

    [Theory]
    [InlineData("INTEREST", 100, null, 100, false)]
    [InlineData("CREDIT INTEREST PAID", 100, null, 100, false)]
    [InlineData("BONUS INTEREST", 100, null, 100, false)]
    [InlineData("INTEREST PAYMENT", 100, null, 100, false)]
    [InlineData("INT/PD", 100, "Bank interest", 100, false)]
    // Money that goes out was charged.
    [InlineData("INTEREST CHARGED", -100, null, 0, false)]
    [InlineData("DEBIT INTEREST", -100, null, 0, false)]
    // Another account's, or somebody's own money.
    [InlineData("TRANSFER INTEREST TO SAVE", 100, null, 0, false)]
    [InlineData("INTEREST FROM ROBIN", 100, "Bank interest", 0, false)]
    [InlineData("TERM DEPOSIT INTEREST", 100, null, 0, false)]
    [InlineData("TD INTEREST", 100, null, 0, false)]
    [InlineData("INTEREST FREE PLAN", 100, null, 0, false)]
    [InlineData("LOAN INTEREST", 100, null, 0, false)]
    // Not a word of its own.
    [InlineData("INTERESTING BOOKS", 100, null, 0, false)]
    [InlineData("REFUND OF FEE", 100, null, 0, false)]
    // What changes it puts the payment in doubt.
    [InlineData("INTEREST REVERSAL", -100, null, 0, true)]
    [InlineData("INTEREST ADJUSTMENT", 100, null, 0, true)]
    [InlineData("REFUND OF INTEREST", 100, null, 0, true)]
    [InlineData("WITHHOLDING TAX", -100, null, 0, true)]
    [InlineData("TFN DEDUCTION", -100, null, 0, true)]
    [InlineData("TAX ON INTEREST", -100, null, 0, true)]
    [InlineData("INTEREST NET OF TAX", 100, null, 0, true)]
    [InlineData("MONTHLY BONUS", 100, null, 0, true)]
    // The tax office's own is another thing.
    [InlineData("TAX OFFICE PAYMENT", -100, null, 0, false)]
    [InlineData("INTEREST RATE CHANGED", 0, null, 0, false)]
    public void Only_what_the_bank_paid_is_interest(string text, long cents, string? category, long paid, bool inDoubt)
    {
        var found = InterestReceived.Find([Whole(text, cents, category)]);

        Assert.Equal((paid, inDoubt ? 1 : 0), (found.Paid.Sum(p => p.Cents), found.Doubtful.Count));
    }

    [Fact]
    public void One_that_was_split_is_still_all_of_it()
    {
        var id = Guid.NewGuid();
        LoanLine Part(long cents, string category) => new(id, true, Day, cents, "INTEREST", category);

        Assert.Equal([new Entry(Day, 100)], InterestReceived.Find([Part(60, "Alex"), Part(40, "Sam")]).Paid);
    }

    private static PaidRate Paid(int bp, params RateStep[] earlier) => new(bp, October, LastNight, 2, 0, earlier, []);

    private static EnteredTerms Entered(int bp, int bonus = 0, BonusRule rule = BonusRule.Never) => new([new(new(2026, 1, 1), bp)], bonus, rule);

    private static PaidRateComparison Beside(PaidRate paid, EnteredTerms terms, EnteredRate? answered = null, bool canUse = true, int? limit = null) => PaidRateComparison.Of(paid, terms, canUse, answered, limit ?? ProsperaSettings.PaidRateFits.Usually());

    [Fact]
    public void Without_a_rate_it_is_offered_and_with_one_that_is_far_out_it_is_said()
    {
        Assert.Equal(new(PaidRateState.Offered, null, 475), Beside(Paid(475), EnteredTerms.None));
        Assert.Equal(new(PaidRateState.Differs, 500, 475), Beside(Paid(475), Entered(500)));
        Assert.Equal(new(PaidRateState.Fits, 480, null), Beside(Paid(475), Entered(480)));
        Assert.Equal(new(PaidRateState.OnlyTold, null, null), Beside(Paid(475), EnteredTerms.None, canUse: false));
    }

    [Fact, Setting("prospera.paid_rate_fits")]
    public void How_far_out_no_longer_fits_is_what_the_home_says()
    {
        Assert.Equal((PaidRateState.Fits, PaidRateState.Differs), (Beside(Paid(475), Entered(484)).State, Beside(Paid(475), Entered(485)).State));
        Assert.Equal((PaidRateState.Fits, PaidRateState.Differs), (Beside(Paid(475), Entered(485), limit: 25).State, Beside(Paid(475), Entered(500), limit: 25).State));
    }

    [Fact]
    public void A_bonus_that_was_entered_is_part_of_what_is_paid_and_stays()
    {
        Assert.Equal(PaidRateState.Fits, Beside(Paid(475), Entered(50, 425, BonusRule.Always)).State);
        Assert.Equal(new(PaidRateState.Differs, 475, 25), Beside(Paid(450), Entered(50, 425, BonusRule.Always)));
        // One that never counts isn't.
        Assert.Equal(new(PaidRateState.Differs, 50, 475), Beside(Paid(475), Entered(50, 425)));
        // Only the base was paid: right where the bonus needs the balance to grow, and not where it always comes.
        Assert.Equal(PaidRateState.Fits, Beside(Paid(50), Entered(50, 425, BonusRule.WhenBalanceGrew)).State);
        Assert.Equal(new(PaidRateState.Differs, 475, null), Beside(Paid(50), Entered(50, 425, BonusRule.Always)));
    }

    [Fact]
    public void A_rate_somebody_entered_from_the_last_month_on_is_newer_than_what_was_paid()
    {
        Assert.Equal(PaidRateState.Fits, Beside(Paid(475), new([new(new(2026, 1, 1), 475), new(new(2026, 12, 1), 450)], 0, BonusRule.Never)).State);
        Assert.Equal(PaidRateState.Fits, Beside(Paid(475), new([new(new(2026, 1, 1), 500), new(new(2026, 11, 15), 450)], 0, BonusRule.Never)).State);
        Assert.Equal(PaidRateState.Differs, Beside(Paid(475), new([new(new(2026, 1, 1), 475), new(October, 450)], 0, BonusRule.Never)).State);
    }

    [Fact]
    public void Once_answered_it_is_asked_again_only_when_another_rate_is_paid()
    {
        var answered = new EnteredRate(new(2026, 7, 1), 475);

        Assert.Equal(new(PaidRateState.Dismissed, 500, 474), Beside(Paid(474), Entered(500), answered));
        Assert.Equal(PaidRateState.Dismissed, Beside(Paid(475), EnteredTerms.None, answered).State);
        Assert.Equal(PaidRateState.Differs, Beside(Paid(450), Entered(500), answered).State);
        // Another rate for a while, and then the same again.
        Assert.Equal(PaidRateState.Differs, Beside(Paid(475, new(new(2026, 7, 1), 475), new(new(2026, 8, 1), 450)), Entered(500), answered).State);
        // What came before the answer was known then.
        Assert.Equal(PaidRateState.Dismissed, Beside(Paid(475, new RateStep(new(2026, 3, 1), 450)), Entered(500), answered).State);
    }

    [Fact]
    public void Used_it_counts_from_its_first_night_and_what_was_before_stays()
    {
        EnteredRate January = new(new(2026, 1, 1), 500), Midway = new(new(2026, 11, 1), 490);

        Assert.Equal([new(October, 475)], PaidRateComparison.Taking([], October, 475));
        Assert.Equal([January, new(October, 475)], PaidRateComparison.Taking([January, Midway], October, 475));
        Assert.Equal([January], PaidRateComparison.Taking([January, Midway], October, 500));
    }

    private static Contracts.V1.PaidRate Shown(PaidRateState state)
    {
        var rate = new Contracts.V1.PaidRate { State = state, RateBp = 475, From = October.ToProtoDate(), Through = LastNight.ToProtoDate(), Agreeing = 4, Less = 1, Offer = "475-20261001", Version = 7 };
        if (state == PaidRateState.Differs) (rate.EnteredBp, rate.UseBp) = (500, 475);
        if (state == PaidRateState.Offered) rate.UseBp = 475;
        rate.Earlier.Add(new Contracts.V1.RateStep { From = Day.ToProtoDate(), RateBp = 500 });
        rate.Months.Add(new PaidMonth { PaidOn = new DateOnly(2026, 11, 1).ToProtoDate(), From = October.ToProtoDate(), To = new DateOnly(2026, 10, 31).ToProtoDate(), PaidCents = 80_68, LowestBp = 474, HighestBp = 477, State = PaidMonthState.Agrees });
        rate.Months.Add(new PaidMonth { PaidOn = new DateOnly(2026, 12, 1).ToProtoDate(), From = new DateOnly(2026, 11, 1).ToProtoDate(), To = LastNight.ToProtoDate(), PaidCents = 8_22, State = PaidMonthState.Unknown });
        return rate;
    }

    private static Task<string> DrawAsync(Contracts.V1.PaidRate rate, bool mayChange = true, string? said = null)
    {
        var parameters = new Dictionary<string, object> { ["AccountId"] = "one" };
        if (said is not null) parameters["Said"] = said;
        return PageDrawing.DrawAsync<PaidRatePart>("/prospera/accounts/one", $"paid-rate-{rate.State}-{said}", new() { ["accounts/one/paidRate"] = rate }, parameters, mayChange);
    }

    [Fact]
    public async Task The_page_offers_it_with_one_tap_to_whoever_may_change_records()
    {
        var offered = await DrawAsync(Shown(PaidRateState.Offered));
        Assert.Contains("Has paid about 4.75% a year since October 2026.</strong> 1 of those 5 payments was much less, as when a bonus isn't earned. The forecast has no rate for this account yet.", offered, StringComparison.Ordinal);
        Assert.Contains("action=\"/prospera/accounts/one/paid-rate/use\"", offered, StringComparison.Ordinal);
        Assert.Contains("Don't offer this", offered, StringComparison.Ordinal);
        Assert.Contains("Before that: 5% from June 2026.", offered, StringComparison.Ordinal);
        Assert.Contains("Can't be told", offered, StringComparison.Ordinal);

        var differs = await DrawAsync(Shown(PaidRateState.Differs));
        Assert.Contains("The forecast goes by 5%.", differs, StringComparison.Ordinal);
        Assert.Contains("Keep mine", differs, StringComparison.Ordinal);

        var looking = await DrawAsync(Shown(PaidRateState.Differs), mayChange: false);
        Assert.Contains("Has paid about 4.75%", looking, StringComparison.Ordinal);
        Assert.DoesNotContain("<form", looking, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_page_offers_nothing_for_a_kind_the_forecast_has_no_rate_for_and_says_nothing_where_nothing_is_known()
    {
        var told = await DrawAsync(Shown(PaidRateState.OnlyTold));
        Assert.Contains("The forecast counts interest on savings accounts only.", told, StringComparison.Ordinal);
        Assert.DoesNotContain("<form", told, StringComparison.Ordinal);

        Assert.DoesNotContain("paid-rate", await DrawAsync(new() { AccountId = "one" }), StringComparison.Ordinal);
        // What was used can be undone though the records have since stopped showing it.
        Assert.Contains("/paid-rate/undo", await DrawAsync(new() { AccountId = "one", Undo = new() }), StringComparison.Ordinal);
    }

    [Fact]
    public void The_words_say_the_months_that_were_less_and_needs_a_look_says_no_money()
    {
        var rate = new Contracts.V1.PaidRate { RateBp = 475, From = October.AddDays(-1).ToProtoDate(), Agreeing = 4, Less = 1, EnteredBp = 500, State = PaidRateState.Differs };

        Assert.Equal("Has paid about 4.75% a year since October 2026.", PaidRateText.Paid(rate));
        Assert.Equal("1 of those 5 payments was much less, as when a bonus isn't earned.", PaidRateText.Besides(rate));
        Assert.DoesNotContain("$", PaidRateText.NoLongerFits("Rainy day") + PaidRateText.Both(rate), StringComparison.Ordinal);
        var later = rate.Clone();
        (later.RateBp, later.Agreeing) = (474, 5);
        Assert.Equal(PaidRateText.Occasion(rate), PaidRateText.Occasion(later));
    }
}

file static class Dates
{
    public static Google.Type.Date ToProtoDate(this DateOnly day) => new() { Year = day.Year, Month = day.Month, Day = day.Day };
}
