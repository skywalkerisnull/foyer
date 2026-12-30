using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;
using Date = Google.Type.Date;

namespace Prospera.IntegrationTests;

public class BudgetApiTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    private static (long, long, long, long, long) Figures(EnvelopeLine line) => (line.CarriedInCents, line.BudgetCents, line.SpentCents, line.MovedCents, line.LeftCents);

    private static (long, long, long, long, long) Total(BudgetPeriod period) =>
        (period.Envelopes.Sum(e => e.CarriedInCents), period.Envelopes.Sum(e => e.BudgetCents), period.Envelopes.Sum(e => e.SpentCents),
            period.Envelopes.Sum(e => e.MovedCents), period.Envelopes.Sum(e => e.LeftCents));

    /// <summary>In, out, in no envelope, unsorted, and income.</summary>
    private static (long, long, long, long, long) Others(BudgetPeriod period) =>
        (period.ContributionsInActualCents, period.ContributionsOutActualCents, period.NoEnvelopeCents, period.UnsortedCents, period.IncomeActualCents);

    private static async Task AssertFieldAsync(Task<HttpResponseMessage> call, string field)
    {
        var error = await call.AssertRefusedAsync(StatusCode.InvalidArgument);
        Assert.Equal([field], error.GetProperty("details")[0].GetProperty("fieldViolations").EnumerateArray().Select(v => v.GetProperty("field").GetString()));
    }

    [Fact]
    public async Task Card_purchase_counts_once_and_its_repayment_counts_nothing()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var (_, category) = await scene.EnvelopeAsync(28000);
        await scene.Home.SpendAsync(scene.Card, Day(2026, 12, 22), -8450, categoryId: category.Id);
        await scene.TransferAsync(scene.Everyday, scene.Card, Day(2026, 12, 24), 8450);

        foreach (var period in new[] { await scene.WeekAsync(), await scene.MonthAsync() })
        {
            Assert.Equal(8450, Assert.Single(period.Envelopes).SpentCents);
            Assert.Equal((0, 0, 0, 0, 0), Others(period));
        }

        Assert.Equal(-8450, Assert.Single(await scene.Api.ListBudgetLinesAsync(new() { BudgetId = BudgetScene.Joint }, TestContext.Current.CancellationToken)).AmountCents);
    }

    [Fact]
    public async Task A_card_repaid_from_a_personal_account_is_a_contribution()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        await scene.TransferAsync(scene.AlexEveryday, scene.Card, Day(2026, 12, 24), 8450);

        Assert.Equal((8450, 0, 0, 0, 0), Others(await scene.WeekAsync()));
        Assert.Equal((0, 8450, 0, 0, 0), Others(await scene.WeekAsync(scene.Home.Alex.Id)));
    }

    [Fact]
    public async Task Loan_repayment_counts_once_in_the_envelope_that_names_the_loan()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var request = scene.Home.NewJointAccount(AccountKind.Mortgage, -50000000);
        request.Source = BalanceSource.Transactions;
        var loan = await scene.Home.AddAsync(request);
        await scene.EnvelopeAsync(75000, kind: EnvelopeKind.SetAside, account: loan);
        await scene.TransferAsync(scene.Everyday, loan, Day(2026, 12, 22), 323600);
        var interest = await scene.Home.AddCategoryAsync();
        await scene.Home.SpendAsync(loan, Day(2026, 12, 22), -250000, "Interest", interest.Id);

        var week = await scene.WeekAsync();

        Assert.Equal(323600, Assert.Single(week.Envelopes).SpentCents);
        Assert.Equal((0, 0, 0, 0, 0), Others(week));
    }

    [Fact]
    public async Task Transfer_between_budgets_is_a_contribution()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        await scene.TransferAsync(scene.AlexEveryday, scene.Everyday, Day(2026, 12, 21), 230000);
        Assert.Equal((230000, 0, 0, 0, 0), Others(await scene.WeekAsync()));
        Assert.Equal((0, 230000, 0, 0, 0), Others(await scene.WeekAsync(scene.Home.Alex.Id)));

        await scene.TransferAsync(scene.Everyday, scene.AlexEveryday, Day(2026, 12, 23), 12000);

        Assert.Equal((218000, 0, 0, 0, 0), Others(await scene.WeekAsync()));
        Assert.Equal((0, 218000, 0, 0, 0), Others(await scene.WeekAsync(scene.Home.Alex.Id)));
        Assert.Equal((0, 0, 0, 0, 0), Others(await scene.WeekAsync(scene.Home.Sam.Id)));
    }

    [Fact]
    public async Task Transfer_between_two_people_is_out_of_one_and_into_the_other()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var request = scene.Home.NewAccount();
        request.Owners[0].PersonId = scene.Home.Sam.Id;
        await scene.TransferAsync(scene.AlexEveryday, await scene.Home.AddAsync(request), Day(2026, 12, 21), 5000);

        Assert.Equal((0, 5000, 0, 0, 0), Others(await scene.WeekAsync(scene.Home.Alex.Id)));
        Assert.Equal((5000, 0, 0, 0, 0), Others(await scene.WeekAsync(scene.Home.Sam.Id)));
        Assert.Equal((0, 0, 0, 0, 0), Others(await scene.WeekAsync()));
    }

    [Fact]
    public async Task Refund_reduces_spending()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var (envelope, category) = await scene.EnvelopeAsync(10000);
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 21), -15000, categoryId: category.Id);
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 22), 3000, categoryId: category.Id);

        // 7 weeks of 10000 carried in, less 12000 this week.
        Assert.Equal((70000, 10000, 12000, 0, 68000), Figures(Assert.Single((await scene.WeekAsync()).Envelopes)));
        Assert.Equal([3000, -15000], (await scene.Api.GetEnvelopeAsync(new() { Id = envelope.Id }, TestContext.Current.CancellationToken)).Lines.Select(l => l.AmountCents));
    }

    [Fact]
    public async Task Each_part_of_a_split_counts_in_its_own_envelope()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var ct = TestContext.Current.CancellationToken;
        var groceries = await scene.EnvelopeAsync(20000, name: "Groceries");
        var gifts = await scene.EnvelopeAsync(5000, name: "Gifts");
        var other = await scene.Home.AddCategoryAsync();
        var shop = await scene.Home.SpendAsync(scene.Card, Day(2026, 12, 22), -10000);
        await scene.Api.SplitTransactionAsync(new()
        {
            Id = shop.Id, Version = shop.Version,
            Parts =
            {
                new SplitPart { AmountCents = -6000, CategoryId = groceries.Category.Id },
                new SplitPart { AmountCents = -3000, CategoryId = gifts.Category.Id },
                new SplitPart { AmountCents = -1000, CategoryId = other.Id },
            },
        }, ct);

        var week = await scene.WeekAsync();

        Assert.Equal((6000, 3000), (week.Envelopes.Single(e => e.EnvelopeId == groceries.Envelope.Id).SpentCents, week.Envelopes.Single(e => e.EnvelopeId == gifts.Envelope.Id).SpentCents));
        Assert.Equal((0, 0, 1000, 0, 0), Others(week));
        Assert.Equal(0, week.UnsortedCount);
        var lines = await scene.Api.ListBudgetLinesAsync(new() { BudgetId = BudgetScene.Joint }, ct);
        Assert.Equal([-6000, -3000, -1000], lines.OrderBy(l => l.AmountCents).Select(l => l.AmountCents));
        Assert.All(lines, l => Assert.Equal(shop.Id, l.TransactionId));
    }

    [Fact]
    public async Task Uncategorised_is_unsorted()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 21), -15000);
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 22), 3000);

        var week = await scene.WeekAsync();

        Assert.Equal((0, 0, 0, 12000, 0), Others(week));
        Assert.Equal(2, week.UnsortedCount);
    }

    [Fact]
    public async Task Income_is_income_and_a_negative_amount_reduces_it()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var salary = await scene.Home.AddCategoryAsync(CategoryKind.Income);
        await scene.Home.SpendAsync(scene.AlexEveryday, Day(2026, 12, 21), 345077, categoryId: salary.Id);
        await scene.Home.SpendAsync(scene.AlexEveryday, Day(2026, 12, 22), -77, categoryId: salary.Id);

        Assert.Equal((0, 0, 0, 0, 345000), Others(await scene.WeekAsync(scene.Home.Alex.Id)));
        Assert.Equal((0, 0, 0, 0, 0), Others(await scene.WeekAsync()));
    }

    [Fact]
    public async Task Category_without_envelope_is_no_envelope()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        // Only the joint budget has an envelope for it.
        var (_, category) = await scene.EnvelopeAsync(100);
        await scene.Home.SpendAsync(scene.AlexEveryday, Day(2026, 12, 21), -15000, categoryId: category.Id);
        await scene.Home.SpendAsync(scene.AlexEveryday, Day(2026, 12, 21), 500, categoryId: category.Id);

        Assert.Equal((0, 0, 14500, 0, 0), Others(await scene.WeekAsync(scene.Home.Alex.Id)));
        Assert.Equal(0, Assert.Single((await scene.WeekAsync()).Envelopes).SpentCents);
    }

    [Fact]
    public async Task Transfer_to_savings_without_envelope_is_no_envelope()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var savings = await scene.Home.AddAsync(scene.Home.NewJointAccount(AccountKind.Savings));
        var super = await scene.Home.AddAsync(AccountKind.Super);
        await scene.TransferAsync(scene.Everyday, savings, Day(2026, 12, 21), 10000);
        await scene.TransferAsync(savings, scene.Everyday, Day(2026, 12, 22), 2500);
        var marked = await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 23), -700);
        await scene.Api.MarkTransferToAccountAsync(new() { TransactionId = marked.Id, AccountId = super.Id }, TestContext.Current.CancellationToken);

        Assert.Equal((0, 0, 8200, 0, 0), Others(await scene.WeekAsync()));

        // An envelope that names both accounts takes it over.
        var category = await scene.Home.AddCategoryAsync();
        await scene.Api.CreateEnvelopeAsync(new()
        {
            BudgetId = BudgetScene.Joint, Name = "Saving", Kind = EnvelopeKind.SetAside, StartWeek = Day(2026, 12, 21), CategoryIds = { category.Id }, AccountIds = { savings.Id, super.Id },
        }, TestContext.Current.CancellationToken);
        var week = await scene.WeekAsync();
        Assert.Equal((0, 0, 0, 0, 0), Others(week));
        Assert.Equal(8200, Assert.Single(week.Envelopes).SpentCents);
    }

    [Fact]
    public async Task Sole_owner_account_is_personal_and_shared_is_joint()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var card = await scene.Home.AddAsync(AccountKind.CreditCard);
        await scene.Home.AddAsync(AccountKind.Savings);
        await scene.Home.AddAsync(scene.Home.NewJointAccount(AccountKind.Offset));

        var budgets = await scene.Api.ListBudgetsAsync(TestContext.Current.CancellationToken);

        Assert.Equal([("Joint", ""), (scene.Home.Alex.DisplayName, scene.Home.Alex.Id), (scene.Home.Sam.DisplayName, scene.Home.Sam.Id)], budgets.Select(b => (b.Name, b.PersonId)));
        Assert.Equal(new[] { scene.Everyday.Id, scene.Card.Id }.Order(), budgets[0].AccountIds.Order());
        Assert.Equal(new[] { scene.AlexEveryday.Id, card.Id }.Order(), budgets[1].AccountIds.Order());
        Assert.Empty(budgets[2].AccountIds);

        // Selling half of it to Sam makes it joint, for all of its history.
        await scene.Home.SpendAsync(card, Day(2026, 12, 22), -100);
        Assert.Equal(0, (await scene.WeekAsync()).UnsortedCount);
        var edit = Edit(await scene.Home.AccountAsync(card.Id));
        edit.Owners.Clear();
        edit.Owners.Add([new() { PersonId = scene.Home.Alex.Id, BasisPoints = 9999 }, new() { PersonId = scene.Home.Sam.Id, BasisPoints = 1 }]);
        await scene.Home.PutAsync<Account>($"/prospera/v1/accounts/{card.Id}", edit);
        Assert.Equal((1, 100), ((await scene.WeekAsync()).UnsortedCount, (await scene.WeekAsync()).UnsortedCents));
    }

    [Fact]
    public async Task Savings_account_can_be_switched_in()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var ct = TestContext.Current.CancellationToken;
        var savings = await scene.Home.AddAsync(scene.Home.NewJointAccount(AccountKind.Savings));
        await scene.TransferAsync(scene.Everyday, savings, Day(2026, 12, 21), 10000);
        await scene.Home.SpendAsync(savings, Day(2026, 12, 22), -900);
        Assert.Equal((0, 0, 10000, 0, 0), Others(await scene.WeekAsync()));

        Assert.Equal(BudgetScene.Joint, await scene.Api.SetBudgetAccountAsync(new() { AccountId = savings.Id, InBudget = true }, ct));

        // Now the transfer is inside the budget, and what it spends counts.
        Assert.Equal((0, 0, 0, 900, 0), Others(await scene.WeekAsync()));
        Assert.Equal(("changed", "in_budget", "No", "Yes"), (await scene.Home.ChangesAsync(savings.Id))[0] is var c ? (c.Action, c.Fields[0].Field, c.Fields[0].OldValue, c.Fields[0].NewValue) : default);
        var super = await scene.Home.AddAsync(AccountKind.Super);
        await scene.Home.PutRawAsync($"/prospera/v1/budgets/accounts/{super.Id}", new SetBudgetAccountRequest { InBudget = true }).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await scene.Home.PutRawAsync($"/prospera/v1/budgets/accounts/{Guid.NewGuid()}", new SetBudgetAccountRequest { InBudget = true }).AssertRefusedAsync(StatusCode.NotFound);
    }

    [Fact]
    public async Task Switching_a_card_out_removes_its_spending()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var (_, category) = await scene.EnvelopeAsync(28000);
        await scene.Home.SpendAsync(scene.Card, Day(2026, 12, 22), -8450, categoryId: category.Id);
        await scene.TransferAsync(scene.Everyday, scene.Card, Day(2026, 12, 24), 8000);

        Assert.Equal("", await scene.Api.SetBudgetAccountAsync(new() { AccountId = scene.Card.Id, InBudget = false }, TestContext.Current.CancellationToken));

        // Its repayment leaves the budget instead.
        var week = await scene.WeekAsync();
        Assert.Equal((0, 0, 8000, 0, 0), Others(week));
        Assert.Equal(0, Assert.Single(week.Envelopes).SpentCents);
    }

    [Fact]
    public async Task A_closed_account_keeps_its_history()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var old = await scene.Home.AddAsync(scene.Home.NewJointAccount(opening: 500));
        await scene.Home.SpendAsync(old, Day(2026, 12, 22), -500);
        await scene.Home.CloseAsync(await scene.Home.AccountAsync(old.Id));

        Assert.Equal((0, 0, 0, 500, 0), Others(await scene.WeekAsync()));
        await scene.Home.PutRawAsync($"/prospera/v1/budgets/accounts/{old.Id}", new SetBudgetAccountRequest()).AssertRefusedAsync(StatusCode.FailedPrecondition);
    }

    [Fact]
    public async Task Category_in_two_envelopes_of_one_budget_is_refused()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var loan = await scene.Home.AddAsync(scene.Home.NewJointAccount(AccountKind.Savings));
        var (envelope, category) = await scene.EnvelopeAsync(28000, account: loan);
        CreateEnvelopeRequest Another() => new() { BudgetId = BudgetScene.Joint, Name = "Another", Kind = EnvelopeKind.Spending };

        var sameCategory = Another();
        sameCategory.CategoryIds.Add(category.Id);
        await AssertFieldAsync(scene.Home.PostRawAsync($"/prospera/v1/budgets/{BudgetScene.Joint}/envelopes", sameCategory), "category_ids");
        var sameAccount = Another();
        sameAccount.AccountIds.Add(loan.Id);
        await AssertFieldAsync(scene.Home.PostRawAsync($"/prospera/v1/budgets/{BudgetScene.Joint}/envelopes", sameAccount), "account_ids");
        var second = await scene.Api.CreateEnvelopeAsync(Another(), TestContext.Current.CancellationToken);
        await AssertFieldAsync(scene.Home.PutRawAsync($"/prospera/v1/envelopes/{second.Id}",
            new UpdateEnvelopeRequest { Version = second.Version, Name = "Another", Kind = EnvelopeKind.Spending, CategoryIds = { category.Id } }), "category_ids");

        // Another budget may have an envelope for it too.
        (sameCategory.BudgetId, sameCategory.StartWeek) = (scene.Home.Alex.Id, Day(2026, 11, 2));
        Assert.Equal([category.Id], (await scene.Api.CreateEnvelopeAsync(sameCategory, TestContext.Current.CancellationToken)).CategoryIds);
        // Once it is taken out of the first, the second can have it.
        await scene.Api.UpdateEnvelopeAsync(new() { Id = envelope.Id, Version = envelope.Version, Name = "First", Kind = EnvelopeKind.Spending }, TestContext.Current.CancellationToken);
        await scene.Api.UpdateEnvelopeAsync(new() { Id = second.Id, Version = second.Version, Name = "Another", Kind = EnvelopeKind.Spending, CategoryIds = { category.Id } }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Another_envelope_can_take_over_from_an_archived_one()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var ct = TestContext.Current.CancellationToken;
        var loan = await scene.Home.AddAsync(scene.Home.NewJointAccount(AccountKind.Savings));
        var (first, category) = await scene.EnvelopeAsync(1000, account: loan);
        await scene.Home.SpendAsync(scene.Card, Day(2026, 12, 9), -500, categoryId: category.Id);
        await scene.Home.SpendAsync(scene.Card, Day(2026, 12, 15), -700, categoryId: category.Id);
        await scene.TransferAsync(scene.Everyday, loan, Day(2026, 12, 13), 20);
        await scene.TransferAsync(scene.Everyday, loan, Day(2026, 12, 14), 30);
        first = await ArchiveAsync(first, Day(2026, 12, 14));
        // What nothing covers any more is suggested again.
        Assert.Equal([category.Id, ""], (await scene.Api.SuggestEnvelopesAsync(BudgetScene.Joint, ct)).Suggestions.Select(s => s.CategoryId).OrderDescending());
        CreateEnvelopeRequest From(int day) => new()
        {
            BudgetId = BudgetScene.Joint, Name = "Second", Kind = EnvelopeKind.Spending, StartWeek = Day(2026, 12, day), CategoryIds = { category.Id }, AccountIds = { loan.Id },
        };

        // The week of 7 December is still the first one's.
        await scene.Home.PostRawAsync($"/prospera/v1/budgets/{BudgetScene.Joint}/envelopes", From(7)).AssertRefusedAsync(StatusCode.InvalidArgument);
        var second = await scene.Api.CreateEnvelopeAsync(From(14), ct);

        Assert.Equal((520, 730), (await SpentAsync(first), await SpentAsync(second)));
        Assert.Empty((await scene.Api.SuggestEnvelopesAsync(BudgetScene.Joint, ct)).Suggestions);
        await scene.Home.PostRawAsync($"/prospera/v1/envelopes/{first.Id}:restore", new RestoreEnvelopeRequest { Version = first.Version }).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await scene.Home.PostRawAsync($"/prospera/v1/envelopes/{first.Id}:archive", new ArchiveEnvelopeRequest { Version = first.Version, FromWeek = Day(2026, 12, 21) }).AssertRefusedAsync(StatusCode.FailedPrecondition);
        first = await ArchiveAsync(first, Day(2026, 12, 7));

        // One that stops in the week it starts never runs, so it is in nobody's way.
        await ArchiveAsync(second, Day(2026, 12, 14));
        first = await scene.Api.RestoreEnvelopeAsync(new() { Id = first.Id, Version = first.Version }, ct);
        Assert.Equal(1250, await SpentAsync(first));

        Task<Envelope> ArchiveAsync(Envelope envelope, Date from) => scene.Api.ArchiveEnvelopeAsync(new() { Id = envelope.Id, Version = envelope.Version, FromWeek = from }, ct);
        async Task<long> SpentAsync(Envelope envelope) => (await scene.Api.GetEnvelopeAsync(new() { Id = envelope.Id, View = BudgetView.Month }, ct)).Figures.SpentCents;
    }

    [Fact]
    public async Task What_an_envelope_covers_is_checked()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var income = await scene.Home.AddCategoryAsync(CategoryKind.Income);
        var (envelope, category) = await scene.EnvelopeAsync(100);
        category = (await scene.Api.ListCategoriesAsync(ct: TestContext.Current.CancellationToken)).Single(c => c.Id == category.Id);
        Assert.True(category.InUse);
        await scene.Home.PostAsync<Category>($"/prospera/v1/categories/{category.Id}:archive", new ArchiveCategoryRequest { Version = category.Version });
        Task<HttpResponseMessage> AddAsync(Action<CreateEnvelopeRequest> change)
        {
            var request = new CreateEnvelopeRequest { Name = "x", Kind = EnvelopeKind.Spending };
            change(request);
            return scene.Home.PostRawAsync($"/prospera/v1/budgets/{BudgetScene.Joint}/envelopes", request);
        }

        await AssertFieldAsync(AddAsync(r => r.CategoryIds.Add(income.Id)), "category_ids");
        await AssertFieldAsync(AddAsync(r => r.CategoryIds.Add(category.Id)), "category_ids");
        await AssertFieldAsync(AddAsync(r => r.AccountIds.Add(scene.AlexEveryday.Id)), "account_ids");
        await AssertFieldAsync(AddAsync(r => r.AccountIds.Add(Guid.NewGuid().ToString())), "account_ids");
        await AssertFieldAsync(AddAsync(r => r.WeeklyCents = -1), "weekly_cents");
        await AssertFieldAsync(AddAsync(r => r.WeeklyCents = long.MaxValue), "weekly_cents");
        await AssertFieldAsync(AddAsync(r => r.OpeningCents = -1), "opening_cents");
        await AssertFieldAsync(AddAsync(r => r.StartWeek = Day(2026, 11, 1)), "start_week");
        await AssertFieldAsync(AddAsync(r => r.StartWeek = Day(2037, 1, 1)), "start_week");
        await AssertFieldAsync(AddAsync(r => r.Kind = EnvelopeKind.Unspecified), "kind");
        await AssertFieldAsync(AddAsync(r => r.Name = " "), "name");
        // An archived category stays where it is, and its spending still counts.
        await scene.Api.UpdateEnvelopeAsync(new() { Id = envelope.Id, Version = envelope.Version, Name = "Kept", Kind = EnvelopeKind.Spending, CategoryIds = { category.Id } }, TestContext.Current.CancellationToken);
    }

    /// <summary>The totals of the worked example, from docs/prospera/superpowers/plans/2026-12-26-budget-figures.py.</summary>
    [Fact]
    public async Task Week_and_month_agree()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        await scene.WorkedExampleAsync();

        var (week, month) = (await scene.WeekAsync(date: Day(2026, 12, 25)), await scene.MonthAsync(date: Day(2026, 12, 25)));

        Assert.Equal((Day(2026, 12, 21), Day(2026, 12, 27), Day(2026, 12, 25)), (week.From, week.To, week.AsAt));
        Assert.Equal((Day(2026, 12, 1), Day(2026, 12, 31), Day(2026, 12, 25)), (month.From, month.To, month.AsAt));
        Assert.Equal((220033, 57189, 37940, 0, 239282), Total(week));
        Assert.Equal((226404, 253266, 207710, 0, 271960), Total(month));
        Assert.Equal([(2745, 28000, 23680, -5000, 2065), (585, 9000, 14260, 5000, 325), (146703, 10189, 0, 0, 156892), (70000, 10000, 0, 0, 80000)], week.Envelopes.Select(Figures));
        Assert.Equal([(-1030, 124000, 99905, -5000, 18065), (4695, 39857, 44085, 5000, 5467), (181311, 45123, 63720, 0, 162714), (41428, 44286, 0, 0, 85714)], month.Envelopes.Select(Figures));

        // An earlier week is up to its own end, and shows what it was over by.
        var earlier = await scene.WeekAsync(date: Day(2026, 12, 9));
        Assert.Equal(((2780L, 9000L, 11875L, 0L, -95L), 95), (Figures(earlier.Envelopes[1]), earlier.Envelopes[1].OverCents));
        Assert.Equal(Day(2026, 12, 13), earlier.AsAt);
    }

    [Fact]
    public async Task An_envelope_shows_its_weeks_and_what_is_behind_them()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var eating = (await scene.WorkedExampleAsync())[1].Envelope;

        var month = await scene.Api.GetEnvelopeAsync(new() { Id = eating.Id, View = BudgetView.Month }, TestContext.Current.CancellationToken);
        var past = await scene.Api.GetEnvelopeAsync(new() { Id = eating.Id, View = BudgetView.Week, Date = Day(2026, 11, 14) }, TestContext.Current.CancellationToken);

        Assert.Equal((4695, 39857, 44085, 5000, 5467), Figures(month.Figures));
        Assert.Equal([325, 585, -95, 2780, 3410, 510, 350, 1750], month.Weeks.Select(w => w.Figures.LeftCents));
        Assert.Equal((Day(2026, 12, 21), Day(2026, 11, 2)), (month.Weeks[0].Week, month.Weeks[^1].Week));
        Assert.Equal(44085, -month.Lines.Sum(l => l.AmountCents));
        Assert.Equal((1750, 9000, 10400, 0, 350), Figures(past.Figures));
        Assert.Equal([-6000, -4400], past.Lines.Select(l => l.AmountCents));
        Assert.All(past.Lines, l => Assert.Equal((LineKind.Envelope, eating.Id, scene.Card.Id, "Corner store"), (l.Kind, l.EnvelopeId, l.AccountId, l.Description)));
        await scene.Home.Client.CallRawAsync(HttpMethod.Get, $"/prospera/v1/envelopes/{Guid.NewGuid()}").AssertRefusedAsync(StatusCode.NotFound);
    }

    [Fact]
    public async Task Recategorising_an_old_transaction_changes_later_carry()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var (_, category) = await scene.EnvelopeAsync(1000);
        var old = await scene.Home.SpendAsync(scene.Everyday, Day(2026, 11, 3), -400);
        Assert.Equal(7000, Assert.Single((await scene.WeekAsync()).Envelopes).CarriedInCents);

        await scene.Api.CategoriseTransactionsAsync(new() { Ids = { old.Id }, CategoryId = category.Id }, TestContext.Current.CancellationToken);

        Assert.Equal(6600, Assert.Single((await scene.WeekAsync()).Envelopes).CarriedInCents);
    }

    [Fact]
    public async Task Move_must_stay_in_one_budget()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var joint = (await scene.EnvelopeAsync(1000)).Envelope.Id;
        var personal = (await scene.EnvelopeAsync(1000, scene.Home.Alex.Id)).Envelope.Id;
        Task<HttpResponseMessage> MoveAsync(string from, string to, long cents = 100, Google.Type.Date? date = null) =>
            scene.Home.PostRawAsync($"/prospera/v1/budgets/{BudgetScene.Joint}/moves", new MoveMoneyRequest { FromEnvelopeId = from, ToEnvelopeId = to, AmountCents = cents, Date = date });

        await AssertFieldAsync(MoveAsync(joint, personal), "to_envelope_id");
        await AssertFieldAsync(MoveAsync(personal, joint), "from_envelope_id");
        await AssertFieldAsync(MoveAsync(joint, joint), "to_envelope_id");
        await AssertFieldAsync(MoveAsync("", ""), "to_envelope_id");
        await AssertFieldAsync(MoveAsync(joint, "", 0), "amount_cents");
        await AssertFieldAsync(MoveAsync(joint, "", -5), "amount_cents");
        await AssertFieldAsync(MoveAsync(joint, "", date: Day(2026, 12, 26)), "date");
        await AssertFieldAsync(MoveAsync(joint, "", date: Day(2026, 11, 1)), "date");
    }

    [Fact]
    public async Task One_sided_moves_and_taking_one_back()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var ct = TestContext.Current.CancellationToken;
        var envelope = (await scene.EnvelopeAsync(1000)).Envelope;
        await scene.Api.MoveMoneyAsync(new() { BudgetId = BudgetScene.Joint, ToEnvelopeId = envelope.Id, AmountCents = 300 }, ct);
        var early = await scene.Api.MoveMoneyAsync(new() { BudgetId = BudgetScene.Joint, FromEnvelopeId = envelope.Id, AmountCents = 50, Date = Day(2026, 12, 2) }, ct);

        Assert.Equal((6950, 1000, 0, 300, 8250), Figures(Assert.Single((await scene.WeekAsync()).Envelopes)));
        Assert.Equal([300, 50], (await scene.Api.ListMovesAsync(new() { BudgetId = BudgetScene.Joint }, ct)).Select(m => m.AmountCents));
        Assert.Equal(early, Assert.Single(await scene.Api.ListMovesAsync(new() { BudgetId = BudgetScene.Joint, From = Day(2026, 12, 1), To = Day(2026, 12, 2) }, ct)));

        await scene.Api.DeleteMoveAsync(early.Id, ct);
        Assert.Equal((7000, 1000, 0, 300, 8300), Figures(Assert.Single((await scene.WeekAsync()).Envelopes)));
        Assert.Equal(["deleted", "created"], (await scene.Home.ChangesAsync(early.Id)).Select(c => c.Action));
        await scene.Home.DeleteRawAsync($"/prospera/v1/moves/{early.Id}").AssertRefusedAsync(StatusCode.NotFound);
    }

    [Fact]
    public async Task Transactions_before_the_start_week_are_ignored()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var (_, category) = await scene.EnvelopeAsync(1000);
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 11, 1), -100000, categoryId: category.Id);
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 11, 2), -400, categoryId: category.Id);
        var budget = (await scene.Api.ListBudgetsAsync(TestContext.Current.CancellationToken))[0];
        Assert.Equal(6600, Assert.Single((await scene.WeekAsync()).Envelopes).CarriedInCents);
        Assert.Equal((0, 0, 0, 0, 0), Others(await scene.MonthAsync(date: Day(2026, 10, 5))));
        Assert.Empty((await scene.MonthAsync(date: Day(2026, 10, 5))).Envelopes);

        // A later start leaves out what came between, on both sides. Any day of the week names it.
        budget = await scene.Api.UpdateBudgetAsync(new() { Id = budget.Id, StartWeek = Day(2026, 12, 9), Version = budget.Version }, TestContext.Current.CancellationToken);
        Assert.Equal(Day(2026, 12, 7), budget.StartWeek);
        Assert.Equal(2000, Assert.Single((await scene.WeekAsync()).Envelopes).CarriedInCents);
    }

    [Fact]
    public async Task Spending_before_an_envelope_starts_or_after_it_stops_is_in_no_envelope()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var ct = TestContext.Current.CancellationToken;
        var category = await scene.Home.AddCategoryAsync();
        var envelope = await scene.Api.CreateEnvelopeAsync(new()
        {
            BudgetId = BudgetScene.Joint, Name = "Short", Kind = EnvelopeKind.Spending, WeeklyCents = 1000, OpeningCents = 50, StartWeek = Day(2026, 12, 7), CategoryIds = { category.Id },
        }, ct);
        foreach (var day in new[] { 6, 7, 20, 21 }) await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, day), -day, categoryId: category.Id);
        envelope = await scene.Api.ArchiveEnvelopeAsync(new() { Id = envelope.Id, Version = envelope.Version, FromWeek = Day(2026, 12, 23) }, ct);

        Assert.Equal((Day(2026, 12, 21), 0), (envelope.ArchivedFrom, envelope.WeeklyCents));
        var month = await scene.MonthAsync();
        // Two weeks of 1000 and 50 to start with, less 27 spent; what was left, 2023, goes out as it stops.
        Assert.Equal((50, 2000, 27, -2023, 0), Figures(Assert.Single(month.Envelopes)));
        Assert.Equal(6 + 21, month.NoEnvelopeCents);
        Assert.Empty((await scene.WeekAsync()).Envelopes);
        Assert.Empty(await scene.Api.ListEnvelopesAsync(BudgetScene.Joint, ct: ct));
        await scene.Home.PostRawAsync($"/prospera/v1/budgets/{BudgetScene.Joint}/moves", new MoveMoneyRequest { ToEnvelopeId = envelope.Id, AmountCents = 1 }).AssertRefusedAsync(StatusCode.InvalidArgument);

        envelope = await scene.Api.RestoreEnvelopeAsync(new() { Id = envelope.Id, Version = envelope.Version }, ct);
        Assert.Null(envelope.ArchivedFrom);
        Assert.Equal((2023, 1000, 21, 0, 3002), Figures(Assert.Single((await scene.WeekAsync()).Envelopes)));
        await AssertFieldAsync(scene.Home.PostRawAsync($"/prospera/v1/envelopes/{envelope.Id}:archive", new ArchiveEnvelopeRequest { Version = envelope.Version, FromWeek = Day(2026, 12, 6) }), "from_week");
    }

    [Fact]
    public async Task A_new_amount_leaves_earlier_weeks_alone()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var ct = TestContext.Current.CancellationToken;
        var envelope = (await scene.EnvelopeAsync(1000)).Envelope;

        envelope = (await scene.Api.SetEnvelopeAmountAsync(new() { Id = envelope.Id, WeeklyCents = 2000 }, ct)).Envelope;
        await scene.Api.SetEnvelopeAmountAsync(new() { Id = envelope.Id, WeeklyCents = 5000, FromWeek = Day(2027, 1, 6) }, ct);
        envelope = (await scene.Api.SetEnvelopeAmountAsync(new() { Id = envelope.Id, WeeklyCents = 3000, FromWeek = Day(2027, 1, 4) }, ct)).Envelope;

        Assert.Equal([(Day(2026, 11, 2), 1000), (Day(2026, 12, 21), 2000), (Day(2027, 1, 4), 3000)], envelope.Amounts.Select(a => (a.FromWeek, a.WeeklyCents)));
        Assert.Equal(2000, envelope.WeeklyCents);
        Assert.Equal((7000, 2000, 0, 0, 9000), Figures(Assert.Single((await scene.WeekAsync()).Envelopes)));
        // A week to come starts from what the ones before it will leave.
        Assert.Equal((11000, 3000, 0, 0, 14000), Figures(Assert.Single((await scene.WeekAsync(date: Day(2027, 1, 10))).Envelopes)));
        await AssertFieldAsync(scene.Home.PostRawAsync($"/prospera/v1/envelopes/{envelope.Id}:setAmount", new SetEnvelopeAmountRequest { WeeklyCents = 1, FromWeek = Day(2026, 11, 1) }), "from_week");
        await AssertFieldAsync(scene.Home.PostRawAsync($"/prospera/v1/envelopes/{envelope.Id}:setAmount", new SetEnvelopeAmountRequest { WeeklyCents = -1 }), "weekly_cents");
    }

    [Fact]
    public async Task Both_people_get_the_same_figures()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        await scene.WorkedExampleAsync();
        using var other = await fixture.ApiClientAsync(scene.Host, Prospera.Server.Auth.ProsperaRoles.Member, ProsperaFixture.NewSubject());
        await other.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { PersonId = scene.Home.Sam.Id });

        foreach (var budget in new[] { BudgetScene.Joint, scene.Home.Alex.Id })
        {
            Assert.Equal(await scene.WeekAsync(budget), await other.CallAsync<BudgetPeriod>(HttpMethod.Get, $"/prospera/v1/budgets/{budget}/period?view=BUDGET_VIEW_WEEK"));
        }
    }

    [Fact]
    public async Task Envelope_changes_are_recorded()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var ct = TestContext.Current.CancellationToken;
        var (envelope, category) = await scene.EnvelopeAsync(1000);
        UpdateEnvelopeRequest Rename(string name) => new() { Id = envelope.Id, Version = envelope.Version, Name = name, Kind = envelope.Kind, Position = envelope.Position, CategoryIds = { category.Id } };

        envelope = await scene.Api.UpdateEnvelopeAsync(Rename(envelope.Name), ct);
        var stale = Rename("Late");
        envelope = await scene.Api.UpdateEnvelopeAsync(Rename("Food"), ct);
        await scene.Home.PutRawAsync($"/prospera/v1/envelopes/{envelope.Id}", stale).AssertRefusedAsync(StatusCode.Aborted);
        await scene.Api.SetEnvelopeAmountAsync(new() { Id = envelope.Id, WeeklyCents = 1200 }, ct);
        await scene.Api.SetEnvelopeAmountAsync(new() { Id = envelope.Id, WeeklyCents = 1200 }, ct);
        envelope = await scene.Api.ArchiveEnvelopeAsync(new() { Id = envelope.Id, Version = envelope.Version }, ct);
        envelope = await scene.Api.RestoreEnvelopeAsync(new() { Id = envelope.Id, Version = envelope.Version }, ct);
        var moved = Rename(envelope.Name);
        moved.Position = 7;
        await scene.Api.UpdateEnvelopeAsync(moved, ct);

        var changes = await scene.Home.ChangesAsync(envelope.Id);
        Assert.Equal([("name", "Food", "Food"), ("position", "1", "7")], changes[0].Fields.Select(f => (f.Field, f.OldValue, f.NewValue)));
        changes = [.. changes.Skip(1)];
        Assert.Equal(["restored", "archived", "amount_set", "changed", "created"], changes.Select(c => c.Action));
        Assert.All(changes, c => Assert.Equal("envelope", c.RecordType));
        Assert.Contains(changes[2].Fields, f => (f.Field, f.OldValue, f.NewValue) == ("weekly_cents", "1000", "1200"));
        Assert.Equal(("start_week", "2026-12-21", "2026-11-02"), Assert.Single(await scene.Home.ChangesAsync(BudgetScene.Joint)).Fields[1] is var f ? (f.Field, f.OldValue, f.NewValue) : default);
    }

    [Fact]
    public async Task What_covers_only_changed_makes_the_old_version_stale()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var (envelope, _) = await scene.EnvelopeAsync(1000);
        var bare = new UpdateEnvelopeRequest { Id = envelope.Id, Version = envelope.Version, Name = envelope.Name, Kind = envelope.Kind, Position = envelope.Position };

        await scene.Api.UpdateEnvelopeAsync(bare, TestContext.Current.CancellationToken);

        await scene.Home.PutRawAsync($"/prospera/v1/envelopes/{envelope.Id}", bare).AssertRefusedAsync(StatusCode.Aborted);
    }

    [Fact]
    public async Task Budgets_are_made_once_however_many_ask()
    {
        await using var host = fixture.OnNewDatabase(BudgetScene.Today);
        using var home = await Household.CreateAsync(fixture, host);

        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => home.GetAsync<ListBudgetsResponse>("/prospera/v1/budgets")));

        Assert.All(answers, a => Assert.Equal(answers[0], a));
        Assert.All(answers[0].Budgets, b => Assert.Equal(Day(2026, 12, 21), b.StartWeek));
        // Someone added since gets one without the list being asked for.
        var late = await home.PostAsync<Person>("/prospera/v1/people", new CreatePersonRequest { DisplayName = "Late" });
        Assert.Empty((await home.GetAsync<BudgetPeriod>($"/prospera/v1/budgets/{late.Id}/period")).Envelopes);
        await home.Client.CallRawAsync(HttpMethod.Get, $"/prospera/v1/budgets/{Guid.NewGuid()}/period").AssertRefusedAsync(StatusCode.NotFound);
        // Their budget, and what was put in it, goes when they do.
        await home.PostAsync<Envelope>($"/prospera/v1/budgets/{late.Id}/envelopes", new CreateEnvelopeRequest { Name = "x", Kind = EnvelopeKind.Spending });
        await home.Client.CallAsync<DeletePersonResponse>(HttpMethod.Delete, $"/prospera/v1/people/{late.Id}");
        Assert.False(await fixture.WithDatabaseAsync(db => db.Envelopes.AnyAsync(TestContext.Current.CancellationToken), host));
    }

    [Fact]
    public async Task Dates_that_make_no_sense_are_refused()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        foreach (var date in new[] { "date.year=9999&date.month=12&date.day=31", "date.year=2026&date.month=2&date.day=30", "date.year=1&date.month=1&date.day=1" })
        {
            await AssertFieldAsync(scene.Home.Client.CallRawAsync(HttpMethod.Get, $"/prospera/v1/budgets/{BudgetScene.Joint}/period?{date}"), "date");
        }

        // A view there isn't never reaches the service: the REST side refuses it, without naming the field.
        await scene.Home.Client.CallRawAsync(HttpMethod.Get, $"/prospera/v1/budgets/{BudgetScene.Joint}/period?view=9").AssertRefusedAsync(StatusCode.InvalidArgument);
        // The largest amounts there can be still add up.
        await scene.EnvelopeAsync(10_000_000_000_000, opening: 10_000_000_000_000);
        Assert.Equal(90_000_000_000_000, Assert.Single((await scene.WeekAsync()).Envelopes).LeftCents);
    }

    [Fact]
    public async Task Occurrences_can_be_asked_for_by_budget()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var ct = TestContext.Current.CancellationToken;
        await scene.Api.CreateRecurringItemAsync(new()
        {
            Name = "Contribution", Kind = RecurringKind.Transfer, AccountId = scene.AlexEveryday.Id, OtherAccountId = scene.Everyday.Id, AmountCents = -230000,
            Frequency = Frequency.Fortnightly, FirstDue = Day(2026, 12, 31), MatchText = "joint",
        }, ct);
        async Task<int> CountAsync(string budgetId) => (await scene.Api.ListOccurrencesAsync(new() { From = Day(2026, 12, 25), To = Day(2027, 1, 14), BudgetId = budgetId }, ct)).Count;

        Assert.Equal((2, 2, 0), (await CountAsync(BudgetScene.Joint), await CountAsync(scene.Home.Alex.Id), await CountAsync(scene.Home.Sam.Id)));
    }

    [Fact]
    public async Task An_envelope_knows_what_its_bills_come_to()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var ct = TestContext.Current.CancellationToken;
        var (envelope, category) = await scene.EnvelopeAsync(1000, kind: EnvelopeKind.SetAside);
        foreach (var (cents, frequency) in new[] { (-52000, Frequency.Quarterly), (-8900, Frequency.Monthly), (-215000, Frequency.Yearly) })
        {
            await scene.Api.CreateRecurringItemAsync(new()
            {
                Name = "Bill", Kind = RecurringKind.Bill, AccountId = scene.Everyday.Id, CategoryId = category.Id, AmountCents = cents, Frequency = frequency, FirstDue = Day(2027, 1, 12), MatchText = "bill",
            }, ct);
        }

        Assert.Equal((envelope.Id, 10189), Assert.Single(await scene.Api.ListEnvelopesAsync(BudgetScene.Joint, ct: ct)) is var e ? (e.Id, e.BillsWeeklyCents) : default);
    }

    [Fact]
    public async Task A_month_shows_its_weeks()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        await scene.WorkedExampleAsync();

        var month = await scene.MonthAsync();

        // Groceries and Eating out. 1 to 6 December is 6 x 4000 + 7715, and 28 to 31 is 4 x 4000 + 5142.
        Assert.Equal(
            [(1, 6, 31715, 30550), (7, 13, 37000, 40335), (14, 20, 37000, 35165), (21, 27, 37000, 37940), (28, 31, 21142, 0)],
            month.Weeks.Select(w => (w.From.Day, w.To.Day, w.BudgetCents, w.SpentCents)));
        var spending = month.Envelopes.Where(e => e.Kind == EnvelopeKind.Spending).ToList();
        Assert.Equal((163857, 143990), (spending.Sum(e => e.BudgetCents), spending.Sum(e => e.SpentCents)));
        Assert.Empty((await scene.WeekAsync()).Weeks);
    }

    [Fact]
    public async Task Envelopes_are_suggested_from_what_was_spent()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var ct = TestContext.Current.CancellationToken;
        var (home, card) = (scene.Home, scene.Card);
        var savings = await home.AddAsync(home.NewJointAccount(AccountKind.Savings));
        var (groceries, rates, phone, refunded, archived, income) = (
            await home.AddCategoryAsync(), await home.AddCategoryAsync(), await home.AddCategoryAsync(), await home.AddCategoryAsync(), await home.AddCategoryAsync(),
            await home.AddCategoryAsync(CategoryKind.Income));
        var (_, covered) = await scene.EnvelopeAsync(1000);
        // The 13 weeks are 21 September to 20 December, though the budget starts on 2 November.
        for (var week = 0; week < 6; week++)
        {
            var day = new DateOnly(2026, 9, 21).AddDays(7 * week);
            await home.SpendAsync(card, Day(day.Year, day.Month, day.Day), -10000, categoryId: groceries.Id);
            await home.SpendAsync(card, Day(day.Year, day.Month, day.Day), -1300, categoryId: phone.Id);
        }

        await home.SpendAsync(card, Day(2026, 12, 20), 500, categoryId: groceries.Id);
        await home.SpendAsync(card, Day(2026, 12, 3), -52000, categoryId: rates.Id);
        await scene.TransferAsync(scene.Everyday, savings, Day(2026, 10, 1), 130000);
        await scene.Api.CreateRecurringItemAsync(new()
        {
            Name = "Phone", Kind = RecurringKind.Bill, AccountId = card.Id, CategoryId = phone.Id, AmountCents = -1300, Frequency = Frequency.Weekly, FirstDue = Day(2026, 12, 28), MatchText = "phone",
        }, ct);
        // None of these: just outside the weeks, covered already, came back, archived, not spending, not sorted, or inside the budget.
        await home.SpendAsync(card, Day(2026, 9, 20), -99900, categoryId: groceries.Id);
        await home.SpendAsync(card, Day(2026, 12, 21), -99900, categoryId: groceries.Id);
        await home.SpendAsync(card, Day(2026, 12, 1), -99900, categoryId: covered.Id);
        await home.SpendAsync(card, Day(2026, 12, 1), -700, categoryId: refunded.Id);
        await home.SpendAsync(card, Day(2026, 12, 2), 700, categoryId: refunded.Id);
        await home.SpendAsync(card, Day(2026, 12, 1), -99900, categoryId: archived.Id);
        await scene.Api.ArchiveCategoryAsync(new() { Id = archived.Id, Version = archived.Version }, ct);
        await home.SpendAsync(scene.Everyday, Day(2026, 12, 1), 99900, categoryId: income.Id);
        await home.SpendAsync(card, Day(2026, 12, 1), -99900);
        await scene.TransferAsync(scene.Everyday, card, Day(2026, 12, 1), 99900);
        await scene.TransferAsync(scene.Everyday, scene.AlexEveryday, Day(2026, 12, 1), 99900);

        var found = await scene.Api.SuggestEnvelopesAsync(BudgetScene.Joint, ct);

        Assert.Equal((Day(2026, 9, 21), Day(2026, 12, 20)), (found.From, found.To));
        Assert.Equal(
            [
                // 130000 / 13; 59500 / 13 is 4576.9, up to the next dollar; 52000 / 13; 7800 / 13.
                ("", savings.Id, EnvelopeKind.SetAside, 10000, 130000, 1),
                (groceries.Id, "", EnvelopeKind.Spending, 4600, 59500, 7),
                (rates.Id, "", EnvelopeKind.SetAside, 4000, 52000, 1),
                (phone.Id, "", EnvelopeKind.SetAside, 600, 7800, 6),
            ],
            found.Suggestions.Select(s => (s.CategoryId, s.AccountId, s.Kind, s.WeeklyCents, s.SpentCents, s.TransactionCount)));
    }

    [Fact]
    public async Task Suggestions_divide_by_the_weeks_there_are()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var ct = TestContext.Current.CancellationToken;
        var category = await scene.Home.AddCategoryAsync();
        await scene.Home.SpendAsync(scene.AlexEveryday, Day(2026, 12, 21), -5000, categoryId: category.Id);
        Assert.Equal(new SuggestEnvelopesResponse(), await scene.Api.SuggestEnvelopesAsync(scene.Home.Alex.Id, ct));

        // The first transaction is on a Wednesday, so the weeks are those of 7 and 14 December.
        await scene.Home.SpendAsync(scene.AlexEveryday, Day(2026, 12, 9), -3000, categoryId: category.Id);

        var found = await scene.Api.SuggestEnvelopesAsync(scene.Home.Alex.Id, ct);

        Assert.Equal((Day(2026, 12, 7), Day(2026, 12, 20)), (found.From, found.To));
        Assert.Equal((1500, EnvelopeKind.Spending), Assert.Single(found.Suggestions) is var s ? (s.WeeklyCents, s.Kind) : default);
        Assert.Empty((await scene.Api.SuggestEnvelopesAsync(BudgetScene.Joint, ct)).Suggestions);
    }
}
