using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Foyer.Tests;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;
using Prospera.Server.Web;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>
/// What the settings of budgets, bills, transfers and forecasts change where the records are needed to show it, each by a change made as the Settings page makes it, while the server runs. The rest
/// are in the unit tests.
/// </summary>
public class PlanningSettingsTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task ChooseAsync(HttpClient who, string setting, string value) =>
        (await who.PutAsJsonAsync("/v1/settings/prospera." + setting, new { value }, Ct)).EnsureSuccessStatusCode();

    /// <summary>For themselves alone.</summary>
    private static async Task ChooseOwnAsync(HttpClient who, string setting, string value) =>
        (await who.PutAsJsonAsync("/v1/people/me/settings/prospera." + setting, new { value }, Ct)).EnsureSuccessStatusCode();

    [Fact, Setting("prospera.safe_window")]
    public async Task Safe_to_spend_and_the_warnings_look_as_far_as_chosen()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        await scene.WorkedExampleWithBillsAsync();
        Assert.Equal(35, (await scene.Api.GetSafeToSpendAsync(BudgetScene.Joint, Ct)).Days.Count);
        var holding = await scene.Home.AddAsync(scene.Home.NewJointAccount(AccountKind.Transaction, 10_00));
        await scene.ItemAsync("Water", RecurringKind.Bill, holding, -90_00, Day(2027, 1, 14), categoryId: (await scene.Home.AddCategoryAsync()).Id);
        Assert.Contains(await scene.Api.ListAccountShortfallsAsync(Ct), s => s.AccountId == holding.Id);

        await ChooseAsync(scene.Home.Client, "safe_window", "14");

        Assert.Equal(14, (await scene.Api.GetSafeToSpendAsync(BudgetScene.Joint, Ct)).Days.Count);
        // It's due on the 21st day.
        Assert.DoesNotContain(await scene.Api.ListAccountShortfallsAsync(Ct), s => s.AccountId == holding.Id);
    }

    [Fact, Setting("prospera.missed_for")]
    public async Task What_was_missed_is_warned_of_for_as_long_as_chosen()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var rent = (await scene.Home.AddCategoryAsync()).Id;
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 1), 5000_00);
        // 36 days ago.
        await scene.ItemAsync("Rent", RecurringKind.Bill, scene.Everyday, -10_00, Day(2026, 11, 19), categoryId: rent, last: Day(2026, 11, 19));
        Assert.Empty((await scene.Api.GetSafeToSpendAsync(BudgetScene.Joint, Ct)).Missed);

        await ChooseAsync(scene.Home.Client, "missed_for", "60");

        Assert.Equal("Rent", Assert.Single((await scene.Api.GetSafeToSpendAsync(BudgetScene.Joint, Ct)).Missed).Name);
    }

    [Fact, Setting("prospera.recurring_ahead"), Setting("prospera.budget_opens"), Setting("prospera.budget_period")]
    public async Task Pages_open_and_look_ahead_as_chosen()
    {
        var subject = ProsperaFixture.NewSubject();
        await using var host = fixture.OnNewDatabase(BudgetScene.Today);
        using var home = await CreateAsync(fixture, host, subject);
        var api = new ProsperaApiClient(home.Client);
        var own = await home.AddAsync(AccountKind.Transaction, 1000_00);
        await home.AddAsync(home.NewJointAccount(AccountKind.Transaction, 1000_00));
        // 48 days away.
        await api.CreateRecurringItemAsync(new() { Name = "Car insurance", Kind = RecurringKind.Bill, AccountId = own.Id, CategoryId = (await home.AddCategoryAsync()).Id, AmountCents = -900_00, Frequency = Frequency.Yearly, FirstDue = Day(2027, 2, 11), MatchText = "INSURANCE" }, Ct);
        using var browser = await ProsperaFixture.PageClientAsync(host, subject);

        const string bills = "/prospera/recurring?show=weeks", none = "Nothing is due";
        var page = await browser.ReadPageAsync(bills);
        Assert.Contains("5 weeks", page);
        Assert.Contains(none, page);
        await ChooseAsync(home.Client, "recurring_ahead", "56");
        page = await browser.ReadPageAsync(bills);
        Assert.Contains("8 weeks", page);
        Assert.Contains("Due in the next eight weeks", page);
        Assert.DoesNotContain(none, page);
        Assert.Matches("due-rows\"[^>]*>\\s*<li", page);

        // The one it opens on is the one an address needn't say, so a link to the other says it.
        page = await browser.ReadPageAsync("/prospera/week");
        Assert.Contains($"budget={home.Alex.Id}", page);
        Assert.DoesNotContain("budget=joint", page);
        Assert.Contains("view=month", page);
        await ChooseOwnAsync(home.Client, "budget_opens", "own");
        await ChooseOwnAsync(home.Client, "budget_period", "month");
        page = await browser.ReadPageAsync("/prospera/week");
        Assert.Contains("budget=joint", page);
        Assert.DoesNotContain($"budget={home.Alex.Id}", page);
        Assert.Contains("view=week", page);
        // What an address says goes first.
        Assert.Contains("budget=joint", await browser.ReadPageAsync("/prospera/week?budget=joint&view=week"));
    }

    [Fact, Setting("prospera.first_graph"), Setting("prospera.each_person")]
    public async Task Two_people_each_get_their_own_forecast_and_the_same_question_is_worked_out_once()
    {
        await using var host = fixture.OnNewDatabase(BudgetScene.Today);
        var subjects = new[] { ProsperaFixture.NewSubject("one"), ProsperaFixture.NewSubject("two") };
        using var one = await CreateAsync(fixture, host, subjects[0]);
        await one.AddAsync(one.NewJointAccount(AccountKind.Transaction, 1000_00));
        using var two = await fixture.ApiClientAsync(host, Server.Auth.ProsperaRoles.Member, subjects[1]);
        await two.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { PersonId = one.Sam.Id });
        using var first = await ProsperaFixture.PageClientAsync(host, subjects[0]);
        using var second = await ProsperaFixture.PageClientAsync(host, subjects[1]);
        await ChooseOwnAsync(one.Client, "each_person", "1");
        await ChooseOwnAsync(one.Client, "first_graph", "balances");
        const string forecast = "/prospera/forecast";
        var memory = host.Services.GetRequiredService<HouseholdMemory>();
        // Who they are in Foyer is written down the first time each of them asks, which moves everything on once.
        foreach (var api in new[] { one.Client, two }) await api.GetStringAsync("/prospera/v1/me", TestContext.Current.CancellationToken);

        var before = memory.WorkedOut;
        Assert.True(IsEach(await first.ReadPageAsync(forecast)));
        Assert.Equal(1, memory.WorkedOut - before);
        Assert.False(IsEach(await second.ReadPageAsync(forecast)));
        Assert.Equal(2, memory.WorkedOut - before);
        Assert.True(IsEach(await first.ReadPageAsync(forecast)));
        Assert.Equal(2, memory.WorkedOut - before);
        Assert.Matches("aria-current=\"true\"[^>]*>Balances", await first.ReadPageAsync(forecast));
        Assert.Matches("aria-current=\"true\"[^>]*>Cash", await second.ReadPageAsync(forecast));
        Assert.Matches("aria-current=\"true\"[^>]*>Cash", await first.ReadPageAsync(forecast + "?show=cash"));

        // Now they choose the same, which moves the settings on, and one answer does for both.
        await ChooseOwnAsync(two, "each_person", "1");
        Assert.True(IsEach(await second.ReadPageAsync(forecast)));
        var worked = memory.WorkedOut;
        Assert.True(IsEach(await first.ReadPageAsync(forecast)));
        Assert.Equal(0, memory.WorkedOut - worked);

        // The switch is for this screen, on or off, whatever the person chose.
        await first.SendFormAsync(forecast, "/prospera/forecast/people", ("people", "0"));
        Assert.False(IsEach(await first.ReadPageAsync(forecast)));
        Assert.True(IsEach(await second.ReadPageAsync(forecast)));

        static bool IsEach(string page) => Regex.IsMatch(page, "aria-pressed=\"true\">(?:(?!</button>).)*Show each person", RegexOptions.Singleline);
    }

    /// <summary>Each person's own, and the switch under the graph is for that screen. It only hides: the answer is the same one.</summary>
    [Fact, Setting("prospera.likely_range")]
    public async Task The_likely_range_is_each_persons_own_to_show()
    {
        await using var host = fixture.OnNewDatabase(BudgetScene.Today);
        var subject = ProsperaFixture.NewSubject();
        using var home = await CreateAsync(fixture, host, subject);
        var request = home.NewAccount(AccountKind.Transaction, 50_000_00);
        request.OpeningDate = On(BudgetScene.Today.AddDays(-7 * 100));
        var everyday = await home.AddAsync(request);
        for (var week = 90; week >= 0; week--) await home.SpendAsync(everyday, On(BudgetScene.Today.AddDays((-7 * week) - 1)), -(200_00 + (week * 37 % 11 * 30_00)), "Any Shop");
        using var browser = await ProsperaFixture.PageClientAsync(host, subject);
        const string forecast = "/prospera/forecast", words = "about eight times in ten";

        Assert.Contains(words, await browser.ReadPageAsync(forecast));
        await ChooseOwnAsync(home.Client, "likely_range", "0");
        var page = await browser.ReadPageAsync(forecast);
        Assert.DoesNotContain(words, page);
        Assert.Contains("id=\"at-hand-year-narrow\"", page);
        await browser.SendFormAsync(forecast, "/prospera/forecast/range", ("likely", "1"));
        Assert.Contains(words, await browser.ReadPageAsync(forecast));

        static Google.Type.Date On(DateOnly on) => new() { Year = on.Year, Month = on.Month, Day = on.Day };
    }

    /// <summary>It is the value in force that counts, whoever set it: the home, or whoever runs Foyer with a limit or a fixed value.</summary>
    [Fact]
    public async Task A_setting_that_changes_ends_what_is_remembered_whoever_changed_it()
    {
        var subject = ProsperaFixture.NewSubject();
        await using var host = fixture.OnNewDatabase(BudgetScene.Today, chosen: ("Foyer:RunBy", subject));
        using var home = await CreateAsync(fixture, host, subject);
        await home.AddAsync(home.NewJointAccount(AccountKind.Transaction, 1000_00));
        var memory = host.Services.GetRequiredService<HouseholdMemory>();
        var choices = host.Services.GetRequiredService<HomeChoices>();
        Assert.Equal(1, await WorkedOutAsync());
        Assert.Equal(0, await WorkedOutAsync());

        await ChooseAsync(home.Client, "late_for", "20");
        Assert.Equal(1, await WorkedOutAsync());
        // Chosen as it is already.
        await ChooseAsync(home.Client, "late_for", "20");
        Assert.Equal(0, await WorkedOutAsync());

        await RunAsync(new { most = 16 }, null);
        Assert.Equal(16, choices.Get(Server.ProsperaSettings.LateFor));
        Assert.Equal(1, await WorkedOutAsync());
        await RunAsync(new { value = "9", locked = true }, new { most = 16 });
        Assert.Equal(9, choices.Get(Server.ProsperaSettings.LateFor));
        Assert.Equal(1, await WorkedOutAsync());
        Assert.Equal(0, await WorkedOutAsync());
        // A limit that changes nothing in force leaves what is remembered.
        await RunAsync(new { }, new { value = "9", locked = true });
        Assert.Equal(1, await WorkedOutAsync());
        await RunAsync(new { most = 20 }, null);
        Assert.Equal(0, await WorkedOutAsync());

        async Task<int> WorkedOutAsync()
        {
            var before = memory.WorkedOut;
            await home.Client.CallAsync<RunForecastResponse>(HttpMethod.Post, "/prospera/v1/forecast:run", new RunForecastRequest { Years = 1 });
            return memory.WorkedOut - before;
        }

        async Task RunAsync(object says, object? seen) =>
            (await home.Client.PutAsJsonAsync<object>("/v1/running/settings/prospera.late_for", seen is null ? new { says } : new { says, seen }, Ct)).EnsureSuccessStatusCode();
    }

    [Fact, Setting("prospera.forecasts_remembered"), Setting("prospera.forecast_memory")]
    public async Task As_many_answers_are_kept_and_as_much_memory_used_as_chosen()
    {
        await using var host = fixture.OnNewDatabase(BudgetScene.Today);
        using var home = await CreateAsync(fixture, host);
        var chosen = new Chosen().With(Server.ProsperaSettings.ForecastsRemembered, 10).With(Server.ProsperaSettings.ForecastMemory, 4);
        var memory = new HouseholdMemory(host.Services.GetRequiredService<IServiceScopeFactory>(), host.Services.GetRequiredService<HouseholdClock>(), host.Services.GetRequiredService<IHostApplicationLifetime>(),
            new HttpContextAccessor(), new HomeChoices(chosen), new Foyer.HomeMemory(1L << 30), Microsoft.Extensions.Logging.Abstractions.NullLogger<HouseholdMemory>.Instance);

        for (var i = 0; i < 15; i++) await AskAsync($"{i}", 1);
        Assert.Equal(10, memory.Kept.Count);
        for (var i = 0; i < 4; i++) await AskAsync($"large {i}", 1_500_000);
        Assert.InRange(memory.Kept.Bytes, 1_500_000, 4_000_000);
        var before = memory.WorkedOut;
        await AskAsync("too large", 4_000_001);
        await AskAsync("too large", 4_000_001);
        Assert.Equal(2, memory.WorkedOut - before);

        Task<string> AskAsync(string question, long bytes) =>
            fixture.WithDatabaseAsync(db => memory.AskAsync<string>(db, question, (_, _) => Task.FromResult(() => Task.FromResult(question)), _ => bytes, Ct), host);
    }

    [Fact]
    public async Task Only_the_years_offered_can_be_asked_for_and_what_was_saved_before_still_works()
    {
        var subject = ProsperaFixture.NewSubject();
        await using var host = fixture.OnNewDatabase(BudgetScene.Today);
        using var home = await CreateAsync(fixture, host, subject);
        await home.AddAsync(home.NewJointAccount(AccountKind.Transaction, 1000_00));
        using var browser = await ProsperaFixture.PageClientAsync(host, subject);

        await ChooseAsync(home.Client, "horizons", "2,8");

        var page = await browser.ReadPageAsync("/prospera/forecast");
        Assert.Contains("years=2", page);
        Assert.Contains("years=8", page);
        Assert.DoesNotContain("years=10", page);
        Assert.Equal(2028, (await RunAsync(2)).End.Year);
        // The five years that the assumptions have from before.
        Assert.Equal(2031, (await RunAsync(0)).End.Year);
        await Assert.ThrowsAnyAsync<Exception>(() => RunAsync(10));

        Task<RunForecastResponse> RunAsync(int years) => new ProsperaApiClient(home.Client).RunForecastAsync(new() { Years = years }, Ct);
    }
}
