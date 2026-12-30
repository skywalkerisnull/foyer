using System.Net;
using Prospera.Contracts.V1;

namespace Prospera.IntegrationTests;

/// <summary>The change record in plain words.</summary>
public partial class ChangePageTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    [Fact]
    public async Task An_accounts_changes_read_as_sentences()
    {
        using var home = await Household.CreateAsync(fixture);
        using var browser = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var account = await home.AddAsync(home.NewJointAccount(AccountKind.CreditCard, opening: -5000));
        var edit = Household.Edit(account);
        edit.Name = "Visa <b>";
        account = await home.PutAsync<Account>($"/prospera/v1/accounts/{account.Id}", edit);
        edit = Household.Edit(account);
        edit.OpeningBalanceCents = 0;
        account = await home.PutAsync<Account>($"/prospera/v1/accounts/{account.Id}", edit);
        edit = Household.Edit(account);
        (edit.Institution, edit.OpeningDate) = ("Harbour Bank", Household.Day(2025, 12, 1));
        account = await home.PutAsync<Account>($"/prospera/v1/accounts/{account.Id}", edit);
        await home.RecordAsync(account, Household.Day(2026, 2, 1), -100);
        await home.RecordAsync(account, Household.Day(2026, 2, 1), -200);

        var raw = await browser.GetStringAsync($"/prospera/changes?record_id={account.Id}", TestContext.Current.CancellationToken);
        var html = WebUtility.HtmlDecode(raw);

        Assert.Contains($"{home.Alex.DisplayName}</span> added the account Test account", html);
        Assert.Contains("changed an account's name from Test account to Visa <b>", html);
        Assert.DoesNotContain("<b>", raw);
        Assert.Contains("changed the opening balance of Visa <b> from \u2212$50.00 to $0.00", html);
        Assert.Contains("recorded a balance of \u2212$1.00 for Visa <b> on 1 Feb 2026", html);
        Assert.Contains("changed the balance recorded for Visa <b> on 1 Feb 2026 from \u2212$1.00 to \u2212$2.00", html);
        // More than one field: listed beside the sentence.
        Assert.Contains("changed Visa <b></span>", html);
        Assert.Contains("1 Jan 2026</del> <span>to 1 Dec 2025", html);
        Assert.Contains("<span>Credit card</span>", html);
        Assert.Contains($"{home.Alex.DisplayName} 50%, {home.Sam.DisplayName} 50%", html);
        foreach (var code in (string[])["_cents", "opening_", "value_recorded", "CreditCard", "last_four"]) Assert.DoesNotContain(code, html);
        Assert.Contains($"href=\"/prospera/accounts/{account.Id}\"", html);
    }

    [Fact]
    public async Task Transactions_and_rules_are_described_too()
    {
        using var home = await Household.CreateAsync(fixture);
        using var browser = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var transaction = await home.SpendAsync(await home.AddAsync(), Household.Day(2026, 2, 1), -6000, "=1+1");
        var category = await home.AddCategoryAsync();
        var rule = await home.PostAsync<CategoryRule>("/prospera/v1/rules", new CreateRuleRequest { Text = Guid.NewGuid().ToString("N"), CategoryId = category.Id });

        var added = await browser.ReadPageAsync($"/prospera/changes?record_id={transaction.Id}");
        Assert.Contains("added a transaction to Test account", added);
        Assert.Contains("\u2212$60.00", added);
        Assert.Contains("=1+1", added);
        Assert.Contains("added a rule", await browser.ReadPageAsync($"/prospera/changes?record_id={rule.Id}"));
    }

    [Fact]
    public async Task Forecast_details_are_described_too()
    {
        using var home = await Household.CreateAsync(fixture);
        using var browser = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var unit = await home.AddAsync(AccountKind.Property);
        await home.PutAsync<AccountTerms>($"/prospera/v1/accounts/{unit.Id}/terms", new SetAccountTermsRequest { Growth = new() { YearlyRateBp = -150 } });
        await home.PutAsync<RentalDetail>($"/prospera/v1/accounts/{unit.Id}/rental", new SetRentalDetailRequest { CapitalWorksYearlyCents = 520000 });
        await home.PutAsync<PersonTax>($"/prospera/v1/people/{home.Sam.Id}/tax", new SetPersonTaxRequest { OtherDeductionsYearlyCents = 45000 });

        var account = await browser.ReadPageAsync($"/prospera/changes?record_id={unit.Id}");
        Assert.Contains("changed the forecast terms of Test account", account);
        Assert.Contains("-1.5%", account);
        Assert.Contains("changed the rental details of Test account", account);
        Assert.Contains("$5,200.00", account);
        Assert.Contains($"changed the other deductions a year of {home.Sam.DisplayName} from $0.00 to $450.00", await browser.ReadPageAsync($"/prospera/changes?record_id={home.Sam.Id}"));
    }

    [Fact]
    public async Task Older_changes_are_a_link_away_and_a_broken_address_still_opens()
    {
        using var home = await Household.CreateAsync(fixture);
        using var browser = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var account = await home.AddAsync(AccountKind.Property);
        for (var day = 1; day <= 51; day++) await home.RecordAsync(account, Household.Day(2026, 1 + day / 28, 1 + day % 28), day);

        // Newest first: 25, then 50, then all 52.
        var address = $"/prospera/changes?record_id={account.Id}";
        foreach (var shown in new[] { 25, 50 })
        {
            var html = await browser.ReadPageAsync(address);
            Assert.Equal(shown, Rows(html));
            Assert.DoesNotContain("added the account", html);
            address = More().Match(html).Groups[1].Value;
        }

        var all = await browser.ReadPageAsync(address);
        Assert.Equal(52, Rows(all));
        Assert.Contains("added the account", all);
        Assert.DoesNotMatch(More(), all);

        Assert.Contains("Changes", await browser.ReadPageAsync("/prospera/changes?record_id=nothing&page_token=x"));
    }

    [Fact]
    public async Task Changes_are_shown_by_who_and_by_what()
    {
        using var home = await Household.CreateAsync(fixture);
        using var browser = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var account = await home.AddAsync();
        var category = await home.AddCategoryAsync();
        var rule = await home.PostAsync<CategoryRule>("/prospera/v1/rules", new CreateRuleRequest { Text = Guid.NewGuid().ToString("N"), CategoryId = category.Id });

        var rules = await browser.ReadPageAsync($"/prospera/changes?what=rules&who={home.Alex.Id}");
        Assert.Contains(rule.Text, rules);
        Assert.Contains($"Showing only: Categories and rules, by {home.Alex.DisplayName}", rules);
        Assert.DoesNotContain("added the account", rules);
        Assert.DoesNotContain(rule.Text, await browser.ReadPageAsync($"/prospera/changes?what=rules&who={home.Sam.Id}"));

        // The filter stays with one record's changes, and so does the way to clear it.
        var one = await browser.ReadPageAsync($"/prospera/changes?record_id={account.Id}&what=accounts");
        Assert.Contains("added the account", one);
        Assert.Contains($"href=\"/prospera/changes?record_id={account.Id}\"", one);
        Assert.Contains("Nothing matches", await browser.ReadPageAsync($"/prospera/changes?record_id={account.Id}&what=goals"));
    }

    [Fact]
    public async Task Every_change_is_reached_whatever_is_shown_of_them()
    {
        using var home = await Household.CreateAsync(fixture);
        using var browser = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var account = await home.AddAsync(AccountKind.Property);
        for (var day = 0; day < 130; day++) await home.RecordAsync(account, Household.Day(2026, 1 + day / 28, 1 + day % 28), day);

        var (seen, address) = (new HashSet<string>(), $"/prospera/changes?record_id={account.Id}&what=accounts");
        while (address.Length > 0)
        {
            var html = await browser.ReadPageAsync(address);
            seen.UnionWith(Row().Matches(html).Select(m => m.Value));
            address = More().Match(html).Groups[1].Value;
        }

        Assert.Equal(131, seen.Count);
    }

    /// <summary>A type that no kind has could never be filtered for.</summary>
    [Fact]
    public void Every_type_of_record_is_in_one_kind()
    {
        var types = typeof(Server.Data.RecordTypes).GetFields().Select(f => (string)f.GetRawConstantValue()!).Order(StringComparer.Ordinal);

        Assert.Equal(types, Server.Web.ChangeFilter.Kinds.SelectMany(k => k.Types).Order(StringComparer.Ordinal));
    }

    private static int Rows(string html) => Row().Count(html);

    [System.Text.RegularExpressions.GeneratedRegex("<li id=\"change-\\d+")] private static partial System.Text.RegularExpressions.Regex Row();
    [System.Text.RegularExpressions.GeneratedRegex("href=\"(/prospera/changes[^\"#]*)[^\"]*\">(Show 25 more|Older|Look further back)")] private static partial System.Text.RegularExpressions.Regex More();
}
