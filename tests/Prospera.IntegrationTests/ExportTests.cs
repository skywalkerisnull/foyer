using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Excel;
using Prospera.Server.Web;
using Prospera.Tests.Excel;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>The Excel files, opened and compared with what the API says. Today is Friday 25 December 2026.</summary>
public sealed partial class ExportTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>, IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private BudgetScene scene = null!;
    private HttpClient browser = null!;
    private string subject = null!;

    private Household Home => scene.Home;
    private ProsperaApiClient Api => scene.Api;

    public async ValueTask InitializeAsync()
    {
        scene = await BudgetScene.CreateAsync(fixture);
        subject = ProsperaFixture.NewSubject("Kim");
        using var api = await fixture.ApiClientAsync(scene.Host, ProsperaRoles.Member, subject);
        await api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = "Kim" });
        browser = await ProsperaFixture.PageClientAsync(scene.Host, subject);
    }

    public async ValueTask DisposeAsync()
    {
        browser?.Dispose();
        await scene.DisposeAsync();
    }

    private async Task<ExcelFile> DownloadAsync(string url, string name)
    {
        using var response = await browser.GetAsync(url, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {url}: {(int)response.StatusCode} {response.Headers.Location}");
        Assert.Equal(Workbook.ContentType, response.Content.Headers.ContentType!.MediaType);
        Assert.Equal(("attachment", $"prospera-{name}-2026-12-25.xlsx"), (response.Content.Headers.ContentDisposition!.DispositionType, response.Content.Headers.ContentDisposition.FileName));
        Assert.True(response.Headers.CacheControl!.NoStore);
        return new(await response.Content.ReadAsByteArrayAsync(Ct));
    }

    /// <summary>The link on a page to its file.</summary>
    private async Task<string> LinkOnAsync(string page)
    {
        var html = await browser.ReadPageAsync(page);
        var start = html.IndexOf("href=\"/prospera/export/", StringComparison.Ordinal);
        Assert.True(start > 0, $"{page} has no export.");
        return html[(start + 6)..html.IndexOf('"', start + 6)];
    }

    [Fact]
    public async Task Transactions_have_every_row_that_the_filters_find()
    {
        var (food, other) = (await Home.AddCategoryAsync(), await Home.AddCategoryAsync());
        // More than one of the export's pages, and many more than one of the page's.
        const int rows = 2_345;
        var card = Guid.Parse(scene.Card.Id);
        await fixture.WithDatabaseAsync(db => db.Database.ExecuteSqlAsync($"""
            INSERT INTO transactions (id, account_id, date, amount_cents, description, match_text, category_id, categorised_by, note, occurrence)
            SELECT gen_random_uuid(), {card}, DATE '2026-02-01' + i % 300, -(100 + i), 'Shop ' || i, 'SHOP ' || i, {Guid.Parse(food.Id)}, 'Person', '', 1
            FROM generate_series(0, {rows - 1}) i
            """, Ct), scene.Host);
        await Home.SpendAsync(scene.Card, Day(2026, 3, 1), -999, "Cinema", other.Id);
        await Home.SpendAsync(scene.AlexEveryday, Day(2026, 3, 1), -888, "Shop elsewhere", food.Id);

        var url = await LinkOnAsync($"/prospera/transactions?account_id={scene.Card.Id}&text=shop&from=2026-02-01&to=2026-11-30");
        var sheet = (await DownloadAsync(url, "transactions"))["Transactions"];

        var expected = new List<Transaction>();
        for (var request = new ListTransactionsRequest { AccountId = scene.Card.Id, Text = "shop" }; ;)
        {
            var page = await Api.ListTransactionsAsync(request, Ct);
            expected.AddRange(page.Transactions);
            if (page.NextPageToken.Length == 0) break;
            request.PageToken = page.NextPageToken;
        }

        Assert.Equal(rows, sheet.Rows.Count);
        Assert.Equal(expected.Select(t => ((DateOnly?)t.Date.ToDay(), t.Description, (long?)t.AmountCents)), sheet.Rows.Select(r => (r["Date"].Day, r["Description"].Text, r["Amount"].Cents)));
        Assert.All(sheet.Rows, r => Assert.Equal(("Test account (2)", food.Name, "Test"), (r["Account"].Text, r["Category"].Text, r["Category group"].Text)));
        Assert.Equal($"{Home.Alex.DisplayName} and {Home.Sam.DisplayName}, 50/50", sheet.Rows[0]["Owners"].Text);
        // 100 + 101 + … + 2444 cents.
        Assert.Equal(-(100L + 2_444) * rows / 2, sheet.Totals["Amount"].Cents);
        Assert.Contains("Only: “shop”", sheet.Notes);

        // A later page's link exports from the first row too, and everything has the two others.
        var older = await Api.ListTransactionsAsync(new() { Text = "shop" }, Ct);
        Assert.Equal(rows + 1, (await DownloadAsync(await LinkOnAsync($"/prospera/transactions?text=shop&page_token={older.NextPageToken}"), "transactions"))["Transactions"].Rows.Count);
        Assert.Equal(rows + 2, (await DownloadAsync("/prospera/export/transactions", "transactions"))["Transactions"].Rows.Count);
    }

    [Fact]
    public async Task Splits_transfers_and_what_looks_like_a_formula()
    {
        const string formula = "=HYPERLINK(\"https://example.com\",\"Refund\")";
        var (food, fun, clothes) = (await Home.AddCategoryAsync(), await Home.AddCategoryAsync(), await Home.AddCategoryAsync());
        var back = await Home.SpendAsync(scene.AlexEveryday, Day(2026, 12, 3), 1_234, formula);
        await Api.UpdateTransactionAsync(new() { Id = back.Id, Version = back.Version, CategoryId = clothes.Id, MoneyBack = MoneyBack.Refund }, Ct);
        var whole = await Home.SpendAsync(scene.Everyday, Day(2026, 12, 2), -10_000, "Market");
        await Api.SplitTransactionAsync(new()
        {
            Id = whole.Id, Version = whole.Version,
            Parts = { new SplitPart { AmountCents = -7_001, CategoryId = food.Id, Note = "+vegetables" }, new SplitPart { AmountCents = -2_999, CategoryId = fun.Id } },
        }, Ct);
        await scene.TransferAsync(scene.AlexEveryday, scene.Everyday, Day(2026, 12, 1), 5_000);

        var sheet = (await DownloadAsync("/prospera/export/transactions", "transactions"))["Transactions"];

        Assert.Equal(5, sheet.Rows.Count);
        Assert.Equal((formula, true, null, 1_234), (sheet.Rows[0]["Description"].Text, sheet.Rows[0]["Description"].IsText, sheet.Rows[0]["Description"].Formula, sheet.Rows[0]["Amount"].Cents));
        Assert.Equal((clothes.Name, "Refund", ""), (sheet.Rows[0]["Category"].Text, sheet.Rows[0]["Money back"].Text, sheet.Rows[1]["Money back"].Text));
        Assert.Equal((-7_001, food.Name, "1 of 2", -10_000, "+vegetables"),
            (sheet.Rows[1]["Amount"].Cents, sheet.Rows[1]["Category"].Text, sheet.Rows[1]["Part"].Text, sheet.Rows[1]["Whole transaction"].Cents, sheet.Rows[1]["Note"].Text));
        Assert.Equal((-2_999, fun.Name, "2 of 2"), (sheet.Rows[2]["Amount"].Cents, sheet.Rows[2]["Category"].Text, sheet.Rows[2]["Part"].Text));
        Assert.Equal([-5_000L, 5_000L], sheet.Rows.Skip(3).Select(r => r["Amount"].Cents!.Value).Order());
        // All three accounts are called Test account.
        Assert.Equal([(5_000L, "Test account (1)", "Test account (3)"), (-5_000L, "Test account (3)", "Test account (1)")], sheet.Rows.Skip(3).Select(r => (r["Amount"].Cents!.Value, r["Account"].Text, r["Transfer to or from"].Text)).OrderDescending());
        Assert.All(sheet.Rows.Skip(3), r => Assert.Equal("", r["Category"].Text));
        Assert.Equal(1_234 - 10_000, sheet.Totals["Amount"].Cents);

        // By category, the other part isn't in it.
        var one = (await DownloadAsync($"/prospera/export/transactions?category_id={food.Id}", "transactions"))["Transactions"];
        Assert.Equal((-7_001, -10_000), (Assert.Single(one.Rows)["Amount"].Cents, one.Rows[0]["Whole transaction"].Cents));
    }

    [Fact]
    public async Task Budget_has_the_week_or_month_shown()
    {
        await scene.WorkedExampleAsync();

        var week = await DownloadAsync(await LinkOnAsync("/prospera/week"), "budget");
        AssertEnvelopes(week["This week"], await scene.WeekAsync());
        // The design's worked example, to the cent.
        var groceries = week["This week"].Rows.Single(r => r["Envelope"].Text == "Groceries");
        Assert.Equal((2_745, 28_000, 23_680, -5_000, 2_065),
            (groceries["Carried in"].Cents, groceries["Budget"].Cents, groceries["Spent"].Cents, groceries["Moved in or out"].Cents, groceries["Left"].Cents));
        Assert.DoesNotContain("Weeks of the month", week.Names);

        var month = await DownloadAsync(await LinkOnAsync("/prospera/week?view=month&date=2026-11-15"), "budget");
        var period = await scene.MonthAsync(date: Day(2026, 11, 15));
        AssertEnvelopes(month["November 2026"], period);
        Assert.NotEmpty(period.Weeks);
        Assert.Equal(period.Weeks.Select(w => ((DateOnly?)w.From.ToDay(), (DateOnly?)w.To.ToDay(), (long?)w.BudgetCents, (long?)w.SpentCents)),
            month["Weeks of the month"].Rows.Select(r => (r["From"].Day, r["To"].Day, r["Budget"].Cents, r["Spent"].Cents)));
        Assert.Equal(period.Envelopes.Sum(e => e.SpentCents), month["Planned and actual"].Rows.Single(r => r["What"].Text == "Envelopes")["Actual"].Cents);

        static void AssertEnvelopes(ExcelFile.ExcelSheet sheet, BudgetPeriod period)
        {
            Assert.Equal(4, sheet.Rows.Count);
            Assert.Equal(period.Envelopes.Select(e => (e.Name, (long?)e.CarriedInCents, (long?)e.BudgetCents, (long?)e.SpentCents, (long?)e.MovedCents, (long?)e.LeftCents)).Order(),
                sheet.Rows.Select(r => (r["Envelope"].Text, r["Carried in"].Cents, r["Budget"].Cents, r["Spent"].Cents, r["Moved in or out"].Cents, r["Left"].Cents)).Order());
            Assert.Equal(period.Envelopes.Sum(e => e.LeftCents), sheet.Totals["Left"].Cents);
        }
    }

    [Fact]
    public async Task Forecast_has_every_month_for_the_years_and_person_shown()
    {
        await scene.WorkedExampleWithBillsAsync();

        var file = await DownloadAsync(await LinkOnAsync($"/prospera/forecast?years=10&who={Home.Alex.Id}"), "forecast");

        var run = await Api.RunForecastAsync(new() { Years = 10, PersonId = Home.Alex.Id }, Ct);
        var months = file["Forecast by month"];
        Assert.InRange(run.Points.Count, 120, 122);
        Assert.Contains($"{Home.Alex.DisplayName}'s share", months.Notes);
        Assert.Equal(run.Points.Select(p => ((DateOnly?)p.Date.ToDay(), (long?)p.MoneyInCents, (long?)p.MoneyOutCents, (long?)p.LoanRepaymentsCents, (long?)p.InterestChargedCents, (long?)p.NetWorthCents)),
            months.Rows.Select(r => (r["Date"].Day, r["Money in"].Cents, r["Money out"].Cents, r["Loan repayments"].Cents, r["Interest charged"].Cents, r["Net worth"].Cents)));
        var balances = file["Forecast balances"];
        // Every account here is called Test account, so they are numbered in the order they were added.
        var added = (await Api.ListAccountsAsync(includeClosed: true, Ct)).Where(a => a.Name == "Test account").Select(a => a.Id).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["Date", .. run.Accounts.Select(a => a.Name == "Test account" ? $"Test account ({added.IndexOf(a.Id) + 1})" : a.Name)], balances.Headings);
        var last = Enumerable.Range(0, run.Accounts.Count).Select(i => balances[$"{(char)('B' + i)}{balances.HeaderRow + run.Points.Count}"].Cents!.Value);
        Assert.Equal(run.Points[^1].BalancesCents, last);
        Assert.Equal(run.TaxYears.Count, file["Tax years"].Rows.Count);
        Assert.Equal(run.Gaps.Select(g => g.Message), file["Assumptions"].Rows.Select(r => r["What was done"].Text));
    }

    [Fact]
    public async Task Forecast_has_each_persons_part_when_the_page_does()
    {
        await scene.WorkedExampleWithBillsAsync();

        var file = await DownloadAsync(await LinkOnAsync("/prospera/forecast?years=1&people=1"), "forecast");

        var months = file["Forecast by month"];
        foreach (var figure in new[] { "Money in", "Money out", "Debts", "Net worth" })
            Assert.All(months.Rows, r => Assert.Equal(r[figure].Cents, r[$"{figure}, {Home.Alex.DisplayName}"].Cents + r[$"{figure}, {Home.Sam.DisplayName}"].Cents));
        var balances = file["Forecast balances"];
        foreach (var account in balances.Headings.Skip(1).Where(h => !h.Contains(", ", StringComparison.Ordinal)))
            Assert.All(balances.Rows, r => Assert.Equal(r[account].Cents, r[$"{account}, {Home.Alex.DisplayName}"].Cents + r[$"{account}, {Home.Sam.DisplayName}"].Cents));
        Assert.DoesNotContain($"Money in, {Home.Alex.DisplayName}", (await DownloadAsync("/prospera/export/forecast?years=1&people=0", "forecast"))["Forecast by month"].Headings);
    }

    [Fact]
    public async Task What_the_forecast_warns_of_is_in_its_file()
    {
        // $2,000 a week out of an account with nothing in it, and shares last valued long ago.
        await scene.EnvelopeAsync(200_000, account: null, name: "Too much");
        await Home.SpendAsync(scene.Everyday, Day(2026, 12, 20), -10_000);
        await Home.RecordAsync(await Home.AddAsync(AccountKind.Shares), Day(2026, 2, 1), 500_000);

        var run = await Api.RunForecastAsync(new() { Years = 10 }, Ct);
        Assert.Contains(run.Warnings, w => w.Kind == ForecastWarningKind.Shortfall);
        var page = Pages.Words(await browser.ReadPageAsync("/prospera/forecast?years=10"));
        foreach (var address in new[] { "/prospera/export/forecast?years=10", "/prospera/export/everything" })
        {
            var sheet = new ExcelFile(await browser.GetByteArrayAsync(address, Ct))["Worth a look"];
            Assert.Contains(sheet.Rows, r => r["Kind"].Text == "Runs short" && r["What"].Text.EndsWith("goes below zero", StringComparison.Ordinal) && r["Details"].Text.Contains("down to −$", StringComparison.Ordinal));
            Assert.Contains(sheet.Rows, r => r["Kind"].Text == "Old value" && r["Date"].Day == new DateOnly(2026, 2, 1));
            if (address.EndsWith("everything", StringComparison.Ordinal)) continue;
            Assert.Equal(run.Warnings.Count + 1, sheet.Rows.Count);
            Assert.Equal(run.Warnings.Select(w => (DateOnly?)w.Date.ToDay()), sheet.Rows.SkipLast(1).Select(r => r["Date"].Day));
            Assert.All(sheet.Rows, r => Assert.Contains(r["Details"].Text, page));
        }
    }

    [Fact]
    public async Task Things_with_one_name_are_told_apart()
    {
        // Two people called Alex, with $700 and $50 of their own, two accounts called Test account that end in different digits, and two envelopes and goals with one name.
        var sam = (await Api.ListPeopleAsync(Ct)).Single(p => p.Id == Home.Sam.Id);
        await Api.RenamePersonAsync(new() { Id = sam.Id, Version = sam.Version, DisplayName = Home.Alex.DisplayName }, Ct);
        await Home.SpendAsync(scene.AlexEveryday, Day(2026, 12, 1), 70_000);
        var other = Home.NewAccount(opening: 5_000);
        (other.Owners[0].PersonId, other.LastFour) = (Home.Sam.Id, "4321");
        var samEveryday = await Home.AddAsync(other);
        var (first, _) = await scene.EnvelopeAsync(1_000, kind: EnvelopeKind.SetAside, name: "Trip");
        var (second, _) = await scene.EnvelopeAsync(2_000, kind: EnvelopeKind.SetAside, name: "Trip");
        foreach (var envelope in new[] { first, second }) await Home.PostAsync<Goal>("/prospera/v1/goals", new CreateGoalRequest { Name = "Trip", EnvelopeId = envelope.Id, TargetCents = 500_000 });
        var (alex, alexToo) = ($"{Home.Alex.DisplayName} (1)", $"{Home.Alex.DisplayName} (2)");

        var file = await DownloadAsync("/prospera/export/everything", "everything");

        var accounts = file["Accounts"];
        Assert.Equal((70_000, 5_000), (accounts.Totals[$"{alex}'s part"].Cents, accounts.Totals[$"{alexToo}'s part"].Cents));
        Assert.Equal(["SUBTOTAL(109,G", "SUBTOTAL(109,H"], new[] { alex, alexToo }.Select(n => accounts.Totals[$"{n}'s part"].Formula![..14]));
        Assert.Contains("Test account (ends 4321)", accounts.Rows.Select(r => r["Account"].Text));
        Assert.All(file.Names, n => Assert.Equal(file[n].Headings.Count, file[n].Headings.Distinct(StringComparer.OrdinalIgnoreCase).Count()));
        Assert.Equal(accounts.Rows.Count, accounts.Rows.Select(r => r["Account"].Text).Distinct().Count());
        Assert.Contains("Test account (ends 4321)", file["Forecast balances"].Headings);
        Assert.Equal([alex, alexToo], file["Net worth"].Headings.Skip(1).Take(2));
        Assert.Equal([(1_000L, "Trip (1)"), (2_000L, "Trip (2)")], file["This week"].Rows.Select(r => (r["Budget"].Cents!.Value, r["Envelope"].Text)).Order());
        Assert.Equal([("Trip (1)", "Trip (1), in the joint budget"), ("Trip (2)", "Trip (2), in the joint budget")], file["Goals"].Rows.Select(r => (r["Goal"].Text, r["Account or envelope"].Text)).Order());

        // The files of single pages say the same.
        Assert.Contains(alexToo, (await DownloadAsync("/prospera/export/net-worth", "net-worth"))["Net worth"].Headings);
        Assert.Contains("Test account (ends 4321)", (await DownloadAsync("/prospera/export/forecast", "forecast"))["Forecast balances"].Headings);
        Assert.Contains("Trip (2)", (await DownloadAsync("/prospera/export/week", "budget"))["This week"].Rows.Select(r => r["Envelope"].Text));
        Assert.Contains($"{alexToo}'s", string.Join(' ', (await DownloadAsync($"/prospera/export/forecast?who={Home.Sam.Id}", "forecast"))["Forecast by month"].Notes));
        Assert.NotNull(samEveryday);
    }

    [Fact]
    public async Task Shares_have_what_is_held_every_entry_dividends_and_prices()
    {
        var request = Home.NewAccount(AccountKind.Shares);
        (request.Name, request.Source) = ("Index funds", BalanceSource.Holdings);
        var account = await Home.AddAsync(request);
        Assert.DoesNotContain("Holdings", (await DownloadAsync("/prospera/export/everything", "everything")).Names);
        // A name like a formula stays text.
        var entry = await AddAsync(HoldingEntryKind.Buy, Day(2026, 7, 1), 1_050_000_000, 1_000_00);
        await AddAsync(HoldingEntryKind.Dividend, Day(2026, 12, 1), 0, 45_50);
        await Home.PutAsync<SecurityPrice>($"/prospera/v1/securities/{entry.SecurityId}/prices", new RecordPriceRequest { Date = Day(2026, 12, 24), PriceMicros = 98_765_400 });

        var file = await DownloadAsync(await LinkOnAsync("/prospera/shares"), "shares");

        Assert.Equal(["Holdings", "Share entries", "Dividends", "Prices"], file.Names);
        // 10.5 at $98.7654 is $1,037.0367. With $45.50 paid out, that is $82.54 more than was put in.
        var held = Assert.Single(file["Holdings"].Rows);
        Assert.Equal(("=1+1", "10.50000000", "98.765400"), (held["Name"].Text, held["Units"].Text, held["Price"].Text));
        Assert.Equal((1_037_04, 1_000_00, 82_54), (held["Worth"].Cents, held["Cost"].Cents, held["Gain"].Cents));
        Assert.Equal(1_037_04, file["Holdings"].Totals["Worth"].Cents);
        Assert.Equal(["Dividend", "Bought"], file["Share entries"].Rows.Select(r => r["What"].Text));
        var year = Assert.Single(file["Dividends"].Rows);
        Assert.Equal(("2027", 45_50), (year["Year to June"].Text, year["Paid to you"].Cents));
        Assert.Contains("98.765400", file["Prices"].Rows.Select(r => r["Price"].Text));
        Assert.Contains("Holdings", (await DownloadAsync("/prospera/export/everything", "everything")).Names);

        Task<HoldingEntry> AddAsync(HoldingEntryKind kind, Google.Type.Date on, long units, long cents) => Home.PostAsync<HoldingEntry>("/prospera/v1/holdings/entries", new CreateEntryRequest
        {
            AccountId = account.Id, NewSecurity = new() { Code = "TSAU1", Name = "=1+1", Exchange = SecurityExchange.NotListed, Kind = SecurityKind.Fund }, Kind = kind, Date = on, UnitsE8 = units, AmountCents = cents,
        });
    }

    [Fact]
    public async Task Tax_years_are_those_of_the_forecast()
    {
        var pay = await Api.CreateRecurringItemAsync(new()
        {
            Name = "Salary", Kind = RecurringKind.Income, AccountId = scene.AlexEveryday.Id, CategoryId = (await Home.AddCategoryAsync(CategoryKind.Income)).Id, PersonId = Home.Alex.Id,
            AmountCents = 200_000, Frequency = Frequency.Fortnightly, FirstDue = Day(2026, 12, 31), MatchText = "SALARY",
        }, Ct);
        await Api.SetPayDetailAsync(new() { ItemId = pay.Id, GrossYearlyCents = 7_000_000 }, Ct);

        var file = await DownloadAsync("/prospera/export/forecast?years=1", "forecast");

        var years = (await Api.RunForecastAsync(new() { Years = 1 }, Ct)).TaxYears;
        Assert.NotEmpty(years);
        Assert.Equal(years.Select(y => (Home.Alex.DisplayName, (long?)y.TaxableCents, (long?)y.PayableCents, (long?)y.WithheldCents, (long?)y.SettledCents)),
            file["Tax years"].Rows.Select(r => (r["Person"].Text, r["Taxable income"].Cents, r["Tax for the year"].Cents, r["Taken from pay"].Cents, r["Still to pay"].Cents)));
        Assert.Equal(years.Sum(y => y.PayableCents), file["Tax working"].Rows.Where(r => r["Part"].Text == "Tax").Sum(r => r["Amount"].Cents));
    }

    [Fact]
    public async Task Goals_net_worth_and_accounts_match_the_api()
    {
        await scene.WorkedExampleWithBillsAsync();
        var home = await Home.AddAsync(AccountKind.Property);
        await Home.RecordAsync(home, Day(2026, 10, 5), 80_000_000);
        await Home.CloseAsync(await Home.AddAsync());
        await Home.PostAsync<Goal>("/prospera/v1/goals", new CreateGoalRequest { Name = "@Trip", AccountId = scene.Everyday.Id, TargetCents = 900_000, TargetDate = Day(2027, 6, 30) });

        var (kitchen, _) = await scene.EnvelopeAsync(5_000, kind: EnvelopeKind.SetAside, name: "New kitchen");
        await Home.PostAsync<Goal>("/prospera/v1/goals", new CreateGoalRequest { Name = "Kitchen", EnvelopeId = kitchen.Id, TargetCents = 500_000 });

        var progress = (await Api.ListGoalProgressAsync(ct: Ct)).Goals;
        var goal = progress[0];
        var goals = await DownloadAsync(await LinkOnAsync("/prospera/goals"), "goals");
        Assert.Equal(["Test account (1)", "New kitchen, in the joint budget"], goals["Goals"].Rows.Select(r => r["Account or envelope"].Text));
        Assert.Equal(progress[1].PlanDate.ToDay(), goals["Goals"].Rows[1]["Forecast or plan date"].Day);
        var row = goals["Goals"].Rows[0];
        Assert.Equal(("@Trip", true, 900_000, new DateOnly(2027, 6, 30), goal.NowCents), (row["Goal"].Text, row["Goal"].IsText, row["Amount wanted"].Cents, row["Wanted by"].Day, row["Now"].Cents));
        Assert.Equal(progress.Sum(g => g.History.Count + g.Pace.Count + g.Forecast.Count + g.Plan.Count), goals["Goals over time"].Rows.Count);

        foreach (var (query, range) in new[] { ("", HistoryRange.OneYear), ("?period=all", HistoryRange.All) })
        {
            var points = await Api.GetNetWorthHistoryAsync(range, Ct);
            var worth = (await DownloadAsync(await LinkOnAsync("/prospera/net-worth" + query), "net-worth"))["Net worth"];
            Assert.Equal(points.Select(p => ((DateOnly?)p.Date.ToDay(), (long?)p.HouseholdCents, (long?)p.People.Single(a => a.PersonId == Home.Sam.Id).AmountCents)),
                worth.Rows.Select(r => (r["Date"].Day, r["Household"].Cents, r[Home.Sam.DisplayName].Cents)));
        }

        var now = await Api.GetNetWorthAsync(Ct);
        var accounts = (await DownloadAsync(await LinkOnAsync("/prospera/accounts"), "accounts"))["Accounts"];
        Assert.Equal((await Api.ListAccountsAsync(includeClosed: true, Ct)).Count, accounts.Rows.Count);
        Assert.Equal(now.Household.NetCents, accounts.Totals["Balance"].Cents);
        Assert.All(now.People, p => Assert.Equal(p.Totals.NetCents, accounts.Totals[$"{p.DisplayName}'s part"].Cents ?? 0));
        Assert.Equal(new DateOnly(2026, 10, 5), accounts.Rows.Single(r => r["Kind"].Text == "Property")["Value from"].Day);
        Assert.Equal((new DateOnly(2026, 12, 25), null), (accounts.Rows[^1]["Closed on"].Day, accounts.Rows[^1]["Balance"].Cents));

        var debts = (await DownloadAsync(await LinkOnAsync($"/prospera/accounts?person={Home.Sam.Id}&show=debts"), "accounts"))["Accounts"];
        Assert.Equal(["Credit card"], debts.Rows.Select(r => r["Kind"].Text));
        Assert.Equal(["Debts"], debts.Rows.Select(r => r["Group"].Text));

        var byGoals = (await DownloadAsync(await LinkOnAsync("/prospera/accounts?by=goals"), "accounts"))["Accounts"];
        Assert.Equal(now.Household.NetCents, byGoals.Totals["Balance"].Cents);
        Assert.StartsWith("@Trip: ", Assert.Single(byGoals.Rows, r => r["Goals"].Text.Length > 0)["Goals"].Text, StringComparison.Ordinal);
        Assert.Equal(("No goal", "Closed"), (byGoals.Rows[^2]["Group"].Text, byGoals.Rows[^1]["Group"].Text));
    }

    [Fact]
    public async Task Everything_has_a_sheet_for_each_part()
    {
        await scene.WorkedExampleWithBillsAsync();
        Assert.Contains("The file isn't protected.", await browser.ReadPageAsync("/prospera/export"));

        var file = await DownloadAsync("/prospera/export/everything", "everything");

        Assert.Equal(["About", "Accounts", "Recorded values", "Transactions", "This week", "This month", "Weeks of the month", "Planned and actual", "Bills and income", "Forecast by month",
            "Worth a look", "Forecast balances", "Tax years", "Tax working", "Assumptions", "Goals", "Goals over time", "Net worth", "Categories"], file.Names);
        Assert.Contains("This file isn't protected.", file["About"].Notes);
        Assert.Equal((await Api.ListTransactionsAsync(new(), Ct)).TotalCount, file["Transactions"].Rows.Count);
        Assert.Equal(file.Names.Skip(1).Select(n => (n, $"{file[n].Rows.Count}")), file["About"].Rows.Select(r => (r["Sheet"].Text, r["Rows"].Text)));
        // The joint budget's four envelopes.
        Assert.Equal(4, file["This month"].Rows.Count);
        var loan = file["Bills and income"].Rows.Single(r => r["Name"].Text == "Home loan");
        Assert.Equal(("Transfer", -323_600, new DateOnly(2027, 1, 1)), (loan["Kind"].Text, loan["Amount"].Cents, loan["Next due"].Day));
        Assert.Equal((await Api.ListCategoriesAsync(includeArchived: true, Ct)).Count, file["Categories"].Rows.Count);
    }

    [Fact]
    public async Task An_empty_household_exports_too()
    {
        await using var host = fixture.OnNewDatabase(BudgetScene.Today);
        var subject = ProsperaFixture.NewSubject();
        using var home = await CreateAsync(fixture, host, subject);
        using var pages = await ProsperaFixture.PageClientAsync(host, subject);

        var file = new ExcelFile(await pages.GetByteArrayAsync("/prospera/export/everything", Ct));

        Assert.Empty(file["Transactions"].Rows);
        Assert.Contains("There is no forecast.", file["About"].Notes);
        foreach (var part in new[] { "transactions", "week", "week?view=month", "goals", "net-worth", "accounts" }) _ = new ExcelFile(await pages.GetByteArrayAsync($"/prospera/export/{part}", Ct));
    }

    [Fact]
    public async Task What_the_page_refuses_goes_back_to_the_page()
    {
        using var badDate = await browser.GetAsync("/prospera/export/transactions?from=soon&text=a", Ct);
        using var noBudget = await browser.GetAsync($"/prospera/export/week?budget={Guid.NewGuid()}", Ct);

        Assert.Equal("/prospera/transactions?from=soon&text=a", badDate.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.NotFound, noBudget.StatusCode);
    }

    [Fact]
    public async Task One_that_waits_too_long_says_to_try_again()
    {
        // The least that can be set, so that the test isn't half a minute.
        await using var host = scene.Host.WithWebHostBuilder(b => b.UseSetting("Prospera:ExportsWait", "00:00:05"));
        var turns = host.Services.GetRequiredService<ExportTurn>();
        browser.Dispose();
        browser = await ProsperaFixture.PageClientAsync(host, subject);
        using (await turns.TakeAsync(Ct))
        {
            using var busy = await browser.GetAsync("/prospera/export/transactions?text=a", Ct);
            var html = await busy.Content.ReadAsStringAsync(Ct);

            Assert.Equal((HttpStatusCode.ServiceUnavailable, TimeSpan.FromSeconds(30)), (busy.StatusCode, busy.Headers.RetryAfter!.Delta));
            Assert.Contains("It may be busy or restarting.", html);
            Assert.Contains("href=\"/prospera/export/transactions?text=a\">Try again", html);
        }

        // One that the page refuses gives its turn back, and so does one that is made.
        using var refused = await browser.GetAsync("/prospera/export/transactions?from=soon", Ct);
        Assert.Equal(HttpStatusCode.Redirect, refused.StatusCode);
        for (var i = 0; i < 2; i++) await DownloadAsync("/prospera/export/accounts", "accounts");

        // Nor does someone who leaves half-way keep it.
        using var gone = new CancellationTokenSource();
        var left = browser.GetAsync("/prospera/export/everything", gone.Token);
        await Task.Delay(20, Ct);
        await gone.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => left);
        await DownloadAsync("/prospera/export/accounts", "accounts");
    }

    [Theory]
    [InlineData("transactions")]
    [InlineData("week")]
    [InlineData("forecast")]
    [InlineData("goals")]
    [InlineData("net-worth")]
    [InlineData("accounts")]
    [InlineData("accounts/7d0a3c0e-0000-4000-8000-000000000001/interest")]
    [InlineData("everything")]
    public async Task Only_members_with_a_person_download(string part)
    {
        using var nobody = fixture.Factory.CreateClient(new() { AllowAutoRedirect = false });
        using var noRole = await fixture.PageClientAsync(ProsperaFixture.NewSubject("norole"));
        using var unlinked = await fixture.PageClientAsync(ProsperaFixture.NewSubject(), link: false);

        using var signIn = await nobody.GetAsync($"/prospera/export/{part}", Ct);
        using var denied = await noRole.GetAsync($"/prospera/export/{part}", Ct);
        using var choose = await unlinked.GetAsync($"/prospera/export/{part}", Ct);

        Assert.Equal(HttpStatusCode.Redirect, signIn.StatusCode);
        Assert.StartsWith(fixture.Issuer, signIn.Headers.Location!.AbsoluteUri, StringComparison.Ordinal);
        Assert.Equal((HttpStatusCode.Redirect, "/denied"), (denied.StatusCode, denied.Headers.Location!.AbsolutePath));
        Assert.StartsWith("/prospera/choose?return=", choose.Headers.Location!.OriginalString, StringComparison.Ordinal);
    }

    /// <summary>A large household: over 20,000 transactions in some seconds, and nothing of them in the log.</summary>
    [Fact]
    public async Task Everything_of_a_large_household_is_quick_and_not_logged()
    {
        const int rows = 25_000;
        const string secret = "sentinel-5512-private";
        var card = Guid.Parse(scene.Card.Id);
        await DownloadAsync("/prospera/export/everything", "everything"); // So that starting up isn't timed.
        await fixture.WithDatabaseAsync(db => db.Database.ExecuteSqlAsync($"""
            INSERT INTO transactions (id, account_id, date, amount_cents, description, match_text, categorised_by, note, occurrence)
            SELECT gen_random_uuid(), {card}, DATE '2026-01-01' + i % 350, -(7391000 + i), {secret} || i, upper({secret} || i), 'None', '', 1
            FROM generate_series(0, {rows - 1}) i
            """, Ct), scene.Host);

        var timer = Stopwatch.StartNew();
        var content = await browser.GetByteArrayAsync($"/prospera/export/everything", Ct);
        timer.Stop();
        TestContext.Current.SendDiagnosticMessage($"{rows} transactions: {timer.ElapsedMilliseconds} ms, {content.Length / 1024} KB");

        // About 2 s on a quiet machine.
        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(20), $"It took {timer.Elapsed}.");
        Assert.Equal(rows, new ExcelFile(content)["Transactions"].Rows.Count);
        await DownloadAsync($"/prospera/export/transactions?text={secret}1", "transactions");
        Assert.DoesNotContain(scene.Host.Logs.Lines, l => l.Contains(secret, StringComparison.OrdinalIgnoreCase) || Amounts().IsMatch(l.WithoutIds()));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 3)]
    [InlineData(0, 5)]
    public async Task Pages_are_as_long_as_asked(int size, int given)
    {
        for (var i = 1; i <= 5; i++) await Home.SpendAsync(scene.Card, Day(2026, 12, i), -i);

        var page = await Api.ListTransactionsAsync(new() { PageSize = size }, Ct);

        Assert.Equal((given, 5, given < 5), (page.Transactions.Count, page.TotalCount, page.NextPageToken.Length > 0));
        foreach (var wrong in new[] { -1, 1001 }) Assert.Contains("page_size", (await Assert.ThrowsAsync<Foyer.ApiValidationException>(() => Api.ListTransactionsAsync(new() { PageSize = wrong }, Ct))).Fields.Keys);
    }

    /// <summary>The first thousand of those of a large household, in cents or dollars. Whole, as four digits may also be how long something took.</summary>
    [GeneratedRegex(@"7391\d{3}|73,?91\d\.\d\d")]
    private static partial Regex Amounts();
}
