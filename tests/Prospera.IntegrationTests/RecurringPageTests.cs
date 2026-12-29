using System.Net;
using System.Text.RegularExpressions;
using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>/prospera/recurring shows the whole household's items, so each test has a database of its own, on Christmas Day 2026.</summary>
public sealed class RecurringPageTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>, IAsyncLifetime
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
        home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = name, Kind = RecurringKind.Bill, AccountId = account.Id, CategoryId = spending.Id, AmountCents = cents,
            Frequency = frequency, FirstDue = Day(2026, month, day), MatchText = name,
        });

    private async Task<IReadOnlyList<RecurringItem>> ItemsAsync() => (await home.GetAsync<ListRecurringItemsResponse>("/prospera/v1/recurring?include_ended=true")).Items;

    private (string, string)[] Typed(params (string Name, string Value)[] changes) =>
        [.. new Dictionary<string, string>
        {
            ["name"] = "Internet", ["account_id"] = account.Id, ["category_id"] = spending.Id, ["amount_cents"] = "89", ["frequency"] = "Monthly",
            ["first_due"] = "2027-01-12", ["match_text"] = "internet",
        }.Where(d => changes.All(c => c.Name != d.Key)).Select(d => (d.Key, d.Value)).Concat(changes)];

    [Fact]
    public async Task An_empty_page_leads_to_adding_each_kind()
    {
        var page = await browser.ReadPageAsync("/prospera/recurring");

        Assert.Contains("Nothing recurring yet", page);
        foreach (var kind in new[] { "bill", "income", "transfer" }) Assert.Contains($"href=\"/prospera/recurring/add?kind={kind}\"", page);
        Assert.Matches("<h1[^>]*>Bills and income</h1>", page);
    }

    [Fact]
    public async Task Sent_twice_an_item_and_a_goal_are_added_once()
    {
        var item = await browser.ReadPageAsync("/prospera/recurring/add?kind=bill");
        var goal = await browser.ReadPageAsync("/prospera/goals/add");
        for (var i = 0; i < 2; i++)
        {
            using var added = await browser.SendAsync(Pages.FormRequest(item, "/prospera/recurring/add", Typed()), Ct);
            using var set = await browser.SendAsync(Pages.FormRequest(goal, "/prospera/goals/add", ("name", "Trip"), ("account_id", account.Id), ("target_cents", "3,000")), Ct);
            Assert.Equal((HttpStatusCode.Redirect, "/prospera/goals"), (set.StatusCode, set.Headers.Location?.OriginalString));
            Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);
        }

        Assert.Single(await ItemsAsync());
        Assert.Single(Regex.Matches(await browser.ReadPageAsync("/prospera/goals"), "href=\"/prospera/goals/[0-9a-f-]{36}[^>]*>Trip<"));
    }

    [Fact]
    public async Task Bill_is_added_and_its_errors_keep_what_was_typed()
    {
        using var refused = await browser.SendFormAsync("/prospera/recurring/add?kind=bill", "/prospera/recurring/add", Typed(("amount_cents", "lots"), ("match_text", ""), ("varies", "true")));
        var html = await refused.ReadHtmlAsync();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("Enter an amount in dollars, such as 45.00.", html);
        Assert.Contains("value=\"lots\"", html);
        Assert.Matches("name=\"varies\" value=\"true\" checked", html);
        using var blank = await browser.SendFormAsync("/prospera/recurring/add?kind=bill", "/prospera/recurring/add", Typed(("match_text", ""), ("category_id", "")));
        Assert.Contains("id=\"recurring-add-match_text-err\"", await blank.ReadHtmlAsync());

        using var added = await browser.SendFormAsync("/prospera/recurring/add?kind=bill&who=joint", "/prospera/recurring/add", Typed());

        Assert.StartsWith("/prospera/recurring?who=joint&done=added&new=", added.Headers.Location!.OriginalString);
        var item = Assert.Single(await ItemsAsync());
        Assert.Equal((RecurringKind.Bill, -8900L, Frequency.Monthly, Day(2027, 1, 12), "INTERNET", false),
            (item.Kind, item.AmountCents, item.Frequency, item.FirstDue, item.MatchText, item.Varies));
    }

    [Fact]
    public async Task Income_belongs_to_a_person_and_a_transfer_to_the_side_with_transactions()
    {
        var (income, super) = (await home.AddCategoryAsync(CategoryKind.Income), await home.AddAsync(AccountKind.Super));
        using var pay = await browser.SendFormAsync("/prospera/recurring/add?kind=income", "/prospera/recurring/add", Typed(("name", "Pay"), ("category_id", income.Id), ("person_id", home.Sam.Id)));
        // Super has no transactions, so a payment out of it is seen from the account it goes to.
        using var pension = await browser.SendFormAsync("/prospera/recurring/add?kind=transfer", "/prospera/recurring/add", Typed(("name", "Pension"), ("category_id", ""), ("account_id", super.Id), ("other_account_id", account.Id)));
        using var saving = await browser.SendFormAsync("/prospera/recurring/add?kind=transfer", "/prospera/recurring/add", Typed(("name", "Extra super"), ("category_id", ""), ("other_account_id", super.Id)));

        var items = (await ItemsAsync()).ToDictionary(i => i.Name);
        Assert.Equal((8900L, home.Sam.Id), (items["Pay"].AmountCents, items["Pay"].PersonId));
        Assert.Equal((8900L, account.Id, super.Id), (items["Pension"].AmountCents, items["Pension"].AccountId, items["Pension"].OtherAccountId));
        Assert.Equal((-8900L, account.Id, super.Id), (items["Extra super"].AmountCents, items["Extra super"].AccountId, items["Extra super"].OtherAccountId));

        // Edited without a change to its accounts, it stays the way round it was.
        var pensionId = items["Pension"].Id;
        using var edited = await browser.SendFormAsync($"/prospera/recurring/{pensionId}/edit", $"/prospera/recurring/{pensionId}/edit",
            Typed(("name", "Pension"), ("category_id", ""), ("account_id", super.Id), ("other_account_id", account.Id), ("amount_cents", "90")));
        Assert.Equal(HttpStatusCode.Redirect, edited.StatusCode);
        var changed = (await ItemsAsync()).Single(i => i.Id == pensionId);
        Assert.Equal((9000L, account.Id), (changed.AmountCents, changed.AccountId));
    }

    [Fact]
    public async Task Item_is_changed_and_a_stale_copy_is_refused()
    {
        var item = await AddBillAsync();
        var (page, action) = ($"/prospera/recurring/{item.Id}/edit", $"/prospera/recurring/{item.Id}/edit");
        var old = await browser.ReadPageAsync(page);
        Assert.Contains("value=\"89.00\"", old);

        using var saved = await browser.SendAsync(Pages.FormRequest(old, action, Typed(("name", "Broadband"), ("first_due", "2026-12-12"), ("last_due", "2027-06-12"))), Ct);
        using var stale = await browser.SendAsync(Pages.FormRequest(old, action, Typed(("name", "Other"))), Ct);
        using var wrong = await browser.SendFormAsync(page, action, Typed(("name", "")));

        Assert.Equal("/prospera/recurring?done=saved", saved.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains("Enter a name.", await wrong.ReadHtmlAsync());
        item = Assert.Single(await ItemsAsync());
        Assert.Equal(("Broadband", Day(2027, 6, 12)), (item.Name, item.LastDue));
    }

    [Fact]
    public async Task New_amount_is_from_a_date_and_shown_until_it_is_cancelled()
    {
        var item = await AddBillAsync();
        var (page, action) = ($"/prospera/recurring/{item.Id}/edit", $"/prospera/recurring/{item.Id}/edit");
        (string, string)[] Change(string amount, string from) => Typed(("first_due", "2026-12-12"), ("amount_cents", amount), ("amount_from", from));
        // 12 December is late, so it is what a new amount would be for first.
        Assert.Contains("name=\"amount_from\"", await browser.ReadPageAsync(page));
        Assert.Matches("value=\"2026-12-12\"[^>]*name=\"amount_from\"|name=\"amount_from\"[^>]*value=\"2026-12-12\"", await browser.ReadPageAsync(page));

        using var wrong = await browser.SendFormAsync(page, action, Change("95", "2027-02-13"));
        var html = await wrong.ReadHtmlAsync();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.StatusCode);
        Assert.Contains("id=\"recurring-" + item.Id + "-edit-amount_from-err\"", html);
        Assert.Contains("Choose a date it is due.", html);
        Assert.Contains("value=\"2027-02-13\"", html);

        using var february = await browser.SendFormAsync(page, action, Change("95", "2027-02-12"));
        using var march = await browser.SendFormAsync(page, action, Change("99.50", "2027-03-12"));
        // Saving something else, with the date the form comes with, leaves both.
        using var renamed = await browser.SendFormAsync(page, action, [.. Change("89", "2026-12-12"), ("last_due", "2027-12-12")]);
        Assert.Equal("/prospera/recurring?done=saved", renamed.Headers.Location!.OriginalString);
        var list = await browser.ReadPageAsync($"/prospera/recurring/{item.Id}");
        foreach (var words in new[] { "$89.00", "$95.00 from 12 Feb 2027", "$99.50 from 12 Mar 2027" }) Assert.Contains(words, list);

        // Only the last can be cancelled: what goes before a change is what takes its place.
        var old = await browser.ReadPageAsync($"/prospera/recurring/{item.Id}");
        string Cancel(string from) => $"/prospera/recurring/{item.Id}/amounts/{from}/cancel";
        Assert.DoesNotContain(Cancel("2027-02-12"), old);
        using var cancelled = await browser.SendAsync(Pages.FormRequest(old, Cancel("2027-03-12")), Ct);
        Assert.Equal("/prospera/recurring?done=kept", cancelled.Headers.Location!.OriginalString);
        Assert.Equal([(-8900L, Day(2026, 12, 12)), (-9500L, Day(2027, 2, 12))], await AmountsAsync());

        var before = await browser.ReadPageAsync($"/prospera/recurring/{item.Id}");
        using var saved = await browser.SendFormAsync(page, action, [.. Change("89", "2026-12-12"), ("last_due", "2027-11-12")]);
        using var stale = await browser.SendAsync(Pages.FormRequest(before, Cancel("2027-02-12")), Ct);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using var last = await browser.SendFormAsync($"/prospera/recurring/{item.Id}", Cancel("2027-02-12"));
        Assert.Equal([(-8900L, Day(2026, 12, 12))], await AmountsAsync());
        Assert.DoesNotContain("Due to change", await browser.ReadPageAsync($"/prospera/recurring/{item.Id}"));

        async Task<IEnumerable<(long, Google.Type.Date)>> AmountsAsync() => Assert.Single(await ItemsAsync()).Amounts.Select(a => (a.AmountCents, a.From));
    }

    [Fact]
    public async Task Dates_and_amount_change_together_and_a_change_whose_date_moved_can_be_cancelled()
    {
        var item = await AddBillAsync();
        var (page, action) = ($"/prospera/recurring/{item.Id}/edit", $"/prospera/recurring/{item.Id}/edit");
        using var later = await browser.SendFormAsync(page, action, Typed(("first_due", "2026-12-12"), ("amount_cents", "95"), ("amount_from", "2027-03-12")));

        // The form came with 12 December, which is no longer a date it is due.
        using var moved = await browser.SendFormAsync(page, action, Typed(("first_due", "2026-12-15"), ("amount_from", "2026-12-12")));
        Assert.Equal(HttpStatusCode.Redirect, moved.StatusCode);
        using var cancelled = await browser.SendFormAsync($"/prospera/recurring/{item.Id}", $"/prospera/recurring/{item.Id}/amounts/2027-03-12/cancel");
        Assert.Equal(HttpStatusCode.Redirect, cancelled.StatusCode);
        Assert.Equal(-8900, Assert.Single(Assert.Single(await ItemsAsync()).Amounts).AmountCents);

        using var both = await browser.SendFormAsync(page, action, Typed(("first_due", "2026-12-18"), ("amount_cents", "91"), ("amount_from", "2026-12-15")));
        Assert.Equal(HttpStatusCode.Redirect, both.StatusCode);
        item = Assert.Single(await ItemsAsync());
        Assert.Equal((-9100L, Day(2027, 1, 18)), (item.AmountCents, item.NextDue));
    }

    [Fact]
    public async Task When_to_be_reminded_is_chosen_shown_and_kept_when_a_coming_amount_is_cancelled()
    {
        var item = await AddBillAsync();
        var (details, page) = ($"/prospera/recurring/{item.Id}", $"/prospera/recurring/{item.Id}/edit");
        Assert.Contains("Remind us By its size", Pages.Words(await browser.ReadPageAsync(details)));

        using var refused = await browser.SendFormAsync(page, page, Typed(("first_due", "2026-12-12"), ("remind_days", "29")));
        var html = await refused.ReadHtmlAsync();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("Choose at most 28 days.", html);

        using var chosen = await browser.SendFormAsync(page, page, Typed(("first_due", "2026-12-12"), ("amount_cents", "95"), ("amount_from", "2027-03-12"), ("remind_days", "7")));
        Assert.Equal(HttpStatusCode.Redirect, chosen.StatusCode);
        Assert.Contains("Remind us A week before", Pages.Words(await browser.ReadPageAsync(details)));
        Assert.Matches("<option value=\"7\" selected", await browser.ReadPageAsync(page));

        using var cancelled = await browser.SendFormAsync(details, $"{details}/amounts/2027-03-12/cancel");
        Assert.Equal(HttpStatusCode.Redirect, cancelled.StatusCode);
        item = Assert.Single(await ItemsAsync());
        Assert.Equal((7, 1), (item.RemindDays, item.Amounts.Count));

        using var usual = await browser.SendFormAsync(page, page, Typed(("first_due", "2026-12-12"), ("remind_days", "")));
        Assert.False(Assert.Single(await ItemsAsync()).HasRemindDays);
        Assert.DoesNotContain("remind_days", await browser.ReadPageAsync("/prospera/recurring/add?kind=income"));
    }

    [Fact]
    public async Task What_a_reminder_asks_about_is_first_and_marked_with_one_tap()
    {
        // Its first was a year ago, so the next is on 14 January 2027.
        var item = await AddBillAsync("Insurance", 1, 14, -1240_00, Frequency.Yearly);
        var paid = await home.SpendAsync(account, Day(2026, 12, 20), -1240_00, "Insurance");
        var (date, pay) = ($"/prospera/recurring/{item.Id}/2027-01-14", $"/prospera/recurring/{item.Id}/2027-01-14/paid/{paid.Id}");
        Assert.DoesNotContain("Was this it?", await browser.ReadPageAsync(date));

        var asked = await browser.ReadPageAsync($"{date}?was={paid.Id}");
        Assert.Contains("Was this it?", asked);
        Assert.Single(Regex.Matches(asked, $"action=\"{Regex.Escape(pay)}"));
        // Opening it marks nothing.
        Assert.Equal(OccurrenceState.Due, await StateAsync());

        using var marked = await browser.SendFormAsync($"{date}?was={paid.Id}", pay);
        Assert.Equal(HttpStatusCode.Redirect, marked.StatusCode);
        Assert.Equal(OccurrenceState.Paid, await StateAsync());
        Assert.DoesNotContain("Was this it?", await browser.ReadPageAsync($"{date}?was={paid.Id}"));

        async Task<OccurrenceState> StateAsync() =>
            Assert.Single((await home.GetAsync<ListOccurrencesResponse>("/prospera/v1/recurring/occurrences?from.year=2027&from.month=1&from.day=14&to.year=2027&to.month=1&to.day=14")).Occurrences).State;
    }

    [Fact]
    public async Task The_year_has_what_comes_seldom_with_last_time_and_what_is_only_likely()
    {
        var insurance = await AddBillAsync("Insurance", 1, 14, -1300_00, Frequency.Yearly);
        await home.SpendAsync(account, Day(2026, 1, 14), -1300_00, "Insurance");
        await AddBillAsync();
        foreach (var month in new[] { 3, 6, 9, 12 }) await home.SpendAsync(account, Day(2026, month, 3), -300_00, "Water Co");
        var found = Assert.Single((await home.GetAsync<ListRecurringSuggestionsResponse>("/prospera/v1/recurring/suggestions")).Suggestions);

        var page = await browser.ReadPageAsync("/prospera/recurring?show=year");

        Assert.Matches("show=year\"[^>]*aria-current=\"true\"", page);
        Assert.Contains("id=\"bills-months-wide\"", page);
        var words = Pages.Words(page);
        Assert.Contains("January 2027", words);
        Assert.Contains("Yearly, $1,300.00 last time, on 14 Jan 2026", words);
        Assert.Contains("Quarterly, $300.00 last time, on 3 Dec 2026", words);
        Assert.Contains("Likely", words);
        Assert.Contains($"href=\"/prospera/recurring/{insurance.Id}?show=year\"", page);
        Assert.Contains($"/prospera/recurring/add?kind=bill&from={found.Evidence[^1].TransactionId}", page);
        // One that comes every month is in the columns, and not in the list.
        Assert.DoesNotContain(">Internet</a>", page);

        // The lists and the date itself say it too.
        Assert.Contains("$1,300.00 last time, on 14 Jan 2026", Pages.Words(await browser.ReadPageAsync("/prospera/recurring?show=all")));
        Assert.Contains("$1,300.00 last time, on 14 Jan 2026", Pages.Words(await browser.ReadPageAsync("/prospera/recurring?show=weeks")));
        Assert.Contains("$1,300.00 last time, on 14 Jan 2026", Pages.Words(await browser.ReadPageAsync($"/prospera/recurring/{insurance.Id}/2027-01-14")));
        Assert.Contains("$1,300.00 last time, on 14 January 2026", Pages.Words(await browser.ReadPageAsync($"/prospera/recurring/{insurance.Id}")));
    }

    [Fact]
    public async Task Paid_item_keeps_its_dates_and_accounts()
    {
        var item = await AddBillAsync();
        var (page, action) = ($"/prospera/recurring/{item.Id}/edit", $"/prospera/recurring/{item.Id}/edit");
        const string Fixed = "This has payments already. To change when it is due, end it and add a new one.";
        var old = await browser.ReadPageAsync(page);
        Assert.DoesNotContain(Fixed, old);
        await home.SpendAsync(account, Day(2026, 12, 12), -8900, "Internet");

        var html = await browser.ReadPageAsync(page);
        Assert.Contains(Fixed, html);
        Assert.Contains("<dd>12 Dec 2026</dd>", html);
        foreach (var name in new[] { "account_id", "frequency", "first_due" }) Assert.DoesNotContain($"name=\"{name}\"", html);

        using var saved = await browser.SendFormAsync(page, action,
            ("name", "Broadband"), ("category_id", spending.Id), ("amount_cents", "95"), ("amount_from", "2027-01-12"), ("last_due", ""), ("match_text", "internet"));
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        item = Assert.Single(await ItemsAsync());
        Assert.Equal(("Broadband", -9500L, account.Id, Frequency.Monthly, Day(2026, 12, 12)), (item.Name, item.AmountCents, item.AccountId, item.Frequency, item.FirstDue));
        Assert.Equal([-8900L, -9500L], item.Amounts.Select(a => a.AmountCents));

        // A form opened before the payment came still has the date. What it asks for is refused, not dropped.
        using var refused = await browser.SendFormAsync(page, action, Typed(("first_due", "2026-12-20")));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains(Fixed, await refused.ReadHtmlAsync());
    }

    [Fact]
    public async Task Paid_transfer_seen_from_the_account_it_goes_to_stays_that_way_round()
    {
        var super = await home.AddAsync(AccountKind.Super);
        using var added = await browser.SendFormAsync("/prospera/recurring/add?kind=transfer", "/prospera/recurring/add",
            Typed(("name", "Pension"), ("category_id", ""), ("account_id", super.Id), ("other_account_id", account.Id), ("first_due", "2026-12-12")));
        await home.SpendAsync(account, Day(2026, 12, 12), 8900, "Internet");
        var item = Assert.Single(await ItemsAsync());
        Assert.True(item.HasPayments);

        using var saved = await browser.SendFormAsync($"/prospera/recurring/{item.Id}/edit", $"/prospera/recurring/{item.Id}/edit", ("name", "Pension"), ("amount_cents", "95"), ("match_text", "internet"));

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        item = Assert.Single(await ItemsAsync());
        Assert.Equal((9500L, account.Id, super.Id), (item.AmountCents, item.AccountId, item.OtherAccountId));
    }

    [Fact]
    public async Task Item_is_ended_or_deleted()
    {
        var item = await AddBillAsync();
        var page = $"/prospera/recurring/{item.Id}";
        using var early = await browser.SendFormAsync(page + "/end", $"/prospera/recurring/{item.Id}/end", ("last_due", "2026-01-01"));
        Assert.Contains("This is before the first date it is due.", await early.ReadHtmlAsync());
        using var ended = await browser.SendFormAsync(page + "/end", $"/prospera/recurring/{item.Id}/end", ("last_due", "2026-12-12"));
        Assert.Equal("/prospera/recurring?done=ended", ended.Headers.Location!.OriginalString);
        Assert.Contains("Ended 1 Internet", Pages.Words(await browser.ReadPageAsync("/prospera/recurring?show=all")));

        await home.SpendAsync(account, Day(2026, 12, 12), -8900, "Internet");
        using var paid = await browser.SendFormAsync(page + "/delete", $"/prospera/recurring/{item.Id}/delete");
        Assert.Contains("This has been paid at least once. End it instead.", await paid.ReadHtmlAsync());
        var mistake = await AddBillAsync("Mistake", day: 24);
        using var deleted = await browser.SendFormAsync($"/prospera/recurring/{mistake.Id}/delete", $"/prospera/recurring/{mistake.Id}/delete");
        Assert.Equal("/prospera/recurring?done=deleted", deleted.Headers.Location!.OriginalString);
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

        var page = await browser.ReadPageAsync("/prospera/recurring?show=weeks");

        foreach (var words in new[] { "Late, 7 days", "Missed", "Paid 23 Dec", "Due today", "1 missed" }) Assert.Contains(words, page);
        Assert.Contains("−$88.00", page);
        Assert.DoesNotContain("Gym", await DuePanelAsync("joint"));
        Assert.Contains("Gym", await DuePanelAsync(home.Alex.Id));

        async Task<string> DuePanelAsync(string who)
        {
            var html = await browser.ReadPageAsync("/prospera/recurring?who=" + who);
            var start = html.IndexOf("id=\"due\"", StringComparison.Ordinal);
            return html[start..html.IndexOf("</section>", start, StringComparison.Ordinal)];
        }
    }

    [Fact]
    public async Task Date_is_skipped_put_back_and_matched_by_hand()
    {
        var item = await AddBillAsync();
        var paid = await home.SpendAsync(account, Day(2026, 12, 20), -12000, "Different words");
        var date = $"/prospera/recurring/{item.Id}/2026-12-12";
        string Choose(string due) => $"/prospera/recurring/{item.Id}/{due}";
        var choose = Choose("2026-12-12");

        using var skipped = await browser.SendFormAsync(choose, $"{date}/skip");
        Assert.Equal("/prospera/recurring?done=skipped", skipped.Headers.Location!.OriginalString);
        // Settled more than a week ago, it has left the list, and can still be opened by its address.
        Assert.DoesNotContain(choose, await browser.ReadPageAsync("/prospera/recurring"));
        Assert.Contains("Don't skip it", await browser.ReadPageAsync(choose));
        using var matched = await browser.SendFormAsync(choose, $"{date}/paid/{paid.Id}");
        Assert.Equal("/prospera/recurring?done=matched", matched.Headers.Location!.OriginalString);
        var occurrences = await home.GetAsync<ListOccurrencesResponse>("/prospera/v1/recurring/occurrences?from.year=2026&from.month=12&from.day=1&to.year=2026&to.month=12&to.day=31");
        Assert.Equal((OccurrenceState.Paid, paid.Id), (Assert.Single(occurrences.Occurrences).State, occurrences.Occurrences[0].TransactionId));
        using var twice = await browser.SendFormAsync(Choose("2027-01-12"), $"/prospera/recurring/{item.Id}/2027-01-12/skip");
        using var cleared = await browser.SendFormAsync(Choose("2027-01-12"), $"/prospera/recurring/{item.Id}/2027-01-12/clear");
        Assert.Equal("/prospera/recurring?done=cleared", cleared.Headers.Location!.OriginalString);

        var changes = await browser.ReadPageAsync("/prospera/changes");
        foreach (var words in new[] { "added Internet to bills and income", "skipped Internet due on 12 Dec 2026", "chose the transaction that paid Internet due on 12 Dec 2026", "undid the choice made about Internet due on 12 Jan 2027" })
        {
            Assert.Contains(words, changes);
        }
    }

    [Fact]
    public async Task What_paid_a_transfer_is_chosen_from_either_account()
    {
        var savings = await home.AddAsync(AccountKind.Savings);
        var item = await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Saving", Kind = RecurringKind.Transfer, AccountId = account.Id, OtherAccountId = savings.Id, AmountCents = -50000,
            Frequency = Frequency.Monthly, FirstDue = Day(2026, 12, 20), MatchText = "saving",
        });
        await home.SpendAsync(account, Day(2026, 12, 18), -49000, "Left here");
        var arrived = await home.SpendAsync(savings, Day(2026, 12, 19), 45000, "Came there");
        await home.SpendAsync(savings, Day(2026, 12, 19), -45000, "Wrong way");
        var choose = $"/prospera/recurring/{item.Id}/2026-12-20";

        var page = await browser.ReadPageAsync(choose);
        foreach (var words in new[] { "Left here", "Came there" }) Assert.Contains(words, page);
        Assert.DoesNotContain("Wrong way", page);
        using var matched = await browser.SendFormAsync(choose, $"/prospera/recurring/{item.Id}/2026-12-20/paid/{arrived.Id}");

        Assert.Equal("/prospera/recurring?done=matched", matched.Headers.Location!.OriginalString);
        Assert.Contains($"It arrived in {savings.Name} and hasn't been seen leaving {account.Name} yet.", await browser.ReadPageAsync(choose));
    }

    /// <summary>The page had its forms on itself before they had panels. Links to them are still about, and people keep them.</summary>
    [Fact]
    public async Task Old_addresses_lead_to_the_panels()
    {
        var item = await AddBillAsync();
        foreach (var (old, now) in new[]
        {
            ($"/prospera/recurring?edit={item.Id}", $"/prospera/recurring/{item.Id}"), ($"/prospera/recurring?item={item.Id}&due=2026-12-12", $"/prospera/recurring/{item.Id}/2026-12-12"), ("/prospera/recurring?add=transfer", "/prospera/recurring/add?kind=transfer"),
        })
        {
            using var sent = await browser.GetAsync(old, Ct);
            Assert.Equal((HttpStatusCode.Found, now), (sent.StatusCode, new Uri(browser.BaseAddress!, sent.Headers.Location!).PathAndQuery));
            await browser.ReadPageAsync(now);
        }
    }

    [Fact]
    public async Task What_a_closed_account_paid_has_ended()
    {
        await AddBillAsync("Gym", cents: -1000, frequency: Frequency.Weekly, month: 12, day: 28);
        var closing = await home.AddAsync();
        account = closing;
        await AddBillAsync("Rent", cents: -200000, month: 12, day: 28);

        var before = Pages.Words(await browser.ReadPageAsync($"/prospera/accounts/{closing.Id}/close"));
        Assert.Contains("This recurring item uses it: Rent Next due 28 Dec 2026", before);
        Assert.Contains("won't be counted in safe to spend or the forecast", before);

        await home.CloseAsync(closing);

        var page = await browser.ReadPageAsync("/prospera/recurring?show=all");
        Assert.Contains("Ended 1 Rent", Pages.Words(page));
        Assert.Contains("Its account is closed", page);
        Assert.Contains("Bills $10.00 a week", Pages.Words(page));
    }
}
