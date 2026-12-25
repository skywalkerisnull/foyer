using System.Net;
using Prospera.Contracts.V1;

namespace Prospera.IntegrationTests;

/// <summary>The change record in plain words.</summary>
[Collection(ProsperaCollection.Name)]
public class ChangePageTests(ProsperaFixture fixture)
{
    [Fact]
    public async Task An_accounts_changes_read_as_sentences()
    {
        using var home = await Household.CreateAsync(fixture);
        using var browser = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var account = await home.AddAsync(home.NewJointAccount(AccountKind.CreditCard, opening: -5000));
        var edit = Household.Edit(account);
        edit.Name = "Visa <b>";
        account = await home.PutAsync<Account>($"/v1/accounts/{account.Id}", edit);
        edit = Household.Edit(account);
        edit.OpeningBalanceCents = 0;
        account = await home.PutAsync<Account>($"/v1/accounts/{account.Id}", edit);
        edit = Household.Edit(account);
        (edit.Institution, edit.OpeningDate) = ("Harbour Bank", Household.Day(2025, 12, 1));
        account = await home.PutAsync<Account>($"/v1/accounts/{account.Id}", edit);
        await home.RecordAsync(account, Household.Day(2026, 2, 1), -100);
        await home.RecordAsync(account, Household.Day(2026, 2, 1), -200);

        var raw = await browser.GetStringAsync($"/changes?record_id={account.Id}", TestContext.Current.CancellationToken);
        var html = WebUtility.HtmlDecode(raw);

        Assert.Contains($"{home.Alex.DisplayName}</span> added the account Test account", html);
        Assert.Contains("changed an account's name from Test account to Visa <b>", html);
        Assert.DoesNotContain("<b>", raw);
        Assert.Contains("changed the opening balance of Visa <b> from \u2212$50.00 to $0.00", html);
        Assert.Contains("recorded a balance of \u2212$1.00 for Visa <b> on 1 Feb 2026", html);
        Assert.Contains("changed the balance recorded for Visa <b> on 1 Feb 2026 from \u2212$1.00 to \u2212$2.00", html);
        // More than one field: listed beside the sentence.
        Assert.Contains("changed Visa <b></th>", html);
        Assert.Contains("1 Jan 2026</del> <span>to 1 Dec 2025", html);
        Assert.Contains("<span>Credit card</span>", html);
        Assert.Contains($"{home.Alex.DisplayName} 50%, {home.Sam.DisplayName} 50%", html);
        foreach (var code in (string[])["_cents", "opening_", "value_recorded", "CreditCard", "last_four"]) Assert.DoesNotContain(code, html);
        Assert.Contains($"href=\"/accounts/{account.Id}\"", html);
    }

    [Fact]
    public async Task Transactions_and_rules_are_described_too()
    {
        using var home = await Household.CreateAsync(fixture);
        using var browser = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var transaction = await home.SpendAsync(await home.AddAsync(), Household.Day(2026, 2, 1), -6000, "=1+1");
        var category = await home.AddCategoryAsync();
        var rule = await home.PostAsync<CategoryRule>("/v1/rules", new CreateRuleRequest { Text = Guid.NewGuid().ToString("N"), CategoryId = category.Id });

        var added = await browser.ReadPageAsync($"/changes?record_id={transaction.Id}");
        Assert.Contains("added a transaction to Test account", added);
        Assert.Contains("\u2212$60.00", added);
        Assert.Contains("=1+1", added);
        Assert.Contains("added a rule", await browser.ReadPageAsync($"/changes?record_id={rule.Id}"));
    }

    [Fact]
    public async Task Forecast_details_are_described_too()
    {
        using var home = await Household.CreateAsync(fixture);
        using var browser = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var unit = await home.AddAsync(AccountKind.Property);
        await home.PutAsync<AccountTerms>($"/v1/accounts/{unit.Id}/terms", new SetAccountTermsRequest { Growth = new() { YearlyRateBp = -150 } });
        await home.PutAsync<RentalDetail>($"/v1/accounts/{unit.Id}/rental", new SetRentalDetailRequest { CapitalWorksYearlyCents = 520000 });
        await home.PutAsync<PersonTax>($"/v1/people/{home.Sam.Id}/tax", new SetPersonTaxRequest { OtherDeductionsYearlyCents = 45000 });

        var account = await browser.ReadPageAsync($"/changes?record_id={unit.Id}");
        Assert.Contains("changed the forecast terms of Test account", account);
        Assert.Contains("-1.5%", account);
        Assert.Contains("changed the rental details of Test account", account);
        Assert.Contains("$5,200.00", account);
        Assert.Contains($"changed the other deductions a year of {home.Sam.DisplayName} from $0.00 to $450.00", await browser.ReadPageAsync($"/changes?record_id={home.Sam.Id}"));
    }

    [Fact]
    public async Task Older_changes_are_a_link_away_and_a_broken_address_still_opens()
    {
        using var home = await Household.CreateAsync(fixture);
        using var browser = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var account = await home.AddAsync(AccountKind.Property);
        for (var day = 1; day <= 51; day++) await home.RecordAsync(account, Household.Day(2026, 1 + day / 28, 1 + day % 28), day);

        var first = await browser.ReadPageAsync($"/changes?record_id={account.Id}");
        Assert.DoesNotContain("added the account", first);
        var older = System.Text.RegularExpressions.Regex.Match(first, "href=\"(/changes\\?record_id=[^\"]*&page_token=[^\"]*)\"").Groups[1].Value;
        Assert.Contains("added the account", await browser.ReadPageAsync(older));

        Assert.Contains("Changes", await browser.ReadPageAsync("/changes?record_id=nothing&page_token=x"));
    }
}
