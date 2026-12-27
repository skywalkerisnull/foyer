using System.Net;
using System.Text.RegularExpressions;
using Prospera.Contracts.V1;
using Prospera.Server.Web;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>
/// What a what-if does to week-to-week money, to accounts that run out and to goals, from the API and in the pages' words, where today
/// is Monday 28 December 2026. The expected figures are worked out by hand from the household below. Each test has a database of its own.
/// </summary>
[Collection(ProsperaCollection.Name)]
public sealed partial class WhatIfBudgetTests(ProsperaFixture fixture) : IAsyncLifetime
{
    private readonly ProsperaFactory host = fixture.OnNewDatabase(new DateOnly(2026, 12, 28));
    private Household home = null!;
    private HttpClient browser = null!;
    private ProsperaApiClient api = null!;
    private Account everyday = null!, savings = null!;
    private RecurringItem saving = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// $20,000 in a joint account and $1,000 in savings. Each Monday from 4 January $1,000 comes in and $600 goes out, so $400 a week
    /// is left over. Prices rise by 2.5% on 1 July, which makes that $385. On the 15th of each month $500 goes to savings.
    /// </summary>
    public async ValueTask InitializeAsync()
    {
        var subject = ProsperaFixture.NewSubject();
        home = await CreateAsync(fixture, host, subject);
        browser = await ProsperaFixture.PageClientAsync(host, subject);
        api = new(home.Client);
        var request = home.NewJointAccount(opening: 20_000_00);
        request.Name = "Everyday";
        everyday = await home.AddAsync(request);
        request = home.NewJointAccount(AccountKind.Savings, 1_000_00);
        request.Name = "Rainy day";
        savings = await home.AddAsync(request);
        await ItemAsync("Wages", RecurringKind.Income, 1_000_00, (await home.AddCategoryAsync(CategoryKind.Income)).Id);
        await ItemAsync("Costs", RecurringKind.Bill, -600_00, (await home.AddCategoryAsync()).Id);
        saving = await api.CreateRecurringItemAsync(new()
        {
            Name = "Savings", Kind = RecurringKind.Transfer, AccountId = everyday.Id, OtherAccountId = savings.Id, AmountCents = -500_00, Frequency = Frequency.Monthly, FirstDue = Day(2027, 1, 15), MatchText = "SAVE",
        }, Ct);
    }

    public async ValueTask DisposeAsync()
    {
        home?.Dispose();
        browser?.Dispose();
        await host.DisposeAsync();
    }

    private Task<RecurringItem> ItemAsync(string name, RecurringKind kind, long cents, string category) => api.CreateRecurringItemAsync(new()
    {
        Name = name, Kind = kind, AccountId = everyday.Id, AmountCents = cents, Frequency = Frequency.Weekly, FirstDue = Day(2027, 1, 4), MatchText = name, CategoryId = category,
    }, Ct);

    private Task<Goal> GoalAsync(string name, long target, Account account, Google.Type.Date? by = null) =>
        home.PostAsync<Goal>("/prospera/v1/goals", new CreateGoalRequest { Name = name, AccountId = account.Id, TargetCents = target, TargetDate = by });

    private async Task<Scenario> ScenarioAsync(string name, params ScenarioChange[] changes)
    {
        var scenario = await api.CreateScenarioAsync(new() { Name = name }, Ct);
        foreach (var change in changes) scenario = await api.AddChangeAsync(new() { ScenarioId = scenario.Id, Change = change }, Ct);
        return scenario;
    }

    private Task<CompareScenariosResponse> CompareAsync(Scenario scenario, int years) =>
        api.CompareScenariosAsync(new() { Years = years, Combinations = { new Combination { ScenarioIds = { scenario.Id } } } }, Ct);

    /// <summary>Childcare of $150 each Monday from 1 March to 29 August: 26 of them in 26 weeks.</summary>
    private ScenarioChange Childcare => new()
    {
        AddFlow = new() { Name = "Childcare", Kind = RecurringKind.Bill, AccountId = everyday.Id, AmountCents = 150_00, Frequency = Frequency.Weekly, First = Day(2027, 3, 1), Last = Day(2027, 8, 29) },
    };

    private static ScenarioChange Spend(string name, long cents, Google.Type.Date on, Account from) => new() { OneOff = new() { On = on, FromAccountId = from.Id, AmountCents = cents, Name = name } };

    private async Task<string> WordsAsync(string page) => Spaces().Replace(WebUtility.HtmlDecode(Tags().Replace(await browser.ReadPageAsync(page), " ")), " ");

    [GeneratedRegex("<[^>]*>")] private static partial Regex Tags();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();

    [Fact]
    public async Task A_cost_that_lasts_six_months_is_told_while_it_lasts()
    {
        var scenario = await ScenarioAsync("Childcare", Childcare, Spend("Pram", 900_00, Day(2027, 2, 20), everyday));

        var summary = (await CompareAsync(scenario, 1)).Combinations[0].Summary;

        var stretches = summary.WeekToWeek.Stretches;
        Assert.Equal([(Day(2026, 12, 28), Day(2027, 2, 28)), (Day(2027, 3, 1), Day(2027, 8, 29)), (Day(2027, 8, 30), Day(2027, 12, 31))], stretches.Select(s => (s.From, s.To)));
        Assert.Equal([0L, -3_900_00L, 0L], stretches.Select(s => s.DifferenceCents));
        // $250, less the $15 that eight Mondays from 5 July cost more: $120 over 26 weeks.
        Assert.Equal((-150_00, 245_38, false), (stretches[1].WeeklyDifferenceCents, stretches[1].WeeklyLeftCents, stretches[1].Short));
        Assert.Equal([-75_00L, -75_00L], stretches[1].People.Select(p => p.WeeklyDifferenceCents));
        var once = Assert.Single(summary.WeekToWeek.Once);
        Assert.Equal(("Pram", Day(2027, 2, 20), -900_00), (once.Name, once.On, once.Cents));

        var page = await WordsAsync($"/prospera/whatif/{scenario.Id}?years=1");
        foreach (var words in new[] { page, await WordsAsync($"/prospera/whatif?with={scenario.Id}&years=1") })
        {
            Assert.Contains("$150 less a week", words);
            Assert.Contains(" From 1 Mar 2027 to 29 Aug 2027. About $245 a week is left over then. On today's plan it is $395. $900 goes out once, on 20 Feb 2027: Pram. From 30 Aug 2027 on: the same as on today's plan.", words);
            Assert.Contains("No everyday, offset or savings account goes below zero.", words);
            Assert.True(words.IndexOf("$150 less a week", StringComparison.Ordinal) < words.IndexOf("$4,800 worse off", StringComparison.Ordinal));
            // The graph of cash is the one that shows, and net worth's the next.
            Assert.Contains(" Cash Net worth ", words);
            Assert.DoesNotContain("How far net worth is from today's plan", words);
        }

        Assert.Contains($"By each person's share of the accounts: {home.Alex.DisplayName} $75 less, {home.Sam.DisplayName} $75 less.", page);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public async Task The_weeks_add_up_to_the_forecasts_own_figures_for_each_person_too(int years)
    {
        var scenario = await ScenarioAsync("Busy", Childcare, Spend("Boat", 30_000_00, Day(2027, 3, 1), everyday), new ScenarioChange { ChangeFlow = new() { FlowId = saving.Id, From = Day(2027, 2, 1), AmountCents = 250_00 } });

        var money = (await CompareAsync(scenario, years)).Combinations[0].Summary.WeekToWeek;

        Assert.Equal(await FlowAsync(""), money.Stretches.Sum(s => s.DifferenceCents) + money.Once.Sum(o => o.Cents) + money.TaxDifferenceCents);
        foreach (var person in new[] { home.Alex, home.Sam })
        {
            // Half of the boat is each one's.
            Assert.Equal(await FlowAsync(person.Id), money.Stretches.Sum(s => s.People.Single(p => p.PersonId == person.Id).DifferenceCents) - 15_000_00);
        }

        async Task<long> FlowAsync(string person)
        {
            var with = await api.RunForecastAsync(new() { Years = years, PersonId = person, ScenarioIds = { scenario.Id } }, Ct);
            return Of(with) - Of(await api.RunForecastAsync(new() { Years = years, PersonId = person }, Ct));
            static long Of(RunForecastResponse run) => run.Points.Sum(p => p.MoneyInCents - p.MoneyOutCents + p.OneOffCents);
        }
    }

    [Fact]
    public async Task An_account_that_runs_out_is_named_with_when_how_low_and_for_how_long()
    {
        // By 1 March there is $20,000 + 9 x $400 - 2 x $500 = $22,600. 26 weeks and six
        // transfers after the boat it would be at $0 but for nine Mondays at $15 more, so it is above zero a week later, on 6 September.
        var boat = Spend("Boat", 30_000_00, Day(2027, 3, 1), everyday);
        var scenario = await ScenarioAsync("Boat", boat);

        var compared = await CompareAsync(scenario, 1);

        Assert.Empty(compared.Baseline.Summary.BelowZero);
        var below = Assert.Single(compared.Combinations[0].Summary.BelowZero);
        Assert.Equal((everyday.Id, Day(2027, 3, 1), -7_400_00, Day(2027, 3, 1), 189), (below.AccountId, below.From, below.LowestCents, below.LowestOn, below.Days));
        var words = await WordsAsync($"/prospera/whatif/{scenario.Id}?years=1");
        Assert.Contains("$30,000 out of your cash, once On 1 Mar 2027: Boat.", words);
        Assert.Contains("Runs short Everyday would go below zero from 1 Mar 2027, down to \u2212$7,400 on 1 Mar 2027. It is below zero on 189 days. On today's plan it never does.", words);

        // One that is below zero on today's plan already, for all of the 369 days, says only what changes.
        var request = home.NewJointAccount(opening: -50_00);
        request.Name = "Bills";
        var bills = await home.AddAsync(request);
        var also = await WordsAsync($"/prospera/whatif/{scenario.Id}?years=1");
        Assert.Contains("On today's plan it never does. No change Bills goes below zero from 28 Dec 2026, down to \u2212$50, just as on today's plan.", also);
        var (deeper, sooner) = (await ScenarioAsync("Fee", Spend("Fee", 100_00, Day(2027, 3, 1), bills)),
            await ScenarioAsync("Top up", new ScenarioChange { OneOff = new() { On = Day(2027, 1, 8), ToAccountId = bills.Id, AmountCents = 100_00, Name = "Gift" } }));
        Assert.Contains("Worse Bills would go below zero from 28 Dec 2026, down to \u2212$150, not \u2212$50. It is below zero on 369 days, as on today's plan.", await WordsAsync($"/prospera/whatif/{deeper.Id}?years=1"));
        Assert.Contains("Better Bills would go below zero from 28 Dec 2026, down to \u2212$50. It is below zero on 11 days. On today's plan it is on 369.", await WordsAsync($"/prospera/whatif/{sooner.Id}?years=1"));
    }

    [Fact]
    public async Task A_goal_wanted_within_a_month_is_in_time_by_the_day()
    {
        // $500 arrives on the 15th of January, and the 20th from January when it is put off: both by the end of the month.
        await GoalAsync("Fence", 1_500_00, savings, Day(2027, 1, 16));
        var fee = await ScenarioAsync("Fee", Spend("Fee", 100_00, Day(2027, 1, 10), savings),
            new ScenarioChange { OneOff = new() { On = Day(2027, 1, 20), ToAccountId = savings.Id, AmountCents = 100_00, Name = "Back" } });

        var compared = await api.CompareScenariosAsync(new() { Years = 1, Combinations = { new Combination { ScenarioIds = { fee.Id } } } }, Ct);

        var (was, now) = (compared.Baseline.Summary.Goals[0], compared.Combinations[0].Summary.Goals[0]);
        Assert.Equal((Day(2027, 1, 31), true, Day(2027, 1, 31), false), (was.ReachedOn, was.InTime, now.ReachedOn, now.InTime));
        Assert.Equal(GoalStatus.OnTrack, (await home.GetAsync<ListGoalProgressResponse>("/prospera/v1/goals:progress")).Goals[0].Status);
        Assert.Contains("Too late Fence: there by the end of January 2027, the same month as on today's plan. That is after 16 Jan 2027, when it is wanted.", await WordsAsync($"/prospera/whatif/{fee.Id}?years=1"));
    }

    [Fact]
    public async Task Goals_say_how_much_later_and_when_savings_fall_short_again()
    {
        // Savings are $1,000 and $500 more each month: $2,000 by the end of February, and $5,000, for both goals, by the end of August.
        await GoalAsync("Buffer", 2_000_00, savings);
        await GoalAsync("Trip", 3_000_00, savings, Day(2027, 12, 31));
        var old = await home.AddAsync(home.NewJointAccount(AccountKind.Savings));
        await GoalAsync("Old one", 100_00, old);
        await home.PostAsync<Account>($"/prospera/v1/accounts/{old.Id}:close", new CloseAccountRequest { Version = old.Version, ClosedOn = Day(2026, 12, 28) });
        // Half as much from February: $1,500 then $250 a month, so two and fourteen months from January.
        var less = await ScenarioAsync("Save less", new ScenarioChange { ChangeFlow = new() { FlowId = saving.Id, From = Day(2027, 2, 1), AmountCents = 250_00 } });
        // $3,500 on 15 May is $1,500 after the car. June makes it $2,000 again, and December $5,000.
        var car = await ScenarioAsync("Car", Spend("Car", 2_000_00, Day(2027, 5, 20), savings));

        var compared = await api.CompareScenariosAsync(new() { Years = 5, Combinations = { new Combination { ScenarioIds = { less.Id } }, new Combination { ScenarioIds = { car.Id } } } }, Ct);

        var progress = (await home.GetAsync<ListGoalProgressResponse>("/prospera/v1/goals:progress")).Goals;
        Assert.Equal(progress.Select(g => (g.Goal.Id, g.ForecastDate)), compared.Baseline.Summary.Goals.Select(g => (g.GoalId, g.ReachedOn)));
        Assert.Equal([Day(2027, 2, 28), Day(2027, 8, 31), null], compared.Baseline.Summary.Goals.Select(g => g.ReachedOn));
        Assert.Equal([Day(2027, 3, 31), Day(2028, 3, 31), null], compared.Combinations[0].Summary.Goals.Select(g => g.ReachedOn));
        Assert.Equal([true, true, false], compared.Combinations[0].Summary.Goals.Select(g => g.InForecast));
        var buffer = compared.Combinations[1].Summary.Goals[0];
        Assert.Equal((Day(2027, 2, 28), Day(2027, 5, 31), Day(2027, 6, 30)), (buffer.ReachedOn, buffer.ShortAgainOn, buffer.BackOn));

        // The goals look ten years ahead even over one year.
        var words = await WordsAsync($"/prospera/whatif/{less.Id}?years=1");
        Assert.Contains("No change As much to spend or save each week as on today's plan.", words);
        Assert.Contains("Later Buffer: 1 month later, by the end of March 2027 instead of February 2027.", words);
        Assert.Contains("Later Trip: 7 months later, by the end of March 2028 instead of August 2027. That is after 31 Dec 2027, when it is wanted.", words);
        Assert.Contains("Not forecast Old one: its account isn't in the forecast, so this doesn't say what the choice does to it.", words);
        words = await WordsAsync($"/prospera/whatif?with={car.Id}&years=1");
        Assert.Contains("Falls back Buffer: there by the end of February 2027, but short again by the end of May 2027. It is there again by the end of June 2027. On today's plan it stays there.", words);
        Assert.Contains("Later Trip: 4 months later, by the end of December 2027 instead of August 2027.", words);
        Assert.Contains("Old one can't be forecast here", words);
    }
}
