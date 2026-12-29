using System.Diagnostics;
using System.Net.Http.Json;
using Foyer.Tests;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Web;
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
        // A year of records is too little for a likely range, and it says when that comes.
        Assert.Equal((LikelyRangeWait.LongerRecords, 0), (run.LikelyWaits, run.LikelyWaitsFor.Count));
        Assert.All(run.AtHand, a => Assert.False(a.HasLowCents || a.HasHighCents));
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

    /// <summary>Ninety weeks of uneven spending, on a card too. The line is the same accounts' balances to the cent, and the range is around it for as long as the household leaves out what is unusual.</summary>
    [Fact]
    public async Task Money_at_hand_has_a_likely_range_after_a_year_and_a_half()
    {
        await using var host = fixture.OnNewDatabase(Today);
        var subject = ProsperaFixture.NewSubject();
        using var home = await CreateAsync(fixture, host, subject);
        var accounts = new List<Account>();
        foreach (var (kind, opening) in new[] { (AccountKind.Transaction, 90_000_00L), (AccountKind.Savings, 20_000_00), (AccountKind.CreditCard, -1_000_00) })
        {
            var request = home.NewJointAccount(kind, opening);
            request.OpeningDate = Day(2025, 3, 1);
            accounts.Add(await home.AddAsync(request));
        }

        var food = (await home.AddCategoryAsync()).Id;
        for (var week = 89; week >= 0; week--) await home.SpendAsync(accounts[week % 5 == 0 ? 2 : 0], Friday(week), -(300_00 + (week * 37 % 11 * 40_00)), "Any Shop", food);
        // Both files go up to yesterday, so nothing is missing and the range starts at nothing.
        foreach (var account in new[] { accounts[0], accounts[2] }) await home.SpendAsync(account, Day(2026, 12, 27), 1);

        var run = await RunAsync(home);

        Assert.Equal(14, run.AtHand.Count);
        Assert.Equal(LikelyRangeWait.Unspecified, run.LikelyWaits);
        Assert.All(run.AtHand.Zip(run.Points), p => Assert.Equal((p.Second.Date, p.Second.BalancesCents.Sum()), (p.First.Date, p.First.Cents)));
        Assert.Equal((run.AtHand[0].Cents, run.AtHand[0].Cents), (run.AtHand[0].LowCents, run.AtHand[0].HighCents));
        Assert.True(run.AtHand[^1].LowCents < run.AtHand[^1].Cents && run.AtHand[^1].Cents < run.AtHand[^1].HighCents);
        Assert.Equal(run.AtHand.Select(a => a.HighCents - a.LowCents).Order(), run.AtHand.Select(a => a.HighCents - a.LowCents));
        using var browser = await ProsperaFixture.PageClientAsync(host, subject);
        Assert.Contains($"In 12 months, likely {MoneyText.Dollars(run.AtHand[^1].LowCents)} to {MoneyText.Dollars(run.AtHand[^1].HighCents)}: about eight times in ten, going by your own past.", await browser.ReadPageAsync("/prospera/forecast"));

        // One person's part has none.
        Assert.Empty((await home.PostAsync<RunForecastResponse>("/prospera/v1/forecast:run", new RunForecastRequest { Years = 1, PersonId = home.Alex.Id })).AtHand);

        // An envelope says what is spent from then on, and it strays all the same.
        await home.GetAsync<ListBudgetsResponse>("/prospera/v1/budgets");
        await home.PostAsync<Envelope>($"/prospera/v1/budgets/{BudgetEntity.JointId}/envelopes", new CreateEnvelopeRequest { Name = "Food", Kind = EnvelopeKind.Spending, WeeklyCents = 400_00, CategoryIds = { food } });
        var planned = await RunAsync(home);
        Assert.True(planned.AtHand[^1].HasLowCents && planned.AtHand[^1].LowCents < planned.AtHand[^1].HighCents);

        await ChooseAsync(home, "leave_out_unusual", "false");
        run = await RunAsync(home);
        Assert.Equal((14, LikelyRangeWait.Unspecified), (run.AtHand.Count, run.LikelyWaits));
        Assert.All(run.AtHand, a => Assert.False(a.HasLowCents || a.HasHighCents));
    }

    /// <summary>
    /// A hundred weeks of spending that grew by $1 each, $100 to $199, so that every past day is off by the same and the root mean square is just that. By hand:
    /// The average of 13 weeks is what was spent seven weeks before the day. The 26 weeks after it have $19.50 a week more than that on the mean and the 52 weeks $32.50: $507 and $1,690. Eight past days
    /// had 52 weeks to be wrong in, and eight are enough. 1.45 times those is $735.15 and $2,450.50. 31 December is day 368, on the line through both: 735.15 + 1,715.35 x 186 / 182 = $2,488.20 either way.
    /// The last 13 weeks had $193 on the mean. $50,000.00 today, less 26 weeks and three days of that to June ($5,100.71) and 26 weeks and two days of 2.5% more, $197.83, from July ($5,200.10), is $39,699.19.
    /// </summary>
    [Fact]
    public async Task The_likely_range_is_as_wide_as_the_averages_were_off()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        // $14,950 was spent since.
        var request = home.NewAccount(AccountKind.Transaction, 64_950_00);
        request.OpeningDate = Day(2025, 1, 1);
        var everyday = await home.AddAsync(request);
        for (var week = 0; week < 100; week++) await home.SpendAsync(everyday, On(Today.AddDays((7 * (week - 99)) - 1)), -(100 + week) * 100, "Any Shop");

        var hand = (await RunAsync(home)).AtHand;

        Assert.Equal((Day(2026, 12, 28), 50_000_00, 50_000_00, 50_000_00), (hand[0].Date, hand[0].Cents, hand[0].LowCents, hand[0].HighCents));
        Assert.Equal((Day(2027, 12, 31), 39_699_19), (hand[^1].Date, hand[^1].Cents));
        Assert.Equal((37_210_99, 42_187_39), (hand[^1].LowCents, hand[^1].HighCents));
    }

    /// <summary>
    /// The same household with a file that ends on 29 November, four weeks before today. Each past day is off by what it was there, and the width counts from the 30th. 28 days on it is 1.45 times the $34 that
    /// the first four weeks were off, $49.30: they have $8.50 a week more than the average on the mean. 31 December is day 396: 735.15 + 1,715.35 x 214 / 182 = $2,752.10. With one that ends 16 weeks
    /// before today nothing is filled in, so there is none.
    /// </summary>
    [Fact]
    public async Task With_an_old_file_the_likely_range_counts_from_its_end()
    {
        foreach (var weeksAgo in new[] { 4, 16 })
        {
            await using var host = fixture.OnNewDatabase(Today);
            var subject = ProsperaFixture.NewSubject();
            using var home = await CreateAsync(fixture, host, subject);
            var request = home.NewAccount(AccountKind.Transaction, 64_950_00);
            request.OpeningDate = Day(2024, 6, 3);
            var everyday = await home.AddAsync(request);
            for (var week = 0; week < 100; week++) await home.SpendAsync(everyday, On(Today.AddDays((7 * (week - 99 - weeksAgo)) - 1)), -(100 + week) * 100, "Any Shop");

            var run = await RunAsync(home);

            if (weeksAgo == 4)
            {
                Assert.Equal(LikelyRangeWait.Unspecified, run.LikelyWaits);
                Assert.Equal((49_950_70, 50_049_30), (run.AtHand[0].LowCents, run.AtHand[0].HighCents));
                Assert.Equal((2_752_10, 2_752_10), (run.AtHand[^1].HighCents - run.AtHand[^1].Cents, run.AtHand[^1].Cents - run.AtHand[^1].LowCents));
                continue;
            }

            Assert.Equal((14, LikelyRangeWait.NewerRecords), (run.AtHand.Count, run.LikelyWaits));
            Assert.All(run.AtHand, a => Assert.False(a.HasLowCents || a.HasHighCents));
            using var browser = await ProsperaFixture.PageClientAsync(host, subject);
            Assert.Contains($"Import a newer file for {everyday.Name} to see the likely range, or close it", await browser.ReadPageAsync("/prospera/forecast"));
        }
    }

    /// <summary>
    /// $300 a week on a fresh account and $100 on a card. Its file ended 15 weeks before, so the range only holds if it is no longer used, and the page says so. With one that ended over a year before nobody asks.
    /// </summary>
    [Fact]
    public async Task The_likely_range_says_which_account_it_takes_to_be_out_of_use()
    {
        foreach (var (weeksAgo, isSaid) in new[] { (15, true), (60, false) })
        {
            await using var one = fixture.OnNewDatabase(Today);
            var subject = ProsperaFixture.NewSubject();
            using var home = await CreateAsync(fixture, one, subject);
            var (fresh, old) = (home.NewAccount(AccountKind.Transaction, 90_000_00), home.NewAccount(AccountKind.CreditCard, 0));
            fresh.OpeningDate = old.OpeningDate = Day(2025, 1, 1);
            var (everyday, card) = (await home.AddAsync(fresh), await home.AddAsync(old));
            for (var week = 0; week < 100; week++) await home.SpendAsync(everyday, On(Today.AddDays((-7 * week) - 1)), -300_00, "Any Shop");
            for (var week = weeksAgo; week < 100; week++) await home.SpendAsync(card, On(Today.AddDays((-7 * week) - 1)), -100_00, "Other Shop");

            var run = await RunAsync(home);

            Assert.True(run.AtHand[^1].HasLowCents);
            Assert.Equal(isSaid ? [(card.Id, card.Name, On(Today.AddDays((-7 * weeksAgo) - 1)), false)] : [], run.LikelyIf.Select(a => (a.AccountId, a.AccountName, a.LatestTransaction, a.IsReplaced)));
            using var browser = await ProsperaFixture.PageClientAsync(one, subject);
            Assert.Equal(isSaid, (await browser.ReadPageAsync("/prospera/forecast")).Contains($", if {card.Name} is no longer used: about eight times in ten"));
        }
    }

    /// <summary>
    /// $300 a week on a fresh account and $75 on another, a fifth of it all, whose file ended ten or fifteen weeks before. The page asks for a newer file or to close it, and once it is closed today there is a range
    /// without a condition. What went through it is in the averages still.
    /// </summary>
    [Theory]
    [InlineData(10)]
    [InlineData(15)]
    public async Task Closing_the_account_that_the_likely_range_asks_about_settles_it(int weeksAgo)
    {
        await using var host = fixture.OnNewDatabase(Today);
        var subject = ProsperaFixture.NewSubject();
        using var home = await CreateAsync(fixture, host, subject);
        // Nothing is left in it, so it can be closed.
        var (fresh, old) = (home.NewAccount(AccountKind.Transaction, 90_000_00), home.NewAccount(AccountKind.Transaction, (100 - weeksAgo) * 75_00));
        fresh.OpeningDate = old.OpeningDate = Day(2025, 1, 1);
        var (everyday, other) = (await home.AddAsync(fresh), await home.AddAsync(old));
        for (var week = 0; week < 100; week++) await home.SpendAsync(everyday, On(Today.AddDays((-7 * week) - 1)), -300_00, "Any Shop");
        for (var week = weeksAgo; week < 100; week++) await home.SpendAsync(other, On(Today.AddDays((-7 * week) - 1)), -75_00, "Other Shop");
        var run = await RunAsync(home);
        Assert.Equal([other.Name], weeksAgo == 10 ? run.LikelyWaitsFor : run.LikelyIf.Select(a => a.AccountName));

        await home.CloseAsync(await home.AccountAsync(other.Id));

        run = await RunAsync(home);
        Assert.Equal((LikelyRangeWait.Unspecified, 0, 0, true), (run.LikelyWaits, run.LikelyWaitsFor.Count, run.LikelyIf.Count, run.AtHand[^1].HasLowCents));
        using var browser = await ProsperaFixture.PageClientAsync(host, subject);
        var page = await browser.ReadPageAsync("/prospera/forecast");
        Assert.Contains("In 12 months, likely $", page);
        Assert.DoesNotContain("no longer used", page);
        Assert.DoesNotContain("Import a newer file", page);
    }

    /// <summary>
    /// $300 a week on a fresh account and $100 on another whose file ends ten weeks before: with three full weeks nothing says what it went on with. And one account with $100 a week whose last payment is from six
    /// days ago: five days of it, $71.43, aren't in the line, so only the low side is lower. Nothing ever strayed from $100.
    /// </summary>
    [Fact]
    public async Task What_a_file_lacks_shows_in_the_likely_range()
    {
        await using (var host = fixture.OnNewDatabase(Today))
        {
            using var home = await CreateAsync(fixture, host);
            var (fresh, old) = (home.NewAccount(AccountKind.Transaction, 90_000_00), home.NewAccount(AccountKind.Transaction, 40_000_00));
            fresh.OpeningDate = old.OpeningDate = Day(2025, 1, 1);
            var (everyday, other) = (await home.AddAsync(fresh), await home.AddAsync(old));
            for (var week = 0; week < 100; week++) await home.SpendAsync(everyday, On(Today.AddDays((-7 * week) - 1)), -300_00, "Any Shop");
            for (var week = 10; week < 100; week++) await home.SpendAsync(other, On(Today.AddDays((-7 * week) - 1)), -100_00, "Other Shop");

            var run = await RunAsync(home);

            Assert.Equal((LikelyRangeWait.NewerRecords, other.Name, false), (run.LikelyWaits, Assert.Single(run.LikelyWaitsFor), run.AtHand[^1].HasLowCents));
        }

        await using (var host = fixture.OnNewDatabase(Today))
        {
            using var home = await CreateAsync(fixture, host);
            var request = home.NewAccount(AccountKind.Transaction, 90_000_00);
            request.OpeningDate = Day(2025, 1, 1);
            var everyday = await home.AddAsync(request);
            for (var week = 0; week < 100; week++) await home.SpendAsync(everyday, On(Today.AddDays((-7 * week) - 6)), -100_00, "Any Shop");

            var hand = (await RunAsync(home)).AtHand;

            Assert.All(hand, a => Assert.Equal((71_43, 0), (a.Cents - a.LowCents, a.HighCents - a.Cents)));
        }
    }

    /// <summary>Two years of the household's spending, and an account of Alex's own: with an envelope and no records, with $5 a week for ten weeks, and with $400 a week besides.</summary>
    [Fact]
    public async Task Whose_records_the_likely_range_waits_for_is_told()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var (joint, own) = (home.NewJointAccount(AccountKind.Transaction, 90_000_00), home.NewAccount(AccountKind.Transaction, 9_000_00));
        joint.OpeningDate = Day(2025, 1, 1);
        var (theirs, hers) = (await home.AddAsync(joint), await home.AddAsync(own));
        for (var week = 0; week < 100; week++) await home.SpendAsync(theirs, On(Today.AddDays((7 * (week - 99)) - 1)), -(100 + week) * 100, "Any Shop");
        var food = (await home.AddCategoryAsync()).Id;
        await home.GetAsync<ListBudgetsResponse>("/prospera/v1/budgets");
        await home.PostAsync<Envelope>($"/prospera/v1/budgets/{home.Alex.Id}/envelopes", new CreateEnvelopeRequest { Name = "Food", Kind = EnvelopeKind.Spending, WeeklyCents = 50_00, CategoryIds = { food } });

        var run = await RunAsync(home);
        Assert.Equal((LikelyRangeWait.FirstRecords, home.Alex.DisplayName, false), (run.LikelyWaits, Assert.Single(run.LikelyWaitsFor), run.AtHand[^1].HasLowCents));

        for (var week = 9; week >= 0; week--) await home.SpendAsync(hers, On(Today.AddDays((-7 * week) - 1)), -5_00, "Any Shop", food);
        run = await RunAsync(home);
        Assert.Equal((LikelyRangeWait.Unspecified, 0, true), (run.LikelyWaits, run.LikelyWaitsFor.Count, run.AtHand[^1].HasLowCents));

        for (var week = 9; week >= 0; week--) await home.SpendAsync(hers, On(Today.AddDays((-7 * week) - 1)), -400_00, "Other Shop", food);
        run = await RunAsync(home);
        Assert.Equal((LikelyRangeWait.LongerRecords, home.Alex.DisplayName, false), (run.LikelyWaits, Assert.Single(run.LikelyWaitsFor), run.AtHand[^1].HasLowCents));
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
        Assert.True(own.AtHand.Count > 0 && own.LikelyWaits == LikelyRangeWait.LongerRecords);
        Assert.Equal((0, LikelyRangeWait.Unspecified), (told.AtHand.Count, told.LikelyWaits));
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
