using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Web;
using static Prospera.IntegrationTests.Household;
using Date = Google.Type.Date;

namespace Prospera.IntegrationTests;

/// <summary>
/// A household on a database of its own, where today is Friday 25 December 2026 and the budgets start on Monday 2 November, with
/// the accounts of the worked example in docs/superpowers/specs/2026-12-26-budget-design.md.
/// </summary>
internal sealed class BudgetScene : IAsyncDisposable
{
    public static readonly DateOnly Today = new(2026, 12, 25);
    public static readonly string Joint = BudgetEntity.JointId.ToString();

    public required ProsperaFactory Host { get; init; }
    public required Household Home { get; init; }
    public required ProsperaApiClient Api { get; init; }
    /// <summary>Owned by both, like the card.</summary>
    public required Account Everyday { get; init; }
    public required Account Card { get; init; }
    /// <summary>Alex's own.</summary>
    public required Account AlexEveryday { get; init; }

    public static async Task<BudgetScene> CreateAsync(ProsperaFixture fixture)
    {
        var host = fixture.OnNewDatabase(Today);
        var home = await Household.CreateAsync(fixture, host);
        var scene = new BudgetScene
        {
            Host = host,
            Home = home,
            Api = new ProsperaApiClient(home.Client),
            Everyday = await home.AddAsync(home.NewJointAccount()),
            Card = await home.AddAsync(home.NewJointAccount(AccountKind.CreditCard)),
            AlexEveryday = await home.AddAsync(),
        };
        foreach (var budget in await scene.Api.ListBudgetsAsync()) await scene.Api.UpdateBudgetAsync(new() { Id = budget.Id, StartWeek = Day(2026, 11, 2), Version = budget.Version });
        return scene;
    }

    public async ValueTask DisposeAsync()
    {
        Home.Dispose();
        await Host.DisposeAsync();
    }

    public async Task<(Envelope Envelope, Category Category)> EnvelopeAsync(
        long weekly, string? budgetId = null, EnvelopeKind kind = EnvelopeKind.Spending, long opening = 0, Account? account = null, string name = "Envelope")
    {
        var category = await Home.AddCategoryAsync();
        var request = new CreateEnvelopeRequest
        {
            BudgetId = budgetId ?? Joint, Name = name, Kind = kind, WeeklyCents = weekly, OpeningCents = opening, StartWeek = Day(2026, 11, 2), CategoryIds = { category.Id },
        };
        if (account is not null) request.AccountIds.Add(account.Id);
        return (await Api.CreateEnvelopeAsync(request), category);
    }

    /// <summary>A transfer between two accounts, linked.</summary>
    public async Task<LinkTransferResponse> TransferAsync(Account from, Account to, Date date, long cents) => await Api.LinkTransferAsync(new()
    {
        OutId = (await Home.SpendAsync(from, date, -cents, "Transfer out")).Id, InId = (await Home.SpendAsync(to, date, cents, "Transfer in")).Id,
    });

    public Task<BudgetPeriod> WeekAsync(string? budgetId = null, Date? date = null) =>
        Api.GetBudgetPeriodAsync(new() { BudgetId = budgetId ?? Joint, View = BudgetView.Week, Date = date });

    public Task<BudgetPeriod> MonthAsync(string? budgetId = null, Date? date = null) =>
        Api.GetBudgetPeriodAsync(new() { BudgetId = budgetId ?? Joint, View = BudgetView.Month, Date = date });

    /// <summary>
    /// The four envelopes of the worked example, with their spending and the money moved. The amounts are the inputs of
    /// docs/prospera/superpowers/plans/2026-12-26-budget-figures.py.
    /// </summary>
    public async Task<(Envelope Envelope, Category Category)[]> WorkedExampleAsync()
    {
        var groceries = await EnvelopeAsync(28000, name: "Groceries");
        var eating = await EnvelopeAsync(9000, name: "Eating out");
        var bills = await EnvelopeAsync(10189, kind: EnvelopeKind.SetAside, opening: 148000, name: "Bills");
        var holidays = await EnvelopeAsync(10000, kind: EnvelopeKind.SetAside, name: "Holidays");
        (int Day, long Cents)[] shops =
        [
            (2, 14120), (5, 12420), (8, 16005), (12, 13110), (17, 24890), (23, 18015), (27, 12260), (28, 6210), (31, 11940), (33, 8980), (37, 15000), (40, 13460),
            (43, 12845), (47, 14000), (49, 9630), (51, 14050),
        ];
        (int Day, long Cents)[] meals = [(4, 7250), (10, 4400), (12, 6000), (19, 8840), (25, 6100), (32, 9630), (38, 3875), (40, 8000), (46, 8320), (50, 3460), (52, 10800)];
        (int Day, long Cents)[] paid = [(10, 8900), (31, 54820), (40, 8900)];
        foreach (var (rows, category) in new[] { (shops, groceries.Category), (meals, eating.Category), (paid, bills.Category) })
        {
            foreach (var (day, cents) in rows) await Home.SpendAsync(Card, FromStart(day), -cents, categoryId: category.Id);
        }

        await Api.MoveMoneyAsync(new() { BudgetId = Joint, FromEnvelopeId = groceries.Envelope.Id, ToEnvelopeId = eating.Envelope.Id, AmountCents = 5000, Note = "Cover" });
        return [groceries, eating, bills, holidays];
    }

    /// <summary>The worked example with its balances, bills and contributions as well. Gives the Bills envelope.</summary>
    public async Task<(Envelope Envelope, Category Category)> WorkedExampleWithBillsAsync()
    {
        var bills = (await WorkedExampleAsync())[2];
        // The budget ignores what is before it starts, so this only sets the balances.
        foreach (var (account, cents) in new[] { (Everyday, 481236L), (Card, -123690L) })
        {
            await Home.SpendAsync(account, Day(2026, 11, 1), cents - (await Home.TransactionsAsync(account)).Sum(t => t.AmountCents));
        }

        var (loan, samEveryday) = (await Home.AddAsync(Home.NewJointAccount(AccountKind.Savings)), await SamsAccountAsync());
        var health = await Home.AddCategoryAsync();
        await ItemAsync("Health insurance", RecurringKind.Bill, Everyday, -36800, Day(2026, 12, 28), categoryId: health.Id);
        await ItemAsync("Contribution A", RecurringKind.Transfer, AlexEveryday, -230000, Day(2026, 12, 31), Frequency.Fortnightly, Everyday);
        await ItemAsync("Home loan", RecurringKind.Transfer, Everyday, -323600, Day(2027, 1, 1), other: loan);
        await ItemAsync("Internet", RecurringKind.Bill, Everyday, -8900, Day(2027, 1, 12), categoryId: bills.Category.Id);
        await ItemAsync("Home insurance", RecurringKind.Bill, Everyday, -215000, Day(2027, 1, 14), Frequency.Yearly, categoryId: bills.Category.Id);
        await ItemAsync("Contribution S", RecurringKind.Transfer, samEveryday, -420000, Day(2027, 1, 15), other: Everyday);
        return bills;
    }

    public async Task<Account> SamsAccountAsync()
    {
        var request = Home.NewAccount();
        request.Owners.Clear();
        request.Owners.Add(new AccountOwner { PersonId = Home.Sam.Id, BasisPoints = 10000 });
        return await Home.AddAsync(request);
    }

    public Task<RecurringItem> ItemAsync(
        string name, RecurringKind kind, Account account, long cents, Date first, Frequency frequency = Frequency.Monthly, Account? other = null, string categoryId = "", Date? last = null) =>
        Api.CreateRecurringItemAsync(new()
        {
            Name = name, Kind = kind, AccountId = account.Id, OtherAccountId = other?.Id ?? "", CategoryId = categoryId, AmountCents = cents, Frequency = frequency, FirstDue = first, LastDue = last, MatchText = name,
        });

    private static Date FromStart(int days)
    {
        var day = new DateOnly(2026, 11, 2).AddDays(days);
        return Day(day.Year, day.Month, day.Day);
    }
}
