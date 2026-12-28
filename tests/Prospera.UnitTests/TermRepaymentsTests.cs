using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Forecasts;
using Forecast = Prospera.Forecasting;
using Frequency = Prospera.Forecasting.Frequency;

namespace Prospera.UnitTests;

public class TermRepaymentsTests
{
    private static readonly DateOnly Start = new(2026, 12, 28);
    private static readonly Guid Loan = Guid.NewGuid();
    private static readonly Guid Everyday = Guid.NewGuid();
    private static readonly Guid Rent = Guid.NewGuid();

    private static Forecast.LoanTerms Terms(Guid paidFrom, long set = 0) => new([new(Start, 600)], Forecast.RepaymentType.PrincipalAndInterest, null, new(2051, 1, 1),
        new(Frequency.Weekly, new(2026, 12, 29)), set, paidFrom, []);

    private static RecurringItemEntity Item(Guid from, long cents, Frequency frequency = Frequency.Weekly, DateOnly? last = null, bool onTheLoan = false)
    {
        var id = Guid.NewGuid();
        return new()
        {
            Id = id, Name = "Repayment", MatchText = "", Kind = RecurringKind.Transfer, AccountId = onTheLoan ? Loan : from, OtherAccountId = onTheLoan ? from : Loan, Frequency = frequency,
            FirstDue = new(2026, 12, 30), LastDue = last, Account = Any(), OtherAccount = Any(), Amounts = [new() { ItemId = id, From = new(2026, 1, 1), AmountCents = onTheLoan ? cents : -cents }],
        };

        static AccountEntity Any() => new() { Name = "Any", Institution = "" };
    }

    private static (RecurringItemEntity Item, bool Named)? Of(Forecast.LoanTerms terms, params RecurringItemEntity[] items) => TermRepayments.Of(Loan, terms, items, Start);

    [Fact]
    public void It_is_the_one_from_the_account_the_terms_name()
    {
        var (own, larger) = (Item(Everyday, 700_00), Item(Rent, 900_00));

        Assert.Equal((own, true), Of(Terms(Everyday, 900_00), larger, own));
        Assert.Equal((larger, true), Of(Terms(Rent), own, larger));
        // Either account may have the item.
        var turned = Item(Rent, 900_00, onTheLoan: true);
        Assert.Equal((turned, true), Of(Terms(Rent), own, turned));
    }

    [Fact]
    public void Of_several_from_there_it_is_the_nearest()
    {
        var (small, large, monthly) = (Item(Everyday, 100_00), Item(Everyday, 700_00), Item(Everyday, 3_000_00, Frequency.Monthly));

        Assert.Equal(large, Of(Terms(Everyday), small, large, monthly)?.Item);
        Assert.Equal(small, Of(Terms(Everyday, 150_00), small, large, monthly)?.Item);
        Assert.Equal(monthly, Of(Terms(Everyday), monthly)?.Item);
    }

    [Fact]
    public void With_none_from_there_it_is_the_best_of_the_others() => Assert.Equal(false, Of(Terms(Everyday), Item(Rent, 900_00))?.Named);

    [Fact]
    public void One_that_is_over_is_not_it() => Assert.Null(Of(Terms(Everyday), Item(Everyday, 700_00, last: new(2026, 12, 20))));
}
