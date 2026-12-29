using System.Diagnostics;
using System.Net.Http.Json;
using Foyer.Tests;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Web;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>What a forecast makes of an amount that changed for good, or was over, and what it says of it. Each test has its own database, because a forecast is of everything in it.</summary>
public class ForecastSignalTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    /// <summary>A Monday, so the weeks end the day before.</summary>
    private static readonly DateOnly Today = new(2026, 12, 28);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<RunForecastResponse> RunAsync(Household home) => home.PostAsync<RunForecastResponse>("/prospera/v1/forecast:run", new RunForecastRequest { Years = 1 });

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

    /// <summary>$500 a week for 47 weeks, and since then $600 to someone else.</summary>
    private static async Task RentAsync(Household home, Account from)
    {
        for (var week = 51; week >= 0; week--) await home.SpendAsync(from, Friday(week), week < 5 ? -600_00 : -500_00, week < 5 ? "Other Homes" : "Any Agent");
        // The records go to the last day of the weeks.
        await home.SpendAsync(from, Day(2026, 12, 27), 1);
    }

    private static async Task ChooseAsync(Household home, string setting, string value) =>
        (await home.Client.PutAsJsonAsync("/v1/settings/prospera." + setting, new { value }, Ct)).EnsureSuccessStatusCode();

    [Fact]
    public async Task Rent_that_moved_goes_on_at_the_new_amount_and_the_page_says_so()
    {
        await using var host = fixture.OnNewDatabase(Today);
        var subject = ProsperaFixture.NewSubject();
        using var home = await CreateAsync(fixture, host, subject);
        await RentAsync(home, await OpenAsync(home));

        var run = await RunAsync(home);

        Assert.Equal(600_00, Weekly(run, ForecastGapKind.SpendingFromHistory));
        var changed = Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.LevelChanged);
        Assert.Equal((600_00, 500_00, Day(2026, 11, 23), Day(2026, 11, 23), Day(2026, 12, 27)), (changed.WeeklyCents, changed.WeeklyBeforeCents, changed.ChangedOn, changed.HistoryFrom, changed.HistoryTo));
        Assert.Contains("from about $500 a week to $600 in the week of 23 November 2026", changed.Message);
        Assert.All(run.Gaps, g => Assert.DoesNotContain("Agent", g.Message, StringComparison.OrdinalIgnoreCase));
        Assert.Equal([HindsightKind.PlainAverage, HindsightKind.SeldomAndLarge, HindsightKind.UsualSizes, HindsightKind.Levels], run.Hindsight.Ways.Select(w => w.Kind));
        using var browser = await ProsperaFixture.PageClientAsync(host, subject);
        var page = await browser.ReadPageAsync("/prospera/forecast/details");
        Assert.Contains(changed.Message, page);
        Assert.Contains("<summary>How well this would have done</summary>", page);
    }

    /// <summary>The same rent as it was before any of this: eight of $500 and five of $600 in 13 weeks.</summary>
    [Fact, Setting("prospera.leave_out_unusual")]
    public async Task Turned_off_it_is_the_average_there_was()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        await RentAsync(home, await OpenAsync(home));
        Assert.Equal(600_00, Weekly(await RunAsync(home), ForecastGapKind.SpendingFromHistory));

        await ChooseAsync(home, "leave_out_unusual", "false");

        var run = await RunAsync(home);
        Assert.Equal(538_47, Weekly(run, ForecastGapKind.SpendingFromHistory));
        Assert.DoesNotContain(run.Gaps, g => g.Kind == ForecastGapKind.LevelChanged || g.OneOffs.Any(o => o.Unusual));
        Assert.Null(run.Hindsight);
    }

    [Fact]
    public async Task Savings_that_were_raised_go_on_at_the_new_amount()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var (everyday, savings) = (await OpenAsync(home), await OpenAsync(home, AccountKind.Savings, 1_000_00));
        for (var week = 51; week >= 0; week--) await MoveAsync(home, everyday, savings, Friday(week), week < 8 ? 350_00 : 200_00);
        await home.SpendAsync(everyday, Day(2026, 12, 27), -1);

        var run = await RunAsync(home);

        Assert.Equal(350_00, Weekly(run, ForecastGapKind.TransfersFromHistory));
        Assert.Contains("from about $200 a week to $350", Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.LevelChanged).Message);
    }

    /// <summary>$2,600 a fortnight until eight weeks ago, and $3,700 from someone else since.</summary>
    [Fact]
    public async Task A_new_job_replaces_the_old_one()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var everyday = await OpenAsync(home);
        for (var week = 50; week >= 0; week -= 2) await home.SpendAsync(everyday, Friday(week), week < 8 ? 3_700_00 : 2_600_00, week < 8 ? "New Employer" : "Old Employer");
        await home.SpendAsync(everyday, Day(2026, 12, 27), -1);

        var run = await RunAsync(home);

        Assert.Equal(1_850_00, Weekly(run, ForecastGapKind.IncomeFromHistory));
        Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.LevelChanged);
    }

    /// <summary>$200 saved each week, and $1,000 a week taken out for four weeks of leave that ended seven weeks ago.</summary>
    [Fact]
    public async Task A_holiday_from_savings_that_is_over_does_not_go_on()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var (everyday, savings) = (await OpenAsync(home), await OpenAsync(home, AccountKind.Savings, 20_000_00));
        for (var week = 51; week >= 0; week--) await MoveAsync(home, everyday, savings, Friday(week), 200_00);
        for (var week = 10; week >= 7; week--) await MoveAsync(home, savings, everyday, Friday(week), 1_000_00);
        await home.SpendAsync(everyday, Day(2026, 12, 27), -1);

        var run = await RunAsync(home);

        var transfers = Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.TransfersFromHistory);
        Assert.Equal((200_00, savings.Id), (transfers.WeeklyCents, transfers.AccountId));
        Assert.Contains("and to nothing since", Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.LevelChanged).Message);
    }

    /// <summary>A pay that rose by more than a payment may differ is the recurring one now, and what it was isn't other money besides it.</summary>
    [Fact]
    public async Task A_recurring_pay_that_rose_is_not_counted_beside_what_it_was()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var everyday = await OpenAsync(home);
        for (var week = 51; week >= 0; week--) await home.SpendAsync(everyday, Friday(week), week < 9 ? 1_200_00 : 1_000_00, "Any Employer");
        await home.SpendAsync(everyday, Day(2026, 12, 27), -1);
        await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Pay", Kind = RecurringKind.Income, AccountId = everyday.Id, AmountCents = 1_200_00, Frequency = Frequency.Weekly, FirstDue = Day(2027, 1, 1), MatchText = "Any Employer",
        });

        Assert.Equal(0, Weekly(await RunAsync(home), ForecastGapKind.OtherIncomeFromHistory));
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
        await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Any", Kind = kind, AccountId = everyday.Id, AmountCents = sign * 2_000_00, Frequency = Frequency.Monthly, FirstDue = Day(2027, 1, 5), MatchText = "Any Agent",
        });

        var run = await RunAsync(home);

        Assert.Equal((2_900_00, Day(2026, 11, 18)), Assert.Single(Assert.Single(run.Gaps, g => g.Kind == leftOut).OneOffs) is var one ? (one.Cents, one.Date) : default);
        Assert.InRange(Weekly(run, average), 0, 1);
    }

    /// <summary>The figures are as good as anyone's, and nothing says what was left out, what changed or how well it would have done (ADR-0004).</summary>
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
        var told = (await new ProsperaApiClient(assistant).CompareScenariosAsync(new() { Years = 1 }, Ct)).Baseline.Forecast;

        Assert.Contains(own.Gaps, g => g.Kind == ForecastGapKind.LevelChanged);
        ForecastGapKind[] once = [ForecastGapKind.OneOffSpendingLeftOut, ForecastGapKind.OneOffIncomeLeftOut, ForecastGapKind.OneOffTransferLeftOut];
        foreach (var kind in once)
        {
            var said = Assert.Single(own.Gaps, g => g.Kind == kind);
            Assert.NotEmpty(said.OneOffs);
            Assert.NotEqual("", said.Message);
            Assert.Equal("", Assert.Single(told.Gaps, g => g.Kind == kind).Message);
        }

        Assert.Equal(own.Points[^1].NetWorthCents, told.Points[^1].NetWorthCents);
        Assert.DoesNotContain(told.Gaps, g => g.Kind == ForecastGapKind.LevelChanged || g.OneOffs.Count > 0);
        Assert.Null(told.Hindsight);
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
