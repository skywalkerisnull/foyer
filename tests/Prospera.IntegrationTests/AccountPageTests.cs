using System.Net;
using System.Text.RegularExpressions;
using Prospera.Contracts.V1;

namespace Prospera.IntegrationTests;

/// <summary>The accounts list, an account's page and their forms.</summary>
public sealed partial class AccountPageTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>, IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private Household home = null!;
    private HttpClient browser = null!;

    public async ValueTask InitializeAsync()
    {
        home = await Household.CreateAsync(fixture);
        browser = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
    }

    public ValueTask DisposeAsync()
    {
        home.Dispose();
        browser.Dispose();
        return ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData("Mortgage", "Transactions", "486,320.40", false, -48632040)]
    [InlineData("CreditCard", "", "20", true, 2000)]
    [InlineData("Savings", "", "-3.50", false, -350)]
    public async Task An_amount_owed_needs_no_minus(string kind, string source, string typed, bool credit, long cents)
    {
        var page = await browser.ReadPageAsync("/prospera/accounts/add");
        Assert.Contains("How much is owed?", page);

        using var added = await AddAsync(Fields(("kind", kind), ("source", source), ("opening_balance_cents", typed)), credit);

        var account = await AddedAsync(added);
        Assert.Equal(cents, account.OpeningBalanceCents);
        Assert.Equal(cents, account.BalanceCents);
        Assert.Equal([new AccountOwner { PersonId = home.Alex.Id, BasisPoints = 10000 }], account.Owners);
    }

    [Theory]
    [InlineData("Property", "", "815,000", 81500000)]
    [InlineData("Mortgage", "Values", "1,000.00", -100000)]
    public async Task An_account_that_goes_by_values_starts_with_one(string kind, string source, string typed, long cents)
    {
        using var added = await AddAsync(Fields(("kind", kind), ("source", source), ("opening_balance_cents", typed)));

        var account = await AddedAsync(added);
        Assert.Equal(BalanceSource.Values, account.Source);
        Assert.Equal(cents, account.BalanceCents);
        Assert.Equal(Household.Day(2026, 1, 1), account.ValueDate);
    }

    [Fact]
    public async Task Exact_shares_are_percentages()
    {
        using var added = await AddAsync(Fields(("owners", "shares"), Share(home.Alex, "33.33"), Share(home.Sam, "66.67%")));

        var account = await AddedAsync(added);
        Assert.Equal([3333, 6667], account.Owners.Select(o => o.BasisPoints));
        Assert.Contains($"{home.Alex.DisplayName} and {home.Sam.DisplayName}, 33.33/66.67", await browser.ReadPageAsync($"/prospera/accounts/{account.Id}"));
    }

    [Fact]
    public async Task Everything_wrong_is_said_beside_its_field_and_what_was_typed_stays()
    {
        using var refused = await AddAsync(Fields(("name", ""), ("institution", "Wattle <b>"), ("kind", "Mortgage"), ("opening_balance_cents", "-5"),
            ("opening_date", "31/02/2026"), ("owners", "shares"), Share(home.Alex, "60"), Share(home.Sam, "50")));
        var raw = await refused.Content.ReadAsStringAsync(Ct);
        var html = WebUtility.HtmlDecode(raw);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("href=\"#accounts-add-name\">Enter a name.", html);
        Assert.Contains("Enter a date such as 25/12/2026.", html);
        Assert.Contains("The shares add up to 110%. They must total 100%.", html);
        Assert.Contains("value=\"Wattle <b>\"", html);
        Assert.DoesNotContain("Wattle <b>", raw);
        Assert.Matches("""<option value="Mortgage"[^>]* selected""", html);
        Assert.Matches($"""id="accounts-add-share_{home.Alex.Id}"[^>]* value="60" """.TrimEnd(), html);
    }

    [Theory]
    [InlineData("-2,653.26", false, -2653_26)]
    [InlineData("2,653.26", false, -2653_26)]
    [InlineData("-10", true, 10_00)]
    public async Task What_is_owed_is_the_same_with_or_without_a_minus(string typed, bool inCredit, long cents)
    {
        (string, string)[] credit = inCredit ? [("in_credit", "true")] : [];
        using var added = await AddAsync([.. Fields(("kind", "CreditCard"), ("opening_balance_cents", typed)), .. credit]);

        Assert.Equal(cents, (await AddedAsync(added)).OpeningBalanceCents);
    }

    [Fact]
    public async Task Correcting_the_balance_moves_the_opening_and_nothing_else()
    {
        var account = await home.AddAsync(AccountKind.CreditCard, opening: -100_00);
        await home.SpendAsync(account, Household.Day(2026, 2, 3), -20_00);
        var page = $"/prospera/accounts/{account.Id}";
        Assert.Contains($"{page}/balance", await browser.ReadPageAsync(page));

        using var saved = await browser.SendFormAsync($"{page}/balance", $"{page}/balance", ("balance_cents", "-150.50"));

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var now = await home.AccountAsync(account.Id);
        Assert.Equal((-150_50, -130_50, account.OpeningDate), (now.BalanceCents, now.OpeningBalanceCents, now.OpeningDate));
        Assert.Equal(-20_00, Assert.Single(await home.TransactionsAsync(account)).AmountCents);

        // Asked for straight after the last transaction here, as the bank may have later ones, even that day.
        var open = await browser.ReadPageAsync($"{page}/balance");
        Assert.Contains("The last transaction here is Corner store, −$20.00 on 3 Feb 2026.", Pages.Words(open).Replace('-', '−'));
        Assert.Contains("How much was owed straight after it?", open);
        Assert.DoesNotContain("from that day", open);
        var another = await home.SpendAsync(account, Household.Day(2026, 2, 3), 0_01);
        Assert.Contains("There are 2 here from that day.", await browser.ReadPageAsync($"{page}/balance"));
        (await home.DeleteRawAsync($"/prospera/v1/transactions/{another.Id}")).Dispose();
        var late = await home.SpendAsync(account, Household.Day(2026, 2, 4), -1_00);
        using var moved = await browser.SendAsync(Pages.FormRequest(open, $"{page}/balance", ("balance_cents", "1")), Ct);
        Assert.Equal(HttpStatusCode.Conflict, moved.StatusCode);
        (await home.DeleteRawAsync($"/prospera/v1/transactions/{late.Id}")).Dispose();

        using var back = await browser.SendFormAsync($"{page}/balance", $"{page}/balance", ("balance_cents", "120"));
        Assert.Equal(HttpStatusCode.Redirect, back.StatusCode);
        Assert.Equal(account.OpeningBalanceCents, (await home.AccountAsync(account.Id)).OpeningBalanceCents);
    }

    [Fact]
    public async Task The_apis_own_errors_land_beside_their_fields()
    {
        using var refused = await AddAsync(Fields(("last_four", "77600"), ("opening_date", "2999-01-01")));
        var html = await refused.ReadHtmlAsync();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("id=\"accounts-add-last_four-err\"", html);
        Assert.Contains("id=\"accounts-add-opening_date-err\"", html);
    }

    [Fact]
    public async Task Editing_works_says_what_is_wrong_and_refuses_an_old_page()
    {
        var account = await home.AddAsync(AccountKind.CreditCard, opening: -5000);
        var (page, action) = ($"/prospera/accounts/{account.Id}", $"/prospera/accounts/{account.Id}/edit");
        var old = await browser.ReadPageAsync(action);
        Assert.Contains("value=\"50.00\"", old);
        (string, string)[] fields = [.. Fields(("name", "Everyday card"), ("kind", "CreditCard"), ("opening_balance_cents", "75"))];

        using var wrong = await browser.SendAsync(Pages.FormRequest(old, action, [.. Fields(("name", " "), ("kind", "CreditCard"))]), Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.StatusCode);
        Assert.Contains($"id=\"accounts-{account.Id}-edit-name-err\"", await wrong.ReadHtmlAsync());

        using var saved = await browser.SendAsync(Pages.FormRequest(old, action, fields), Ct);
        Assert.Equal(page, saved.Headers.Location!.OriginalString);
        var now = await home.AccountAsync(account.Id);
        Assert.Equal(("Everyday card", -7500), (now.Name, now.BalanceCents));

        using var stale = await browser.SendAsync(Pages.FormRequest(Pages.InAnotherTab(old), action, fields), Ct);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains("This changed since you opened it", await stale.ReadHtmlAsync());
    }

    [Fact]
    public async Task Editing_an_account_with_values_keeps_where_its_balance_comes_from()
    {
        var account = await home.AddAsync(new CreateAccountRequest(home.NewAccount(AccountKind.CarLoan)) { Source = BalanceSource.Values });
        await home.RecordAsync(account, Household.Day(2026, 2, 1), -90000);
        var page = $"/prospera/accounts/{account.Id}";
        var form = FormOf(await browser.ReadPageAsync($"{page}/edit"), $"{page}/edit");
        Assert.DoesNotContain("name=\"source\"", form);
        Assert.DoesNotContain("name=\"opening_date\"", form);
        Assert.DoesNotContain("value=\"Savings\"", form);

        using var saved = await browser.SendFormAsync(page, $"{page}/edit", ("name", "Car"), ("kind", "CarLoan"), ("owners", home.Sam.Id));

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var now = await home.AccountAsync(account.Id);
        Assert.Equal((BalanceSource.Values, -90000, home.Sam.Id), (now.Source, now.BalanceCents, now.Owners.Single().PersonId));
    }

    [Fact]
    public async Task A_recorded_value_shows_with_its_date_and_change_and_can_be_removed()
    {
        var account = await home.AddAsync(home.NewJointAccount(AccountKind.Property));
        var page = $"/prospera/accounts/{account.Id}";
        Assert.Contains("No value yet", await browser.ReadPageAsync(page));

        using var wrong = await browser.SendFormAsync(page, $"{page}/value", ("date", "2026-01-31"), ("amount_cents", "lots"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.StatusCode);
        var html = await wrong.ReadHtmlAsync();
        Assert.Contains($"id=\"accounts-{account.Id}-value-amount_cents-err\"", html);
        Assert.Contains("value=\"lots\"", html);

        using var first = await browser.SendFormAsync(page, $"{page}/value", ("date", "2026-01-31"), ("amount_cents", "$798,000"));
        using var second = await browser.SendFormAsync(page, $"{page}/value", ("date", "28/02/2026"), ("amount_cents", "815000.01"));
        Assert.Equal(page, second.Headers.Location!.OriginalString);
        html = await browser.ReadPageAsync(page);
        Assert.Contains("$815,000.01", html);
        Assert.Contains("28 Feb 2026", html);
        Assert.Contains("$17,000.01", await browser.ReadPageAsync($"{page}/values"));
        // Each owner's part, the odd cent going to the one added first.
        Assert.Contains("$407,500.01", html);
        Assert.Contains("$407,500.00", html);
        Assert.Contains("role=\"img\"", html);

        using var removed = await browser.SendFormAsync(page, $"{page}/values/2026-02-28/delete");
        Assert.Equal($"{page}/values", removed.Headers.Location!.OriginalString);
        Assert.Equal(79800000, (await home.AccountAsync(account.Id)).BalanceCents);
    }

    [Fact]
    public async Task A_statement_balance_shows_its_difference_and_changes_nothing()
    {
        var account = await home.AddAsync(AccountKind.CreditCard);
        await home.SpendAsync(account, Household.Day(2026, 2, 1), -6000, "<script>alert(1)</script>");
        var page = $"/prospera/accounts/{account.Id}";

        using var same = await browser.SendFormAsync(page, $"{page}/value", ("date", "2026-02-01"), ("amount_cents", "60"));
        using var other = await browser.SendFormAsync(page, $"{page}/value", ("date", "2026-02-02"), ("amount_cents", "105"));

        Assert.Equal(HttpStatusCode.Redirect, other.StatusCode);
        var checks = await browser.ReadPageAsync($"{page}/values");
        Assert.Contains("Matches", checks);
        Assert.Contains("Differs by \u2212$45.00", checks);
        var raw = await browser.GetStringAsync(page, Ct);
        var html = WebUtility.HtmlDecode(raw);
        Assert.Contains("differs by \u2212$45.00", html);
        Assert.Contains("<script>alert(1)</script>", html);
        Assert.DoesNotContain("<script>alert", raw);
        Assert.Equal(-6000, (await home.AccountAsync(account.Id)).BalanceCents);
    }

    [Fact]
    public async Task Closing_and_deleting_are_offered_only_when_they_can_be_done()
    {
        var used = await home.AddAsync(opening: 1000);
        await home.SpendAsync(used, Household.Day(2026, 2, 1), -400);
        var page = $"/prospera/accounts/{used.Id}";
        var (close, delete) = (await browser.ReadPageAsync($"{page}/close"), await browser.ReadPageAsync($"{page}/delete"));
        Assert.Contains("It can't be closed yet", close);
        Assert.Contains("It can't be deleted, because it has transactions", delete);
        Assert.DoesNotContain($"action=\"{page}/close\"", close);
        Assert.DoesNotContain($"action=\"{page}/delete\"", delete);

        await home.SpendAsync(used, Household.Day(2026, 2, 2), -600);
        var old = await browser.ReadPageAsync($"{page}/close");
        using var wrong = await browser.SendAsync(Pages.FormRequest(old, $"{page}/close", ("closed_on", "2025-12-31")), Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.StatusCode);
        Assert.Contains($"id=\"accounts-{used.Id}-close-closed_on-err\"", await wrong.ReadHtmlAsync());

        using var closed = await browser.SendAsync(Pages.FormRequest(old, $"{page}/close", ("closed_on", "2026-02-03")), Ct);
        Assert.Equal(page, closed.Headers.Location!.OriginalString);
        using var twice = await browser.SendAsync(Pages.FormRequest(Pages.InAnotherTab(old), $"{page}/close", ("closed_on", "2026-02-03")), Ct);
        Assert.Equal(HttpStatusCode.Conflict, twice.StatusCode);

        var html = await browser.ReadPageAsync(page);
        Assert.Contains("Closed on 3 Feb 2026.", html);
        Assert.DoesNotContain($"{page}/edit", html);
        Assert.DoesNotContain(used.Id, await browser.ReadPageAsync("/prospera/accounts"));
        Assert.Contains(used.Id, await browser.ReadPageAsync("/prospera/accounts?closed=true"));

        var reopen = await browser.ReadPageAsync($"{page}/reopen");
        using var reopened = await browser.SendAsync(Pages.FormRequest(reopen, $"{page}/reopen"), Ct);
        using var again = await browser.SendAsync(Pages.FormRequest(Pages.InAnotherTab(reopen), $"{page}/reopen"), Ct);
        Assert.Equal(page, reopened.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Null((await home.AccountAsync(used.Id)).ClosedOn);
    }

    [Fact]
    public async Task An_unused_account_can_be_deleted()
    {
        var account = await home.AddAsync();
        var page = $"/prospera/accounts/{account.Id}";

        using var deleted = await browser.SendFormAsync(page, $"{page}/delete");

        Assert.Equal("/prospera/accounts", deleted.Headers.Location!.OriginalString);
        using var gone = await browser.GetAsync(page, Ct);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
    }

    [Fact]
    public async Task A_persons_list_counts_their_shares()
    {
        await home.AddAsync(home.NewJointAccount(AccountKind.Transaction, opening: 101));
        await home.AddAsync(AccountKind.CreditCard, opening: -30);
        await home.AddAsync(home.NewJointAccount(AccountKind.Super));

        var everything = await browser.ReadPageAsync($"/prospera/accounts?person={home.Alex.Id}");
        Assert.Contains($"{home.Alex.DisplayName} net worth", everything);
        Assert.Contains("$0.21", everything);
        Assert.Contains("No value yet", everything);
        Assert.Contains("$0.50", await browser.ReadPageAsync($"/prospera/accounts?person={home.Sam.Id}&show=assets"));

        var debts = await browser.ReadPageAsync($"/prospera/accounts?person={home.Alex.Id}&show=debts");
        Assert.Contains("\u2212$0.30", debts);
        Assert.DoesNotContain("$0.51", debts);
        Assert.DoesNotContain("No value yet", debts);
    }

    [Fact]
    public async Task The_grouping_is_in_the_address_and_the_last_one_chosen_is_remembered()
    {
        foreach (var bank in new[] { "Harbour Bank", " harbour  bank " })
        {
            var at = home.NewAccount(opening: 1_000);
            at.Institution = bank;
            await home.AddAsync(at);
        }

        Assert.Contains("<h2>Everyday and savings</h2>", await browser.ReadPageAsync("/prospera/accounts"));
        // Opening an address with one remembers nothing.
        var banks = await browser.ReadPageAsync($"/prospera/accounts?person={home.Alex.Id}&by=bank");
        Assert.Equal((1, 0), (Regex.Count(banks, "<h2>harbour bank</h2>", RegexOptions.IgnoreCase), Regex.Count(banks, "No bank given")));
        Assert.Contains("$20.00", banks);
        Assert.Contains($"/prospera/export/accounts?person={home.Alex.Id}&by=bank", banks);
        Assert.Contains("<h2>Everyday and savings</h2>", await browser.ReadPageAsync("/prospera/accounts"));

        using var chosen = await browser.SendFormAsync($"/prospera/accounts?person={home.Alex.Id}&show=assets&closed=true", "/prospera/accounts/group", ("by", "type"));
        Assert.Equal(HttpStatusCode.Redirect, chosen.StatusCode);
        Assert.Equal($"/prospera/accounts?person={home.Alex.Id}&show=assets&closed=true&by=type", chosen.Headers.Location!.ToString());
        var cookie = Assert.Single(chosen.Headers.GetValues("Set-Cookie"), c => c.StartsWith("prospera.accounts-by=", StringComparison.Ordinal)).Split(';')[0];
        using var again = new HttpRequestMessage(HttpMethod.Get, "/prospera/accounts");
        again.Headers.Add("Cookie", cookie);
        using var remembered = await browser.SendAsync(again, Ct);
        var html = await remembered.Content.ReadAsStringAsync(Ct);
        Assert.Contains("Group by: Type", html);
        Assert.Contains("<h2>Transaction</h2>", html);

        using var usual = await browser.SendFormAsync("/prospera/accounts?by=type", "/prospera/accounts/group", ("by", "kind"));
        Assert.Equal("/prospera/accounts?by=kind", usual.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Grouping_by_goals_says_what_the_goals_page_says()
    {
        var saved = await home.AddAsync(home.NewAccount(opening: 1_380_000));
        await home.AddAsync();
        await home.PostAsync<Goal>("/prospera/v1/goals", new CreateGoalRequest { Name = "Emergency fund", AccountId = saved.Id, TargetCents = 1_500_000, TargetDate = Household.Day(2027, 6, 30) });

        var html = await browser.ReadPageAsync("/prospera/accounts?by=goals");

        Assert.Contains("<h2>Behind</h2>", html);
        Assert.Contains("<h2>No goal</h2>", html);
        Assert.Contains("Emergency fund: $1,200 short of $15,000", html);
        Assert.Contains("</svg>Behind</span>", html);
        Assert.Contains("</svg>Behind</span>", await browser.ReadPageAsync("/prospera/goals"));
        Assert.DoesNotContain("short of", await browser.ReadPageAsync("/prospera/accounts?by=bank"));
    }

    [Fact]
    public async Task People_who_own_accounts_cannot_be_deleted_and_the_page_says_so()
    {
        await home.AddAsync(home.NewJointAccount());

        var html = await browser.ReadPageAsync("/prospera/people");

        Assert.Contains($"Owns <a href=\"/prospera/accounts?person={home.Sam.Id}&closed=true\">1 account</a>", html);
        Assert.Contains("Can't be deleted while they own any", html);
        Assert.DoesNotContain($"/prospera/people/{home.Sam.Id}/delete", html);
    }

    [Theory]
    [InlineData("/prospera/accounts/add")]
    [InlineData("/prospera/accounts/0197a3a5-0000-7000-8000-000000000000/delete")]
    public async Task A_forged_post_is_refused(string action)
    {
        using var forged = await browser.PostAsync(action, new FormUrlEncodedContent([new("name", "Forged")]), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
    }

    /// <summary>A whole form for an account of Alex's, with some fields changed.</summary>
    private List<(string Name, string Value)> Fields(params (string Name, string Value)[] changed)
    {
        var fields = new Dictionary<string, string>
        {
            ["name"] = "Test account", ["institution"] = "", ["kind"] = "Transaction", ["last_four"] = "",
            ["opening_date"] = "2026-01-01", ["opening_balance_cents"] = "0", ["owners"] = home.Alex.Id,
        };
        foreach (var (name, value) in changed) fields[name] = value;
        return [.. fields.Select(f => (f.Key, f.Value))];
    }

    private static (string, string) Share(Person person, string percent) => ($"share_{person.Id}", percent);

    private Task<HttpResponseMessage> AddAsync(List<(string, string)> fields, bool credit = false)
    {
        if (credit) fields.Add(("in_credit", "true"));
        return browser.SendFormAsync("/prospera/accounts", "/prospera/accounts/add", [.. fields]);
    }

    private async Task<Account> AddedAsync(HttpResponseMessage added)
    {
        Assert.True(added.StatusCode == HttpStatusCode.Redirect, await added.ReadHtmlAsync());
        return await home.AccountAsync(added.Headers.Location!.OriginalString["/prospera/accounts/".Length..]);
    }

    private static string FormOf(string html, string action) => Forms().Matches(html).Single(f => f.Value.Contains($"action=\"{action}\"", StringComparison.Ordinal)).Value;

    [GeneratedRegex("<form .*?</form>", RegexOptions.Singleline)]
    private static partial Regex Forms();
}
