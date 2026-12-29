using System.Net;
using Grpc.Core;
using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;
using Date = Google.Type.Date;

namespace Prospera.IntegrationTests;

/// <summary>Money flow through the API and on its page, on Friday 25 December 2026. Each test has a database of its own.</summary>
public sealed class FlowTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>, IAsyncLifetime
{
    private ProsperaFactory host = null!;
    private Household home = null!;
    private HttpClient browser = null!;
    private Dictionary<string, Category> categories = [];
    private Account everyday = null!, holding = null!, loan = null!;

    public async ValueTask InitializeAsync()
    {
        host = fixture.OnNewDatabase(new(2026, 12, 25));
        var subject = ProsperaFixture.NewSubject();
        home = await CreateAsync(fixture, host, subject);
        browser = await ProsperaFixture.PageClientAsync(host, subject);
        categories = (await home.GetAsync<ListCategoriesResponse>("/prospera/v1/categories")).Categories.ToDictionary(c => c.Name);
        everyday = await AddAsync("Joint everyday", AccountKind.Transaction, 4_100_00);
        holding = await AddAsync("Loan holding", AccountKind.Savings, 50_00);
        loan = await AddAsync("Home loan", AccountKind.Mortgage, -500_000_00);
    }

    public async ValueTask DisposeAsync()
    {
        home?.Dispose();
        browser?.Dispose();
        await host.DisposeAsync();
    }

    [Fact]
    public async Task A_month_shows_each_step_from_the_pay_to_the_loan()
    {
        await SpendAsync(everyday, 15, 6_003_34, "Employer pay", "Salary");
        await TransferAsync(everyday, 28, holding, 28, 3_300_00);
        await TransferAsync(holding, 29, loan, 29, 3_300_00);
        await SpendAsync(loan, 1, -2_050_11, "INTEREST CHARGED");
        await SpendAsync(loan, 2, -10_00, "ACCOUNT FEE");
        await SpendAsync(everyday, 20, -80_00, "Corner store");

        var flow = await FlowAsync("?date.year=2026&date.month=11&date.day=9");

        Assert.Equal((FlowPeriod.Month, Day(2026, 11, 1), Day(2026, 11, 30), false), (flow.Period, flow.From, flow.To, flow.Ongoing));
        Assert.Equal((Day(2026, 10, 31), Day(2026, 12, 1)), (flow.Earlier, flow.Later));
        Assert.Equal(
            [("Joint everyday", 4_100_00, 6_003_34, 3_380_00, 0, 6_723_34), ("Loan holding", 50_00, 3_300_00, 3_300_00, 0, 50_00), ("Home loan", -500_000_00, 3_300_00, 10_00, 2_050_11, -498_760_11)],
            flow.Accounts.Select(a => (a.Name, a.StartedCents, a.InCents, a.OutCents, a.ChargedCents, a.EndedCents)));
        // As the accounts themselves have it: nothing has moved since.
        Assert.Equal((await home.AccountAsync(loan.Id)).BalanceCents, flow.Accounts[2].EndedCents);
        var step = flow.Movements.Single(m => m.From.AccountId == holding.Id);
        Assert.Equal((FlowEndKind.Account, loan.Id, 3_300_00, 1), (step.To.Kind, step.To.AccountId, step.AmountCents, step.Count));
        Assert.Equal(categories["Salary"].Id, flow.Movements.Single(m => m.From.Kind == FlowEndKind.Income).CategoryId);

        var page = await PageAsync("/prospera/flow?date=2026-11-09");
        Assert.Contains("November 2026", page);
        Assert.Contains("<title>Joint everyday to Loan holding: $3,300.00, 1 transfer, 28 Nov</title>", page);
        Assert.Contains($"href=\"#flow-{holding.Id}-sums\"", page);
        Assert.Contains($"id=\"flow-{holding.Id}-sums\"", page);
        Assert.Contains("Interest charged inside it", page);
    }

    [Fact]
    public async Task The_planned_route_is_beside_what_happened_and_says_what_was_not_seen()
    {
        await ItemAsync("Employer", RecurringKind.Income, everyday, 6_000_00, 10, category: "Salary");
        await ItemAsync("Loan money", RecurringKind.Transfer, everyday, -3_300_00, 12, holding);
        await ItemAsync("Loan top-up", RecurringKind.Transfer, everyday, -650_00, 21, holding);
        await ItemAsync("Home loan", RecurringKind.Transfer, holding, -3_300_00, 29, loan);
        await home.SpendAsync(everyday, Day(2026, 12, 10), 6_000_00, "Employer", categories["Salary"].Id);
        await home.SpendAsync(everyday, Day(2026, 12, 12), -3_300_00, "Loan money");
        await home.SpendAsync(holding, Day(2026, 12, 12), 3_300_00, "Loan money");

        Assert.Null((await FlowAsync("")).Planned);
        var planned = (await FlowAsync("?include_planned=true")).Planned;

        Assert.Equal(Day(2026, 12, 31), planned.To);
        Assert.Equal([("Salary", "Joint everyday", 6_000_00), ("Joint everyday", "Loan holding", 3_950_00), ("Loan holding", "Home loan", 3_300_00)], planned.Movements.Select(m => (m.Movement.From.Name, m.Movement.To.Name, m.Movement.AmountCents)));
        Assert.Equal([OccurrenceState.Paid, OccurrenceState.Late], planned.Movements[1].Dues.Select(d => d.State));
        Assert.Equal(OccurrenceState.Due, Assert.Single(planned.Movements[2].Dues).State);

        var page = await PageAsync("/prospera/flow?period=month&view=planned");
        Assert.Contains("4 payments were planned: 2 seen, 1 not seen and 1 still to come.", page);
        Assert.Contains("Joint everyday to Loan holding. Planned $650.00<", page);
        Assert.Contains("Not seen, 4 days late", page);
        Assert.Contains("<title>Joint everyday to Loan holding: Planned $3,950.00, 2 transfers, 12 Dec to 21 Dec. 1 of 2 not seen</title>", page);
        Assert.Contains("An estimate from your own figures and the assumptions shown.", page);
        // What happened is what the page opens with.
        Assert.DoesNotContain("Not seen", await PageAsync("/prospera/flow?period=month"));
    }

    private Task<RecurringItem> ItemAsync(string name, RecurringKind kind, Account account, long cents, int day, Account? other = null, string? category = null) => home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
    {
        Name = name, Kind = kind, AccountId = account.Id, OtherAccountId = other?.Id ?? "", CategoryId = category is null ? "" : categories[category].Id, AmountCents = cents, Frequency = Frequency.Monthly, FirstDue = Day(2026, 12, day), MatchText = name.ToUpperInvariant(),
    });

    [Fact]
    public async Task A_pay_cycle_goes_by_when_pays_arrived_even_before_the_item_was_first_due()
    {
        var pay = await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Alex's pay", Kind = RecurringKind.Income, AccountId = everyday.Id, CategoryId = categories["Salary"].Id, AmountCents = 3_000_00, Frequency = Frequency.Fortnightly,
            FirstDue = Day(2026, 12, 31), MatchText = "EMPLOYER PAY",
        });
        foreach (var (month, day) in new[] { (11, 19), (12, 4), (12, 17) }) await home.SpendAsync(everyday, Day(2026, month, day), 3_000_00, "Employer pay", categories["Salary"].Id);
        await home.SpendAsync(everyday, Day(2026, 12, 9), 3_000_00, "A gift");

        var cycle = await FlowAsync("?period=FLOW_PERIOD_PAY_CYCLE&date.year=2026&date.month=12&date.day=10");
        Assert.Equal((FlowPeriod.PayCycle, pay.Id, Day(2026, 12, 4), Day(2026, 12, 16), false), (cycle.Period, cycle.PayItemId, cycle.From, cycle.To, cycle.Ongoing));
        Assert.Equal((Day(2026, 12, 3), Day(2026, 12, 17)), (cycle.Earlier, cycle.Later));
        var now = await FlowAsync($"?period=FLOW_PERIOD_PAY_CYCLE&payItemId={pay.Id}");
        Assert.Equal((Day(2026, 12, 17), Day(2026, 12, 25), true, null), (now.From, now.To, now.Ongoing, now.Later));

        // Before any pay it is the month, and the page says why.
        Assert.Equal(FlowPeriod.Month, (await FlowAsync("?period=FLOW_PERIOD_PAY_CYCLE&date.year=2026&date.month=11&date.day=1")).Period);
        Assert.Contains("No pay from that income had arrived by then", await PageAsync($"/prospera/flow?pay={pay.Id}&date=2026-11-01"));
        Assert.Contains("17 Dec 2026 to today", await PageAsync($"/prospera/flow?pay={pay.Id}"));
    }

    [Fact]
    public async Task What_looks_like_a_transfer_is_counted_once_and_leads_to_where_it_is_linked()
    {
        await SpendAsync(everyday, 30, -400_00, "To holding");
        await home.SpendAsync(holding, Day(2026, 12, 2), 400_00, "From joint");
        // Two the same: any can go with either, and they are two transfers all the same.
        foreach (var day in new[] { 10, 11 })
        {
            await SpendAsync(everyday, day, -200_00, "Extra");
            await SpendAsync(holding, day, 200_00, "Extra");
        }

        var flow = await FlowAsync("?date.year=2026&date.month=11&date.day=9");

        Assert.Equal((3, 800_00), (flow.UnlinkedCount, flow.UnlinkedCents));
        Assert.All(flow.Movements, m => Assert.Contains(FlowEndKind.NotSorted, new[] { m.From.Kind, m.To.Kind }));
        var page = await PageAsync("/prospera/flow?date=2026-11-09");
        Assert.Contains("3 movements look like transfers between your accounts and aren't linked ($800.00)", Pages.Words(page));
        Assert.Contains("href=\"/prospera/transfers\"", page);
        // Neither side is claimed as money in from outside.
        Assert.Contains("$0.00 came in from outside and $0.00 went out. Not sorted yet: $400.00 in and $800.00 out.", Pages.Words(page));

        await home.PostAsync<LinkUnambiguousTransfersResponse>("/prospera/v1/transfers:linkUnambiguous", new LinkUnambiguousTransfersRequest());
        flow = await FlowAsync("?date.year=2026&date.month=11&date.day=9");
        Assert.Equal((2, 400_00), (flow.UnlinkedCount, flow.UnlinkedCents));
        Assert.Equal(400_00, flow.Movements.Single(m => m.To.Kind == FlowEndKind.OnItsWay && m.To.AccountId == holding.Id).AmountCents);
    }

    /// <summary>Two people with a card each and one between them that the joint account pays, once a month for several purchases.</summary>
    [Fact]
    public async Task What_is_bought_on_a_card_is_spent_once_and_paying_the_card_is_a_transfer()
    {
        var (alexEveryday, samEveryday) = (await AddAsync("Alex everyday", AccountKind.Transaction, 0, home.Alex), await AddAsync("Sam everyday", AccountKind.Transaction, 0, home.Sam));
        var (alexCard, samCard, jointCard) = (await AddAsync("Alex card", AccountKind.CreditCard, 0, home.Alex), await AddAsync("Sam card", AccountKind.CreditCard, 0, home.Sam), await AddAsync("Joint card", AccountKind.CreditCard, 0));
        foreach (var budget in (await home.GetAsync<ListBudgetsResponse>("/prospera/v1/budgets")).Budgets)
            await home.PutAsync<Budget>($"/prospera/v1/budgets/{budget.Id}", new UpdateBudgetRequest { StartWeek = Day(2026, 11, 2), Version = budget.Version });
        await SpendAsync(alexEveryday, 5, 3_000_00, "Employer", "Salary");
        await SpendAsync(samEveryday, 6, 4_000_00, "Another employer", "Salary");
        await TransferAsync(alexEveryday, 9, everyday, 9, 1_500_00);
        await TransferAsync(samEveryday, 9, everyday, 9, 1_500_00);
        await SpendAsync(jointCard, 10, -120_00, "Corner grocer", "Groceries");
        await SpendAsync(jointCard, 12, -80_00, "Fuel stop", "Fuel");
        await SpendAsync(jointCard, 15, -45_50, "Noodle bar", "Eating out");
        await SpendAsync(alexCard, 16, -60_00, "Shirts", "Clothing");
        await SpendAsync(samCard, 17, -35_00, "Yarn", "Hobbies");
        await TransferAsync(everyday, 27, jointCard, 27, 245_50);
        await TransferAsync(alexEveryday, 28, alexCard, 28, 60_00);

        var flow = await FlowAsync("?date.year=2026&date.month=11&date.day=9");

        // 120.00 + 80.00 + 45.50 on the joint card, and 60.00 and 35.00 on their own. No payment is in it.
        Assert.Equal(340_50, flow.Movements.Where(m => m.To.Kind == FlowEndKind.Spending).Sum(m => m.AmountCents));
        Assert.DoesNotContain(flow.Movements, m => m.To.Kind == FlowEndKind.Spending && m.From.AccountId == everyday.Id);
        var payment = flow.Movements.Single(m => m.To.AccountId == jointCard.Id);
        Assert.Equal((FlowEndKind.Account, everyday.Id, 245_50, 1), (payment.From.Kind, payment.From.AccountId, payment.AmountCents, payment.Count));
        var card = flow.Accounts.Single(a => a.AccountId == jointCard.Id);
        Assert.Equal((0, 245_50, 245_50, 0), (card.StartedCents, card.InCents, card.OutCents, card.EndedCents));
        var joint = await home.GetAsync<BudgetPeriod>($"/prospera/v1/budgets/{Prospera.Server.Data.BudgetEntity.JointId}/period?view=BUDGET_VIEW_MONTH&date.year=2026&date.month=11&date.day=9");
        Assert.Equal((245_50, 3_000_00), (joint.NoEnvelopeCents, joint.ContributionsInActualCents));

        var page = await PageAsync("/prospera/flow?date=2026-11-09");
        Assert.Contains("$7,000.00 came in from outside and $340.50 went out.", Pages.Words(page));
        Assert.Contains("<title>Joint everyday to Joint card: $245.50, 1 card payment, 27 Nov</title>", page);
        Assert.Contains("Paying the card only moves money between your accounts.", page);
        Assert.Contains("Bought on the card", page);
        Assert.Contains("Paid to the card", page);

        // From the joint account: only what it paid for, through the card between them.
        var followed = (await FlowAsync($"?date.year=2026&date.month=11&date.day=9&accountId={everyday.Id}")).Followed;
        Assert.True(new HashSet<string>([everyday.Id, jointCard.Id]).SetEquals(followed.AccountIds));
        Assert.Equal((245_50, 0, false), (followed.Cards.Single().PaidCents, followed.Cards.Single().MatchedCents, followed.Cards.Single().Exact));
        Assert.Equal(245_50, followed.Movements.Where(m => m.From.AccountId == jointCard.Id && m.To.Kind == FlowEndKind.Spending).Sum(m => m.AmountCents));
        page = await PageAsync($"/prospera/flow?date=2026-11-09&account={everyday.Id}");
        Assert.Contains("$3,000.00 came into Joint everyday and $245.50 left it.", Pages.Words(page));
        Assert.Contains("This is everything the card bought in November 2026, whoever paid for it.", page);
        Assert.DoesNotContain("Alex card", page[page.IndexOf("flow-heading", StringComparison.Ordinal)..]);

        // A payment that is said to be for some of them leads to those.
        var row = (await home.TransactionsAsync(jointCard)).Single(t => t.AmountCents == 245_50);
        await fixture.WithDatabaseAsync(async db =>
        {
            var on = db.Transactions.Where(t => t.AccountId == Guid.Parse(jointCard.Id)).ToList();
            on.Single(t => t.AmountCents > 0).Settling = Prospera.Server.Data.Settling.Person;
            foreach (var bought in on.Where(t => t.AmountCents < -50_00)) bought.SettledBy = Guid.Parse(row.Id);
            return await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }, host);
        followed = (await FlowAsync($"?date.year=2026&date.month=11&date.day=9&accountId={everyday.Id}")).Followed;
        Assert.Equal((200_00, true), (followed.Cards.Single().MatchedCents, followed.Cards.Single().Exact));
        Assert.Equal(45_50, followed.Movements.Single(m => m.To.Kind == FlowEndKind.NotMatched).AmountCents);
        Assert.Contains("Nobody has said what the other $45.50 was for.", await PageAsync($"/prospera/flow?date=2026-11-09&account={everyday.Id}"));
    }

    [Fact]
    public async Task What_cant_be_asked_is_refused_and_an_odd_address_shows_a_month()
    {
        await home.Client.CallRawAsync(HttpMethod.Get, "/prospera/v1/flow?period=9").AssertRefusedAsync(StatusCode.InvalidArgument);
        await home.Client.CallRawAsync(HttpMethod.Get, $"/prospera/v1/flow?period=FLOW_PERIOD_PAY_CYCLE&payItemId={Guid.NewGuid()}").AssertRefusedAsync(StatusCode.NotFound);
        await home.Client.CallRawAsync(HttpMethod.Get, $"/prospera/v1/flow?accountId={Guid.NewGuid()}").AssertRefusedAsync(StatusCode.NotFound);
        Assert.Contains("21 Nov to 25 Dec", await PageAsync("/prospera/flow?period=nonsense&pay=nonsense&date=nonsense&day=nonsense&account=nonsense"));
        Assert.Contains("December 2026, so far", await PageAsync("/prospera/flow?period=month"));
        Assert.Contains("Nothing moved through your accounts", await PageAsync("/prospera/flow?date=2030-01-01"));
    }

    [Fact]
    public async Task A_day_of_the_month_is_refused_where_no_month_to_a_date_ends_on_it()
    {
        var api = new Prospera.Server.Web.ProsperaApiClient(home.Client);
        foreach (var (period, date, day) in new[] { (FlowPeriod.MonthToDate, 28, 32), (FlowPeriod.MonthToDate, 28, -1), (FlowPeriod.MonthToDate, 27, 31), (FlowPeriod.FiveWeeks, 25, 25), (FlowPeriod.Month, 25, 25) })
        {
            var refused = await Assert.ThrowsAsync<Foyer.ApiValidationException>(() => api.GetFlowAsync(new() { Period = period, Date = Day(2026, 2, date), DayOfMonth = day }, TestContext.Current.CancellationToken));
            Assert.Equal("day_of_month", Assert.Single(refused.Fields).Key);
        }

        Assert.Equal(Day(2026, 3, 31), (await api.GetFlowAsync(new() { Period = FlowPeriod.MonthToDate, Date = Day(2026, 2, 28), DayOfMonth = 31 }, TestContext.Current.CancellationToken)).Later);
    }

    [Fact]
    public async Task A_time_that_ends_today_has_what_moved_on_its_days_and_steps_by_its_own_length()
    {
        await home.SpendAsync(everyday, Day(2026, 10, 16), -7_00, "Corner store", categories["Groceries"].Id); // a day before the time before
        await home.SpendAsync(everyday, Day(2026, 10, 17), -20_00, "Corner store", categories["Groceries"].Id);
        await home.SpendAsync(everyday, Day(2026, 11, 20), -30_00, "Corner store", categories["Groceries"].Id);
        await home.SpendAsync(everyday, Day(2026, 11, 21), -80_00, "Corner store", categories["Groceries"].Id);
        await home.SpendAsync(everyday, Day(2026, 12, 25), -5_00, "Corner store", categories["Groceries"].Id);

        var flow = await FlowAsync("?period=FLOW_PERIOD_FIVE_WEEKS");
        Assert.Equal((FlowPeriod.FiveWeeks, Day(2026, 11, 21), Day(2026, 12, 25), true), (flow.Period, flow.From, flow.To, flow.Ongoing));
        Assert.Equal((Day(2026, 10, 17), Day(2026, 11, 20), null), (flow.EarlierFrom, flow.Earlier, flow.Later));
        Assert.Equal(85_00, flow.Movements.Single(m => m.To.Kind == FlowEndKind.Spending).AmountCents);
        // One that is still to come is the one that ends today.
        Assert.Equal(flow, await FlowAsync("?period=FLOW_PERIOD_FIVE_WEEKS&date.year=2027&date.month=6&date.day=1"));

        var page = Pages.Words(await PageAsync("/prospera/flow"));
        Assert.Contains("21 Nov to 25 Dec, Last 5 weeks", page);
        var html = await PageAsync("/prospera/flow");
        Assert.Contains("href=\"/prospera/flow?period=5-weeks&date=2026-11-20\"", html);
        Assert.Contains("href=\"/prospera/flow?period=5-weeks&date=2026-12-25&view=categories\"", html);
        html = await PageAsync("/prospera/flow?period=5-weeks&date=2026-11-20");
        Assert.Contains("17 Oct to 20 Nov", html);
        Assert.DoesNotContain("flow-now", html);
        Assert.Contains("href=\"/prospera/flow?period=5-weeks&date=2026-12-25\"", html);

        // Held against the five weeks before, by their dates.
        page = Pages.Words(await PageAsync("/prospera/flow?view=categories"));
        Assert.Contains("$50.00 from 17 Oct to 20 Nov", page);
        Assert.Contains("in November", await PageAsync("/prospera/flow?period=month&view=categories"));
    }

    [Fact]
    public async Task What_is_planned_is_from_today_on_and_what_was_due_until_yesterday_is_a_step_back()
    {
        await ItemAsync("Gym", RecurringKind.Bill, everyday, -40_00, 24, category: "Hobbies");

        var planned = (await FlowAsync("?period=FLOW_PERIOD_FIVE_WEEKS&include_planned=true")).Planned;

        Assert.Equal((Day(2026, 12, 25), Day(2027, 1, 28)), (planned.From, planned.To));
        Assert.Equal(Day(2027, 1, 24), Assert.Single(Assert.Single(planned.Movements).Dues).Due);
        var page = await PageAsync("/prospera/flow?view=planned");
        Assert.Contains("Planned for 25 Dec 2026 to 28 Jan 2027", page);
        Assert.Contains("Next 5 weeks", page);
        Assert.Contains("href=\"/prospera/flow?period=5-weeks&date=2026-12-24&view=planned\"", page);
        page = await PageAsync("/prospera/flow?period=5-weeks&date=2026-12-24&view=planned");
        Assert.Contains("Planned for 20 Nov to 24 Dec", page);
        Assert.Contains("Not seen, 1 day late", page);
    }

    [Fact]
    public async Task What_is_chosen_in_the_menu_is_remembered_and_an_address_is_not()
    {
        Assert.Contains("Period: <strong>28 days", await PageAsync("/prospera/flow?period=28-days&date=2026-12-10"));
        Assert.Contains("Period: <strong>5 weeks", await PageAsync("/prospera/flow"));

        var chosen = await browser.SendFormAsync($"/prospera/flow?date=2026-11-09&account={everyday.Id}", "/prospera/flow/period", ("period", "28-days"));

        // It ends where what was shown did, for the same account.
        Assert.Equal($"/prospera/flow?period=28-days&date=2026-11-30&account={everyday.Id}", chosen.Headers.Location!.OriginalString);
        // Its kind is remembered, and never its dates.
        Assert.Contains("28 Nov to 25 Dec", await PageAsync("/prospera/flow"));
        await PageAsync("/prospera/flow?period=month");
        await PageAsync("/prospera/flow?date=2026-11-09");
        Assert.Contains("Period: <strong>28 days", await PageAsync("/prospera/flow"));

        // Nothing that isn't there is remembered.
        await browser.SendFormAsync("/prospera/flow", "/prospera/flow/period", ("period", "nonsense"));
        Assert.Contains("Period: <strong>28 days", await PageAsync("/prospera/flow"));
    }

    [Fact]
    public async Task Both_ways_is_chosen_once_and_kept_and_no_address_chooses_it()
    {
        var savings = await AddAsync("My savings", AccountKind.Savings, 1_000_00);
        await TransferAsync(everyday, 10, savings, 10, 500_00);
        await TransferAsync(savings, 20, everyday, 20, 200_00);
        var address = $"/prospera/flow?period=month&date=2026-11-30&account={everyday.Id}";
        var page = await PageAsync(address);
        Assert.Contains("value=\"net\" aria-current=\"true\"", page);
        Assert.DoesNotContain("class=\"flow-back\"", page);
        Assert.Contains("$200.00 came back", page);
        Assert.DoesNotContain("aria-current=\"true\">Both ways", await PageAsync(address + "&ways=both"));

        Assert.Contains("The picture leaves out the $200.00 that went round.", page);

        // Back to the same page, with its account and dates.
        var chosen = await browser.SendFormAsync(address, "/prospera/flow/ways", ("ways", "both"));
        Assert.Equal(address, chosen.Headers.Location!.OriginalString);
        page = await PageAsync(address);
        Assert.Contains("value=\"both\" aria-current=\"true\"", page);
        Assert.Contains("class=\"flow-back\"", page);
        // Each of the two drawings says how much, how often and when, wherever its boxes and lanes have the amount: the wide one on pointing, the narrow one on a touch.
        var narrow = page.IndexOf("class=\"flow-narrow\"", StringComparison.Ordinal);
        Assert.Contains("<title>My savings to Joint everyday: $200.00 back, 1 transfer, 20 Nov</title>", page[..narrow]);
        Assert.Contains("data-name=\"My savings to Joint everyday\" data-told=\"$200.00 back, 1 transfer, 20 Nov\"", page[narrow..]);
        Assert.Contains("$200.00 came back", page);
        // Planned is drawn so too, and what it was for has no ways to choose.
        Assert.Contains("value=\"both\" aria-current=\"true\"", await PageAsync("/prospera/flow?view=planned"));
        Assert.DoesNotContain("name=\"ways\"", await PageAsync("/prospera/flow?view=categories"));

        // Nothing that isn't there is remembered.
        await browser.SendFormAsync(address, "/prospera/flow/ways", ("ways", "nonsense"));
        Assert.Contains("class=\"flow-back\"", await PageAsync(address));
        await browser.SendFormAsync(address, "/prospera/flow/ways", ("ways", "net"));
        Assert.DoesNotContain("class=\"flow-back\"", await PageAsync(address));
    }

    /// <summary>It is kept as a length is. Once it can't be gone on with, the page opens as if none had been chosen.</summary>
    [Fact]
    public async Task A_pay_chosen_in_the_menu_is_remembered_until_it_ends_or_is_gone()
    {
        var pay = await ItemAsync("Employer pay", RecurringKind.Income, everyday, 3_000_00, 17, category: "Salary");
        var other = await ItemAsync("Side job", RecurringKind.Income, everyday, 100_00, 30, category: "Salary");
        await ChooseAsync(other);
        // None of its pays has arrived: the month, and why.
        Assert.Contains("No pay from that income had arrived by then", await PageAsync("/prospera/flow"));
        await home.Client.DeleteAsync($"/prospera/v1/recurring/{other.Id}", TestContext.Current.CancellationToken);
        var page = await PageAsync("/prospera/flow");
        Assert.Contains("Period: <strong>5 weeks", page);
        Assert.DoesNotContain("No pay from that income", page);

        await home.SpendAsync(everyday, Day(2026, 12, 17), 3_000_00, "Employer pay", categories["Salary"].Id);
        Assert.Equal($"/prospera/flow?pay={pay.Id}", (await ChooseAsync(pay)).Headers.Location!.OriginalString);
        Assert.Contains("17 Dec 2026 to today", await PageAsync("/prospera/flow"));
        Assert.Contains("data-remember=\"/prospera/flow?view=categories\"", await PageAsync("/prospera/flow?view=categories"));
        Assert.Contains("Period: <strong>28 days", await PageAsync("/prospera/flow?period=28-days"));

        pay = (await home.GetAsync<ListRecurringItemsResponse>("/prospera/v1/recurring")).Items.Single(i => i.Id == pay.Id);
        await home.PostAsync<RecurringItem>($"/prospera/v1/recurring/{pay.Id}:end", new EndRecurringItemRequest { LastDue = Day(2026, 12, 17), Version = pay.Version });
        Assert.True((await FlowAsync("")).Pays.Single(p => p.ItemId == pay.Id).Past);
        Assert.Contains("Period: <strong>5 weeks", await PageAsync("/prospera/flow"));
        // Asked for, it is still there.
        Assert.Contains("17 Dec 2026 to today", await PageAsync($"/prospera/flow?pay={pay.Id}"));

        Task<HttpResponseMessage> ChooseAsync(RecurringItem item) => browser.SendFormAsync("/prospera/flow", "/prospera/flow/period", ("period", item.Id));
    }

    /// <summary>It is there to be looked at, by a link beside the pays that go on.</summary>
    [Fact]
    public async Task Looking_at_a_pay_that_has_ended_leaves_what_was_remembered()
    {
        var pay = await ItemAsync("Employer pay", RecurringKind.Income, everyday, 3_000_00, 17, category: "Salary");
        var old = await ItemAsync("Old job", RecurringKind.Income, everyday, 2_000_00, 10, category: "Salary");
        await home.SpendAsync(everyday, Day(2026, 12, 10), 2_000_00, "Old job", categories["Salary"].Id);
        old = (await home.GetAsync<ListRecurringItemsResponse>("/prospera/v1/recurring")).Items.Single(i => i.Id == old.Id);
        await home.PostAsync<RecurringItem>($"/prospera/v1/recurring/{old.Id}:end", new EndRecurringItemRequest { LastDue = Day(2026, 12, 10), Version = old.Version });
        await ChooseAsync("28-days");

        var page = await PageAsync("/prospera/flow");
        Assert.Contains($"<a href=\"/prospera/flow?pay={old.Id}\">Old job</a>", page);
        Assert.DoesNotContain($"value=\"{old.Id}\"", page);
        Assert.Contains($"value=\"{pay.Id}\"", page);
        page = await PageAsync($"/prospera/flow?pay={old.Id}");
        Assert.Contains("10 Dec 2026 to today", page);
        Assert.Contains("data-remember=\"/prospera/flow\"", page);
        Assert.Contains("Period: <strong>28 days", await PageAsync("/prospera/flow"));

        // Sent all the same, as from a page opened before it ended, it is shown and not kept. One that is gone is neither.
        var sent = await ChooseAsync(old.Id);
        Assert.Equal($"/prospera/flow?pay={old.Id}", sent.Headers.Location!.OriginalString);
        Assert.False(sent.Headers.TryGetValues("Set-Cookie", out var cookies) && cookies.Any(c => c.StartsWith("prospera.flow-period=", StringComparison.Ordinal)));
        Assert.Equal("/prospera/flow", (await ChooseAsync(Guid.NewGuid().ToString())).Headers.Location!.OriginalString);
        Assert.Contains("Period: <strong>28 days", await PageAsync("/prospera/flow"));

        Task<HttpResponseMessage> ChooseAsync(string period) => browser.SendFormAsync("/prospera/flow", "/prospera/flow/period", ("period", period));
    }

    /// <summary>What the page says for the switcher, and what its menu sends once the page was open past midnight.</summary>
    [Fact]
    public async Task Only_a_time_that_is_over_keeps_its_dates_when_it_is_come_back_to_or_changed()
    {
        var page = await PageAsync("/prospera/flow?period=28-days&date=2026-12-25&view=categories");
        Assert.Contains("data-remember=\"/prospera/flow?period=28-days&view=categories\"", page);
        Assert.Contains("name=\"date\" value=\"\"", page);
        page = await PageAsync("/prospera/flow?period=28-days&date=2026-12-24");
        Assert.DoesNotContain("data-remember", page);
        Assert.Contains("name=\"date\" value=\"2026-12-24\"", page);

        // The day it is by then.
        var chosen = await browser.SendFormAsync("/prospera/flow", "/prospera/flow/period", ("period", "28-days"));
        Assert.Equal("/prospera/flow?period=28-days&date=2026-12-25", chosen.Headers.Location!.OriginalString);
    }

    /// <summary>Links from elsewhere: one with the month's own figures, and one to where an account's money is.</summary>
    [Fact]
    public async Task Links_from_other_pages_go_to_the_time_they_are_about()
    {
        await home.SpendAsync(everyday, Day(2026, 11, 28), -5_00, "Corner store", categories["Groceries"].Id);
        Assert.Contains("href=\"/prospera/flow?period=month\"", await PageAsync("/prospera/overview"));
        var link = $"href=\"/prospera/flow?account={everyday.Id}\"";
        Assert.Contains(link, await PageAsync($"/prospera/accounts/{everyday.Id}"));

        await browser.SendFormAsync("/prospera/flow", "/prospera/flow/period", ("period", "month"));

        // This month has nothing of it.
        Assert.Contains($"href=\"/prospera/flow?date=2026-11-28&account={everyday.Id}\"", await PageAsync($"/prospera/accounts/{everyday.Id}"));
    }

    private Task<GetFlowResponse> FlowAsync(string query) => home.GetAsync<GetFlowResponse>("/prospera/v1/flow" + query);

    private async Task<string> PageAsync(string url)
    {
        using var response = await browser.GetAsync(url, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    /// <param name="owner">Null for both.</param>
    private Task<Account> AddAsync(string name, AccountKind kind, long opening, Person? owner = null)
    {
        var request = home.NewJointAccount(kind, opening);
        if (owner is not null)
        {
            request.Owners.Clear();
            request.Owners.Add(new AccountOwner { PersonId = owner.Id, BasisPoints = 10000 });
        }

        (request.Name, request.Source) = (name, BalanceSource.Transactions);
        return home.AddAsync(request);
    }

    private Task<Transaction> SpendAsync(Account account, int day, long cents, string description, string category = "") =>
        home.SpendAsync(account, Day(2026, 11, day), cents, description, category.Length == 0 ? "" : categories[category].Id);

    private async Task TransferAsync(Account from, int left, Account to, int arrived, long cents) => await home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", new LinkTransferRequest
    {
        OutId = (await SpendAsync(from, left, -cents, "Transfer out")).Id, InId = (await SpendAsync(to, arrived, cents, "Transfer in")).Id,
    });
}
