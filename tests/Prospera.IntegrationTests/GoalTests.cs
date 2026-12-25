using System.Net;
using Grpc.Core;
using Prospera.Contracts.V1;
using Prospera.Server.Goals;
using Prospera.Server.Web;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>Goals through the API and on the pages, where today is 28 December 2026. Each test has a database of its own.</summary>
[Collection(ProsperaCollection.Name)]
public sealed class GoalTests(ProsperaFixture fixture) : IAsyncLifetime
{
    private static readonly DateOnly Today = new(2026, 12, 28);
    private readonly ProsperaFactory host = fixture.OnNewDatabase(Today);
    private Household home = null!;
    private HttpClient browser = null!;
    private Account savings = null!;

    public async ValueTask InitializeAsync()
    {
        var subject = ProsperaFixture.NewSubject();
        home = await CreateAsync(fixture, host, subject);
        browser = await ProsperaFixture.PageClientAsync(host, subject);
        var everyday = await home.AddAsync(home.NewJointAccount(opening: 20_000_00));
        var request = home.NewJointAccount(AccountKind.Savings, 1_000_00);
        request.Name = "Rainy day";
        savings = await home.AddAsync(request);
        // $900 in the last three months, then $50 a month planned.
        foreach (var month in new[] { 10, 11, 12 }) await home.SpendAsync(savings, Day(2026, month, 10), 300_00);
        await home.PostAsync<RecurringItem>("/v1/recurring", new CreateRecurringItemRequest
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
        home.PostAsync<Goal>("/v1/goals", new CreateGoalRequest { Name = name, AccountId = (account ?? savings).Id, TargetCents = target, TargetDate = by });

    private async Task<GoalProgress> ProgressAsync(Goal goal) => (await home.GetAsync<ListGoalProgressResponse>("/v1/goals:progress")).Goals.Single(g => g.Goal.Id == goal.Id);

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

        var run = await home.PostAsync<RunForecastResponse>("/v1/forecast:run", new RunForecastRequest { Years = 10 });
        var at = run.Accounts.Select(a => a.Id).ToList().IndexOf(savings.Id);
        var shortBy = 2_500_00 - run.Points.Single(p => p.Date.Equals(Day(2027, 6, 30))).BalancesCents[at];
        Assert.Equal(300_00, shortBy);
        Assert.Equal((GoalStatus.Behind, shortBy, GoalLine.ExtraWeekly(shortBy, Today, new(2027, 6, 30))), (second.Status, second.ShortCents, second.ExtraWeeklyCents));
        Assert.Equal(run.Points.Skip(1).First(p => p.BalancesCents[at] >= 2_500_00).Date, second.ForecastDate);
        Assert.Equal(700_00, second.Forecast.Single(p => p.Date.Equals(Day(2027, 6, 30))).AmountCents);
        Assert.Equal(second.Pace.Select(p => p.Date), second.Forecast.Select(p => p.Date));
        Assert.Equal((Day(2026, 12, 28), 400_00), (second.History[^1].Date, second.History[^1].AmountCents));

        // Moved to the front, it is filled first.
        await home.PostAsync<Goal>($"/v1/goals/{trip.Id}:move", new MoveGoalRequest { Position = 1 });
        Assert.Equal(GoalStatus.Reached, (await ProgressAsync(trip)).Status);
        Assert.Equal(900_00, (await ProgressAsync(buffer)).NowCents);
        Assert.Equal(["Trip", "Buffer"], (await home.GetAsync<ListGoalsResponse>("/v1/goals")).Goals.Select(g => g.Name));

        await home.DeleteRawAsync($"/v1/goals/{trip.Id}");
        var left = Assert.Single((await home.GetAsync<ListGoalsResponse>("/v1/goals")).Goals);
        Assert.Equal(("Buffer", 1), (left.Name, left.Position));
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
            var refused = await home.PostRawAsync("/v1/goals", request).AssertRefusedAsync(StatusCode.InvalidArgument);
            Assert.Contains($"\"{field}\"", refused.ToString());
        }

        var goal = await AddAsync("Trip", 1_000_00);
        var edit = new UpdateGoalRequest { Version = goal.Version, Name = "Big trip", TargetCents = 2_000_00 };
        await home.PutAsync<Goal>($"/v1/goals/{goal.Id}", edit);
        await home.PutRawAsync($"/v1/goals/{goal.Id}", edit).AssertRefusedAsync(StatusCode.Aborted);
        await home.PostRawAsync($"/v1/goals/{Guid.NewGuid()}:move", new MoveGoalRequest { Position = 1 }).AssertRefusedAsync(StatusCode.NotFound);
    }

    [Fact]
    public async Task The_pages_add_a_goal_and_show_how_it_is_going()
    {
        Assert.Contains("No goals yet", await browser.ReadPageAsync("/goals"));
        Assert.Contains("Set a goal", await browser.ReadPageAsync("/"));

        using var wrong = await browser.SendFormAsync("/goals", "/goals/add", ("name", "Trip <b>"), ("account_id", savings.Id), ("target_cents", "lots"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.StatusCode);
        using var added = await browser.SendFormAsync("/goals", "/goals/add", ("name", "Trip <b>"), ("account_id", savings.Id), ("target_cents", "2,500"), ("target_date", "2027-06-30"));
        Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);

        var page = await browser.ReadPageAsync("/goals");
        Assert.Contains("$1,900.00", page);
        Assert.Contains("76% of the way", page);
        Assert.Contains("The forecast is $300 short on 30 Jun 2027. About $12 more a week would make that up.", page);
        Assert.Contains("Lately the account grows by about $301 a month. At that pace it gets there in February 2027.", page);
        Assert.Contains("Show these figures as a table", page);
        Assert.DoesNotContain("<b></h2>", await browser.GetStringAsync("/goals", TestContext.Current.CancellationToken));
        Assert.Contains("$12 more a week to make it", await browser.ReadPageAsync("/"));
        Assert.Contains("the goal Trip <b>", await browser.ReadPageAsync("/changes"));
    }
}
