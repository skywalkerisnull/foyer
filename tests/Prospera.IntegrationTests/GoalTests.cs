using System.Net;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Goals;
using Prospera.Server.Web;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>Goals through the API and on the pages, where today is 28 December 2026. Each test has a database of its own.</summary>
public sealed class GoalTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>, IAsyncLifetime
{
    private static readonly DateOnly Today = new(2026, 12, 28);
    private readonly ProsperaFactory host = fixture.OnNewDatabase(Today);
    private Household home = null!;
    private HttpClient browser = null!;
    private Account everyday = null!, savings = null!;

    public async ValueTask InitializeAsync()
    {
        var subject = ProsperaFixture.NewSubject();
        home = await CreateAsync(fixture, host, subject);
        browser = await ProsperaFixture.PageClientAsync(host, subject);
        everyday = await home.AddAsync(home.NewJointAccount(opening: 20_000_00));
        var request = home.NewJointAccount(AccountKind.Savings, 1_000_00);
        request.Name = "Rainy day";
        savings = await home.AddAsync(request);
        // $900 in the last three months, then $50 a month planned.
        foreach (var month in new[] { 10, 11, 12 }) await home.SpendAsync(savings, Day(2026, month, 10), 300_00);
        await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Savings", Kind = RecurringKind.Transfer, AccountId = everyday.Id, OtherAccountId = savings.Id, AmountCents = -50_00, Frequency = Frequency.Monthly, FirstDue = Day(2027, 1, 15), MatchText = "SAVE",
        });
    }

    public async ValueTask DisposeAsync()
    {
        home?.Dispose();
        browser?.Dispose();
        await host.DisposeAsync();
    }

    private Task<Goal> AddAsync(string name, long target, Google.Type.Date? by = null, Account? account = null) =>
        home.PostAsync<Goal>("/prospera/v1/goals", new CreateGoalRequest { Name = name, AccountId = (account ?? savings).Id, TargetCents = target, TargetDate = by });

    private async Task<GoalProgress> ProgressAsync(Goal goal) => (await home.GetAsync<ListGoalProgressResponse>("/prospera/v1/goals:progress")).Goals.Single(g => g.Goal.Id == goal.Id);

    [Fact]
    public async Task Goals_in_one_account_fill_in_order_and_follow_the_forecast()
    {
        var (buffer, trip) = (await AddAsync("Buffer", 1_500_00), await AddAsync("Trip", 1_000_00, Day(2027, 6, 30)));

        var first = await ProgressAsync(buffer);
        Assert.Equal((GoalStatus.Reached, 1_500_00, 10_000), (first.Status, first.NowCents, first.ProgressBp));

        // $1,900 is there, and the first goal takes $1,500 of it.
        var second = await ProgressAsync(trip);
        Assert.Equal((400_00, 4_000), (second.NowCents, second.ProgressBp));
        // $900 in the 91 days since 28 September, so the $600 missing takes 61.
        Assert.Equal((true, 300_82), (second.PaceKnown, second.PaceMonthlyCents));
        Assert.Equal(Day(2027, 2, 27), second.PaceDate);

        var run = await home.PostAsync<RunForecastResponse>("/prospera/v1/forecast:run", new RunForecastRequest { Years = 10 });
        var at = run.Accounts.Select(a => a.Id).ToList().IndexOf(savings.Id);
        var shortBy = 2_500_00 - run.Points.Single(p => p.Date.Equals(Day(2027, 6, 30))).BalancesCents[at];
        Assert.Equal(300_00, shortBy);
        Assert.Equal((GoalStatus.Behind, shortBy, GoalLine.ExtraWeekly(shortBy, Today, new(2027, 6, 30))), (second.Status, second.ShortCents, second.ExtraWeeklyCents));
        Assert.Equal(run.Points.Skip(1).First(p => p.BalancesCents[at] >= 2_500_00).Date, second.ForecastDate);
        Assert.Equal(700_00, second.Forecast.Single(p => p.Date.Equals(Day(2027, 6, 30))).AmountCents);
        Assert.Equal(second.Pace.Select(p => p.Date), second.Forecast.Select(p => p.Date));
        Assert.Equal((Day(2026, 12, 28), 400_00), (second.History[^1].Date, second.History[^1].AmountCents));

        // Moved to the front, it is filled first.
        await home.PostAsync<Goal>($"/prospera/v1/goals/{trip.Id}:move", new MoveGoalRequest { Position = 1 });
        Assert.Equal(GoalStatus.Reached, (await ProgressAsync(trip)).Status);
        Assert.Equal(900_00, (await ProgressAsync(buffer)).NowCents);
        Assert.Equal(["Trip", "Buffer"], (await home.GetAsync<ListGoalsResponse>("/prospera/v1/goals")).Goals.Select(g => g.Name));

        await home.DeleteRawAsync($"/prospera/v1/goals/{trip.Id}");
        var left = Assert.Single((await home.GetAsync<ListGoalsResponse>("/prospera/v1/goals")).Goals);
        Assert.Equal(("Buffer", 1), (left.Name, left.Position));
    }

    [Fact]
    public async Task A_goals_history_goes_back_to_the_start_when_asked_for()
    {
        var opened = home.NewAccount(AccountKind.Savings, 100_00);
        opened.OpeningDate = Day(2024, 11, 15);
        var goal = await AddAsync("Old", 9_000_00, account: await home.AddAsync(opened));

        // November 2024 to November 2026 is 25 month ends, then today.
        var whole = (await home.GetAsync<ListGoalProgressResponse>("/prospera/v1/goals:progress?whole_history=true")).Goals.Single(g => g.Goal.Id == goal.Id).History;
        Assert.Equal((26, Day(2024, 11, 30), Day(2026, 12, 28)), (whole.Count, whole[0].Date, whole[^1].Date));
        var usual = (await ProgressAsync(goal)).History;
        Assert.Equal(whole.TakeLast(13), usual);
    }

    [Fact]
    public async Task A_debt_is_followed_down_from_what_was_first_owed()
    {
        var loan = await home.AddAsync(home.NewAccount(AccountKind.CreditCard, -10_000_00));
        await home.SpendAsync(loan, Day(2026, 11, 2), 2_500_00);

        var progress = await ProgressAsync(await AddAsync("Clear the card", 0, account: loan));

        Assert.Equal((true, 10_000_00, 7_500_00, 2_500), (progress.IsDebt, progress.StartCents, progress.NowCents, progress.ProgressBp));
        Assert.Equal([10_000_00, 7_500_00], progress.History.TakeLast(3).Select(p => p.AmountCents).Distinct());
    }

    /// <summary>
    /// A set aside envelope of $100 a week in the joint budget from Monday 2 November, which opened with $500. $75 was spent from
    /// it, and a bill of $50 comes from it on the 12th of each month from January.
    /// </summary>
    private async Task<Envelope> KitchenAsync()
    {
        var budget = (await home.GetAsync<ListBudgetsResponse>("/prospera/v1/budgets")).Budgets.Single(b => b.PersonId.Length == 0);
        await home.PutAsync<Budget>($"/prospera/v1/budgets/{budget.Id}", new UpdateBudgetRequest { Version = budget.Version, StartWeek = Day(2026, 11, 2) });
        var category = await home.AddCategoryAsync();
        var envelope = await home.PostAsync<Envelope>($"/prospera/v1/budgets/{budget.Id}/envelopes", new CreateEnvelopeRequest
        {
            Name = "Kitchen", Kind = EnvelopeKind.SetAside, WeeklyCents = 100_00, OpeningCents = 500_00, StartWeek = Day(2026, 11, 2), CategoryIds = { category.Id },
        });
        await home.SpendAsync(everyday, Day(2026, 12, 10), -75_00, categoryId: category.Id);
        await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Storage", Kind = RecurringKind.Bill, AccountId = everyday.Id, CategoryId = category.Id, AmountCents = -50_00, Frequency = Frequency.Monthly, FirstDue = Day(2027, 1, 12), MatchText = "STORAGE",
        });
        return envelope;
    }

    private Task<Goal> AddAsync(string name, long target, Envelope envelope, Google.Type.Date? by = null) =>
        home.PostAsync<Goal>("/prospera/v1/goals", new CreateGoalRequest { Name = name, EnvelopeId = envelope.Id, TargetCents = target, TargetDate = by });

    [Fact]
    public async Task Goals_on_an_envelope_follow_its_page_and_its_plan()
    {
        var kitchen = await KitchenAsync();
        var (plans, cupboards, rest) = (
            await AddAsync("Plans", 1_000_00, kitchen), await AddAsync("Cupboards", 2_000_00, kitchen, Day(2027, 3, 31)), await AddAsync("The rest", 100_000_00, kitchen));

        // Nine weeks of $100 on top of $500, less $75.
        var page = await home.GetAsync<GetEnvelopeResponse>($"/prospera/v1/envelopes/{kitchen.Id}");
        Assert.Equal(1_325_00, page.Figures.LeftCents);
        var (first, second, third) = (await ProgressAsync(plans), await ProgressAsync(cupboards), await ProgressAsync(rest));
        Assert.Equal((GoalStatus.Reached, 1_000_00), (first.Status, first.NowCents));
        Assert.Equal(page.Figures.LeftCents, first.NowCents + second.NowCents + third.NowCents);

        // November's end is what the envelope's page has for November.
        var november = await home.GetAsync<GetEnvelopeResponse>($"/prospera/v1/envelopes/{kitchen.Id}?view={(int)BudgetView.Month}&date.year=2026&date.month=11&date.day=1");
        Assert.InRange(november.Figures.LeftCents, 900_00, 999_99);
        Assert.Equal([(Day(2026, 11, 30), november.Figures.LeftCents), (Day(2026, 12, 28), 1_000_00)], first.History.Select(p => (p.Date, p.AmountCents)));

        // $825 in the nine weeks to 3 January.
        Assert.Equal((true, 398_31), (second.PaceKnown, second.PaceMonthlyCents));
        // Thirteen more weeks by 31 March, less three bills, is $2,475 of the $3,000. It takes 14 weeks, this one included.
        Assert.Equal((GoalStatus.Behind, 525_00, 37_50), (second.Status, second.ShortCents, second.ExtraWeeklyCents));
        Assert.Equal(1_475_00, second.Plan.Single(p => p.Date.Equals(Day(2027, 3, 31))).AmountCents);
        Assert.Empty(second.Forecast);
        Assert.Null(second.ForecastDate);
        // 78 weeks and 18 bills to the end of June 2028 make $8,225, and the first two goals take $3,000 of it.
        Assert.Equal((GoalStatus.NoDate, 5_225_00), (third.Status, third.Plan.Single(p => p.Date.Equals(Day(2028, 6, 30))).AmountCents));
        Assert.False(second.NotGivenAJobKnown);

        // An amount already entered for later counts: $100 more in each of March's five weeks.
        await home.PostAsync<SetEnvelopeAmountResponse>($"/prospera/v1/envelopes/{kitchen.Id}:setAmount", new SetEnvelopeAmountRequest { WeeklyCents = 200_00, FromWeek = Day(2027, 3, 1) });
        Assert.Equal(25_00, (await ProgressAsync(cupboards)).ShortCents);

        // It can stop, and its goals wait for it.
        kitchen = await home.PostAsync<Envelope>($"/prospera/v1/envelopes/{kitchen.Id}:archive", new ArchiveEnvelopeRequest { Version = page.Envelope.Version, FromWeek = Day(2027, 3, 1) });
        second = await ProgressAsync(cupboards);
        Assert.Equal((GoalStatus.Behind, 0, Day(2027, 3, 1)), (second.Status, second.ExtraWeeklyCents, second.EnvelopeStops));
        kitchen = await home.PostAsync<Envelope>($"/prospera/v1/envelopes/{kitchen.Id}:archive", new ArchiveEnvelopeRequest { Version = kitchen.Version });
        Assert.Equal(GoalStatus.Unknown, (await ProgressAsync(cupboards)).Status);
        Assert.Contains("Its envelope has stopped", await browser.ReadPageAsync($"/prospera/goals/{cupboards.Id}"));
        await home.PostAsync<Envelope>($"/prospera/v1/envelopes/{kitchen.Id}:restore", new RestoreEnvelopeRequest { Version = kitchen.Version });
        Assert.Equal(GoalStatus.Behind, (await ProgressAsync(cupboards)).Status);
    }

    [Fact]
    public async Task An_envelope_that_is_over_has_nothing_towards_its_goal()
    {
        var kitchen = await KitchenAsync();
        await home.SpendAsync(everyday, Day(2026, 12, 28), -1_500_00, categoryId: kitchen.CategoryIds[0]);

        var progress = await ProgressAsync(await AddAsync("Cupboards", 100_00, kitchen));

        Assert.Equal((0, 0, 175_00), (progress.NowCents, progress.ProgressBp, progress.OverCents));
        // $75 over after 4 January and $25 left after the 11th. The bill on the 12th makes it $25 over, so the 18th has $75 and the 25th $175.
        Assert.Equal(Day(2027, 1, 25), progress.PlanDate);
    }

    [Fact]
    public async Task Goals_are_only_on_set_aside_envelopes()
    {
        var kitchen = await KitchenAsync();
        var spending = await home.PostAsync<Envelope>($"/prospera/v1/budgets/{kitchen.BudgetId}/envelopes", new CreateEnvelopeRequest { Name = "Food", Kind = EnvelopeKind.Spending, WeeklyCents = 1_00 });
        var stopped = await home.PostAsync<Envelope>($"/prospera/v1/budgets/{kitchen.BudgetId}/envelopes", new CreateEnvelopeRequest { Name = "Old", Kind = EnvelopeKind.SetAside, WeeklyCents = 1_00 });
        await home.PostAsync<Envelope>($"/prospera/v1/envelopes/{stopped.Id}:archive", new ArchiveEnvelopeRequest { Version = stopped.Version });
        foreach (var (field, account, envelope) in new[]
        {
            ("account_id", "", ""), ("envelope_id", savings.Id, kitchen.Id), ("envelope_id", "", spending.Id), ("envelope_id", "", stopped.Id), ("envelope_id", "", Guid.NewGuid().ToString()), ("envelope_id", "", "x"),
        })
        {
            var refused = await home.PostRawAsync("/prospera/v1/goals", new CreateGoalRequest { Name = "Trip", AccountId = account, EnvelopeId = envelope, TargetCents = 1_00 }).AssertRefusedAsync(StatusCode.InvalidArgument);
            Assert.Contains($"\"{field}\"", refused.ToString());
        }

        await AddAsync("Cupboards", 100_00, kitchen);
        var edit = new UpdateEnvelopeRequest { Version = kitchen.Version, Name = "Kitchen", Kind = EnvelopeKind.Spending, CategoryIds = { kitchen.CategoryIds } };
        Assert.Contains("\"kind\"", (await home.PutRawAsync($"/prospera/v1/envelopes/{kitchen.Id}", edit).AssertRefusedAsync(StatusCode.InvalidArgument)).ToString());
        edit.Kind = EnvelopeKind.SetAside;
        await home.PutAsync<Envelope>($"/prospera/v1/envelopes/{kitchen.Id}", edit);
    }

    [Fact]
    public async Task The_pages_follow_an_envelopes_goal_and_raise_its_weekly_amount()
    {
        var kitchen = await KitchenAsync();
        var income = await home.AddCategoryAsync(CategoryKind.Income);
        await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Pay", Kind = RecurringKind.Income, AccountId = everyday.Id, CategoryId = income.Id, AmountCents = 300_00, Frequency = Frequency.Weekly, FirstDue = Day(2026, 12, 31), MatchText = "PAY",
        });
        var own = $"/prospera/week/envelopes/{kitchen.Id}";
        Assert.Contains($"/prospera/goals/add?envelope={kitchen.Id}", await browser.ReadPageAsync(own));
        using var older = await browser.GetAsync($"/prospera/goals?envelope={kitchen.Id}", TestContext.Current.CancellationToken);
        Assert.Equal($"/prospera/goals/add?envelope={kitchen.Id}", older.Headers.Location?.ToString());
        var asked = await browser.ReadPageAsync($"/prospera/goals/add?envelope={kitchen.Id}");
        Assert.Contains("<optgroup label=\"From the budget\">", asked);
        Assert.Matches($"<option value=\"envelope:{kitchen.Id}\" selected[^>]*>Kitchen \\(the joint budget\\)</option>", asked);

        using var wrong = await browser.SendFormAsync("/prospera/goals/add", "/prospera/goals/add", ("name", "Cupboards"), ("account_id", $"envelope:{Guid.NewGuid()}"), ("target_cents", "3,000"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.StatusCode);
        Assert.Contains("This envelope doesn't exist.", await wrong.ReadHtmlAsync());
        using var added = await browser.SendFormAsync($"/prospera/goals/add?envelope={kitchen.Id}", "/prospera/goals/add", ("name", "Cupboards"), ("account_id", $"envelope:{kitchen.Id}"), ("target_cents", "3,000"), ("target_date", "2027-03-31"));
        Assert.Equal((HttpStatusCode.Redirect, "/prospera/goals"), (added.StatusCode, added.Headers.Location?.ToString()));

        var goal = Assert.Single((await home.GetAsync<ListGoalsResponse>("/prospera/v1/goals")).Goals);
        Assert.Contains($"href=\"/prospera/goals/{goal.Id}\"", await browser.ReadPageAsync("/prospera/goals"));
        var words = Pages.Words(await browser.ReadPageAsync($"/prospera/goals/{goal.Id}"));
        Assert.Contains("$1,325.00 of $3,000.00", words);
        Assert.Contains("44% of the way, in Kitchen in the joint budget", words);
        Assert.Contains("Your plan is $525 short on 31 Mar 2027. About $38 more a week would make that up.", words);
        Assert.Contains("The joint budget has $200.00 a week that isn't given a job.", words);
        Assert.Contains("Goal: $3,000.00 by 31 Mar 2027", await browser.ReadPageAsync("/prospera/week"));
        Assert.Contains("$38 more a week than planned to make it", await browser.ReadPageAsync(own));
        Assert.Contains("$1,325 of $3,000. On top of your plan, $38 more a week makes it by 31 Mar 2027", Pages.Words(await browser.ReadPageAsync("/prospera/overview")));
        Assert.Contains("the goal Cupboards", await browser.ReadPageAsync("/prospera/changes"));

        Assert.Contains("value=\"138.00\"", await browser.ReadPageAsync($"/prospera/goals/{goal.Id}/amount"));
        using var raised = await browser.SendFormAsync($"/prospera/goals/{goal.Id}/amount", $"/prospera/goals/{goal.Id}/amount", ("weekly_cents", "138"));
        Assert.Equal(HttpStatusCode.Redirect, raised.StatusCode);
        Assert.Equal(138_00, (await home.GetAsync<GetEnvelopeResponse>($"/prospera/v1/envelopes/{kitchen.Id}")).Envelope.WeeklyCents);
        Assert.Contains("Your plan gets there in March 2027, and it is wanted by 31 Mar 2027.", await browser.ReadPageAsync($"/prospera/goals/{goal.Id}"));
    }

    [Fact]
    public async Task Goals_from_before_envelopes_could_have_them_are_kept()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await ProsperaFixture.TablesAsync(fixture.NewDatabase());
        using var here = ProsperaFixture.InTheHomeOf(db);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261225214504_AddGoals", ct);
        var (account, goal) = (Guid.NewGuid(), Guid.NewGuid());
        await db.Database.ExecuteSqlAsync($"INSERT INTO accounts (id, name, institution, kind, last_four, source, opening_date, opening_balance_cents) VALUES ({account}, 'Account', '', 'Savings', '', 'Transactions', DATE '2026-01-01', 0)", ct);
        await db.Database.ExecuteSqlAsync($"INSERT INTO goals (id, name, account_id, target_cents, target_date, position) VALUES ({goal}, 'Trip', {account}, 5000, DATE '2028-06-30', 1)", ct);

        await migrator.MigrateAsync(cancellationToken: ct);

        var kept = await db.Goals.SingleAsync(ct);
        Assert.Equal((goal, account, null, 5000), (kept.Id, kept.AccountId, kept.EnvelopeId, kept.TargetCents));
        // Neither, which the check refuses.
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.Database.ExecuteSqlAsync($"UPDATE goals SET account_id = NULL", ct));
        await db.Database.EnsureDeletedAsync(ct);
    }

    private Task<RecurringItem> BillAsync(Account from, long cents, Google.Type.Date due, string categoryId = "") => home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
    {
        Name = "Big bill", Kind = RecurringKind.Bill, AccountId = from.Id, CategoryId = categoryId, AmountCents = -cents, Frequency = Frequency.Yearly, FirstDue = due, MatchText = "BIG BILL",
    });

    [Fact]
    public async Task Enough_now_that_is_due_to_go_isnt_reached()
    {
        var kitchen = await KitchenAsync();
        await BillAsync(everyday, 2_500_00, Day(2027, 3, 12), kitchen.CategoryIds[0]);
        // $1,325, 26 more weeks, six bills of $50 and the big one leave $1,125 on 30 June.
        var cupboards = await AddAsync("Cupboards", 1_300_00, kitchen, Day(2027, 6, 30));
        var progress = await ProgressAsync(cupboards);
        Assert.Equal((GoalStatus.Behind, 175_00, 1_300_00), (progress.Status, progress.ShortCents, progress.NowCents));
        var words = Pages.Words(await browser.ReadPageAsync($"/prospera/goals/{cupboards.Id}"));
        Assert.Contains("There now, but $175 short on 30 Jun 2027.", words);
        Assert.Contains("Falls short", words);

        await home.PostAsync<Envelope>($"/prospera/v1/envelopes/{kitchen.Id}:archive", new ArchiveEnvelopeRequest { Version = kitchen.Version, FromWeek = Day(2027, 5, 3) });
        Assert.Contains("There now, but its envelope stops on 3 May 2027", await browser.ReadPageAsync($"/prospera/goals/{cupboards.Id}"));

        var request = home.NewJointAccount(AccountKind.Savings, 10_000_00);
        request.Name = "Second savings";
        var second = await home.AddAsync(request);
        await BillAsync(second, 4_000_00, Day(2027, 3, 12), kitchen.CategoryIds[0]);
        progress = await ProgressAsync(await AddAsync("Roof", 9_000_00, Day(2027, 6, 30), second));
        Assert.Equal((GoalStatus.Behind, 3_000_00), (progress.Status, progress.ShortCents));
        // Without a date it is reached, and what is coming is still said.
        await AddAsync("Shed", 1_00, account: second);
        await home.DeleteRawAsync($"/prospera/v1/goals/{progress.Goal.Id}");
        progress = await ProgressAsync(await AddAsync("Roof again", 9_000_00, account: second));
        Assert.Equal(GoalStatus.Reached, progress.Status);
        Assert.Contains("There now, but what is due takes it below again in March 2027.", await browser.ReadPageAsync($"/prospera/goals/{progress.Goal.Id}"));
    }

    [Fact]
    public async Task A_date_is_judged_on_the_day_and_not_the_month_before()
    {
        // $1,900 now and $50 on 15 January.
        var progress = await ProgressAsync(await AddAsync("Bike", 1_950_00, Day(2027, 1, 30)));
        Assert.Equal((GoalStatus.OnTrack, 0), (progress.Status, progress.ShortCents));
        Assert.Contains("The forecast gets there by the end of January 2027, and it is wanted by 30 Jan 2027.", await browser.ReadPageAsync($"/prospera/goals/{progress.Goal.Id}"));
        progress = await ProgressAsync(await AddAsync("Bike lock", 50_00, Day(2027, 1, 30)));
        Assert.Equal((GoalStatus.Behind, 50_00), (progress.Status, progress.ShortCents));
    }

    [Fact]
    public async Task A_goal_that_is_met_and_then_spent_says_so()
    {
        var category = await home.AddCategoryAsync();
        await BillAsync(savings, 500_00, Day(2027, 4, 10), category.Id);
        // $2,000 on 15 February, and $1,700 on 30 June.
        var progress = await ProgressAsync(await AddAsync("Bike", 2_000_00, Day(2027, 6, 30)));
        Assert.Equal((GoalStatus.Behind, 300_00), (progress.Status, progress.ShortCents));
        Assert.Contains("It gets there in February 2027, but what is due after that takes it below again.", await browser.ReadPageAsync($"/prospera/goals/{progress.Goal.Id}"));
        var overview = await browser.ReadPageAsync("/prospera/overview");
        Assert.Contains("more a week makes it", overview);
        Assert.DoesNotContain("Feb 2027", overview);
    }

    [Fact]
    public async Task The_pace_of_an_account_valued_now_and_then_is_between_its_values()
    {
        var super = await home.AddAsync(AccountKind.Super);
        await home.RecordAsync(super, Day(2024, 12, 20), 100_000_00);
        await home.RecordAsync(super, Day(2025, 12, 20), 108_000_00);
        await home.RecordAsync(super, Day(2026, 12, 20), 116_000_00);
        // $8,000 in 365 days.
        Assert.Equal((true, 666_66), await PaceAsync(super));

        var older = await home.AddAsync(AccountKind.Super);
        await home.RecordAsync(older, Day(2026, 9, 20), 108_000_00);
        Assert.Equal((false, 0), await PaceAsync(older));
        await home.RecordAsync(older, Day(2025, 9, 20), 100_000_00);
        Assert.Equal((true, 666_66), await PaceAsync(older));
        var last = (await home.GetAsync<ListGoalsResponse>("/prospera/v1/goals")).Goals.Last(g => g.AccountId == older.Id);
        var page = await browser.ReadPageAsync($"/prospera/goals/{last.Id}");
        Assert.Contains("From its value on 20 Sep 2025 to the one on 20 Sep 2026, the account grew by about $667 a month.", page);
        Assert.DoesNotContain("Lately", page);

        async Task<(bool, long)> PaceAsync(Account account)
        {
            var progress = await ProgressAsync(await AddAsync("Retire", 1_000_000_00, account: account));
            return (progress.PaceKnown, progress.PaceMonthlyCents);
        }
    }

    [Fact]
    public async Task A_new_accounts_first_deposit_isnt_a_pace()
    {
        var request = home.NewAccount(AccountKind.Savings);
        request.OpeningDate = Day(2026, 11, 10);
        var account = await home.AddAsync(request);
        await home.SpendAsync(account, Day(2026, 11, 10), 10_000_00);
        await home.SpendAsync(account, Day(2026, 12, 1), 200_00);
        var progress = await ProgressAsync(await AddAsync("Car", 20_000_00, account: account));
        // $200 in the 48 days since.
        Assert.Equal((true, 126_73), (progress.PaceKnown, progress.PaceMonthlyCents));
    }

    [Fact]
    public async Task A_debt_that_grew_first_is_measured_from_the_most_owed()
    {
        var card = await home.AddAsync(home.NewAccount(AccountKind.CreditCard));
        await home.SpendAsync(card, Day(2026, 1, 5), -5_000_00);
        await home.SpendAsync(card, Day(2026, 12, 2), 4_000_00);
        var loan = await home.AddAsync(home.NewAccount(AccountKind.CreditCard, -1_000_00));
        await home.SpendAsync(loan, Day(2026, 1, 5), -5_000_00);
        await home.SpendAsync(loan, Day(2026, 12, 2), 2_500_00);

        var (first, second) = (await ProgressAsync(await AddAsync("Clear it", 0, account: card)), await ProgressAsync(await AddAsync("Halve it", 3_000_00, account: loan)));

        Assert.Equal((5_000_00, 1_000_00, 8_000), (first.StartCents, first.NowCents, first.ProgressBp));
        Assert.Equal((6_000_00, 3_500_00, 8_333), (second.StartCents, second.NowCents, second.ProgressBp));
        Assert.Contains("80% of the way from the most owed, $5,000.00", await browser.ReadPageAsync($"/prospera/goals/{first.Goal.Id}"));
    }

    [Fact]
    public async Task An_account_with_a_goal_stays_what_the_goal_needs()
    {
        var pot = await home.AddAsync(home.NewAccount(AccountKind.Savings));
        await AddAsync("Trip", 1_000_00, account: pot);
        var edit = Edit(pot);
        foreach (var (kind, source) in new[] { (AccountKind.CreditCard, BalanceSource.Transactions), (AccountKind.Property, BalanceSource.Values), (AccountKind.Vehicle, BalanceSource.Values) })
        {
            (edit.Kind, edit.Source) = (kind, source);
            Assert.Contains("\"kind\"", (await home.PutRawAsync($"/prospera/v1/accounts/{pot.Id}", edit).AssertRefusedAsync(StatusCode.InvalidArgument)).ToString());
        }

        (edit.Kind, edit.Source) = (AccountKind.Offset, BalanceSource.Transactions);
        await home.PutAsync<Account>($"/prospera/v1/accounts/{pot.Id}", edit);
    }

    [Fact]
    public async Task Moving_or_deleting_one_goal_leaves_the_edit_of_another_open()
    {
        var (one, two, three) = (await AddAsync("One", 1_00), await AddAsync("Two", 2_00), await AddAsync("Three", 3_00));
        await home.PostAsync<Goal>($"/prospera/v1/goals/{three.Id}:move", new MoveGoalRequest { Position = 1 });
        await home.DeleteRawAsync($"/prospera/v1/goals/{one.Id}");
        var edited = await home.PutAsync<Goal>($"/prospera/v1/goals/{two.Id}", new UpdateGoalRequest { Version = two.Version, Name = "Second", TargetCents = 2_00 });
        Assert.Equal(("Second", 2), (edited.Name, edited.Position));
        // What someone else changed about the same goal still counts.
        foreach (var stale in new[] { two.Version, 0u })
            await home.PutRawAsync($"/prospera/v1/goals/{two.Id}", new UpdateGoalRequest { Version = stale, Name = "Two again", TargetCents = 2_00 }).AssertRefusedAsync(StatusCode.Aborted);
    }

    [Fact]
    public async Task A_goal_on_an_account_says_what_envelopes_hold_of_it()
    {
        var kitchen = await KitchenAsync();
        var house = await AddAsync("House", 50_000_00, account: everyday);
        await AddAsync("Cupboards", 2_000_00, kitchen);
        var trip = await AddAsync("Trip", 5_000_00);

        var page = await browser.ReadPageAsync($"/prospera/goals/{house.Id}");

        Assert.Contains("The joint budget has $1,325.00 set aside in envelopes, held in this account. A goal on one of those envelopes counts that money too.", page);
        // Not for savings, which the budget doesn't spend from.
        Assert.DoesNotContain("set aside in envelopes", await browser.ReadPageAsync($"/prospera/goals/{trip.Id}"));
    }

    [Fact]
    public async Task Wrong_goals_are_refused()
    {
        var car = await home.AddAsync(AccountKind.Vehicle);
        CreateGoalRequest Good() => new() { Name = "Trip", AccountId = savings.Id, TargetCents = 1_00 };
        foreach (var (field, spoil) in new (string, Action<CreateGoalRequest>)[]
        {
            ("name", r => r.Name = " "), ("target_cents", r => r.TargetCents = 0), ("target_cents", r => r.TargetCents = -1), ("account_id", r => r.AccountId = car.Id),
            ("account_id", r => r.AccountId = Guid.NewGuid().ToString()), ("target_date", r => r.TargetDate = Day(2026, 12, 28)), ("target_date", r => r.TargetDate = Day(2040, 1, 1)),
        })
        {
            var request = Good();
            spoil(request);
            var refused = await home.PostRawAsync("/prospera/v1/goals", request).AssertRefusedAsync(StatusCode.InvalidArgument);
            Assert.Contains($"\"{field}\"", refused.ToString());
        }

        var goal = await AddAsync("Trip", 1_000_00);
        var edit = new UpdateGoalRequest { Version = goal.Version, Name = "Big trip", TargetCents = 2_000_00 };
        await home.PutAsync<Goal>($"/prospera/v1/goals/{goal.Id}", edit);
        await home.PutRawAsync($"/prospera/v1/goals/{goal.Id}", edit).AssertRefusedAsync(StatusCode.Aborted);
        await home.PostRawAsync($"/prospera/v1/goals/{Guid.NewGuid()}:move", new MoveGoalRequest { Position = 1 }).AssertRefusedAsync(StatusCode.NotFound);
    }

    [Fact]
    public async Task The_pages_add_a_goal_and_show_how_it_is_going()
    {
        Assert.Contains("No goals yet", await browser.ReadPageAsync("/prospera/goals"));
        Assert.Contains("Set a goal", await browser.ReadPageAsync("/prospera/overview"));

        using var wrong = await browser.SendFormAsync("/prospera/goals/add", "/prospera/goals/add", ("name", "Trip <b>"), ("account_id", savings.Id), ("target_cents", "lots"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.StatusCode);
        using var added = await browser.SendFormAsync("/prospera/goals/add", "/prospera/goals/add", ("name", "Trip <b>"), ("account_id", savings.Id), ("target_cents", "2,500"), ("target_date", "2027-06-30"));
        Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);

        var list = Pages.Words(await browser.ReadPageAsync("/prospera/goals"));
        Assert.Contains("$1,900.00 of $2,500.00", list);
        Assert.Contains("$12 more a week", list);
        var address = $"/prospera/goals/{Assert.Single((await home.GetAsync<ListGoalsResponse>("/prospera/v1/goals")).Goals).Id}";
        var page = await browser.ReadPageAsync(address);
        Assert.Contains("$1,900.00", page);
        Assert.Contains("76% of the way", page);
        Assert.Contains("The forecast is $300 short on 30 Jun 2027. About $12 more a week would make that up.", page);
        Assert.Contains("Lately the account grows by about $301 a month. At that pace it gets there in February 2027.", page);
        Assert.Contains("Show these figures as a table", page);
        foreach (var shown in new[] { "/prospera/goals", address }) Assert.DoesNotContain("Trip <b>", await browser.GetStringAsync(shown, TestContext.Current.CancellationToken));
        Assert.Contains("$1,900 of $2,500. On top of what's forecast, $12 more a week makes it", Pages.Words(await browser.ReadPageAsync("/prospera/overview")));
        Assert.Contains("the goal Trip <b>", await browser.ReadPageAsync("/prospera/changes"));
    }
}
