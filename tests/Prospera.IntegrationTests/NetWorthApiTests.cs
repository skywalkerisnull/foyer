using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>Household figures include other tests' accounts, so these look at people and accounts of their own.</summary>
[Collection(ProsperaCollection.Name)]
public class NetWorthApiTests(ProsperaFixture fixture)
{
    private DateOnly Today => fixture.Factory.Services.GetRequiredService<HouseholdClock>().Today();

    private static WorthTotals Totals(long assets, long debts) => new() { AssetsCents = assets, DebtsCents = debts, NetCents = assets + debts };

    private static Task<GetMoneyInOutResponse> MonthAsync(Household home, Person? person, int month = 2) =>
        home.GetAsync<GetMoneyInOutResponse>($"/prospera/v1/money-in-out?year=2026&month={month}&person_id={person?.Id}");

    [Fact]
    public async Task Mortgage_and_property_net_correctly()
    {
        using var home = await CreateAsync(fixture);
        var house = await home.AddAsync(home.NewJointAccount(AccountKind.Property));
        await home.RecordAsync(house, Day(2026, 1, 1), 900_000_01);
        var request = home.NewJointAccount(AccountKind.Mortgage, -500_000_01);
        request.Source = BalanceSource.Transactions;
        var loan = await home.AddAsync(request);
        await home.SpendAsync(loan, Day(2026, 2, 1), 1_000_00);
        await home.AddAsync(AccountKind.Super); // no value yet: counts for nothing

        var worth = await home.GetAsync<GetNetWorthResponse>("/prospera/v1/net-worth");

        Assert.Equal(Today.ToProto(), worth.Date);
        Assert.Equal(Totals(450_000_01, -249_500_01), worth.People.Single(p => p.PersonId == home.Alex.Id).Totals);
        Assert.Equal(Totals(450_000_00, -249_500_00), worth.People.Single(p => p.PersonId == home.Sam.Id).Totals);
        Assert.Equal(worth.Household.NetCents, worth.People.Sum(p => p.Totals.NetCents));
        Assert.Equal(worth.Household.AssetsCents, worth.Accounts.Where(a => a.BalanceCents > 0).Sum(a => a.BalanceCents));
        var shown = worth.Accounts.Single(a => a.AccountId == house.Id);
        Assert.Equal((Day(2026, 1, 1), Today > new DateOnly(2026, 1, 1).AddDays(90)), (shown.ValueDate, shown.ValueIsOld));
        Assert.Equal([450_000_01, 450_000_00], shown.Owners.Select(o => o.AmountCents));
        Assert.Null(worth.Accounts.Single(a => a.AccountId == loan.Id).ValueDate);
    }

    [Theory]
    [InlineData("ONE_YEAR")]
    [InlineData("FIVE_YEARS")]
    [InlineData("ALL")]
    public async Task Overview_equals_the_last_history_point(string range)
    {
        using var home = await CreateAsync(fixture);
        var request = home.NewJointAccount(opening: 100_01);
        request.OpeningDate = Day(2018, 6, 15);
        var account = await home.AddAsync(request);
        await home.SpendAsync(account, Day(2018, 6, 15), -1);
        await home.SpendAsync(account, Day(2026, 2, 1), -5000);
        await home.SpendAsync(account, Today.ToProto(), 7);
        var fund = await home.AddAsync(home.NewJointAccount(AccountKind.Super));
        await home.RecordAsync(fund, Day(2026, 3, 5), 10);
        await home.RecordAsync(fund, Day(2026, 3, 20), 333);
        await home.RecordAsync(fund, Day(2026, 5, 20), 999);

        var worth = await home.GetAsync<GetNetWorthResponse>("/prospera/v1/net-worth");
        var points = (await home.GetAsync<GetNetWorthHistoryResponse>($"/prospera/v1/net-worth/history?range=HISTORY_RANGE_{range}")).Points;

        Assert.Equal((worth.Date, worth.Household.NetCents), (points[^1].Date, points[^1].HouseholdCents));
        Assert.Equal(worth.People.Select(p => (p.PersonId, p.Totals.NetCents)), points[^1].People.Select(p => (p.PersonId, p.AmountCents)));
        Assert.All(points, p => Assert.Equal(p.HouseholdCents, p.People.Sum(x => x.AmountCents)));

        long Mine(Google.Type.Date date) => points.Single(p => p.Date.Equals(date)).People.Where(p => p.PersonId == home.Alex.Id || p.PersonId == home.Sam.Id).Sum(p => p.AmountCents);
        Assert.Equal(100_00, Mine(Day(2026, 1, 31)));
        Assert.Equal(50_00, Mine(Day(2026, 2, 28)));
        Assert.Equal(50_00 + 333, Mine(Day(2026, 4, 30)));
        Assert.Contains(fund.Id, points.Single(p => p.Date.Equals(Day(2026, 3, 31))).AddedAccountIds);
        if (range == "ALL") Assert.Contains(account.Id, points.Single(p => p.Date.Equals(Day(2018, 6, 30))).AddedAccountIds);
    }

    [Fact]
    public async Task Transfers_are_neither_in_nor_out()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var paid = await home.SpendAsync(account, Day(2026, 2, 1), -9_111_111);
        var received = await home.SpendAsync(await home.AddAsync(), Day(2026, 2, 1), 9_111_111);
        await home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", new LinkTransferRequest { OutId = paid.Id, InId = received.Id });
        var fund = await home.AddAsync(AccountKind.Super);
        var marked = await home.SpendAsync(account, Day(2026, 2, 1), -300);
        await home.PostAsync<Transaction>($"/prospera/v1/transactions/{marked.Id}:markTransfer", new MarkTransferToAccountRequest { AccountId = fund.Id });

        Assert.Equal(new GetMoneyInOutResponse(), await MonthAsync(home, home.Alex));
    }

    [Fact]
    public async Task Uncategorised_is_separate()
    {
        using var home = await CreateAsync(fixture);
        var joint = await home.AddAsync(home.NewJointAccount());
        var (pay, food) = (await home.AddCategoryAsync(CategoryKind.Income), await home.AddCategoryAsync());
        await home.SpendAsync(joint, Day(2026, 2, 1), 1001, categoryId: pay.Id);
        await home.SpendAsync(joint, Day(2026, 2, 28), -301, categoryId: food.Id);
        await home.SpendAsync(joint, Day(2026, 2, 28), 100, categoryId: food.Id); // a refund
        await home.SpendAsync(joint, Day(2026, 2, 5), 51);
        await home.SpendAsync(joint, Day(2026, 2, 5), -71);
        await home.SpendAsync(joint, Day(2026, 3, 1), -5);
        await home.SpendAsync(joint, Day(2026, 1, 31), -5);

        var alex = await MonthAsync(home, home.Alex);
        var sam = await MonthAsync(home, home.Sam);
        var all = await MonthAsync(home, null);

        // Halves of 1001, -201, 51 and -71: the odd cents are Alex's, who was added first.
        Assert.Equal((501, -101, 26, -36), (alex.IncomeCents, alex.SpendingCents, alex.UncategorisedInCents, alex.UncategorisedOutCents));
        Assert.Equal((500, -100, 25, -35), (sam.IncomeCents, sam.SpendingCents, sam.UncategorisedInCents, sam.UncategorisedOutCents));
        Assert.Equal((pay.Id, pay.Name, 501), (alex.Income.Single().CategoryId, alex.Income.Single().Name, alex.Income.Single().AmountCents));
        Assert.Equal(-201, all.Spending.Single(c => c.CategoryId == food.Id).AmountCents);
        await home.Client.CallRawAsync(HttpMethod.Get, "/prospera/v1/money-in-out?year=2026&month=13").AssertRefusedAsync(StatusCode.InvalidArgument);
    }
}
