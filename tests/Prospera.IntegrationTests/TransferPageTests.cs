using System.Net;
using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;
using Date = Google.Type.Date;

namespace Prospera.IntegrationTests;

[Collection(ProsperaCollection.Name)]
public class TransferPageTests(ProsperaFixture fixture)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private const string Page = "/prospera/transfers";

    private static readonly DateOnly Now = DateOnly.FromDateTime(DateTime.UtcNow);

    /// <summary>Recent, so what a test adds is at the top of the suggestions.</summary>
    private static readonly Date Today = Day(Now.Year, Now.Month, Now.Day);

    private static long cents = 7_000_000 + Random.Shared.Next(1_000_000);

    /// <summary>An amount no other test uses, so nothing else pairs with it.</summary>
    private static long NewAmount() => Interlocked.Increment(ref cents);

    private Task<HttpClient> BrowserAsync() => fixture.PageClientAsync(ProsperaFixture.NewSubject());

    private static async Task<(Transaction Out, Transaction In)> PairAsync(Household home)
    {
        var amount = NewAmount();
        return (await home.SpendAsync(await home.AddAsync(), Today, -amount, "Sent"), await home.SpendAsync(await home.AddAsync(), Today, amount, "Received"));
    }

    private static async Task<string> RefusedAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        return await response.ReadHtmlAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_suggestion_is_confirmed_once_and_unlinked(bool htmx)
    {
        using var home = await CreateAsync(fixture);
        var (outgoing, incoming) = await PairAsync(home);
        using var browser = await BrowserAsync();
        if (htmx) browser.DefaultRequestHeaders.Add("HX-Request", "true");
        var link = $"/prospera/transfers/link/{outgoing.Id}/{incoming.Id}";
        var old = await browser.ReadPageAsync(Page);

        using var linked = await browser.SendAsync(Pages.FormRequest(old, link), Ct);
        Assert.Equal("/prospera/transfers?linked=1", linked.Headers.Location!.OriginalString);
        Assert.Equal(incoming.Id, (await home.ReadAsync(outgoing)).TransferTransactionId);
        using var twice = await browser.SendAsync(Pages.FormRequest(Pages.InAnotherTab(old), link), Ct);
        Assert.Contains("This is already a transfer.", await RefusedAsync(twice, HttpStatusCode.UnprocessableEntity));

        Assert.DoesNotContain(link, await browser.ReadPageAsync(Page));
        // Confirmed ones have a list of their own, and each asks before it is unlinked.
        var html = await browser.ReadPageAsync("/prospera/transfers?show=confirmed");
        Assert.Contains($"/prospera/transfers/{outgoing.Id}/unlink", html);
        Assert.DoesNotContain($"/prospera/transfers/{incoming.Id}/unlink", html);
        await browser.ReadPageAsync("/prospera/transfers?page_token=nonsense");
        html = await browser.ReadPageAsync($"/prospera/transfers/{outgoing.Id}/unlink");
        using var unlinked = await browser.SendAsync(Pages.FormRequest(html, $"/prospera/transfers/{outgoing.Id}/unlink"), Ct);
        Assert.Equal(Page, unlinked.Headers.Location!.OriginalString);
        Assert.Equal("", (await home.ReadAsync(incoming)).TransferAccountId);
        using var again = await browser.SendAsync(Pages.FormRequest(Pages.InAnotherTab(html), $"/prospera/transfers/{outgoing.Id}/unlink"), Ct);
        Assert.Contains("This isn't a transfer.", await RefusedAsync(again, HttpStatusCode.UnprocessableEntity));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Confirming_all_leaves_out_the_unclear_ones_and_says_why(bool htmx)
    {
        using var home = await CreateAsync(fixture);
        var (first, second) = (await PairAsync(home), await PairAsync(home));
        var unclear = await PairAsync(home);
        var rival = await home.SpendAsync(await home.AddAsync(), Today, unclear.In.AmountCents, "Refund");
        using var browser = await BrowserAsync();
        if (htmx) browser.DefaultRequestHeaders.Add("HX-Request", "true");
        var html = await browser.ReadPageAsync(Page);
        Assert.DoesNotContain($"/prospera/transfers/link/{unclear.Out.Id}/{rival.Id}", html[..html.IndexOf("id=\"unsure\"", StringComparison.Ordinal)]);
        var unsure = await browser.ReadPageAsync("/prospera/transfers?show=unsure");
        Assert.Contains("The money out also fits 1 other deposit.", unsure);
        Assert.Contains($"/prospera/transfers/link/{unclear.Out.Id}/{rival.Id}", unsure);

        using var linked = await browser.SendAsync(Pages.FormRequest(html, "/prospera/transfers/link-clear"), Ct);

        Assert.StartsWith("/prospera/transfers?linked=", linked.Headers.Location!.OriginalString);
        Assert.Equal(first.In.Id, (await home.ReadAsync(first.Out)).TransferTransactionId);
        Assert.Equal(second.In.Id, (await home.ReadAsync(second.Out)).TransferTransactionId);
        Assert.Equal("", (await home.ReadAsync(unclear.Out)).TransferTransactionId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Marking_a_transfer_to_super_offers_its_new_value(bool htmx)
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var super = await home.AddAsync(AccountKind.Super);
        await home.RecordAsync(super, Day(2026, 1, 5), 1000);
        var row = await home.SpendAsync(account, Day(2026, 2, 1), -300, "Contribution");
        using var browser = await BrowserAsync();
        if (htmx) browser.DefaultRequestHeaders.Add("HX-Request", "true");
        var list = $"/prospera/transactions?account_id={account.Id}";
        var old = await browser.ReadPageAsync($"/prospera/transactions/{row.Id}/transfer?account_id={account.Id}");
        var mark = $"/prospera/transactions/{row.Id}/transfer";

        using var refused = await browser.SendAsync(Pages.FormRequest(old, mark, ("account_id", "")), Ct);
        Assert.Contains("Choose an account.", await RefusedAsync(refused, HttpStatusCode.UnprocessableEntity));
        using var marked = await browser.SendAsync(Pages.FormRequest(old, mark, ("account_id", super.Id)), Ct);
        Assert.Equal($"/prospera/transactions/value/{super.Id}?account_id={account.Id}", marked.Headers.Location!.OriginalString);
        Assert.Equal(1000, (await home.AccountAsync(super.Id)).BalanceCents);
        using var twice = await browser.SendAsync(Pages.FormRequest(Pages.InAnotherTab(old), mark, ("account_id", super.Id)), Ct);
        Assert.Contains("This is already a transfer.", await RefusedAsync(twice, HttpStatusCode.UnprocessableEntity));

        var html = await browser.ReadPageAsync(marked.Headers.Location!.OriginalString);
        var shown = await browser.ReadPageAsync(list);
        Assert.Contains("Transfer to Test account", shown);
        Assert.DoesNotContain($"/prospera/transactions/{row.Id}/choices", shown);
        var value = $"/prospera/transactions/value/{super.Id}";
        using var wrong = await browser.SendAsync(Pages.FormRequest(html, value, ("amount_cents", "x"), ("date", "2026-02-01")), Ct);
        Assert.Contains("value=\"x\"", await RefusedAsync(wrong, HttpStatusCode.UnprocessableEntity));
        using var recorded = await browser.SendAsync(Pages.FormRequest(html, value, ("amount_cents", "13.00"), ("date", "2026-02-01")), Ct);
        Assert.Equal($"{list}&recorded=true", recorded.Headers.Location!.OriginalString);
        Assert.Equal(1300, (await home.AccountAsync(super.Id)).BalanceCents);

        using var unlinked = await browser.SendFormAsync(list, $"/prospera/transactions/{row.Id}/unlink");
        Assert.Equal($"{list}&saved=1", unlinked.Headers.Location!.OriginalString);
        Assert.Equal("", (await home.ReadAsync(row)).TransferAccountId);
    }

    [Fact]
    public async Task What_is_owed_is_recorded_as_a_debt()
    {
        using var home = await CreateAsync(fixture);
        var loan = home.NewAccount(AccountKind.CarLoan);
        loan.Source = BalanceSource.Values;
        var account = await home.AddAsync(loan);
        using var browser = await BrowserAsync();

        using var recorded = await browser.SendFormAsync("/prospera/transactions", $"/prospera/transactions/value/{account.Id}", ("amount_cents", "9,000"), ("date", "2026-02-01"));

        Assert.Equal("/prospera/transactions?recorded=true", recorded.Headers.Location!.OriginalString);
        Assert.Equal(-900000, (await home.AccountAsync(account.Id)).BalanceCents);
    }

    [Fact]
    public async Task One_side_of_a_transfer_keeps_its_amount_when_edited()
    {
        using var home = await CreateAsync(fixture);
        var (outgoing, incoming) = await PairAsync(home);
        await home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", new LinkTransferRequest { OutId = outgoing.Id, InId = incoming.Id });
        using var browser = await BrowserAsync();
        var page = $"/prospera/transactions/{outgoing.Id}";
        var day = $"{Now:yyyy-MM-dd}";

        Assert.DoesNotContain("name=\"amount_cents\"", await browser.ReadPageAsync(page));
        using var saved = await browser.SendFormAsync(page, $"/prospera/transactions/{outgoing.Id}", ("description", "Renamed"), ("date", day), ("note", "x"));

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var now = await home.ReadAsync(outgoing);
        Assert.Equal(("Renamed", outgoing.AmountCents, incoming.Id), (now.Description, now.AmountCents, now.TransferTransactionId));
    }

    [Fact]
    public async Task What_Prospera_linked_is_listed_with_why_and_undone_without_scripts()
    {
        using var home = await CreateAsync(fixture);
        var (from, to) = (await home.AddAsync(), await home.AddAsync(AccountKind.CreditCard));
        var amount = NewAmount();
        await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Card payment", Kind = RecurringKind.Transfer, AccountId = from.Id, OtherAccountId = to.Id, AmountCents = -amount,
            Frequency = Frequency.Monthly, FirstDue = Today, MatchText = "Visa",
        });
        var paid = await home.SpendAsync(from, Today, -amount, "Visa autopay");
        Assert.Equal((to.Id, ""), (paid.TransferAccountId, paid.TransferTransactionId));
        using var browser = await BrowserAsync();
        Assert.Contains("not in its records yet", await browser.ReadPageAsync("/prospera/transfers?show=linked"));

        await home.SpendAsync(to, Today, amount, "Payment thank you");
        var html = await browser.ReadPageAsync(Page);

        Assert.Contains("Linked by Prospera", html);
        html = await browser.ReadPageAsync("/prospera/transfers?show=linked");
        Assert.Contains("pays Card payment, due", html);
        using var undone = await browser.SendAsync(Pages.FormRequest(await browser.ReadPageAsync($"/prospera/transfers/{paid.Id}/unlink"), $"/prospera/transfers/{paid.Id}/unlink"), Ct);
        Assert.Equal(Page, undone.Headers.Location!.OriginalString);
        Assert.Equal("", (await home.ReadAsync(paid)).TransferAccountId);
        Assert.DoesNotContain($"/prospera/transfers/{paid.Id}/unlink", await browser.ReadPageAsync("/prospera/transfers?show=linked"));
    }
}
