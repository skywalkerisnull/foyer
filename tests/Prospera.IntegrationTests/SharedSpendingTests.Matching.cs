using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;
using Date = Google.Type.Date;

namespace Prospera.IntegrationTests;

/// <summary>What is owed when payments arrive late, over several cards, with fees or from someone else's account. Every figure expected here was worked out by hand.</summary>
public partial class SharedSpendingTests
{
    /// <summary>The household owes Sam $80.00 and then $3,000.00 more.</summary>
    private async Task<Month> OwingSamAsync()
    {
        var month = await MonthAsync();
        await month.TurnOnAsync();
        await month.Home.SpendAsync(month.SamCard, Day(2026, 11, 14), -3000_00, "Holiday house", month.Groceries.Id);
        return month;
    }

    private static async Task<Account> SamsAsync(Month month, AccountKind kind)
    {
        var account = month.Home.NewAccount(kind);
        account.Owners[0].PersonId = month.Home.Sam.Id;
        return await month.Home.AddAsync(account);
    }

    /// <summary>A side that had a category when it was marked, so Prospera left it for a person instead of linking it.</summary>
    private static async Task<Transaction> MarkedApartAsync(Month month, Account account, Date date, long cents, Account other) =>
        await month.Api.MarkTransferToAccountAsync(new() { TransactionId = (await month.Home.SpendAsync(account, date, cents, "Card payment", month.Groceries.Id)).Id, AccountId = other.Id }, Ct);

    /// <summary>$250.00 leaves on the 1st and the 8th and arrives on the 5th and the 12th: $3,080.00 less $500.00.</summary>
    [Fact]
    public async Task Weekly_payments_that_arrive_late_each_pay_back_once()
    {
        await using var month = await OwingSamAsync();
        foreach (var day in new[] { 1, 8 }) await MarkedApartAsync(month, month.Scene.Everyday, Day(2026, 12, day), -250_00, month.SamCard);
        foreach (var day in new[] { 5, 12 }) await MarkedApartAsync(month, month.SamCard, Day(2026, 12, day), 250_00, month.Scene.Everyday);

        Assert.Equal(2580_00, await OwedToAsync(month, month.Sam));
    }

    /// <summary>$510.00 and $306.00 leave and $500.00 and $300.00 arrive: $3,080.00 less $800.00.</summary>
    [Fact]
    public async Task Two_payments_with_fees_close_together_pay_back_what_arrived()
    {
        await using var month = await OwingSamAsync();
        await MarkedAsync(month, month.Scene.Everyday, Day(2026, 12, 1), -510_00, month.SamCard);
        await MarkedAsync(month, month.Scene.Everyday, Day(2026, 12, 1), -306_00, month.SamCard);
        await MarkedAsync(month, month.SamCard, Day(2026, 12, 2), 300_00, month.Scene.Everyday);
        await MarkedAsync(month, month.SamCard, Day(2026, 12, 2), 500_00, month.Scene.Everyday);

        Assert.Equal(2280_00, await OwedToAsync(month, month.Sam));
    }

    /// <summary>$2,000.00 is marked to one card of Sam's. $1,500.00 of it reaches that one and $500.00 another: $3,080.00 less $2,000.00.</summary>
    [Fact]
    public async Task One_payment_for_two_cards_pays_back_once()
    {
        await using var month = await OwingSamAsync();
        var second = await SamsAsync(month, AccountKind.CreditCard);
        await MarkedAsync(month, month.Scene.Everyday, Day(2026, 12, 1), -2000_00, month.SamCard);
        await MarkedAsync(month, month.SamCard, Day(2026, 12, 2), 1500_00, month.Scene.Everyday);
        Assert.Equal(1080_00, await OwedToAsync(month, month.Sam));

        using var browser = await BrowserAsync(month);
        Assert.Contains("$500.00 of it isn't marked as reaching any account yet", Pages.Words(await browser.ReadPageAsync("/transfers")));

        await MarkedAsync(month, second, Day(2026, 12, 2), 500_00, month.Scene.Everyday);
        Assert.Equal(1080_00, await OwedToAsync(month, month.Sam));
        Assert.DoesNotContain("isn't marked as reaching", Pages.Words(await browser.ReadPageAsync("/transfers")));
        Assert.Equal((1, 2, 0), (await month.Api.ListJoinedPaymentsAsync(Ct)).Select(p => (p.Left.Count, p.Arrived.Count, (int)p.MissingCents)).Single());
    }

    /// <summary>
    /// Groceries have $250.00 a week and go on the joint card. Eating out has $100.00 a week, and $200.00 a week goes on Sam's card. $1,000.00 is due to it on
    /// 14 January, the twentieth day after today. The envelopes are only taken to spend $100.00 a week on eating out from tomorrow until then, by the day:
    /// $28.58 this weekend, $200.00 in the two weeks after it and $57.14 from the 11th to the 14th, which is $285.72.
    /// </summary>
    [Fact]
    public async Task A_planned_card_payment_pays_back_no_more_of_an_envelope_than_its_own_amount()
    {
        await using var month = await MonthAsync();
        var (_, eating) = await month.Scene.EnvelopeAsync(100_00, name: "Eating out");
        var choice = month.Choice();
        choice.Categories.Add(new UsualFor { Id = eating.Id, ForBudgetId = BudgetScene.Joint });
        await month.TurnOnAsync(choice);
        foreach (var monday in new[] { Day(2026, 11, 23), Day(2026, 11, 30), Day(2026, 12, 7), Day(2026, 12, 14) })
        {
            await month.Home.SpendAsync(month.Scene.Card, monday, -250_00, "Grocer", month.Groceries.Id);
            await month.Home.SpendAsync(month.SamCard, monday, -200_00, "Restaurant", eating.Id);
        }

        await month.Scene.TransferAsync(month.Scene.Everyday, month.SamCard, Day(2026, 12, 21), 880_00);
        await month.Scene.ItemAsync("Card payment", RecurringKind.Transfer, month.Scene.Everyday, -1000_00, Day(2027, 1, 14), other: month.SamCard, last: Day(2027, 1, 14));

        Assert.Equal(285_72, (await month.Scene.WeekAsync()).SafeToSpend.Scheduled.Single().ExpectedBackCents);
    }

    /// <summary>The household owed Sam $300.00 at the start and $80.00 since. Sam owes Alex $45.00.</summary>
    [Fact]
    public async Task Moving_the_start_later_and_back_loses_nothing_that_is_owed()
    {
        await using var month = await MonthAsync();
        await month.Api.SetForAsync(new() { Ids = { month.Own.Id }, ForBudgetId = month.Sam }, Ct);
        var choice = month.Choice();
        choice.Opening.Add(new OwedAmount { BudgetId = month.Sam, Cents = 300_00 });
        await month.TurnOnAsync(choice);
        await CheckAsync();

        await month.TurnOnAsync(new() { On = true, From = Day(2026, 11, 23) });
        await CheckAsync();
        await month.TurnOnAsync(new() { On = true, From = Day(2026, 11, 2) });
        await CheckAsync();

        async Task CheckAsync()
        {
            var owed = (await month.Api.GetSharingAsync(Ct)).Owed;
            Assert.Equal(380_00, owed.Single(o => o.BudgetId == month.Sam && o.OtherBudgetId == BudgetScene.Joint).Cents);
            var between = owed.Single(o => o.OtherBudgetId != BudgetScene.Joint);
            Assert.Equal(45_00, between.BudgetId == month.Alex ? between.Cents : -between.Cents);
        }
    }

    /// <summary>Sam's card is the household's, $1,000.00 is bought on it, and Alex pays it from savings that are in no budget. Alex is owed it now, not Sam.</summary>
    [Fact]
    public async Task Paying_a_household_card_from_someone_elses_savings_moves_what_is_owed_to_them()
    {
        await using var month = await MonthAsync();
        await month.TurnOnAsync();
        await month.Api.SetUsualForAsync(new() { AccountId = month.SamCard.Id, ForBudgetId = BudgetScene.Joint }, Ct);
        await month.Home.SpendAsync(month.SamCard, Day(2026, 12, 1), -1000_00, "Fridge");
        var savings = await month.Home.AddAsync(AccountKind.Savings);
        var (alex, sam, spent) = (await OwedToAsync(month, month.Alex), await OwedToAsync(month, month.Sam), Spending(await LinesAsync(month, BudgetScene.Joint)));

        await month.Scene.TransferAsync(savings, month.SamCard, Day(2026, 12, 14), 1000_00);

        Assert.Equal((alex + 1000_00, sam - 1000_00), (await OwedToAsync(month, month.Alex), await OwedToAsync(month, month.Sam)));
        // The household still bought the fridge.
        Assert.Equal(spent, Spending(await LinesAsync(month, BudgetScene.Joint)));
    }
}
