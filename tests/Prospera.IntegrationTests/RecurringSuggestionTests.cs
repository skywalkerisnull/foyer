using System.Net;
using Grpc.Core;
using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;
using Date = Google.Type.Date;

namespace Prospera.IntegrationTests;

/// <summary>What seems to recur in a household's transactions, each test with a database of its own on Christmas Day 2026.</summary>
public sealed class RecurringSuggestionTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>, IAsyncLifetime
{
    private readonly ProsperaFactory host = fixture.OnNewDatabase(new DateOnly(2026, 12, 25));
    private readonly string subject = ProsperaFixture.NewSubject();
    private Household home = null!;
    private Account account = null!;

    public async ValueTask InitializeAsync()
    {
        home = await CreateAsync(fixture, host, subject);
        account = await home.AddAsync();
    }

    public async ValueTask DisposeAsync()
    {
        home?.Dispose();
        await host.DisposeAsync();
    }

    private async Task<IReadOnlyList<RecurringSuggestion>> SuggestionsAsync() =>
        (await home.GetAsync<ListRecurringSuggestionsResponse>("/prospera/v1/recurring/suggestions")).Suggestions;

    /// <summary>One on the 8th of each month from September to December.</summary>
    private async Task<List<Transaction>> SpendMonthlyAsync(string description, long cents, string categoryId = "", Account? from = null)
    {
        var made = new List<Transaction>();
        for (var month = 9; month <= 12; month++) made.Add(await home.SpendAsync(from ?? account, Day(2026, month, 8), cents, description, categoryId));
        return made;
    }

    private Task<RecurringItem> AddItemAsync(RecurringSuggestion from, string categoryId) => home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
    {
        Name = "Item", Kind = from.Kind, AccountId = from.AccountId, OtherAccountId = from.OtherAccountId, CategoryId = categoryId, AmountCents = from.AmountCents,
        Varies = from.Varies, Frequency = from.Frequency, FirstDue = from.NextDue, MatchText = from.MatchText,
    });

    [Fact]
    public async Task Evidence_lists_the_transactions()
    {
        var category = await home.AddCategoryAsync();
        var paid = await SpendMonthlyAsync("Internet Co", -8900, category.Id);

        var found = Assert.Single(await SuggestionsAsync());

        Assert.Equal((RecurringKind.Bill, account.Id, "", "INTERNET CO", category.Id, Frequency.Monthly, -8900L, false, Day(2027, 1, 8)),
            (found.Kind, found.AccountId, found.OtherAccountId, found.MatchText, found.CategoryId, found.Frequency, found.AmountCents, found.Varies, found.NextDue));
        Assert.Equal(paid.Select(t => (t.Id, t.Date, t.AmountCents)), found.Evidence.Select(e => (e.TransactionId, e.Date, e.AmountCents)));
    }

    [Fact]
    public async Task Suggestion_disappears_once_an_item_matches_it()
    {
        await SpendMonthlyAsync("Council rates", -61000);
        await SpendMonthlyAsync("Council rates unit 4", -52000);
        var home1 = (await SuggestionsAsync()).Single(s => s.MatchText == "COUNCIL RATES");

        await AddItemAsync(home1, (await home.AddCategoryAsync()).Id);

        // The other has the same words and more, and is a bill of its own.
        Assert.Equal("COUNCIL RATES UNIT 4", Assert.Single(await SuggestionsAsync()).MatchText);
    }

    [Fact]
    public async Task Confirmed_fortnightly_transfer_is_suggested_as_a_transfer()
    {
        var savings = await home.AddAsync(AccountKind.Savings);
        Date[] days = [Day(2026, 11, 5), Day(2026, 11, 19), Day(2026, 12, 3), Day(2026, 12, 17)];
        foreach (var day in days)
        {
            var (paid, received) = (await home.SpendAsync(account, day, -20000, "To savings"), await home.SpendAsync(savings, day, 20000, "From everyday"));
            await home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", new LinkTransferRequest { OutId = paid.Id, InId = received.Id });
        }

        var found = Assert.Single(await SuggestionsAsync());

        Assert.Equal((RecurringKind.Transfer, account.Id, savings.Id, "", Frequency.Fortnightly, -20000L, Day(2026, 12, 31)),
            (found.Kind, found.AccountId, found.OtherAccountId, found.CategoryId, found.Frequency, found.AmountCents, found.NextDue));
        await AddItemAsync(found, "");
        Assert.Empty(await SuggestionsAsync());
    }

    [Fact]
    public async Task Two_the_same_on_one_day_become_two_items_that_are_each_paid_once()
    {
        for (var plan = 0; plan < 2; plan++) await SpendMonthlyAsync("Pingle mobile", -4500);
        var category = await home.AddCategoryAsync();

        var first = Assert.Single(await SuggestionsAsync());
        Assert.Equal((-4500L, 2, 4), (first.AmountCents, first.SameDayCount, first.Evidence.Count));
        first.NextDue = Day(2026, 9, 8);
        await AddItemAsync(first, category.Id);
        var second = Assert.Single(await SuggestionsAsync());
        Assert.Equal((-4500L, 1, 4), (second.AmountCents, second.SameDayCount, second.Evidence.Count));
        second.NextDue = Day(2026, 9, 8);
        await AddItemAsync(second, category.Id);

        Assert.Empty(await SuggestionsAsync());
        var due = (await home.GetAsync<ListOccurrencesResponse>("/prospera/v1/recurring/occurrences?from.year=2026&from.month=9&from.day=1&to.year=2026&to.month=12&to.day=25")).Occurrences;
        Assert.Equal((8, 8), (due.Count(o => o.State == OccurrenceState.Paid), due.Select(o => o.TransactionId).Distinct().Count()));
    }

    [Fact]
    public async Task What_has_stopped_and_what_a_loan_charges_are_not_suggested()
    {
        foreach (var month in new[] { 7, 8, 9, 10 }) await home.SpendAsync(account, Day(2026, month, 8), -1500, "Old magazine");
        var loan = home.NewAccount(AccountKind.Mortgage);
        loan.Source = BalanceSource.Transactions;
        await SpendMonthlyAsync("Interest charged", -210000, from: await home.AddAsync(loan));

        Assert.Empty(await SuggestionsAsync());
    }

    /// <summary>What comes once or twice a year is looked for over four years, and everything else as it always was.</summary>
    [Fact]
    public async Task Bills_that_come_seldom_are_found_from_further_back()
    {
        var opened = home.NewAccount();
        opened.OpeningDate = Day(2022, 11, 1);
        var old = await home.AddAsync(opened);
        async Task PaidAsync(string description, params (Date On, long Cents)[] payments)
        {
            foreach (var (on, cents) in payments) await home.SpendAsync(old, on, cents, description);
        }

        await PaidAsync("Car rego", (Day(2025, 2, 10), -900_00), (Day(2026, 2, 12), -930_00));
        await PaidAsync("Pest control", (Day(2025, 3, 1), -240_00), (Day(2025, 9, 1), -240_00), (Day(2026, 3, 1), -240_00), (Day(2026, 9, 1), -240_00));
        await PaidAsync("Lunch club dues", (Day(2025, 4, 6), -120_00), (Day(2026, 4, 7), -120_00));
        // Stopped, or already an item.
        await PaidAsync("Old club", (Day(2023, 3, 1), -80_00), (Day(2024, 3, 1), -80_00), (Day(2025, 3, 1), -80_00));
        await PaidAsync("Home insurance", (Day(2025, 5, 4), -1500_00), (Day(2026, 5, 5), -1520_00));
        await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Insurance", Kind = RecurringKind.Bill, AccountId = old.Id, CategoryId = (await home.AddCategoryAsync()).Id, AmountCents = -1520_00, Frequency = Frequency.Yearly, FirstDue = Day(2027, 5, 5), MatchText = "HOME INSURANCE",
        });
        // Money in isn't a bill, and is only looked for as it was.
        await PaidAsync("Tax refund", (Day(2025, 8, 1), 700_00), (Day(2026, 8, 3), 700_00));
        // Another price long ago neither hides what it is now nor counts in it.
        await PaidAsync("Internet Co", (Day(2024, 3, 8), -30_00), (Day(2024, 4, 8), -30_00), (Day(2024, 5, 8), -30_00));
        await SpendMonthlyAsync("Internet Co", -8900, from: old);

        var found = await SuggestionsAsync();

        Assert.Equal(
            [
                ("CAR REGO", Frequency.Yearly, Day(2027, 2, 12), 2), ("INTERNET CO", Frequency.Monthly, Day(2027, 1, 8), 4),
                ("LUNCH CLUB DUES", Frequency.Yearly, Day(2027, 4, 7), 2), ("PEST CONTROL", Frequency.HalfYearly, Day(2027, 3, 1), 4),
            ],
            found.OrderBy(f => f.MatchText, StringComparer.Ordinal).Select(f => (f.MatchText, f.Frequency, f.NextDue, f.Evidence.Count)));
        Assert.Equal((-8900L, false), found.Single(f => f.MatchText == "INTERNET CO") is var monthly ? (monthly.AmountCents, monthly.Varies) : default);

        await home.PostAsync<DismissRecurringSuggestionResponse>("/prospera/v1/recurring/suggestions:dismiss", new DismissRecurringSuggestionRequest { AccountId = old.Id, Key = "LUNCH CLUB DUES" });
        Assert.DoesNotContain(await SuggestionsAsync(), f => f.MatchText == "LUNCH CLUB DUES");
    }

    [Fact]
    public async Task Accepting_a_suggestion_prefills_the_form()
    {
        using var browser = await ProsperaFixture.PageClientAsync(host, subject);
        await SpendMonthlyAsync("Internet Co", -8900, (await home.AddCategoryAsync()).Id);
        var found = Assert.Single(await SuggestionsAsync());
        var form = $"/prospera/recurring/add?kind=bill&from={found.Evidence[^1].TransactionId}";

        var page = await browser.ReadPageAsync("/prospera/recurring");
        Assert.DoesNotContain("Nothing recurring yet", page);
        Assert.Contains("1 likely bill or pay found in your transactions.", Pages.Words(page));
        page = await browser.ReadPageAsync("/prospera/recurring/found");
        Assert.Contains("Seen 8 Sep, 8 Oct, 8 Nov and 8 Dec, $89.00 each time", page);
        Assert.Contains(form, WebUtility.HtmlDecode(page));

        var filled = await browser.ReadPageAsync(form);
        foreach (var id in new[] { found.AccountId, found.CategoryId, "Monthly" }) Assert.Contains($"<option value=\"{id}\" selected", filled);
        foreach (var (name, value) in new[] { ("name", "Internet Co"), ("amount_cents", "89.00"), ("first_due", "2027-01-08"), ("match_text", "INTERNET CO") })
        {
            Assert.Matches($"<input (?=[^>]*name=\"{name}\")[^>]*value=\"{value}\"", filled);
        }

        using var added = await browser.SendFormAsync(form, "/prospera/recurring/add",
            ("name", "Internet Co"), ("account_id", found.AccountId), ("category_id", found.CategoryId), ("amount_cents", "89.00"), ("frequency", "Monthly"), ("first_due", "2027-01-08"), ("match_text", "INTERNET CO"));

        Assert.StartsWith("/prospera/recurring?done=added&new=", added.Headers.Location!.OriginalString);
        var item = Assert.Single((await home.GetAsync<ListRecurringItemsResponse>("/prospera/v1/recurring")).Items);
        Assert.Equal(("Internet Co", found.AccountId, found.CategoryId, -8900L, Frequency.Monthly, Day(2027, 1, 8), "INTERNET CO"),
            (item.Name, item.AccountId, item.CategoryId, item.AmountCents, item.Frequency, item.FirstDue, item.MatchText));
        Assert.DoesNotContain("found in your transactions", await browser.ReadPageAsync("/prospera/recurring"));
    }

    [Fact]
    public async Task Dismissed_suggestion_stays_away()
    {
        using var browser = await ProsperaFixture.PageClientAsync(host, subject);
        await SpendMonthlyAsync("Lunch club", -2500);
        await SpendMonthlyAsync("Internet Co", -8900);
        var lunch = (await SuggestionsAsync()).Single(s => s.MatchText == "LUNCH CLUB");
        var action = $"/prospera/recurring/suggestions/{lunch.Evidence[^1].TransactionId}/dismiss";
        var page = await browser.ReadPageAsync("/prospera/recurring/found?who=joint");

        using var dismissed = await browser.SendAsync(Pages.FormRequest(page, action), TestContext.Current.CancellationToken);
        using var again = await browser.SendAsync(Pages.FormRequest(Pages.InAnotherTab(page), action), TestContext.Current.CancellationToken);

        Assert.Equal("/prospera/recurring?who=joint&done=dismissed", dismissed.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        await home.SpendAsync(account, Day(2026, 12, 24), -2500, "Lunch club");
        Assert.Equal("INTERNET CO", Assert.Single(await SuggestionsAsync()).MatchText);
        Assert.Contains("said LUNCH CLUB in Test account isn't recurring", await browser.ReadPageAsync("/prospera/changes"));
    }

    [Fact]
    public async Task Dismissing_twice_is_fine_and_needs_an_account_and_a_key()
    {
        var request = new DismissRecurringSuggestionRequest { AccountId = account.Id, Key = "LUNCH CLUB" };
        for (var i = 0; i < 2; i++) await home.PostAsync<DismissRecurringSuggestionResponse>("/prospera/v1/recurring/suggestions:dismiss", request);
        Assert.Single(await home.ChangesAsync(account.Id), c => c.Action == "suggestion_dismissed");

        await home.PostRawAsync("/prospera/v1/recurring/suggestions:dismiss", new DismissRecurringSuggestionRequest { AccountId = account.Id }).AssertRefusedAsync(StatusCode.InvalidArgument);
        request.AccountId = Guid.NewGuid().ToString();
        await home.PostRawAsync("/prospera/v1/recurring/suggestions:dismiss", request).AssertRefusedAsync(StatusCode.NotFound);
    }

    /// <summary>A bill whose amount varies, known only by the bank's words, would be paid by any debit.</summary>
    [Fact]
    public async Task Another_direct_debit_does_not_pay_a_suggested_bill()
    {
        var category = await home.AddCategoryAsync();
        foreach (var (month, cents) in new[] { (9, -24000), (10, -20000), (11, -26000) }) await home.SpendAsync(account, Day(2026, month, 24), cents, $"DIRECT DEBIT 100{month}00 AGL SALES", category.Id);
        var found = Assert.Single(await SuggestionsAsync());
        Assert.Equal(("AGL SALES", true, Day(2026, 12, 24)), (found.MatchText, found.Varies, found.NextDue));
        await AddItemAsync(found, category.Id);

        await home.SpendAsync(account, Day(2026, 12, 23), -1500, "DIRECT DEBIT 777123 CITY GYM");

        var due = (await home.GetAsync<ListOccurrencesResponse>("/prospera/v1/recurring/occurrences?from.year=2026&from.month=12&from.day=1&to.year=2026&to.month=12&to.day=31")).Occurrences;
        Assert.Equal(OccurrenceState.Late, Assert.Single(due).State);
    }

    [Fact]
    public async Task The_add_form_says_what_it_goes_by_and_what_else_has_that()
    {
        using var browser = await ProsperaFixture.PageClientAsync(host, subject);
        var category = await home.AddCategoryAsync();
        await SpendMonthlyAsync("City council rates", -61000, category.Id);
        var form = $"/prospera/recurring/add?kind=bill&from={Assert.Single(await SuggestionsAsync()).Evidence[^1].TransactionId}";

        var page = await browser.ReadPageAsync(form);
        Assert.Contains("It will be recognised by CITY COUNCIL RATES and an amount within 5%", Pages.Words(page));
        Assert.DoesNotContain("also has", page);

        await home.SpendAsync(account, Day(2026, 12, 20), -1500, "City council rates search fee");
        Assert.Contains("also has other transactions with that text, such as City council rates search fee", Pages.Words(await browser.ReadPageAsync(form)));

        // Typed by hand: said once it is added, with the way to change it.
        using var added = await browser.SendFormAsync("/prospera/recurring/add?kind=bill", "/prospera/recurring/add",
            ("name", "Rates"), ("account_id", account.Id), ("category_id", category.Id), ("amount_cents", "610.00"), ("frequency", "Monthly"), ("first_due", "2027-01-08"), ("match_text", "city council"));
        var item = Assert.Single((await home.GetAsync<ListRecurringItemsResponse>("/prospera/v1/recurring")).Items);
        Assert.Equal($"/prospera/recurring?done=added&new={item.Id}", added.Headers.Location!.OriginalString);
        page = await browser.ReadPageAsync(added.Headers.Location.OriginalString);
        Assert.Contains("also has other transactions with that text", Pages.Words(page));
        Assert.Contains($"href=\"/prospera/recurring/{item.Id}", page);

        using var refused = await browser.SendFormAsync("/prospera/recurring/add?kind=bill", "/prospera/recurring/add",
            ("name", ""), ("account_id", account.Id), ("category_id", category.Id), ("amount_cents", "610.00"), ("frequency", "Monthly"), ("first_due", "2027-01-08"), ("match_text", "direct debit"));
        Assert.Contains("Banks put these words on many payments", await refused.ReadHtmlAsync());
    }
}
