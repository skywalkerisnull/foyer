using System.Net;
using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>/recurring shows the whole household's items, so each test has a database of its own, on Christmas Day 2026.</summary>
[Collection(ProsperaCollection.Name)]
public sealed class RecurringPageTests(ProsperaFixture fixture) : IAsyncLifetime
{
    private readonly ProsperaFactory host = fixture.OnNewDatabase(new DateOnly(2026, 12, 25));
    private Household home = null!;
    private HttpClient browser = null!;
    private Account account = null!;
    private Category spending = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var subject = ProsperaFixture.NewSubject();
        home = await CreateAsync(fixture, host, subject);
        browser = await ProsperaFixture.PageClientAsync(host, subject);
        account = await home.AddAsync();
        spending = await home.AddCategoryAsync();
    }

    public async ValueTask DisposeAsync()
    {
        home?.Dispose();
        browser?.Dispose();
        await host.DisposeAsync();
    }

    private Task<RecurringItem> AddBillAsync(string name = "Internet", int month = 12, int day = 12, long cents = -8900, Frequency frequency = Frequency.Monthly) =>
        home.PostAsync<RecurringItem>("/v1/recurring", new CreateRecurringItemRequest
        {
            Name = name, Kind = RecurringKind.Bill, AccountId = account.Id, CategoryId = spending.Id, AmountCents = cents,
            Frequency = frequency, FirstDue = Day(2026, month, day), MatchText = name,
        });

    private async Task<IReadOnlyList<RecurringItem>> ItemsAsync() => (await home.GetAsync<ListRecurringItemsResponse>("/v1/recurring?include_ended=true")).Items;

    private (string, string)[] Typed(params (string Name, string Value)[] changes) =>
        [.. new Dictionary<string, string>
        {
            ["name"] = "Internet", ["account_id"] = account.Id, ["category_id"] = spending.Id, ["amount_cents"] = "89", ["frequency"] = "Monthly",
            ["first_due"] = "2027-01-12", ["match_text"] = "internet",
        }.Where(d => changes.All(c => c.Name != d.Key)).Select(d => (d.Key, d.Value)).Concat(changes)];

    [Fact]
    public async Task An_empty_page_leads_to_adding_each_kind()
    {
        var page = await browser.ReadPageAsync("/recurring");

        Assert.Contains("Nothing recurring yet", page);
        foreach (var kind in new[] { "bill", "income", "transfer" }) Assert.Contains($"href=\"/recurring?add={kind}\"", page);
        Assert.Contains("<span>Bills and income</span>", page);
    }

    [Fact]
    public async Task Bill_is_added_and_its_errors_keep_what_was_typed()
    {
        using var refused = await browser.SendFormAsync("/recurring?add=bill", "/recurring/add", Typed(("amount_cents", "lots"), ("match_text", ""), ("varies", "true")));
        var html = await refused.ReadHtmlAsync();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("Enter an amount in dollars, such as 45.00.", html);
        Assert.Contains("value=\"lots\"", html);
        Assert.Matches("name=\"varies\" value=\"true\" checked", html);
        using var blank = await browser.SendFormAsync("/recurring?add=bill", "/recurring/add", Typed(("match_text", ""), ("category_id", "")));
        Assert.Contains("id=\"recurring-add-match_text-err\"", await blank.ReadHtmlAsync());

        using var added = await browser.SendFormAsync("/recurring?add=bill&who=joint", "/recurring/add", Typed());

        Assert.Equal("/recurring?who=joint&done=added", added.Headers.Location!.OriginalString);
        var item = Assert.Single(await ItemsAsync());
        Assert.Equal((RecurringKind.Bill, -8900L, Frequency.Monthly, Day(2027, 1, 12), "INTERNET", false),
            (item.Kind, item.AmountCents, item.Frequency, item.FirstDue, item.MatchText, item.Varies));
    }

    [Fact]
    public async Task Income_belongs_to_a_person_and_a_transfer_to_the_side_with_transactions()
    {
        var (income, super) = (await home.AddCategoryAsync(CategoryKind.Income), await home.AddAsync(AccountKind.Super));
        using var pay = await browser.SendFormAsync("/recurring?add=income", "/recurring/add", Typed(("name", "Pay"), ("category_id", income.Id), ("person_id", home.Sam.Id)));
        // Super has no transactions, so a payment out of it is seen from the account it goes to.
        using var pension = await browser.SendFormAsync("/recurring?add=transfer", "/recurring/add", Typed(("name", "Pension"), ("category_id", ""), ("account_id", super.Id), ("other_account_id", account.Id)));
        using var saving = await browser.SendFormAsync("/recurring?add=transfer", "/recurring/add", Typed(("name", "Extra super"), ("category_id", ""), ("other_account_id", super.Id)));

        var items = (await ItemsAsync()).ToDictionary(i => i.Name);
        Assert.Equal((8900L, home.Sam.Id), (items["Pay"].AmountCents, items["Pay"].PersonId));
        Assert.Equal((8900L, account.Id, super.Id), (items["Pension"].AmountCents, items["Pension"].AccountId, items["Pension"].OtherAccountId));
        Assert.Equal((-8900L, account.Id, super.Id), (items["Extra super"].AmountCents, items["Extra super"].AccountId, items["Extra super"].OtherAccountId));

        // Edited without a change to its accounts, it stays the way round it was.
        var pensionId = items["Pension"].Id;
        using var edited = await browser.SendFormAsync($"/recurring?edit={pensionId}", $"/recurring/{pensionId}/edit",
            Typed(("name", "Pension"), ("category_id", ""), ("account_id", super.Id), ("other_account_id", account.Id), ("amount_cents", "90")));
        Assert.Equal(HttpStatusCode.Redirect, edited.StatusCode);
        var changed = (await ItemsAsync()).Single(i => i.Id == pensionId);
        Assert.Equal((9000L, account.Id), (changed.AmountCents, changed.AccountId));
    }

    [Fact]
    public async Task Item_is_changed_and_a_stale_copy_is_refused()
    {
        var item = await AddBillAsync();
        var (page, action) = ($"/recurring?edit={item.Id}", $"/recurring/{item.Id}/edit");
        var old = await browser.ReadPageAsync(page);
        Assert.Contains("value=\"89.00\"", old);

        using var saved = await browser.SendAsync(Pages.FormRequest(old, action, Typed(("name", "Broadband"), ("first_due", "2026-12-12"), ("last_due", "2027-06-12"))), Ct);
        using var stale = await browser.SendAsync(Pages.FormRequest(old, action, Typed(("name", "Other"))), Ct);
        using var wrong = await browser.SendFormAsync(page, action, Typed(("name", "")));

        Assert.Equal("/recurring?done=saved", saved.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains("Enter a name.", await wrong.ReadHtmlAsync());
        item = Assert.Single(await ItemsAsync());
        Assert.Equal(("Broadband", Day(2027, 6, 12)), (item.Name, item.LastDue));
    }

    [Fact]
    public async Task Item_is_ended_or_deleted()
    {
        var item = await AddBillAsync();
        var page = $"/recurring?edit={item.Id}";
        using var early = await browser.SendFormAsync(page, $"/recurring/{item.Id}/end", ("last_due", "2026-01-01"));
        Assert.Contains("This is before the first date it is due.", await early.ReadHtmlAsync());
        using var ended = await browser.SendFormAsync(page, $"/recurring/{item.Id}/end", ("last_due", "2026-12-12"));
        Assert.Equal("/recurring?done=ended", ended.Headers.Location!.OriginalString);
        Assert.Contains("Ended (1)", await browser.ReadPageAsync("/recurring"));

        await home.SpendAsync(account, Day(2026, 12, 12), -8900, "Internet");
        using var paid = await browser.SendFormAsync(page, $"/recurring/{item.Id}/delete");
        Assert.Contains("This has been paid at least once. End it instead.", await paid.ReadHtmlAsync());
        var mistake = await AddBillAsync("Mistake", day: 24);
        using var deleted = await browser.SendFormAsync($"/recurring?edit={mistake.Id}", $"/recurring/{mistake.Id}/delete");
        Assert.Equal("/recurring?done=deleted", deleted.Headers.Location!.OriginalString);
        Assert.Single(await ItemsAsync());
    }

    [Fact]
    public async Task Late_and_missed_are_marked_with_words()
    {
        await AddBillAsync("Gym", day: 18);
        await AddBillAsync("Water", day: 10, frequency: Frequency.Quarterly);
        await AddBillAsync("Rates", day: 24, frequency: Frequency.Yearly);
        await AddBillAsync("Phone", day: 25);
        await home.SpendAsync(account, Day(2026, 12, 23), -8800, "Rates");

        var page = await browser.ReadPageAsync("/recurring");

        foreach (var words in new[] { "Late, 7 days", "Missed", "Paid 23 Dec", "Due today", "1 missed" }) Assert.Contains(words, page);
        Assert.Contains("−$88.00", page);
        Assert.DoesNotContain("Gym", await DuePanelAsync("joint"));
        Assert.Contains("Gym", await DuePanelAsync(home.Alex.Id));

        async Task<string> DuePanelAsync(string who)
        {
            var html = await browser.ReadPageAsync("/recurring?who=" + who);
            var start = html.IndexOf("id=\"due\"", StringComparison.Ordinal);
            return html[start..html.IndexOf("</section>", start, StringComparison.Ordinal)];
        }
    }

    [Fact]
    public async Task Date_is_skipped_put_back_and_matched_by_hand()
    {
        var item = await AddBillAsync();
        var paid = await home.SpendAsync(account, Day(2026, 12, 20), -12000, "Different words");
        var date = $"/recurring/{item.Id}/2026-12-12";
        string Choose(string due) => $"/recurring?item={item.Id}&due={due}";
        var choose = Choose("2026-12-12");

        using var skipped = await browser.SendFormAsync(choose, $"{date}/skip");
        Assert.Equal("/recurring?done=skipped", skipped.Headers.Location!.OriginalString);
        // Settled more than a week ago, it has left the list, and can still be opened by its address.
        Assert.DoesNotContain("due=2026-12-12", await browser.ReadPageAsync("/recurring"));
        Assert.Contains("Don't skip it", await browser.ReadPageAsync(choose));
        using var matched = await browser.SendFormAsync(choose, $"{date}/paid/{paid.Id}");
        Assert.Equal("/recurring?done=matched", matched.Headers.Location!.OriginalString);
        var occurrences = await home.GetAsync<ListOccurrencesResponse>("/v1/recurring/occurrences?from.year=2026&from.month=12&from.day=1&to.year=2026&to.month=12&to.day=31");
        Assert.Equal((OccurrenceState.Paid, paid.Id), (Assert.Single(occurrences.Occurrences).State, occurrences.Occurrences[0].TransactionId));
        using var twice = await browser.SendFormAsync(Choose("2027-01-12"), $"/recurring/{item.Id}/2027-01-12/skip");
        using var cleared = await browser.SendFormAsync(Choose("2027-01-12"), $"/recurring/{item.Id}/2027-01-12/clear");
        Assert.Equal("/recurring?done=cleared", cleared.Headers.Location!.OriginalString);

        var changes = await browser.ReadPageAsync("/changes");
        foreach (var words in new[] { "added Internet to bills and income", "skipped Internet due on 12 Dec 2026", "chose the transaction that paid Internet due on 12 Dec 2026", "undid the choice made about Internet due on 12 Jan 2027" })
        {
            Assert.Contains(words, changes);
        }
    }
}
