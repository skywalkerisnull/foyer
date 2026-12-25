using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;
using Date = Google.Type.Date;

namespace Prospera.IntegrationTests;

/// <summary>What is still to come in a budget. Expected values are the spec's worked example, or worked out by hand beside them.</summary>
[Collection(ProsperaCollection.Name)]
public class SafeToSpendApiTests(ProsperaFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_worked_example()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var home = scene.Home;
        var bills = (await scene.WorkedExampleAsync())[2];
        // The budget ignores what is before it starts, so this only sets the balances.
        foreach (var (account, cents) in new[] { (scene.Everyday, 481236L), (scene.Card, -123690L) })
        {
            await home.SpendAsync(account, Day(2026, 11, 1), cents - (await home.TransactionsAsync(account)).Sum(t => t.AmountCents));
        }

        var (loan, samEveryday) = (await home.AddAsync(home.NewJointAccount(AccountKind.Savings)), await SamsAccountAsync(home));
        var health = await home.AddCategoryAsync();
        await ItemAsync(scene, "Health insurance", RecurringKind.Bill, scene.Everyday, -36800, Day(2026, 12, 28), categoryId: health.Id);
        await ItemAsync(scene, "Contribution A", RecurringKind.Transfer, scene.AlexEveryday, -230000, Day(2026, 12, 31), Frequency.Fortnightly, scene.Everyday);
        await ItemAsync(scene, "Home loan", RecurringKind.Transfer, scene.Everyday, -323600, Day(2027, 1, 1), other: loan);
        var internet = await ItemAsync(scene, "Internet", RecurringKind.Bill, scene.Everyday, -8900, Day(2027, 1, 12), categoryId: bills.Category.Id);
        await ItemAsync(scene, "Home insurance", RecurringKind.Bill, scene.Everyday, -215000, Day(2027, 1, 14), Frequency.Yearly, categoryId: bills.Category.Id);
        await ItemAsync(scene, "Contribution S", RecurringKind.Transfer, samEveryday, -420000, Day(2027, 1, 15), other: scene.Everyday);

        var week = await scene.WeekAsync();
        var safe = week.SafeToSpend;

        Assert.Equal((64246, 357546, 144246, 80000, 2390), (safe.SafeCents, safe.CashCents, safe.LowPointCents, safe.HeldCents, safe.LeftInEnvelopesCents));
        Assert.Equal((Day(2026, 12, 25), Day(2027, 1, 13), Day(2026, 12, 31), true), (safe.AsAt, safe.LowPointOn, safe.NextPay, safe.NextPayKnown));
        Assert.Equal([(35, 693161L)], new[] { (safe.Days.Count, safe.Days[^1].Cents) });
        Assert.Equal([-123690, 481236], safe.Accounts.Select(a => a.BalanceCents).Order());
        Assert.Equal(("Holidays", 80000, 0, 80000), Assert.Single(safe.Held) is var h ? (h.Name, h.LeftCents, h.DueCents, h.HeldCents) : default);
        Assert.Equal([-36800, 230000, -323600, -8900, 230000, -215000, 420000, 230000, -36800], safe.Scheduled.Select(d => d.AmountCents));
        Assert.Equal(safe, await scene.Api.GetSafeToSpendAsync(BudgetScene.Joint, Ct));
        // The same in the month's view, where what is left in an envelope is another figure.
        var month = await scene.MonthAsync();
        Assert.Equal(safe, month.SafeToSpend);
        Assert.Null((await scene.WeekAsync(date: Day(2026, 12, 28))).SafeToSpend);

        var line = week.Envelopes.Single(e => e.EnvelopeId == bills.Envelope.Id);
        Assert.Equal((36441, "Home insurance", Day(2027, 1, 14)), (line.Shortfall.Cents, line.Shortfall.Bill.Name, line.Shortfall.Bill.Due));
        Assert.Equal(["Internet", "Home insurance"], line.NextBills.Select(b => b.Name));
        Assert.All(week.Envelopes.Where(e => e.EnvelopeId != line.EnvelopeId), e => Assert.Null(e.Shortfall));

        Assert.Equal((230000, 36800, 0), (month.ContributionsInPlannedCents, month.BillsPlannedCents, month.BillsActualCents));
        // 230000 x 26 / 52, and 420000 x 12 / 52 rounded down; 28000 + 9000 + 10189 + 10000.
        var plan = week.WeeklyPlan;
        Assert.Equal((0, 115000 + 96923, 0, 57189, 154734), (plan.IncomeCents, plan.ContributionsInCents, plan.ContributionsOutCents, plan.EnvelopesCents, plan.NotGivenAJobCents));

        // Internet goes up by 600 from 12 January, and everything after it by as much.
        await scene.Api.UpdateRecurringItemAsync(new()
        {
            Id = internet.Id, Version = internet.Version, Name = internet.Name, Kind = internet.Kind, AccountId = internet.AccountId, CategoryId = internet.CategoryId, AmountCents = -9500,
            Frequency = internet.Frequency, FirstDue = internet.FirstDue, MatchText = internet.MatchText,
        }, Ct);
        week = await scene.WeekAsync();
        Assert.Equal((143646, 63646, 37041),
            (week.SafeToSpend.LowPointCents, week.SafeToSpend.SafeCents, week.Envelopes.Single(e => e.EnvelopeId == bills.Envelope.Id).Shortfall.Cents));
    }

    [Fact]
    public async Task Card_debt_reduces_cash()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 1), 100000);
        await scene.Home.SpendAsync(scene.Card, Day(2026, 12, 2), -40000);
        await scene.Home.SpendAsync(scene.AlexEveryday, Day(2026, 12, 2), 70000);

        var safe = await scene.Api.GetSafeToSpendAsync(BudgetScene.Joint, Ct);

        Assert.Equal((60000, 60000, 2), (safe.CashCents, safe.LowPointCents, safe.Accounts.Count));
        Assert.Equal((null, false), (safe.NextPay, safe.NextPayKnown));
    }

    [Fact]
    public async Task What_the_figure_stands_on()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var alex = scene.Home.Alex.Id;
        await scene.Home.SpendAsync(scene.AlexEveryday, Day(2026, 11, 1), 50000);
        var nothing = await scene.Api.GetSafeToSpendAsync(alex, Ct);
        Assert.Equal((SafeToSpendBasis.NothingSetUp, 50000, 0), (nothing.Basis, nothing.CashCents, nothing.SafeCents));

        // 26 December to 28 January is 34 days of 100.
        var (envelope, _) = await scene.EnvelopeAsync(700, alex);
        var spare = await scene.Api.GetSafeToSpendAsync(alex, Ct);
        Assert.Equal((SafeToSpendBasis.NoPay, 50000 - 3400, Day(2026, 12, 26)), (spare.Basis, spare.SafeCents, spare.ReservedFrom));

        var pay = await scene.Home.AddCategoryAsync(CategoryKind.Income);
        var item = await ItemAsync(scene, "Pay", RecurringKind.Income, scene.AlexEveryday, 100000, Day(2027, 1, 29), categoryId: pay.Id);
        var far = await scene.Api.GetSafeToSpendAsync(alex, Ct);
        Assert.Equal((SafeToSpendBasis.NoPay, false, null, spare.SafeCents), (far.Basis, far.NextPayKnown, far.NextPay, far.SafeCents));

        await scene.Api.DeleteRecurringItemAsync(item.Id, Ct);
        await ItemAsync(scene, "Pay", RecurringKind.Income, scene.AlexEveryday, 100000, Day(2027, 1, 28), categoryId: pay.Id);
        var known = await scene.Api.GetSafeToSpendAsync(alex, Ct);
        Assert.Equal((SafeToSpendBasis.NextPay, 50000, Day(2027, 1, 28), Day(2027, 1, 28)), (known.Basis, known.SafeCents, known.NextPay, known.ReservedFrom));
    }

    [Fact]
    public async Task A_bill_in_a_spending_envelope_counts_once()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 11, 1), 100000);
        var (envelope, category) = await scene.EnvelopeAsync(7000);
        await ItemAsync(scene, "Phone", RecurringKind.Bill, scene.Everyday, -5000, Day(2027, 1, 2), categoryId: category.Id);
        await ItemAsync(scene, "Early", RecurringKind.Bill, scene.Everyday, -300, Day(2026, 12, 25), categoryId: category.Id, last: Day(2026, 12, 25));

        var safe = await scene.Api.GetSafeToSpendAsync(BudgetScene.Joint, Ct);

        // 34 days of 1000 from tomorrow pay Phone; today's comes off as well.
        Assert.Equal(100000 - 34000 - 300, safe.SafeCents);
        Assert.Equal([("Early", false), ("Phone", true)], safe.Scheduled.Select(d => (d.Name, d.FromReserve)));
        Assert.All(safe.Scheduled, d => Assert.Equal(envelope.Id, d.EnvelopeId));
    }

    [Fact]
    public async Task Paid_and_skipped_occurrences_are_left_out()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var category = await scene.Home.AddCategoryAsync();
        async Task<RecurringItem> OnceAsync(string name, long cents, Date due) => await ItemAsync(scene, name, RecurringKind.Bill, scene.Everyday, cents, due, categoryId: category.Id, last: due);
        await OnceAsync("late", -5000, Day(2026, 12, 22));
        await OnceAsync("paid", -6000, Day(2026, 12, 24));
        await OnceAsync("missed", -7000, Day(2026, 12, 4));
        var skipped = await OnceAsync("skipped", -8000, Day(2026, 12, 28));
        await scene.Api.SkipOccurrenceAsync(new() { Id = skipped.Id, Due = Day(2026, 12, 28) }, Ct);
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 23), -6100, "paid", category.Id);

        var month = await scene.MonthAsync();

        // Only the late one is still to come, and it counts today.
        Assert.Equal((-6100, -11100, Day(2026, 12, 25)), (month.SafeToSpend.CashCents, month.SafeToSpend.SafeCents, month.SafeToSpend.LowPointOn));
        var due = Assert.Single(month.SafeToSpend.Scheduled);
        Assert.Equal(("late", true, Day(2026, 12, 22), LineKind.NoEnvelope), (due.Name, due.Late, due.Due, due.CountsAs));
        // Late, paid and missed were planned; one was paid, for a little more.
        Assert.Equal((18000, 6100), (month.BillsPlannedCents, month.BillsActualCents));
    }

    [Fact]
    public async Task Personal_budget_counts_its_contribution_out()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var pay = await scene.Home.AddCategoryAsync(CategoryKind.Income);
        await scene.Home.SpendAsync(scene.AlexEveryday, Day(2026, 11, 1), 300000);
        await ItemAsync(scene, "Pay", RecurringKind.Income, scene.AlexEveryday, 500000, Day(2026, 12, 29), categoryId: pay.Id);
        await ItemAsync(scene, "Contribution", RecurringKind.Transfer, scene.AlexEveryday, -230000, Day(2026, 12, 31), Frequency.Fortnightly, scene.Everyday);

        var month = await scene.MonthAsync(scene.Home.Alex.Id);

        // 300000 today, 800000 on the 29th, then 230000 out on 31 December, 14 January and 28 January.
        Assert.Equal((110000, Day(2027, 1, 28), Day(2026, 12, 29)), (month.SafeToSpend.SafeCents, month.SafeToSpend.LowPointOn, month.SafeToSpend.NextPay));
        Assert.Equal((500000, 0, 230000, 0), (month.IncomePlannedCents, month.ContributionsInPlannedCents, month.ContributionsOutPlannedCents, month.BillsPlannedCents));
        // 500000 x 12 / 52 rounded down, less 230000 x 26 / 52.
        Assert.Equal((115384, 115000, 384), (month.WeeklyPlan.IncomeCents, month.WeeklyPlan.ContributionsOutCents, month.WeeklyPlan.NotGivenAJobCents));
    }

    [Fact]
    public async Task Planned_income_matches_the_occurrences_in_the_period()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var pay = await scene.Home.AddCategoryAsync(CategoryKind.Income);
        await ItemAsync(scene, "wages", RecurringKind.Income, scene.Everyday, 100000, Day(2026, 10, 22), Frequency.Fortnightly, categoryId: pay.Id);
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 3), 101000, "wages", pay.Id);

        // Due on 3, 17 and 31 December; next in the week of 28 December. October is before the budget starts.
        var december = await scene.MonthAsync();
        Assert.Equal((300000, 101000), (december.IncomePlannedCents, december.IncomeActualCents));
        var due = await scene.Api.ListOccurrencesAsync(new() { From = december.From, To = december.To, BudgetId = BudgetScene.Joint }, Ct);
        Assert.Equal(december.IncomePlannedCents, due.Sum(o => o.PlannedCents));
        Assert.Equal((0, 100000), ((await scene.WeekAsync()).IncomePlannedCents, (await scene.WeekAsync(date: Day(2026, 12, 28))).IncomePlannedCents));
        Assert.Equal(0, (await scene.MonthAsync(date: Day(2026, 10, 1))).IncomePlannedCents);
    }

    private static async Task<Account> SamsAccountAsync(Household home)
    {
        var request = home.NewAccount();
        request.Owners.Clear();
        request.Owners.Add(new AccountOwner { PersonId = home.Sam.Id, BasisPoints = 10000 });
        return await home.AddAsync(request);
    }

    private static Task<RecurringItem> ItemAsync(
        BudgetScene scene, string name, RecurringKind kind, Account account, long cents, Date first, Frequency frequency = Frequency.Monthly, Account? other = null, string categoryId = "", Date? last = null) =>
        scene.Api.CreateRecurringItemAsync(new()
        {
            Name = name, Kind = kind, AccountId = account.Id, OtherAccountId = other?.Id ?? "", CategoryId = categoryId, AmountCents = cents, Frequency = frequency, FirstDue = first, LastDue = last, MatchText = name,
        }, Ct);
}
