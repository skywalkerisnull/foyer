using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;
using Prospera.Server.Web;

namespace Prospera.IntegrationTests;

/// <summary>The overview counts everything in the household, so each test has a database of its own.</summary>
[Collection(ProsperaCollection.Name)]
public sealed partial class OverviewPageTests(ProsperaFixture fixture) : IAsyncLifetime
{
    private readonly ProsperaFactory host = fixture.OnNewDatabase();
    private Household home = null!;
    private HttpClient browser = null!;

    private DateOnly Today => host.Services.GetRequiredService<HouseholdClock>().Today();
    private DateOnly MonthStart => Today.AddDays(1 - Today.Day);

    public async ValueTask InitializeAsync()
    {
        var subject = ProsperaFixture.NewSubject();
        home = await Household.CreateAsync(fixture, host, subject);
        browser = await ProsperaFixture.PageClientAsync(host, subject);
    }

    public async ValueTask DisposeAsync()
    {
        home?.Dispose();
        browser?.Dispose();
        await host.DisposeAsync();
    }

    [Fact]
    public async Task An_empty_household_leads_to_adding_an_account()
    {
        var page = await browser.ReadPageAsync("/");

        Assert.Contains("Add your first account", page);
        Assert.Contains("""href="/accounts">""", page);
        Assert.DoesNotContain("<svg viewBox=\"0 0 340", page);
    }

    [Fact]
    public async Task Figures_match_the_api()
    {
        var account = await AddAsync(home.NewJointAccount(opening: 5_000_01));
        await AddAsync(home.NewAccount(AccountKind.CreditCard, -1_200_00));
        var (food, pay) = (await home.AddCategoryAsync(), await home.AddCategoryAsync(CategoryKind.Income));
        await home.SpendAsync(account, Today.ToProto(), -83_21, categoryId: food.Id);
        await home.SpendAsync(account, Today.ToProto(), 2_345_67, categoryId: pay.Id);
        await home.SpendAsync(account, MonthStart.AddDays(-1).ToProto(), -41_10, categoryId: food.Id);
        await home.SpendAsync(account, Today.ToProto(), -17_77);

        var worth = await home.GetAsync<GetNetWorthResponse>("/v1/net-worth");
        var page = await browser.ReadPageAsync("/");

        Assert.Equal(5_000_01 - 1_200_00 - 83_21 + 2_345_67 - 41_10 - 17_77, worth.Household.NetCents);
        Assert.Equal(Text(worth.Household.NetCents), Linked(page, "/accounts"));
        Assert.Equal(Text(worth.Household.AssetsCents), Linked(page, "/accounts?show=assets"));
        Assert.Equal(Text(worth.Household.DebtsCents), Linked(page, "/accounts?show=debts"));
        foreach (var person in worth.People)
        {
            Assert.Equal(Text(person.Totals.NetCents), Linked(page, $"/accounts?person={person.PersonId}"));
            Assert.Equal(Text(person.Totals.AssetsCents), Linked(page, $"/accounts?person={person.PersonId}&show=assets"));
            Assert.Equal(Text(person.Totals.DebtsCents), Linked(page, $"/accounts?person={person.PersonId}&show=debts"));
            var month = await home.GetAsync<GetMoneyInOutResponse>($"/v1/money-in-out?year={Today.Year}&month={Today.Month}&person_id={person.PersonId}");
            Assert.Equal([Text(month.IncomeCents), Text(-month.SpendingCents)], Sums(page, person.PersonId, "so far"));
        }

        Assert.Equal([Text(2_345_67), Text(0)], Row(page, "Total money in"));
        Assert.Equal([Text(83_21), Text(41_10)], Row(page, "Total money out"));
        Assert.Equal([Text(83_21), Text(41_10)], Row(page, food.Name));
        Assert.Equal([Text(17_77), Text(0)], Row(page, "Not counted: no category"));

        // The account a figure opens onto adds up to that figure.
        Assert.Contains(Text(worth.Household.DebtsCents), await browser.ReadPageAsync("/accounts?show=debts"));
    }

    [Theory]
    [InlineData("/", "ONE_YEAR")]
    [InlineData("/?range=5-years", "FIVE_YEARS")]
    [InlineData("/?range=all", "ALL")]
    public async Task The_table_has_every_figure_of_the_chart(string url, string range)
    {
        await AddAsync(home.NewJointAccount(opening: 900_03), MonthStart.AddMonths(-30));
        await AddAsync(home.NewAccount(opening: 70_00), MonthStart.AddMonths(-2));

        var points = (await home.GetAsync<GetNetWorthHistoryResponse>($"/v1/net-worth/history?range=HISTORY_RANGE_{range}")).Points;
        var page = await browser.ReadPageAsync(url);

        foreach (var point in points.SkipLast(1))
        {
            Assert.Equal([.. point.People.Select(p => Text(p.AmountCents)), Text(point.HouseholdCents)], Row(page, DayText.Short(point.Date)));
        }

        Assert.Equal(Text(points[^1].HouseholdCents), Row(page, "Today")[^1]);
        // Once in each size of the chart, and named under it.
        var added = points.Count(p => p.AddedAccountIds.Count > 0);
        Assert.True(added > 0);
        Assert.Equal(2 * added, Regex.Count(page, "class=\"marker\""));
        Assert.Contains("Accounts added: ", page);
        Assert.Contains("class=\"fill-p2\"", page);
    }

    [Fact]
    public async Task Someone_below_zero_gets_lines_instead_of_columns()
    {
        await AddAsync(home.NewAccount(opening: 500_00), MonthStart.AddMonths(-3));
        var debt = home.NewAccount(AccountKind.CreditCard, -200_00);
        debt.Owners[0].PersonId = home.Sam.Id;
        await AddAsync(debt, MonthStart.AddMonths(-3));

        var page = await browser.ReadPageAsync("/");

        // Once in each size of the chart, and once in the legend.
        Assert.Equal(3, Regex.Count(page, "class=\"line s-p2\""));
        Assert.DoesNotContain("class=\"fill-p2\"", page);
    }

    [Fact]
    public async Task Old_values_show_their_date()
    {
        var (old, recent) = (Today.AddDays(-91), Today.AddDays(-90));
        var house = home.NewJointAccount(AccountKind.Property);
        house.Name = "Beach <b>house</b>";
        var valued = await AddAsync(house, old);
        await home.RecordAsync(valued, old.ToProto(), 100_000_00);
        var fund = home.NewAccount(AccountKind.Super);
        fund.Name = "Fresh fund";
        await home.RecordAsync(await AddAsync(fund, recent), recent.ToProto(), 1_00);
        var empty = home.NewAccount(AccountKind.Shares);
        empty.Name = "Unvalued shares";
        await AddAsync(empty);

        var page = await browser.ReadPageAsync("/");

        Assert.Contains($"Beach <b>house</b> was last valued on {DayText.Short(old)}, more than 90 days ago.", page);
        Assert.Contains($"""<a href="/accounts/{valued.Id}">Record a new value</a>""", page);
        Assert.DoesNotContain("Fresh fund was last valued", page);
        Assert.Contains("Unvalued shares has no value yet", page);
        Assert.DoesNotContain("<b>house</b>", await browser.GetStringAsync("/", TestContext.Current.CancellationToken));
    }

    /// <summary>Adds an account that opens long enough ago to count last month, or on the day given.</summary>
    private Task<Account> AddAsync(CreateAccountRequest request, DateOnly? opened = null)
    {
        request.OpeningDate = (opened ?? MonthStart.AddMonths(-2)).ToProto();
        return home.AddAsync(request);
    }

    private static string Text(long cents) => MoneyText.Format(cents);

    /// <summary>The amount inside the only link to an address that holds one.</summary>
    private static string Linked(string page, string url) =>
        Assert.Single(Regex.Matches(page, $"""<a [^>]*href="{Regex.Escape(url)}"[^>]*><span class="money[^"]*">([^<]*)</span></a>""")).Groups[1].Value;

    /// <summary>The amounts in the table row with this heading.</summary>
    private static string[] Row(string page, string heading)
    {
        var row = Assert.Single(TableRow().Matches(page), r => Tag().Replace(r.Groups["heading"].Value, "").Trim() == heading);
        return Amounts(row.Groups["cells"].Value);
    }

    /// <summary>A person's amounts whose label has this in it.</summary>
    private static string[] Sums(string page, string personId, string label)
    {
        var section = page[page.IndexOf($"id=\"person-{personId}\"", StringComparison.Ordinal)..];
        return [.. Sum().Matches(section[..section.IndexOf("</section>", StringComparison.Ordinal)])
            .Where(m => m.Groups["label"].Value.Contains(label, StringComparison.Ordinal)).SelectMany(m => Amounts(m.Groups["amount"].Value))];
    }

    private static string[] Amounts(string html) => [.. Amount().Matches(html).Select(m => m.Groups[1].Value)];

    [GeneratedRegex("""<tr[^>]*>\s*<th scope="row">(?<heading>.*?)</th>(?<cells>.*?)</tr>""", RegexOptions.Singleline)]
    private static partial Regex TableRow();

    [GeneratedRegex("<dt>(?<label>.*?)</dt>\\s*<dd>(?<amount>.*?)</dd>", RegexOptions.Singleline)]
    private static partial Regex Sum();

    [GeneratedRegex("""<span class="money[^"]*">([^<]*)</span>""")]
    private static partial Regex Amount();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tag();
}
