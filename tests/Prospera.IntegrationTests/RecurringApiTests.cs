using Grpc.Core;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Web;
using static Prospera.IntegrationTests.Household;
using Date = Google.Type.Date;

namespace Prospera.IntegrationTests;

public class RecurringApiTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    private static readonly DateOnly Today = new(2026, 12, 25);

    private static CreateRecurringItemRequest Bill(Account account, Category category, Date firstDue, long cents = -8900) => new()
    {
        Name = "Internet", Kind = RecurringKind.Bill, AccountId = account.Id, CategoryId = category.Id, AmountCents = cents,
        Frequency = Frequency.Monthly, FirstDue = firstDue, MatchText = " internet  co ",
    };

    private static UpdateRecurringItemRequest Edit(RecurringItem item) => new()
    {
        Id = item.Id, Version = item.Version, Name = item.Name, Kind = item.Kind, AccountId = item.AccountId, OtherAccountId = item.OtherAccountId,
        CategoryId = item.CategoryId, PersonId = item.PersonId, AmountCents = item.AmountCents, Varies = item.Varies, Frequency = item.Frequency,
        FirstDue = item.FirstDue, LastDue = item.LastDue, MatchText = item.MatchText, TimeZone = item.TimeZone,
    };

    private static Task<RecurringItem> AddAsync(Household home, CreateRecurringItemRequest request) => home.PostAsync<RecurringItem>("/prospera/v1/recurring", request);

    private static async Task AssertFieldAsync(Household home, CreateRecurringItemRequest request, string field)
    {
        var error = await home.PostRawAsync("/prospera/v1/recurring", request).AssertRefusedAsync(StatusCode.InvalidArgument);
        Assert.Equal([field], error.GetProperty("details")[0].GetProperty("fieldViolations").EnumerateArray().Select(v => v.GetProperty("field").GetString()));
    }

    private static async Task<List<Occurrence>> DueAsync(Household home, RecurringItem item, Date from, Date to) =>
        [.. (await new ProsperaApiClient(home.Client).ListOccurrencesAsync(new() { From = from, To = to, AccountId = item.AccountId }, TestContext.Current.CancellationToken)).Where(o => o.ItemId == item.Id)];

    [Fact]
    public async Task Client_reaches_every_route()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var (api, ct) = (new ProsperaApiClient(home.Client), TestContext.Current.CancellationToken);
        var account = await home.AddAsync();
        var paid = await home.SpendAsync(account, Day(2026, 12, 20), -10, "Elsewhere");

        var item = await api.CreateRecurringItemAsync(Bill(account, await home.AddCategoryAsync(), Day(2026, 12, 12)), ct);
        Assert.Equal(("INTERNET CO", Day(2027, 1, 12), 2054L), (item.MatchText, item.NextDue, item.WeeklyCents));
        var edit = Edit(item);
        edit.Name = "Broadband";
        item = await api.UpdateRecurringItemAsync(edit, ct);
        Assert.Equal("Broadband", item.Name);
        Assert.Equal(OccurrenceState.Skipped, (await api.SkipOccurrenceAsync(new() { Id = item.Id, Due = Day(2026, 12, 12) }, ct)).State);
        var matched = await api.MatchOccurrenceAsync(new() { Id = item.Id, Due = Day(2026, 12, 12), TransactionId = paid.Id }, ct);
        Assert.Equal((OccurrenceState.Paid, -10L, -8900L, paid.Id, paid.Date, true),
            (matched.State, matched.ActualCents, matched.PlannedCents, matched.TransactionId, matched.PaidOn, matched.Corrected));
        Assert.Equal(OccurrenceState.Late, (await api.ClearOccurrenceAsync(new() { Id = item.Id, Due = Day(2026, 12, 12) }, ct)).State);
        Assert.Equal([Day(2026, 12, 12), Day(2027, 1, 12)],
            (await api.ListOccurrencesAsync(new() { From = Day(2026, 12, 1), To = Day(2027, 1, 31) }, ct)).Select(o => o.Due));
        item = await api.EndRecurringItemAsync(new() { Id = item.Id, Version = item.Version, LastDue = Day(2026, 12, 24) }, ct);
        Assert.Empty(await api.ListRecurringItemsAsync(ct: ct));
        Assert.Equal(item, Assert.Single(await api.ListRecurringItemsAsync(includeEnded: true, ct)));
        await api.DeleteRecurringItemAsync(item.Id, ct);
        Assert.Empty(await api.ListRecurringItemsAsync(includeEnded: true, ct));
    }

    [Fact]
    public async Task Transfer_item_needs_two_different_accounts()
    {
        using var home = await CreateAsync(fixture);
        var (from, to) = (await home.AddAsync(), await home.AddAsync(AccountKind.Super));
        CreateRecurringItemRequest Transfer(string other) => new()
        {
            Name = "Savings", Kind = RecurringKind.Transfer, AccountId = from.Id, OtherAccountId = other, AmountCents = -100,
            Frequency = Frequency.Weekly, FirstDue = Day(2026, 1, 1), MatchText = "x",
        };

        await AssertFieldAsync(home, Transfer(from.Id), "other_account_id");
        await AssertFieldAsync(home, Transfer(""), "other_account_id");
        await AssertFieldAsync(home, Transfer(Guid.NewGuid().ToString()), "other_account_id");
        var both = Transfer(to.Id);
        both.CategoryId = (await home.AddCategoryAsync()).Id;
        await AssertFieldAsync(home, both, "category_id");
        // The other end may go by its values; the item's own account may not, for nothing would ever pay it.
        Assert.Equal(to.Id, (await AddAsync(home, Transfer(to.Id))).OtherAccountId);
        var backwards = Transfer(from.Id);
        backwards.AccountId = to.Id;
        await AssertFieldAsync(home, backwards, "account_id");
    }

    [Fact]
    public async Task Bill_needs_a_spending_category()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        await AssertFieldAsync(home, Bill(account, await home.AddCategoryAsync(CategoryKind.Income), Day(2026, 1, 1)), "category_id");
        await AssertFieldAsync(home, Bill(account, new Category(), Day(2026, 1, 1)), "category_id");
        await AssertFieldAsync(home, Bill(account, await home.AddCategoryAsync(), Day(2026, 1, 1), 8900), "amount_cents");
        var archived = await home.AddCategoryAsync();
        await home.PostAsync<Category>($"/prospera/v1/categories/{archived.Id}:archive", new ArchiveCategoryRequest { Version = archived.Version });
        await AssertFieldAsync(home, Bill(account, archived, Day(2026, 1, 1)), "category_id");
    }

    [Fact]
    public async Task Income_needs_an_income_category()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var pay = Bill(account, await home.AddCategoryAsync(), Day(2026, 1, 1), 345077);
        (pay.Kind, pay.PersonId) = (RecurringKind.Income, home.Sam.Id);
        await AssertFieldAsync(home, pay, "category_id");
        pay.CategoryId = (await home.AddCategoryAsync(CategoryKind.Income)).Id;

        Assert.Equal(home.Sam.Id, (await AddAsync(home, pay)).PersonId);
        pay.AmountCents = -1;
        await AssertFieldAsync(home, pay, "amount_cents");
    }

    [Fact]
    public async Task Bad_amounts_dates_and_frequencies_are_refused()
    {
        using var home = await CreateAsync(fixture);
        var good = Bill(await home.AddAsync(), await home.AddCategoryAsync(), Day(2026, 1, 1));
        async Task RefusedAsync(string field, Action<CreateRecurringItemRequest> spoil)
        {
            var bad = good.Clone();
            spoil(bad);
            await AssertFieldAsync(home, bad, field);
        }

        await RefusedAsync("frequency", r => r.Frequency = Frequency.Once);
        await RefusedAsync("frequency", r => r.Frequency = Frequency.Unspecified);
        await RefusedAsync("amount_cents", r => r.AmountCents = 0);
        await RefusedAsync("amount_cents", r => r.AmountCents = long.MinValue);
        await RefusedAsync("first_due", r => r.FirstDue = null);
        await RefusedAsync("first_due", r => r.FirstDue = Day(9999, 12, 31));
        await RefusedAsync("first_due", r => r.FirstDue = Day(2026, 2, 29));
        await RefusedAsync("last_due", r => r.LastDue = Day(2025, 12, 31));
        await RefusedAsync("match_text", r => r.MatchText = "  ");
        await RefusedAsync("name", r => r.Name = "");
        await RefusedAsync("kind", r => r.Kind = RecurringKind.Unspecified);
        await RefusedAsync("person_id", r => r.PersonId = home.Alex.Id);
        await RefusedAsync("remind_days", r => r.RemindDays = -3);
        await RefusedAsync("remind_days", r => r.RemindDays = 29);
        // Nobody is reminded of money coming in.
        var income = (await home.AddCategoryAsync(CategoryKind.Income)).Id;
        await RefusedAsync("remind_days", r => (r.Kind, r.AmountCents, r.CategoryId, r.RemindDays) = (RecurringKind.Income, 8900, income, 3));
        await home.Client.CallRawAsync(HttpMethod.Get, "/prospera/v1/recurring/occurrences?from.year=2026&from.month=1&from.day=1&to.year=2028&to.month=1&to.day=3")
            .AssertRefusedAsync(StatusCode.InvalidArgument);
    }

    [Fact]
    public async Task Ending_keeps_past_occurrences()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var account = await home.AddAsync();
        var item = await AddAsync(home, Bill(account, await home.AddCategoryAsync(), Day(2026, 10, 12)));
        await home.SpendAsync(account, Day(2026, 11, 13), -8900, "Internet Co 12");
        await home.PostAsync<Occurrence>($"/prospera/v1/recurring/{item.Id}:skip", new SkipOccurrenceRequest { Due = Day(2027, 1, 12) });

        item = await home.PostAsync<RecurringItem>($"/prospera/v1/recurring/{item.Id}:end", new EndRecurringItemRequest { LastDue = Day(2026, 12, 12), Version = item.Version });

        Assert.Null(item.NextDue);
        var due = await DueAsync(home, item, Day(2026, 1, 1), Day(2027, 6, 30));
        Assert.Equal([(Day(2026, 10, 12), OccurrenceState.Missed), (Day(2026, 11, 12), OccurrenceState.Paid), (Day(2026, 12, 12), OccurrenceState.Late)], due.Select(o => (o.Due, o.State)));
        // The skip was for a date that is no longer due.
        Assert.False(await fixture.WithDatabaseAsync(db => Task.FromResult(db.RecurringExceptions.Any()), host));
        await home.PostRawAsync($"/prospera/v1/recurring/{item.Id}:end", new EndRecurringItemRequest { LastDue = Day(2026, 10, 11), Version = item.Version }).AssertRefusedAsync(StatusCode.InvalidArgument);
        await home.PostRawAsync($"/prospera/v1/recurring/{item.Id}:skip", new SkipOccurrenceRequest { Due = Day(2027, 1, 12) }).AssertRefusedAsync(StatusCode.InvalidArgument);
    }

    [Fact]
    public async Task Delete_is_refused_once_paid()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var account = await home.AddAsync();
        var category = await home.AddCategoryAsync();
        // Due in four days, and paid today.
        var item = await AddAsync(home, Bill(account, category, Day(2026, 12, 29)));
        var paid = await home.SpendAsync(account, Day(2026, 12, 25), -8900, "Internet Co");

        await home.DeleteRawAsync($"/prospera/v1/recurring/{item.Id}").AssertRefusedAsync(StatusCode.FailedPrecondition);
        // The category is in use meanwhile, and so is the account.
        await home.DeleteRawAsync($"/prospera/v1/categories/{category.Id}").AssertRefusedAsync(StatusCode.FailedPrecondition);
        Assert.True((await home.GetAsync<ListCategoriesResponse>("/prospera/v1/categories")).Categories.Single(c => c.Id == category.Id).InUse);

        await home.Client.CallAsync<DeleteTransactionResponse>(HttpMethod.Delete, $"/prospera/v1/transactions/{paid.Id}");
        await home.DeleteRawAsync($"/prospera/v1/accounts/{account.Id}").AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.Client.CallAsync<DeleteRecurringItemResponse>(HttpMethod.Delete, $"/prospera/v1/recurring/{item.Id}");
        await home.DeleteRawAsync($"/prospera/v1/recurring/{item.Id}").AssertRefusedAsync(StatusCode.NotFound);
    }

    [Fact]
    public async Task Occurrences_follow_a_recategorised_transaction()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var account = await home.AddAsync();
        var (category, other) = (await home.AddCategoryAsync(), await home.AddCategoryAsync());
        var item = await AddAsync(home, Bill(account, category, Day(2026, 12, 12)));
        var paid = await home.SpendAsync(account, Day(2026, 12, 14), -8900, "Internet Co", category.Id);

        // Matching goes by account, text, date and amount: the category plays no part in it.
        await home.PostAsync<CategoriseTransactionsResponse>("/prospera/v1/transactions:categorise", new CategoriseTransactionsRequest { Ids = { paid.Id }, CategoryId = other.Id });
        Assert.Equal((OccurrenceState.Paid, paid.Id), Assert.Single(await DueAsync(home, item, Day(2026, 12, 1), Day(2026, 12, 31))) is var due ? (due.State, due.TransactionId) : default);

        // What the transaction itself says does, as soon as it is changed.
        paid = await home.ReadAsync(paid);
        await home.Client.CallAsync<Transaction>(HttpMethod.Patch, $"/prospera/v1/transactions/{paid.Id}", new UpdateTransactionRequest { Version = paid.Version, Description = "Elsewhere" });
        Assert.Equal(OccurrenceState.Late, Assert.Single(await DueAsync(home, item, Day(2026, 12, 1), Day(2026, 12, 31))).State);
    }

    [Fact]
    public async Task When_to_remind_people_is_kept_and_cleared()
    {
        using var home = await CreateAsync(fixture);
        var request = Bill(await home.AddAsync(), await home.AddCategoryAsync(), Day(2026, 1, 1));
        var item = await AddAsync(home, request);
        Assert.False(item.HasRemindDays);

        // Left out, by whoever changes something else, it stays. -2 is by its size again.
        foreach (var (days, kept) in new (int?, int?)[] { (28, 28), (0, 0), (-1, -1), (null, -1), (-2, null), (null, null) })
        {
            var edit = Edit(item);
            if (days is { } said) edit.RemindDays = said;
            item = await home.PutAsync<RecurringItem>($"/prospera/v1/recurring/{item.Id}", edit);
            Assert.Equal(kept, item.HasRemindDays ? item.RemindDays : null);
        }

        Assert.Equal([("", "28 days before"), ("28 days before", "On the day"), ("On the day", "Never"), ("Never", "")],
            (await home.ChangesAsync(item.Id)).Reverse().SelectMany(c => c.Fields).Where(f => f.Field == "remind").Select(f => (f.OldValue, f.NewValue)));
    }

    /// <summary>What was paid last: of any of its dates, whichever way that is known, and before the first one when nothing has paid any.</summary>
    [Fact]
    public async Task Last_time_is_the_latest_payment_or_the_one_before_the_first_date()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var (api, ct, opened) = (new ProsperaApiClient(home.Client), TestContext.Current.CancellationToken, home.NewAccount());
        opened.OpeningDate = Day(2025, 1, 1);
        var (account, category) = (await home.AddAsync(opened), await home.AddCategoryAsync());
        var yearly = Bill(account, category, Day(2027, 1, 14), -1240_00);
        yearly.Frequency = Frequency.Yearly;
        var item = await AddAsync(home, yearly);
        // Fifteen days from where the one before would have been, in another account, and coming in.
        await home.SpendAsync(account, Day(2025, 12, 30), -1240_00, "Internet Co");
        await home.SpendAsync(await home.AddAsync(), Day(2026, 1, 14), -1240_00, "Internet Co");
        await home.SpendAsync(account, Day(2026, 1, 14), 1240_00, "Internet Co");
        Assert.Equal((null, false), await LastAsync());

        // Another bill with the same words, by its amount.
        await home.SpendAsync(account, Day(2026, 1, 13), -300_00, "Internet Co");
        Assert.Equal((null, false), await LastAsync());
        await home.SpendAsync(account, Day(2026, 1, 10), -1100_00, "Internet Co");
        Assert.Equal((Day(2026, 1, 10), -1100_00L), await PaidAsync());
        Assert.False((await ReadAsync()).HasPayments);

        // Paid weeks early, which only somebody can say.
        var early = await home.SpendAsync(account, Day(2026, 12, 20), -1300_00, "By hand");
        await api.MatchOccurrenceAsync(new() { Id = item.Id, Due = Day(2027, 1, 14), TransactionId = early.Id }, ct);
        Assert.Equal((Day(2026, 12, 20), -1300_00L), await PaidAsync());

        var savings = await AddAsync(home, new()
        {
            Name = "Savings", Kind = RecurringKind.Transfer, AccountId = account.Id, OtherAccountId = (await home.AddAsync(AccountKind.Savings)).Id, AmountCents = -100_00,
            Frequency = Frequency.Monthly, FirstDue = Day(2026, 12, 12), MatchText = "saving",
        });
        await home.SpendAsync(account, Day(2026, 12, 12), -100_00, "Saving");
        savings = (await api.ListRecurringItemsAsync(ct: ct)).Single(i => i.Id == savings.Id);
        Assert.Equal((true, null, false), (savings.HasPayments, savings.LastPaidOn, savings.HasLastPaidCents));

        async Task<RecurringItem> ReadAsync() => (await api.ListRecurringItemsAsync(ct: ct)).Single(i => i.Id == item.Id);
        async Task<(Date?, bool)> LastAsync() => await ReadAsync() is var read ? (read.LastPaidOn, read.HasLastPaidCents) : default;
        async Task<(Date?, long)> PaidAsync() => await ReadAsync() is var read ? (read.LastPaidOn, read.LastPaidCents) : default;
    }

    [Fact]
    public async Task A_period_does_not_change_what_paid_what()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var account = await home.AddAsync();
        var weekly = Bill(account, await home.AddCategoryAsync(), Day(2026, 12, 7));
        weekly.Frequency = Frequency.Weekly;
        var item = await AddAsync(home, weekly);
        await home.SpendAsync(account, Day(2026, 12, 10), -8900, "Internet Co");

        // The payment is nearer the 7th, though only the 14th is asked about.
        Assert.Equal(OccurrenceState.Late, Assert.Single(await DueAsync(home, item, Day(2026, 12, 14), Day(2026, 12, 14))).State);
    }

    [Fact]
    public async Task One_transaction_is_chosen_for_one_date()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var account = await home.AddAsync();
        var item = await AddAsync(home, Bill(account, await home.AddCategoryAsync(), Day(2026, 11, 12)));
        var paid = await home.SpendAsync(account, Day(2026, 12, 1), -9999, "By hand");
        var refund = await home.SpendAsync(account, Day(2026, 12, 1), 8900, "Internet Co");
        var elsewhere = await home.SpendAsync(await home.AddAsync(), Day(2026, 12, 1), -8900, "Internet Co");
        MatchOccurrenceRequest Match(Date due, Transaction transaction) => new() { Due = due, TransactionId = transaction.Id };

        await home.PostAsync<Occurrence>($"/prospera/v1/recurring/{item.Id}:match", Match(Day(2026, 11, 12), paid));
        await home.PostRawAsync($"/prospera/v1/recurring/{item.Id}:match", Match(Day(2026, 12, 12), paid)).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.PostRawAsync($"/prospera/v1/recurring/{item.Id}:match", Match(Day(2026, 12, 12), refund)).AssertRefusedAsync(StatusCode.InvalidArgument);
        await home.PostRawAsync($"/prospera/v1/recurring/{item.Id}:match", Match(Day(2026, 12, 12), elsewhere)).AssertRefusedAsync(StatusCode.InvalidArgument);
        await home.DeleteRawAsync($"/prospera/v1/recurring/{item.Id}").AssertRefusedAsync(StatusCode.FailedPrecondition);

        // When the transaction goes, so does the correction.
        await home.Client.CallAsync<DeleteTransactionResponse>(HttpMethod.Delete, $"/prospera/v1/transactions/{paid.Id}");
        Assert.Equal((OccurrenceState.Missed, false), (await DueAsync(home, item, Day(2026, 11, 12), Day(2026, 11, 12))) is [var due] ? (due.State, due.Corrected) : default);
    }

    [Fact]
    public async Task Nothing_is_due_after_an_account_closes()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var account = await home.AddAsync();
        var item = await AddAsync(home, Bill(account, await home.AddCategoryAsync(), Day(2026, 12, 12)));
        account = await home.PostAsync<Account>($"/prospera/v1/accounts/{account.Id}:close", new CloseAccountRequest { Version = account.Version, ClosedOn = Day(2026, 12, 20) });

        Assert.Equal(Day(2026, 12, 12), Assert.Single(await DueAsync(home, item, Day(2026, 12, 1), Day(2027, 12, 1))).Due);
        // The item can still be changed, but nothing new can be put on the account.
        var edit = Edit(item);
        edit.Name = "Old internet";
        await home.PutAsync<RecurringItem>($"/prospera/v1/recurring/{item.Id}", edit);
        await AssertFieldAsync(home, Bill(account, await home.AddCategoryAsync(), Day(2026, 12, 12)), "account_id");
    }

    [Fact]
    public async Task A_new_amount_leaves_earlier_payments_alone()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var (api, ct) = (new ProsperaApiClient(home.Client), TestContext.Current.CancellationToken);
        var account = await home.AddAsync();
        var item = await AddAsync(home, Bill(account, await home.AddCategoryAsync(), Day(2026, 11, 12)));
        Assert.False(item.HasPayments);
        await home.SpendAsync(account, Day(2026, 11, 12), -8900, "Internet Co");
        await home.SpendAsync(account, Day(2026, 12, 12), -8900, "Internet Co");

        // 8900 is more than 5% away from 9500.
        item = await SetAsync(-9500);

        // 9500 x 12 / 52 is 2192.3, rounded up.
        Assert.Equal((-9500, 2193, true), (item.AmountCents, item.WeeklyCents, item.HasPayments));
        Assert.Equal([(Day(2026, 11, 12), -8900), (Day(2027, 1, 12), -9500)], item.Amounts.Select(a => (a.From, a.AmountCents)));
        Assert.Equal([(-8900, OccurrenceState.Paid), (-8900, OccurrenceState.Paid), (-9500, OccurrenceState.Due), (-9500, OccurrenceState.Due)], await SeenAsync());

        // One further on leaves what is due before it, so what the item comes to now stays.
        item = await SetAsync(-12000, Day(2027, 2, 12), varies: true);
        Assert.Equal((-9500, false, 3), (item.AmountCents, item.Varies, item.Amounts.Count));
        Assert.Equal([-8900, -8900, -9500, -12000], (await SeenAsync()).Select(o => o.Item1));
        // Saving something else as it is shown keeps it.
        var edit = Edit(item);
        edit.Name = "Broadband";
        item = await api.UpdateRecurringItemAsync(edit, ct);
        Assert.Equal(3, item.Amounts.Count);

        // An earlier date replaces what came after it, and the same as before goes on without a row of its own.
        item = await SetAsync(-8900, Day(2027, 1, 12));
        Assert.Equal([(Day(2026, 11, 12), -8900)], item.Amounts.Select(a => (a.From, a.AmountCents)));
        // From the first date it is as though it always was so.
        item = await SetAsync(-9500, Day(2026, 11, 12));
        Assert.Equal((-9500, Day(2026, 11, 12)), Assert.Single(item.Amounts) is var only ? (only.AmountCents, only.From) : default);
        // What was paid stays paid.
        Assert.Equal([(-9500, OccurrenceState.Paid), (-9500, OccurrenceState.Paid)], (await SeenAsync()).Take(2));

        async Task<RecurringItem> SetAsync(long cents, Date? from = null, bool varies = false)
        {
            var change = Edit(item);
            (change.AmountCents, change.AmountFrom, change.Varies) = (cents, from, varies);
            return await api.UpdateRecurringItemAsync(change, ct);
        }

        async Task<List<(long, OccurrenceState)>> SeenAsync() => [.. (await DueAsync(home, item, Day(2026, 11, 1), Day(2027, 2, 28))).Select(o => (o.PlannedCents, o.State))];
    }

    [Fact]
    public async Task What_a_new_amount_may_be_and_when()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var account = await home.AddAsync();
        var item = await AddAsync(home, new()
        {
            Name = "Savings", Kind = RecurringKind.Transfer, AccountId = account.Id, OtherAccountId = (await home.AddAsync(AccountKind.Savings)).Id, AmountCents = -100,
            Frequency = Frequency.Monthly, FirstDue = Day(2026, 11, 12), LastDue = Day(2026, 11, 20), MatchText = "savings",
        });

        await RefusedAsync("amount_cents", e => (e.AmountCents, e.AmountFrom) = (100, Day(2026, 11, 12)));
        await RefusedAsync("amount_from", e => (e.AmountCents, e.AmountFrom) = (-200, Day(2026, 11, 13)));
        await RefusedAsync("amount_from", e => (e.AmountCents, e.AmountFrom) = (-200, Day(2026, 12, 12)));
        // It ended and what was due is missed, so there is no next date to take.
        await RefusedAsync("amount_from", e => e.AmountCents = -200);

        async Task RefusedAsync(string field, Action<UpdateRecurringItemRequest> change)
        {
            var edit = Edit(item);
            change(edit);
            var error = await home.PutRawAsync($"/prospera/v1/recurring/{item.Id}", edit).AssertRefusedAsync(StatusCode.InvalidArgument);
            Assert.Equal([field], error.GetProperty("details")[0].GetProperty("fieldViolations").EnumerateArray().Select(v => v.GetProperty("field").GetString()));
        }
    }

    [Fact]
    public async Task When_it_is_due_and_its_accounts_stay_once_paid()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var (account, other) = (await home.AddAsync(), await home.AddAsync());
        var item = await AddAsync(home, Bill(account, await home.AddCategoryAsync(), Day(2026, 12, 12)));
        var edit = Edit(item);
        (edit.Frequency, edit.FirstDue, edit.AccountId) = (Frequency.Quarterly, Day(2026, 12, 11), other.Id);
        item = await home.PutAsync<RecurringItem>($"/prospera/v1/recurring/{item.Id}", edit);
        Assert.Equal((other.Id, Day(2026, 12, 11)), (item.AccountId, item.FirstDue));

        await home.SpendAsync(other, Day(2026, 12, 11), -8900, "Internet Co");
        edit = Edit(item);
        (edit.Frequency, edit.FirstDue, edit.AccountId) = (Frequency.Monthly, Day(2026, 12, 12), account.Id);
        var error = await home.PutRawAsync($"/prospera/v1/recurring/{item.Id}", edit).AssertRefusedAsync(StatusCode.InvalidArgument);
        Assert.Equal(["account_id", "first_due", "frequency"], error.GetProperty("details")[0].GetProperty("fieldViolations").EnumerateArray().Select(v => v.GetProperty("field").GetString()).Order());

        // The rest may change.
        edit = Edit(item);
        (edit.Name, edit.LastDue) = ("Broadband", Day(2027, 6, 11));
        Assert.True((await home.PutAsync<RecurringItem>($"/prospera/v1/recurring/{item.Id}", edit)).HasPayments);
    }

    [Fact]
    public async Task Stale_version_is_refused()
    {
        using var home = await CreateAsync(fixture);
        var item = await AddAsync(home, Bill(await home.AddAsync(), await home.AddCategoryAsync(), Day(2026, 1, 1)));
        var edit = Edit(item);
        edit.Name = "First";
        await home.PutAsync<RecurringItem>($"/prospera/v1/recurring/{item.Id}", edit);
        edit.Name = "Second";

        await home.PutRawAsync($"/prospera/v1/recurring/{item.Id}", edit).AssertRefusedAsync(StatusCode.Aborted);
        await home.PostRawAsync($"/prospera/v1/recurring/{item.Id}:end", new EndRecurringItemRequest { LastDue = Day(2026, 6, 1), Version = item.Version }).AssertRefusedAsync(StatusCode.Aborted);
    }

    [Fact]
    public async Task Changes_are_recorded()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var item = await AddAsync(home, Bill(await home.AddAsync(), await home.AddCategoryAsync(), Day(2026, 12, 12)));
        await home.PutAsync<RecurringItem>($"/prospera/v1/recurring/{item.Id}", Edit(item));
        var edit = Edit(item);
        edit.AmountCents = -9900;
        item = await home.PutAsync<RecurringItem>($"/prospera/v1/recurring/{item.Id}", edit);
        for (var i = 0; i < 2; i++) await home.PostAsync<Occurrence>($"/prospera/v1/recurring/{item.Id}:skip", new SkipOccurrenceRequest { Due = Day(2026, 12, 12) });
        await home.PostAsync<Occurrence>($"/prospera/v1/recurring/{item.Id}:clear", new ClearOccurrenceRequest { Due = Day(2026, 12, 12) });
        await home.Client.CallAsync<DeleteRecurringItemResponse>(HttpMethod.Delete, $"/prospera/v1/recurring/{item.Id}");

        var changes = await home.ChangesAsync(item.Id);
        // Saving without a change, or skipping again, isn't one.
        Assert.Equal(["deleted", "cleared", "skipped", "changed", "created"], changes.Select(c => c.Action));
        Assert.All(changes, c => Assert.Equal((home.Alex.Id, "recurring_item"), (c.PersonId, c.RecordType)));
        Assert.Equal([("amount_cents", "-8900", "-9900"), ("amount_from", "", "2026-12-12")], changes[3].Fields.Select(f => (f.Field, f.OldValue, f.NewValue)));
    }

    [Fact]
    public async Task Undoing_a_rise_from_an_earlier_date_replaces_it()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var api = new ProsperaApiClient(home.Client);
        var item = await AddAsync(home, Bill(await home.AddAsync(), await home.AddCategoryAsync(), Day(2026, 10, 12)));
        foreach (var (cents, from) in new[] { (-9500L, Day(2026, 12, 12)), (-8900L, Day(2026, 11, 12)) })
        {
            var change = Edit(item);
            (change.AmountCents, change.AmountFrom) = (cents, from);
            item = await api.UpdateRecurringItemAsync(change, TestContext.Current.CancellationToken);
        }

        Assert.Equal((-8900, -8900), (item.AmountCents, Assert.Single(item.Amounts).AmountCents));
    }
}
