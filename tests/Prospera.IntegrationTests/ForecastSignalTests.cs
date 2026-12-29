using System.Diagnostics;
using System.Net.Http.Json;
using Foyer.Tests;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>What a forecast makes of a payment that is far more than usual, and what it says of it. Each test has its own database, because a forecast is of everything in it.</summary>
public class ForecastSignalTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    /// <summary>A Monday, so the weeks end the day before.</summary>
    private static readonly DateOnly Today = new(2026, 12, 28);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<RunForecastResponse> RunAsync(Household home) => home.PostAsync<RunForecastResponse>("/prospera/v1/forecast:run", new RunForecastRequest { Years = 1 });

    private static Task<CompareScenariosResponse> CompareAsync(HttpClient client, CompareScenariosRequest request) =>
        client.CallAsync<CompareScenariosResponse>(HttpMethod.Post, "/prospera/v1/scenarios:compare", request);

    private static long Weekly(RunForecastResponse run, ForecastGapKind kind) => run.Gaps.Where(g => g.Kind == kind).Sum(g => g.WeeklyCents);

    private static Google.Type.Date On(DateOnly on) => Day(on.Year, on.Month, on.Day);

    /// <summary>The Friday of a week so many weeks ago. The last one is 0.</summary>
    private static Google.Type.Date Friday(int weeksAgo) => On(Today.AddDays((-7 * weeksAgo) - 3));

    private static async Task<Account> OpenAsync(Household home, AccountKind kind = AccountKind.Transaction, long opening = 200_000_00)
    {
        var request = home.NewAccount(kind, opening);
        request.OpeningDate = Day(2025, 12, 1);
        return await home.AddAsync(request);
    }

    private static async Task MoveAsync(Household home, Account from, Account to, Google.Type.Date day, long cents)
    {
        var (left, arrived) = (await home.SpendAsync(from, day, -cents, "Moved"), await home.SpendAsync(to, day, cents, "Moved"));
        // Prospera may have linked them by itself.
        if ((await home.GetAsync<Transaction>($"/prospera/v1/transactions/{left.Id}")).TransferTransactionId.Length > 0) return;
        await home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", new LinkTransferRequest { OutId = left.Id, InId = arrived.Id });
    }

    /// <summary>$50 of fuel a week for a year, and $900 for tyres in the same category last month.</summary>
    private static async Task TyresAsync(Household home)
    {
        var (from, car) = (await OpenAsync(home), (await home.AddCategoryAsync()).Id);
        for (var week = 51; week >= 0; week--) await home.SpendAsync(from, Friday(week), -50_00, "Any Fuel", car);
        await home.SpendAsync(from, Day(2026, 12, 1), -900_00, "Any Tyres", car);
        // The records go to the last day of the weeks.
        await home.SpendAsync(from, Day(2026, 12, 27), 1);
    }

    private static async Task ChooseAsync(Household home, string setting, string value) =>
        (await home.Client.PutAsJsonAsync("/v1/settings/prospera." + setting, new { value }, Ct)).EnsureSuccessStatusCode();

    [Fact]
    public async Task What_is_far_more_than_usual_is_not_repeated_and_the_page_says_so()
    {
        await using var host = fixture.OnNewDatabase(Today);
        var subject = ProsperaFixture.NewSubject();
        using var home = await CreateAsync(fixture, host, subject);
        await TyresAsync(home);

        var run = await RunAsync(home);

        Assert.Equal(50_00, Weekly(run, ForecastGapKind.SpendingFromHistory));
        var said = Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.OneOffSpendingLeftOut);
        Assert.Contains("One payment of $900.00 is far more than is usual for the category", said.Message);
        Assert.Equal((900_00, Day(2026, 12, 1), true), Assert.Single(said.OneOffs) is var one ? (one.Cents, one.Date, one.Unusual) : default);
        Assert.All(run.Gaps, g => Assert.DoesNotContain("Tyres", g.Message, StringComparison.OrdinalIgnoreCase));
        Assert.Equal([HindsightKind.PlainAverage, HindsightKind.SeldomAndLarge, HindsightKind.UsualSizes], run.Hindsight.Ways.Select(w => w.Kind));
        using var browser = await ProsperaFixture.PageClientAsync(host, subject);
        var page = await browser.ReadPageAsync("/prospera/forecast/details");
        Assert.Contains("$900.00 on 1 December 2026", page);
        Assert.Contains("<summary>How well this would have done</summary>", page);
    }

    /// <summary>$900 is too little for the rule there was before, so it is in the average: $1,550 over 13 weeks.</summary>
    [Fact, Setting("prospera.leave_out_unusual")]
    public async Task Turned_off_it_is_the_average_there_was()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        await TyresAsync(home);
        Assert.Equal(50_00, Weekly(await RunAsync(home), ForecastGapKind.SpendingFromHistory));

        await ChooseAsync(home, "leave_out_unusual", "false");

        var run = await RunAsync(home);
        Assert.Equal(119_24, Weekly(run, ForecastGapKind.SpendingFromHistory));
        Assert.DoesNotContain(run.Gaps, g => g.OneOffs.Count > 0);
        Assert.Null(run.Hindsight);
    }

    /// <summary>
    /// The same tyres with everything unusual counted: $1,550 over 13 weeks is $119.24, rounded up. Once a large one-off is from $900 they are one, as four weeks of the rest are only $200, and the
    /// forecast that was remembered is worked out again: $650 over 13 weeks. Less than $200 or more than $20,000 is no choice.
    /// </summary>
    [Fact, Setting("prospera.one_off_size")]
    public async Task From_what_size_a_large_one_off_is_left_out_is_the_homes_to_choose()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        await TyresAsync(home);
        await ChooseAsync(home, "leave_out_unusual", "false");
        Assert.Equal(119_24, Weekly(await RunAsync(home), ForecastGapKind.SpendingFromHistory));

        await ChooseAsync(home, "one_off_size", "900");

        var run = await RunAsync(home);
        Assert.Equal(50_00, Weekly(run, ForecastGapKind.SpendingFromHistory));
        var said = Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.OneOffSpendingLeftOut);
        Assert.StartsWith("One payment of $900.00 is far bigger than the rest since", said.Message);
        Assert.Equal((900_00, false), Assert.Single(said.OneOffs) is var one ? (one.Cents, one.Unusual) : default);
        foreach (var value in new[] { "199", "20001" }) Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await home.Client.PutAsJsonAsync("/v1/settings/prospera.one_off_size", new { value }, Ct)).StatusCode);
    }

    /// <summary>
    /// Two years of $100 a week and three times that in December, which the forecast has again next December. It is a choice of its own: turned off, every month is the same.
    /// By hand: the December of the year to today had four Mondays, $1,200 of $6,000, and that of the year before five, $1,500 of $6,200. A day in it had 2.3548 and 2.8485 times a day of the year, and the
    /// least counts, 2.3549 once evened out. The other 334 days share the rest: (365 - 31 x 2.3548) / 334 = 0.8742. The recent weeks end in a December that isn't over, so it goes by the last twelve full months,
    /// December to November: $1,500 and 48 Mondays of $100 are $6,300, and 364 of 365 days $6,282.74. A 52nd is $120.83, as money out is rounded up, $284.54 in December and $105.63 in any other. From July a week is
    /// 2.5% more, $123.85: $108.27 in October and $291.65 in December. For 30 days of June, 31 of October and 31 of December.
    /// </summary>
    [Fact, Setting("prospera.expect_dear_months")]
    public async Task A_december_that_is_dear_each_year_is_dear_in_the_forecast()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var request = home.NewAccount(AccountKind.Transaction, 90_000_00);
        request.OpeningDate = Day(2024, 12, 2);
        var (from, food) = (await home.AddAsync(request), await home.AddCategoryAsync());
        for (var on = Today.AddDays(-7 * 108); on < Today; on = on.AddDays(7)) await home.SpendAsync(from, On(on), on.Month == 12 ? -300_00 : -100_00, "Any Shop", food.Id);
        await home.SpendAsync(from, Day(2026, 12, 27), 1);

        var run = await RunAsync(home);

        long Out(RunForecastResponse of, int month) => of.Points.Single(p => (p.Date.Year, p.Date.Month) == (2027, month)).MoneyOutCents;
        Assert.Equal((452_70, 479_49, 1_291_60), (Out(run, 6), Out(run, 10), Out(run, 12)));
        var said = Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.SpendingFromHistory);
        Assert.Contains("Some months are dearer than others in each of the last 2 years", said.Message);
        Assert.Contains("the most is $284.54 a week in December", said.Message);
        // It begins a sentence there, with a capital.
        Assert.Contains($". {char.ToUpperInvariant(food.Name[0])}{food.Name[1..]} goes by the last twelve full months instead, as these weeks say too little of a year of it.", said.Message);
        // All of December 2024 isn't in two years back from today.
        Assert.Contains($"{food.Name}: December was $1,500.00 in 2025, and a usual month is $400.00.", said.Message);
        Assert.Equal(120_83, said.WeeklyCents);

        // What is unusual is another choice, and nothing here is.
        await ChooseAsync(home, "leave_out_unusual", "false");
        Assert.Equal(120_83, Weekly(await RunAsync(home), ForecastGapKind.SpendingFromHistory));

        await ChooseAsync(home, "leave_out_unusual", "true");
        await ChooseAsync(home, "expect_dear_months", "false");
        run = await RunAsync(home);
        // $1,900 over the 13 weeks is $146.16, and $149.81 from July: 31 days of it in either month. A week's odd cent falls on some days of it, so they are a cent apart.
        Assert.Equal((663_45, 663_44), (Out(run, 10), Out(run, 12)));
        Assert.DoesNotContain(run.Gaps, g => g.Message.Contains("dearer", StringComparison.Ordinal));
    }

    /// <summary>$2,000 a month to the agent, entered as a bill from January, and $2,900 to them once in November. The months before say nothing of that one.</summary>
    [Fact]
    public Task A_bill_that_only_begins_later_does_not_make_a_one_off_a_habit() =>
        OneBesidesAsync(RecurringKind.Bill, -1, ForecastGapKind.OneOffSpendingLeftOut, ForecastGapKind.SpendingFromHistory);

    /// <summary>The same for a pay and a bonus.</summary>
    [Fact]
    public Task A_pay_that_only_begins_later_does_not_make_a_bonus_a_habit() =>
        OneBesidesAsync(RecurringKind.Income, 1, ForecastGapKind.OneOffIncomeLeftOut, ForecastGapKind.OtherIncomeFromHistory);

    private async Task OneBesidesAsync(RecurringKind kind, int sign, ForecastGapKind leftOut, ForecastGapKind average)
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var everyday = await OpenAsync(home);
        for (var month = 1; month <= 12; month++) await home.SpendAsync(everyday, Day(2026, month, 5), sign * 2_000_00, "Any Agent");
        await home.SpendAsync(everyday, Day(2026, 11, 18), sign * 2_900_00, "Any Agent");
        // The records go to the last day of the weeks.
        await home.SpendAsync(everyday, Day(2026, 12, 27), -sign);
        var category = await home.AddCategoryAsync(kind == RecurringKind.Income ? CategoryKind.Income : CategoryKind.Spending);
        await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Any", Kind = kind, AccountId = everyday.Id, CategoryId = category.Id, AmountCents = sign * 2_000_00, Frequency = Frequency.Monthly, FirstDue = Day(2027, 1, 5), MatchText = "Any Agent",
        });

        var run = await RunAsync(home);

        Assert.Equal((2_900_00, Day(2026, 11, 18)), Assert.Single(Assert.Single(run.Gaps, g => g.Kind == leftOut).OneOffs) is var one ? (one.Cents, one.Date) : default);
        Assert.InRange(Weekly(run, average), 0, 1);
    }

    /// <summary>The figures are as good as anyone's, and nothing says what was left out or how well it would have done (ADR-0004).</summary>
    [Fact]
    public async Task An_assistant_has_the_better_figures_and_none_of_the_reasons()
    {
        await using var scene = await AssistantScene.EmptyAsync(fixture);
        var everyday = await OpenAsync(scene.Home);
        for (var week = 51; week >= 0; week--) await scene.Home.SpendAsync(everyday, On(AssistantScene.Today.AddDays((-7 * week) - 6)), week < 5 ? -600_00 : -500_00, "Any Agent");
        await scene.Home.SpendAsync(everyday, On(AssistantScene.Today.AddDays(-20)), -30_000_00, "Any Motors");
        // Each kind of one-off there is.
        await scene.Home.SpendAsync(everyday, On(AssistantScene.Today.AddDays(-22)), 40_000_00, "Any Sale");
        var savings = await OpenAsync(scene.Home, AccountKind.Savings, 1_000_00);
        for (var month = 1; month <= 10; month++) await MoveAsync(scene.Home, everyday, savings, Day(2026, month, 5), 100_00);
        await MoveAsync(scene.Home, everyday, savings, On(AssistantScene.Today.AddDays(-24)), 9_000_00);
        await scene.BothAllowAsync();
        using var assistant = await scene.AssistantAsync(fixture);

        var own = await RunAsync(scene.Home);
        var told = (await CompareAsync(assistant, new() { Years = 1 })).Baseline.Forecast;

        ForecastGapKind[] once = [ForecastGapKind.OneOffSpendingLeftOut, ForecastGapKind.OneOffIncomeLeftOut, ForecastGapKind.OneOffTransferLeftOut];
        foreach (var kind in once)
        {
            var said = Assert.Single(own.Gaps, g => g.Kind == kind);
            Assert.NotEmpty(said.OneOffs);
            Assert.NotEqual("", said.Message);
            Assert.Single(told.Gaps, g => g.Kind == kind);
        }

        Assert.Equal(own.Points[^1].NetWorthCents, told.Points[^1].NetWorthCents);
        Assert.Contains(told.Gaps, g => g.Kind == ForecastGapKind.SpendingFromHistory && g.WeeklyCents > 0);
        Assert.All(told.Gaps, g => Assert.Equal(("", 0), (g.Message, g.OneOffs.Count)));
        Assert.Null(told.Hindsight);
    }

    /// <summary>A saved what-if that ends a bill which was deleted since: a member is told which change and why, and an assistant only that there is one.</summary>
    [Fact]
    public async Task An_assistant_hears_of_a_change_that_cannot_be_made_and_not_why()
    {
        await using var scene = await AssistantScene.CreateAsync(fixture);
        var scenario = await scene.Home.PostAsync<Scenario>("/prospera/v1/scenarios", new CreateScenarioRequest { Name = "Cancel" });
        await scene.Home.PostAsync<Scenario>($"/prospera/v1/scenarios/{scenario.Id}/changes", new AddChangeRequest { Change = new() { EndFlow = new() { FlowId = scene.Power.Id, On = Day(2027, 3, 1) } } });
        await scene.Home.DeleteRawAsync($"/prospera/v1/recurring/{scene.Power.Id}");
        await scene.BothAllowAsync();
        using var assistant = await scene.AssistantAsync(fixture);
        var request = new CompareScenariosRequest { Years = 1, Combinations = { new Combination { ScenarioIds = { scenario.Id } } } };

        var own = Assert.Single(Assert.Single((await CompareAsync(scene.Home.Client, request)).Combinations).Forecast.LeftOut);
        var told = Assert.Single(Assert.Single((await CompareAsync(assistant, request)).Combinations).Forecast.LeftOut);

        Assert.True(own.Summary.Length > 0 && own.Reason.Length > 0);
        Assert.Equal((own.ScenarioId, own.ChangeId, "", ""), (told.ScenarioId, told.ChangeId, told.Summary, told.Reason));
    }
}

/// <summary>Every forecast waits for this once after a change, so it may not add much to one.</summary>
[Collection(TimedCollection.Name)]
public class ForecastSignalSpeedTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    private static readonly DateOnly Today = new(2026, 12, 28);

    /// <summary>60,000 payments over ten years in 30 categories: turned off, which is what a forecast took before, and on.</summary>
    [Fact]
    public async Task Ten_years_of_records_add_less_than_half_a_second()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var request = home.NewAccount(opening: 100_000_000_00);
        request.OpeningDate = Day(2017, 1, 1);
        var account = Guid.Parse((await home.AddAsync(request)).Id);
        var categories = new List<Guid>();
        for (var i = 0; i < 30; i++) categories.Add(Guid.Parse((await home.AddCategoryAsync()).Id));
        var ids = categories.ToArray();
        await fixture.WithDatabaseAsync(db => db.Database.ExecuteSqlAsync($"""
            INSERT INTO transactions (id, account_id, date, amount_cents, description, match_text, category_id, categorised_by, note, occurrence)
            SELECT gen_random_uuid(), {account}, DATE '2017-01-02' + i % 3646, -(500 + (i * 7919) % (CASE WHEN i % 12 = 0 THEN 200000 ELSE 15000 END)), 'Shop ' || i % 700, 'SHOP ' || chr(65 + i % 26) || chr(65 + i % 25),
                ({ids}::uuid[])[i % 30 + 1], 'Person', '', 1
            FROM generate_series(0, 59999) i
            """, ct), host);

        // Each is worked out again, since a setting that changed ends what is remembered. The first of each isn't timed.
        var (off, on) = (new List<long>(), new List<long>());
        for (var time = 0; time < 4; time++)
        {
            off.Add(await TimeAsync(false));
            on.Add(await TimeAsync(true));
        }

        var (before, with) = (off.Skip(1).Order().ElementAt(1), on.Skip(1).Order().ElementAt(1));
        TestContext.Current.TestOutputHelper?.WriteLine($"A forecast took {before} ms, and takes {with} ms");
        Assert.True(with - before < 500, $"It adds {with - before} ms to {before} ms.");

        async Task<long> TimeAsync(bool isOn)
        {
            (await home.Client.PutAsJsonAsync("/v1/settings/prospera.leave_out_unusual", new { value = isOn ? "true" : "false" }, ct)).EnsureSuccessStatusCode();
            var watch = Stopwatch.StartNew();
            await home.PostAsync<RunForecastResponse>("/prospera/v1/forecast:run", new RunForecastRequest { Years = 1 });
            return watch.ElapsedMilliseconds;
        }
    }
}
