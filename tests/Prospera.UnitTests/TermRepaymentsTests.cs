using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Forecasts;
using Forecast = Prospera.Forecasting;
using Frequency = Prospera.Forecasting.Frequency;

namespace Prospera.UnitTests;

public class TermRepaymentsTests
{
    private static readonly DateOnly Start = new(2026, 12, 28);
    private static readonly Guid Everyday = Guid.NewGuid();
    private static readonly Guid Rent = Guid.NewGuid();

    private static IntoLoan Into(Guid from, long cents, int perYear = 12) => new(Guid.NewGuid(), from, cents, perYear);

    private static (long Toward, long Besides)[] Of(long yearly, int perYear, params IntoLoan[] transfers)
    {
        var parts = TermRepayments.Of(transfers, Everyday, yearly, perYear);
        return [.. transfers.Select(t => parts.Single(p => p.Transfer == t)).Select(p => (p.TowardCents, p.BesidesCents))];
    }

    [Fact]
    public void Two_halves_of_a_repayment_are_one() =>
        Assert.Equal([(1_546_33, 0), (1_546_33, 0)], Of(3_092_65 * 12, 12, Into(Everyday, 1_546_33), Into(Everyday, 1_546_33)));

    [Fact]
    public void Two_that_come_to_the_set_repayment_pay_it_once() => Assert.Equal([(750_00, 0), (300_00, 0)], Of(1_050_00 * 52, 52, Into(Everyday, 750_00, 52), Into(Everyday, 300_00, 52)));

    [Fact]
    public void Only_what_is_above_the_repayment_is_paid_besides_it() =>
        // The account that the terms name comes first, then the larger.
        Assert.Equal([(300_00, 200_00), (700_00, 0)], Of(1_000_00 * 12, 12, Into(Rent, 500_00), Into(Everyday, 700_00)));

    [Fact]
    public void Those_paid_as_often_as_they_like_are_compared_by_the_year() =>
        // $26,000 a year of $12,000 by the month: $461.54 a fortnight is for the terms.
        Assert.Equal([(461_54, 538_46)], Of(12_000_00, 12, Into(Everyday, 1_000_00, 26)));

    [Fact]
    public void Less_than_the_repayment_adds_nothing() => Assert.Equal([(500_00, 0)], Of(12_000_00, 12, Into(Everyday, 500_00)));

    private static Forecast.LoanTerms Terms(long set = 0, Forecast.RepaymentType type = Forecast.RepaymentType.PrincipalAndInterest) =>
        new([new(new(2026, 1, 1), 600), new(new(2027, 6, 1), 900)], type, null, new(2028, 1, 1), new(Frequency.Monthly, new(2027, 1, 1)), set, Everyday, []);

    [Fact]
    public void The_terms_repay_the_minimum_or_the_set_amount()
    {
        // Thirteen repayments are left, 1 January 2027 to 1 January 2028.
        var minimum = Forecast.Rates.Repayment(10_000_00, 600, 12, 13) * 12;

        Assert.Equal(minimum, TermRepayments.Yearly(Terms(), 10_000_00, 0, Start));
        Assert.Equal(1_000_00 * 12, TermRepayments.Yearly(Terms(set: 1_000_00), 10_000_00, 0, Start));
        Assert.Equal(0, TermRepayments.Yearly(Terms(set: 1_000_00), 0, 0, Start));
        // Only the interest, on what the offset doesn't cover: 6% of $8,000.
        Assert.Equal(480_00, TermRepayments.Yearly(Terms(type: Forecast.RepaymentType.InterestOnly), 10_000_00, 2_000_00, Start));
    }

    [Fact]
    public void An_item_keeps_only_what_is_besides_the_terms()
    {
        var id = Guid.NewGuid();
        var item = new RecurringItemEntity
        {
            Id = id, Name = "Repayment", MatchText = "", Kind = RecurringKind.Transfer, AccountId = Everyday, OtherAccountId = Rent, Frequency = Frequency.Weekly, FirstDue = new(2026, 12, 30),
            Account = new() { Name = "Any", Institution = "" }, Amounts = [new() { ItemId = id, From = new(2026, 1, 1), AmountCents = -500_00 }, new() { ItemId = id, From = new(2027, 2, 1), AmountCents = -300_00 }],
        };

        Assert.Null(TermRepayments.Besides(item, 500_00));
        Assert.Equal([-200_00, -1], TermRepayments.Besides(item, 300_00)!.Amounts.Select(a => a.AmountCents));
        Assert.Equal((Rent, Everyday), (TermRepayments.To(item, Start), TermRepayments.From(item, Start)));
    }
}
