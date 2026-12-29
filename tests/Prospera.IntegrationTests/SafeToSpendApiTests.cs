using Prospera.Contracts.V1;
using Prospera.Server.Web;
using static Prospera.IntegrationTests.Household;
using Date = Google.Type.Date;

namespace Prospera.IntegrationTests;

/// <summary>What is still to come in a budget. Expected values are the spec's worked example, or worked out by hand beside them.</summary>
public class SafeToSpendApiTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_worked_example()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var bills = await scene.WorkedExampleWithBillsAsync();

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
        var internet = (await scene.Api.ListRecurringItemsAsync(ct: Ct)).Single(i => i.Name == "Internet");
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
        var item = await scene.ItemAsync("Pay", RecurringKind.Income, scene.AlexEveryday, 100000, Day(2027, 1, 29), categoryId: pay.Id);
        var far = await scene.Api.GetSafeToSpendAsync(alex, Ct);
        Assert.Equal((SafeToSpendBasis.NoPay, false, null, spare.SafeCents), (far.Basis, far.NextPayKnown, far.NextPay, far.SafeCents));

        await scene.Api.DeleteRecurringItemAsync(item.Id, Ct);
        await scene.ItemAsync("Pay", RecurringKind.Income, scene.AlexEveryday, 100000, Day(2027, 1, 28), categoryId: pay.Id);
        var known = await scene.Api.GetSafeToSpendAsync(alex, Ct);
        Assert.Equal((SafeToSpendBasis.NextPay, 50000, Day(2027, 1, 28), Day(2027, 1, 28)), (known.Basis, known.SafeCents, known.NextPay, known.ReservedFrom));
    }

    [Fact]
    public async Task A_bill_in_a_spending_envelope_counts_once()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 11, 1), 100000);
        var (envelope, category) = await scene.EnvelopeAsync(7000);
        await scene.ItemAsync("Phone", RecurringKind.Bill, scene.Everyday, -5000, Day(2027, 1, 2), categoryId: category.Id);
        await scene.ItemAsync("Early", RecurringKind.Bill, scene.Everyday, -300, Day(2026, 12, 25), categoryId: category.Id, last: Day(2026, 12, 25));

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
        async Task<RecurringItem> OnceAsync(string name, long cents, Date due) => await scene.ItemAsync(name, RecurringKind.Bill, scene.Everyday, cents, due, categoryId: category.Id, last: due);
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
        await scene.ItemAsync("Pay", RecurringKind.Income, scene.AlexEveryday, 500000, Day(2026, 12, 29), categoryId: pay.Id);
        await scene.ItemAsync("Contribution", RecurringKind.Transfer, scene.AlexEveryday, -230000, Day(2026, 12, 31), Frequency.Fortnightly, scene.Everyday);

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
        await scene.ItemAsync("wages", RecurringKind.Income, scene.Everyday, 100000, Day(2026, 10, 22), Frequency.Fortnightly, categoryId: pay.Id);
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 3), 101000, "wages", pay.Id);

        // Due on 3, 17 and 31 December; next in the week of 28 December. October is before the budget starts.
        var december = await scene.MonthAsync();
        Assert.Equal((300000, 101000), (december.IncomePlannedCents, december.IncomeActualCents));
        var due = await scene.Api.ListOccurrencesAsync(new() { From = december.From, To = december.To, BudgetId = BudgetScene.Joint }, Ct);
        Assert.Equal(december.IncomePlannedCents, due.Sum(o => o.PlannedCents));
        Assert.Equal((0, 100000), ((await scene.WeekAsync()).IncomePlannedCents, (await scene.WeekAsync(date: Day(2026, 12, 28))).IncomePlannedCents));
        Assert.Equal(0, (await scene.MonthAsync(date: Day(2026, 10, 1))).IncomePlannedCents);
    }

    [Fact]
    public async Task Envelope_amounts_are_reserved_as_dated()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var alex = scene.Home.Alex.Id;
        foreach (var (account, cents) in new[] { (scene.Everyday, 1000000L), (scene.AlexEveryday, 300000L) }) await scene.Home.SpendAsync(account, Day(2026, 11, 1), cents);
        async Task<long> SafeAsync(string budget) => (await scene.Api.GetSafeToSpendAsync(budget, Ct)).SafeCents;

        // Two days of 40.00, then 32 of 100.00 from Monday 28 December: 80.00 + 3,200.00.
        var (groceries, _) = await scene.EnvelopeAsync(28000);
        await scene.Api.SetEnvelopeAmountAsync(new() { Id = groceries.Id, WeeklyCents = 70000, FromWeek = Day(2026, 12, 28) }, Ct);
        Assert.Equal(672000, await SafeAsync(BudgetScene.Joint));

        // It stops then instead, so only the two days are left; a new one of 700.00 a week takes over.
        groceries = (await scene.Api.SetEnvelopeAmountAsync(new() { Id = groceries.Id, WeeklyCents = 28000, FromWeek = Day(2026, 12, 28) }, Ct)).Envelope;
        await scene.Api.ArchiveEnvelopeAsync(new() { Id = groceries.Id, Version = groceries.Version, FromWeek = Day(2026, 12, 28) }, Ct);
        Assert.Equal(992000, await SafeAsync(BudgetScene.Joint));
        await scene.Api.CreateEnvelopeAsync(new()
        {
            BudgetId = BudgetScene.Joint, Name = "New", Kind = EnvelopeKind.Spending, WeeklyCents = 70000, StartWeek = Day(2026, 12, 28), CategoryIds = { (await scene.Home.AddCategoryAsync()).Id },
        }, Ct);
        Assert.Equal(672000, await SafeAsync(BudgetScene.Joint));

        // From the pay on 31 December: four days of 40.00, then 25 of 100.00 from 4 January. 3,000.00 + 100.00 - 160.00 - 2,500.00.
        var pay = await scene.Home.AddCategoryAsync(CategoryKind.Income);
        await scene.ItemAsync("Pay", RecurringKind.Income, scene.AlexEveryday, 10000, Day(2026, 12, 31), categoryId: pay.Id, last: Day(2026, 12, 31));
        var (own, _) = await scene.EnvelopeAsync(28000, alex);
        await scene.Api.SetEnvelopeAmountAsync(new() { Id = own.Id, WeeklyCents = 70000, FromWeek = Day(2027, 1, 4) }, Ct);
        Assert.Equal(44000, await SafeAsync(alex));
    }

    private static async Task<BudgetScene> ContributionAsync(ProsperaFixture fixture, Date due)
    {
        var scene = await BudgetScene.CreateAsync(fixture);
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 11, 1), 100000);
        await scene.Home.SpendAsync(scene.AlexEveryday, Day(2026, 11, 1), 500000);
        await scene.ItemAsync("Contribution", RecurringKind.Transfer, scene.AlexEveryday, -230000, due, other: scene.Everyday);
        return scene;
    }

    [Theory]
    [InlineData("Contribution")]
    [InlineData("Osko payment received")]
    public async Task Contribution_seen_only_where_it_arrived_counts_once_and_is_still_owing_where_it_left(string words)
    {
        await using var scene = await ContributionAsync(fixture, Day(2026, 12, 24));
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 24), 230000, words);

        var joint = await scene.Api.GetSafeToSpendAsync(BudgetScene.Joint, Ct);
        var alex = await scene.Api.GetSafeToSpendAsync(scene.Home.Alex.Id, Ct);

        // The next is due on 24 January, which only adds to the joint account and takes as much from Alex's.
        Assert.Equal((330000, 330000), (joint.CashCents, joint.SafeCents));
        Assert.Empty(joint.Awaited);
        Assert.Equal((500000, 500000 - 460000), (alex.CashCents, alex.SafeCents));
        Assert.Equal([(true, false), (false, false)], alex.Scheduled.Select(d => (d.OtherAccountHasIt, d.Late)));

        // Alex's file comes, and nothing else changes.
        await scene.Home.SpendAsync(scene.AlexEveryday, Day(2026, 12, 23), -230000, "Contribution");
        joint = await scene.Api.GetSafeToSpendAsync(BudgetScene.Joint, Ct);
        alex = await scene.Api.GetSafeToSpendAsync(scene.Home.Alex.Id, Ct);
        Assert.Equal((330000, 270000, 40000), (joint.SafeCents, alex.CashCents, alex.SafeCents));
        Assert.False(Assert.Single(alex.Scheduled).OtherAccountHasIt);
    }

    [Theory]
    [InlineData(24)]
    [InlineData(28)]
    public async Task Contribution_seen_only_where_it_left_is_not_counted_until_it_arrives(int due)
    {
        await using var scene = await ContributionAsync(fixture, Day(2026, 12, due));
        await scene.Home.SpendAsync(scene.AlexEveryday, Day(2026, 12, 24), -230000, "Contribution");

        var joint = await scene.Api.GetSafeToSpendAsync(BudgetScene.Joint, Ct);

        Assert.Equal((100000, 100000), (joint.SafeCents, joint.Days.Single(d => d.Date.Equals(Day(2026, 12, 31))).Cents));
        var awaited = Assert.Single(joint.Awaited);
        Assert.Equal((230000, true, false, Day(2026, 12, due)), (awaited.AmountCents, awaited.OtherAccountHasIt, awaited.Late, awaited.Due));
        Assert.DoesNotContain(joint.Scheduled, d => d.Due.Equals(awaited.Due));
        Assert.Equal(270000 - 230000, (await scene.Api.GetSafeToSpendAsync(scene.Home.Alex.Id, Ct)).SafeCents);
    }

    [Fact]
    public async Task What_never_left_the_senders_account_stops_owing_like_anything_missed_and_can_be_skipped()
    {
        await using var scene = await ContributionAsync(fixture, Day(2026, 12, 11));
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 11), 230000, "Contribution");
        var alex = scene.Home.Alex.Id;

        // 14 days late today: this one and 11 January's. After 14 days it isn't counted.
        Assert.Equal(500000 - 460000, (await scene.Api.GetSafeToSpendAsync(alex, Ct)).SafeCents);
        var item = Assert.Single(await scene.Api.ListRecurringItemsAsync(ct: Ct));
        await scene.Api.SkipOccurrenceAsync(new() { Id = item.Id, Due = Day(2026, 12, 11) }, Ct);
        Assert.Equal(500000 - 230000, (await scene.Api.GetSafeToSpendAsync(alex, Ct)).SafeCents);
        await scene.Api.DeleteRecurringItemAsync(item.Id, Ct);

        await scene.ItemAsync("Contribution", RecurringKind.Transfer, scene.AlexEveryday, -230000, Day(2026, 12, 10), other: scene.Everyday);
        Assert.Equal(500000 - 230000, (await scene.Api.GetSafeToSpendAsync(alex, Ct)).SafeCents);
    }

    [Fact]
    public async Task What_arrived_can_be_chosen_by_hand()
    {
        await using var scene = await ContributionAsync(fixture, Day(2026, 12, 24));
        var arrived = await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 20), 150000, "Part of it");
        var wrongWay = await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 20), -100, "Wrong way");
        var item = Assert.Single(await scene.Api.ListRecurringItemsAsync(ct: Ct));

        var paid = await scene.Api.MatchOccurrenceAsync(new() { Id = item.Id, Due = Day(2026, 12, 24), TransactionId = arrived.Id }, Ct);

        Assert.Equal((OccurrenceState.Paid, arrived.Id, -150000L, false, true), (paid.State, paid.TransactionId, paid.ActualCents, paid.InAccount, paid.InOtherAccount));
        Assert.Empty((await scene.Api.GetSafeToSpendAsync(BudgetScene.Joint, Ct)).Awaited);
        await Assert.ThrowsAsync<Foyer.ApiValidationException>(() => scene.Api.MatchOccurrenceAsync(new() { Id = item.Id, Due = Day(2027, 1, 24), TransactionId = wrongWay.Id }, Ct));
    }

    [Fact]
    public async Task Late_income_is_not_offered_and_a_late_bill_still_owes()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var (alex, pay) = (scene.Home.Alex.Id, await scene.Home.AddCategoryAsync(CategoryKind.Income));
        await scene.Home.SpendAsync(scene.AlexEveryday, Day(2026, 11, 1), 90000);
        await scene.ItemAsync("Pay", RecurringKind.Income, scene.AlexEveryday, 250000, Day(2026, 12, 24), Frequency.Fortnightly, categoryId: pay.Id);
        await scene.ItemAsync("Rent", RecurringKind.Bill, scene.AlexEveryday, -50000, Day(2026, 12, 23), categoryId: (await scene.Home.AddCategoryAsync()).Id);

        var safe = await scene.Api.GetSafeToSpendAsync(alex, Ct);

        Assert.Equal((40000, Day(2027, 1, 7)), (safe.SafeCents, safe.NextPay));
        Assert.Equal(("Pay", 250000, true, false), Assert.Single(safe.Awaited) is var late ? (late.Name, late.AmountCents, late.Late, late.OtherAccountHasIt) : default);

        // It arrives 8% higher, so it isn't recognised: it is still counted once.
        await scene.Home.SpendAsync(scene.AlexEveryday, Day(2026, 12, 24), 270000, "Pay", pay.Id);
        Assert.Equal(90000 + 270000 - 50000, (await scene.Api.GetSafeToSpendAsync(alex, Ct)).SafeCents);
    }

    [Fact]
    public async Task Transfer_confirmed_to_another_account_pays_no_contribution()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var savings = await scene.Home.AddAsync(AccountKind.Savings);
        await scene.ItemAsync("Transfer out", RecurringKind.Transfer, scene.AlexEveryday, -50000, Day(2026, 12, 25), other: scene.Everyday);
        await scene.TransferAsync(scene.AlexEveryday, savings, Day(2026, 12, 25), 50000);

        // The same words and amount, but the money went to Alex's own savings. What is due today still counts, from tomorrow.
        var joint = await scene.Api.GetSafeToSpendAsync(BudgetScene.Joint, Ct);
        Assert.Equal((0, 50000, 0), (joint.Days[0].Cents, joint.Days[1].Cents, joint.Awaited.Count));
    }

    /// <summary>Saves an item's new amount as the form does when its date is left as it came.</summary>
    private static Task<RecurringItem> SetAmountAsync(BudgetScene scene, RecurringItem item, long cents, Date? from = null) => scene.Api.UpdateRecurringItemAsync(new()
    {
        Id = item.Id, Version = item.Version, Name = item.Name, Kind = item.Kind, AccountId = item.AccountId, OtherAccountId = item.OtherAccountId, CategoryId = item.CategoryId, AmountCents = cents,
        Frequency = item.Frequency, FirstDue = item.FirstDue, LastDue = item.LastDue, MatchText = item.MatchText, TimeZone = item.TimeZone, AmountFrom = from,
    }, Ct);

    [Fact]
    public async Task Correcting_a_pay_that_rose_recognises_the_one_that_came()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var pay = await scene.Home.AddCategoryAsync(CategoryKind.Income);
        var item = await scene.ItemAsync("Pay", RecurringKind.Income, scene.AlexEveryday, 250000, Day(2026, 12, 24), Frequency.Fortnightly, categoryId: pay.Id);
        await scene.Home.SpendAsync(scene.AlexEveryday, Day(2026, 12, 24), 270000, "Pay", pay.Id);
        var late = item.NextUnpaid;

        item = await SetAmountAsync(scene, item, 270000);

        var safe = await scene.Api.GetSafeToSpendAsync(scene.Home.Alex.Id, Ct);
        Assert.Equal((270000, 0), (safe.SafeCents, safe.Awaited.Count));
        Assert.Equal([(270000L, Day(2026, 12, 24))], item.Amounts.Select(a => (a.AmountCents, a.From)));
        Assert.Equal((Day(2026, 12, 24), Day(2027, 1, 7)), (late, item.NextUnpaid));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Bill_paid_early_stays_paid_when_its_price_rises(bool fromThePaidDate)
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var rent = await scene.Home.AddCategoryAsync();
        var item = await scene.ItemAsync("Rent", RecurringKind.Bill, scene.AlexEveryday, -50000, Day(2026, 11, 28), categoryId: rent.Id);
        await scene.Home.SpendAsync(scene.AlexEveryday, Day(2026, 11, 28), -50000, "Rent", rent.Id);
        await scene.Home.SpendAsync(scene.AlexEveryday, Day(2026, 12, 24), -50000, "Rent", rent.Id);
        // Brings the account to nothing.
        await scene.Home.SpendAsync(scene.AlexEveryday, Day(2026, 11, 1), 100000);

        item = await SetAmountAsync(scene, item, -56000, fromThePaidDate ? Day(2026, 12, 28) : null);

        // Only 28 January's is still to come.
        var safe = await scene.Api.GetSafeToSpendAsync(scene.Home.Alex.Id, Ct);
        Assert.Equal((-56000, Day(2027, 1, 28)), (safe.SafeCents, Assert.Single(safe.Scheduled).Due));
        Assert.Equal((-56000, Day(2027, 1, 28)), (item.AmountCents, item.NextUnpaid));
    }

    [Fact]
    public async Task It_says_how_old_the_accounts_are_and_what_was_missed()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var rent = (await scene.Home.AddCategoryAsync()).Id;
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 1), 500000);
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 7), -1000);
        await scene.ItemAsync("Rent", RecurringKind.Bill, scene.Everyday, -200000, Day(2026, 12, 10), categoryId: rent);
        // 36 days ago, and late but still counted.
        await scene.ItemAsync("Old", RecurringKind.Bill, scene.Everyday, -1000, Day(2026, 11, 19), categoryId: rent, last: Day(2026, 11, 19));
        await scene.ItemAsync("Late", RecurringKind.Bill, scene.Everyday, -1000, Day(2026, 12, 11), categoryId: rent, last: Day(2026, 12, 11));
        await scene.ItemAsync("Pay", RecurringKind.Income, scene.Everyday, 1000, Day(2026, 12, 9), categoryId: (await scene.Home.AddCategoryAsync(CategoryKind.Income)).Id, last: Day(2026, 12, 9));

        var safe = await scene.Api.GetSafeToSpendAsync(BudgetScene.Joint, Ct);

        Assert.Equal([(scene.Everyday.Id, Day(2026, 12, 7)), (scene.Card.Id, null)], safe.Accounts.OrderBy(a => a.LatestTransaction is null).Select(a => (a.AccountId, (Date?)a.LatestTransaction)));
        Assert.Equal(("Rent", Day(2026, 12, 10), -200000), Assert.Single(safe.Missed) is var missed ? (missed.Name, missed.Due, missed.AmountCents) : default);
        Assert.Equal(safe, (await scene.WeekAsync()).SafeToSpend);
        // Nobody else's budget is told.
        Assert.Empty((await scene.Api.GetSafeToSpendAsync(scene.Home.Alex.Id, Ct)).Missed);
    }

    [Fact]
    public async Task It_says_what_a_closed_account_leaves_out()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var rent = (await scene.Home.AddCategoryAsync()).Id;
        var closing = await scene.Home.AddAsync(scene.Home.NewJointAccount());
        await scene.ItemAsync("Rent", RecurringKind.Bill, closing, -200000, Day(2026, 12, 28), categoryId: rent);
        await scene.ItemAsync("Over", RecurringKind.Bill, closing, -200000, Day(2026, 12, 1), categoryId: rent, last: Day(2026, 12, 1));
        await scene.ItemAsync("Top up", RecurringKind.Transfer, scene.AlexEveryday, -5000, Day(2027, 1, 3), other: closing);
        Assert.Empty((await scene.Api.GetSafeToSpendAsync(BudgetScene.Joint, Ct)).OnClosedAccounts);

        await scene.Home.CloseAsync(closing);

        var safe = await scene.Api.GetSafeToSpendAsync(BudgetScene.Joint, Ct);
        Assert.Empty(safe.Scheduled);
        Assert.Equal([("Rent", Day(2026, 12, 28), -200000L), ("Top up", Day(2027, 1, 3), 5000L)], safe.OnClosedAccounts.Select(d => (d.Name, d.Due, d.AmountCents)));
        Assert.Equal(["Top up"], (await scene.Api.GetSafeToSpendAsync(scene.Home.Alex.Id, Ct)).OnClosedAccounts.Select(d => d.Name));
    }

    [Fact]
    public async Task Records_are_old_by_what_is_usual_for_the_account()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var (savings, closed) = (await scene.Home.AddAsync(scene.Home.NewJointAccount(AccountKind.Savings)), await scene.Home.AddAsync(scene.Home.NewJointAccount()));
        foreach (var day in new[] { 1, 4, 7 }) await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, day), 1000);
        await scene.Api.SetBudgetAccountAsync(new() { AccountId = savings.Id, InBudget = true }, Ct);
        // Once a month, so 24 days is nothing.
        foreach (var month in new[] { 10, 11, 12 }) await scene.Home.SpendAsync(savings, Day(2026, month, 1), 1000);
        await scene.Home.SpendAsync(scene.Card, Day(2026, 12, 20), -1000);
        await scene.Home.CloseAsync(closed);

        var accounts = (await scene.Api.GetSafeToSpendAsync(BudgetScene.Joint, Ct)).Accounts.ToDictionary(a => a.AccountId, a => a.RecordsOld);

        Assert.Equal((true, false, false), (accounts[scene.Everyday.Id], accounts[savings.Id], accounts[scene.Card.Id]));
        Assert.False(accounts.GetValueOrDefault(closed.Id));
    }

    [Theory]
    [InlineData(10000, 25000, null)]
    [InlineData(25000, 0, 75000L)]
    public async Task Short_by_counts_the_amounts_already_set(long now, long later, long? shortBy)
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var category = await scene.Home.AddCategoryAsync();
        // It starts this week, so it holds one week's amount. Five Mondays come before the bill.
        var envelope = await scene.Api.CreateEnvelopeAsync(new()
        {
            BudgetId = BudgetScene.Joint, Name = "Bills", Kind = EnvelopeKind.SetAside, WeeklyCents = now, StartWeek = Day(2026, 12, 21), CategoryIds = { category.Id },
        }, Ct);
        await scene.ItemAsync("Insurance", RecurringKind.Bill, scene.Everyday, -100000, Day(2027, 1, 29), Frequency.Yearly, categoryId: category.Id);
        await scene.Api.SetEnvelopeAmountAsync(new() { Id = envelope.Id, WeeklyCents = later, FromWeek = Day(2026, 12, 28) }, Ct);

        Assert.Equal(shortBy, Assert.Single((await scene.WeekAsync()).Envelopes).Shortfall?.Cents);
    }

    [Theory]
    [InlineData(EnvelopeKind.SetAside, false)]
    [InlineData(EnvelopeKind.SetAside, true)]
    [InlineData(EnvelopeKind.Spending, false)]
    public async Task Paid_bill_without_a_category_yet_comes_off_once(EnvelopeKind kind, bool split)
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 11, 1), 300000);
        // Full for the bill, with no weekly amount to muddle the sum.
        var (envelope, category) = await scene.EnvelopeAsync(0, kind: kind, opening: 215000);
        await scene.ItemAsync("Insurance", RecurringKind.Bill, scene.Everyday, -215000, Day(2026, 11, 20), Frequency.Yearly, categoryId: category.Id);
        var paid = await scene.Home.SpendAsync(scene.Everyday, Day(2026, 11, 20), -215000, "Insurance");

        // 3,000.00 less the 2,150.00 that went.
        var before = await scene.Api.GetSafeToSpendAsync(BudgetScene.Joint, Ct);
        Assert.Equal((85000, 0), (before.SafeCents, before.HeldCents));
        Assert.Equal(215000, Assert.Single((await scene.WeekAsync()).Envelopes).LeftCents);

        // Sorting it changes nothing here, whole or in parts; the envelope pays it then.
        if (split) await scene.Api.SplitTransactionAsync(new() { Id = paid.Id, Version = paid.Version, Parts = { new SplitPart { AmountCents = -200000, CategoryId = category.Id }, new SplitPart { AmountCents = -15000, CategoryId = category.Id } } }, Ct);
        else await scene.Api.CategoriseTransactionsAsync(new() { Ids = { paid.Id }, CategoryId = category.Id }, Ct);
        var after = await scene.Api.GetSafeToSpendAsync(BudgetScene.Joint, Ct);
        Assert.Equal((85000, 0), (after.SafeCents, after.HeldCents));
        Assert.Equal(0, Assert.Single((await scene.WeekAsync()).Envelopes).LeftCents);
    }

    [Fact]
    public async Task Pay_due_today_counts_from_tomorrow_until_it_arrives()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var pay = await scene.Home.AddCategoryAsync(CategoryKind.Income);
        await scene.Home.SpendAsync(scene.AlexEveryday, Day(2026, 11, 1), 50000);
        await scene.ItemAsync("Pay", RecurringKind.Income, scene.AlexEveryday, 250000, Day(2026, 12, 25), Frequency.Fortnightly, categoryId: pay.Id);
        await scene.ItemAsync("Rent", RecurringKind.Bill, scene.AlexEveryday, -200000, Day(2026, 12, 28), categoryId: (await scene.Home.AddCategoryAsync()).Id);

        // 500.00 is here today, 3,000.00 would be tomorrow and 1,000.00 once the rent is paid.
        var before = await scene.Api.GetSafeToSpendAsync(scene.Home.Alex.Id, Ct);
        Assert.Equal((50000, Day(2026, 12, 25), Day(2026, 12, 26), 0), (before.SafeCents, before.LowPointOn, before.NextPay, before.Awaited.Count));
        Assert.Equal([50000L, 300000L, 300000L, 100000L], before.Days.Take(4).Select(d => d.Cents));
        Assert.Equal((Day(2026, 12, 25), Day(2026, 12, 26)), (before.Scheduled[0].Due, before.Scheduled[0].CountedOn));

        await scene.Home.SpendAsync(scene.AlexEveryday, Day(2026, 12, 25), 250000, "Pay", pay.Id);

        var after = await scene.Api.GetSafeToSpendAsync(scene.Home.Alex.Id, Ct);
        Assert.Equal((100000, Day(2027, 1, 8)), (after.SafeCents, after.NextPay));
    }
}
