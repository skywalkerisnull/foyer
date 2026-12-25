using Grpc.Core;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Web;
using static Prospera.IntegrationTests.Household;
using Date = Google.Type.Date;

namespace Prospera.IntegrationTests;

[Collection(ProsperaCollection.Name)]
public class RecurringApiTests(ProsperaFixture fixture)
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
        FirstDue = item.FirstDue, LastDue = item.LastDue, MatchText = item.MatchText,
    };

    private static Task<RecurringItem> AddAsync(Household home, CreateRecurringItemRequest request) => home.PostAsync<RecurringItem>("/v1/recurring", request);

    private static async Task AssertFieldAsync(Household home, CreateRecurringItemRequest request, string field)
    {
        var error = await home.PostRawAsync("/v1/recurring", request).AssertRefusedAsync(StatusCode.InvalidArgument);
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
        await home.PostAsync<Category>($"/v1/categories/{archived.Id}:archive", new ArchiveCategoryRequest { Version = archived.Version });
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
        await home.Client.CallRawAsync(HttpMethod.Get, "/v1/recurring/occurrences?from.year=2026&from.month=1&from.day=1&to.year=2028&to.month=1&to.day=3")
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
        await home.PostAsync<Occurrence>($"/v1/recurring/{item.Id}:skip", new SkipOccurrenceRequest { Due = Day(2027, 1, 12) });

        item = await home.PostAsync<RecurringItem>($"/v1/recurring/{item.Id}:end", new EndRecurringItemRequest { LastDue = Day(2026, 12, 12), Version = item.Version });

        Assert.Null(item.NextDue);
        var due = await DueAsync(home, item, Day(2026, 1, 1), Day(2027, 6, 30));
        Assert.Equal([(Day(2026, 10, 12), OccurrenceState.Missed), (Day(2026, 11, 12), OccurrenceState.Paid), (Day(2026, 12, 12), OccurrenceState.Late)], due.Select(o => (o.Due, o.State)));
        // The skip was for a date that is no longer due.
        Assert.False(await fixture.WithDatabaseAsync(db => Task.FromResult(db.RecurringExceptions.Any()), host));
        await home.PostRawAsync($"/v1/recurring/{item.Id}:end", new EndRecurringItemRequest { LastDue = Day(2026, 10, 11), Version = item.Version }).AssertRefusedAsync(StatusCode.InvalidArgument);
        await home.PostRawAsync($"/v1/recurring/{item.Id}:skip", new SkipOccurrenceRequest { Due = Day(2027, 1, 12) }).AssertRefusedAsync(StatusCode.InvalidArgument);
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

        await home.DeleteRawAsync($"/v1/recurring/{item.Id}").AssertRefusedAsync(StatusCode.FailedPrecondition);
        // The category is in use meanwhile, and so is the account.
        await home.DeleteRawAsync($"/v1/categories/{category.Id}").AssertRefusedAsync(StatusCode.FailedPrecondition);
        Assert.True((await home.GetAsync<ListCategoriesResponse>("/v1/categories")).Categories.Single(c => c.Id == category.Id).InUse);

        await home.Client.CallAsync<DeleteTransactionResponse>(HttpMethod.Delete, $"/v1/transactions/{paid.Id}");
        await home.DeleteRawAsync($"/v1/accounts/{account.Id}").AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.Client.CallAsync<DeleteRecurringItemResponse>(HttpMethod.Delete, $"/v1/recurring/{item.Id}");
        await home.DeleteRawAsync($"/v1/recurring/{item.Id}").AssertRefusedAsync(StatusCode.NotFound);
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
        await home.PostAsync<CategoriseTransactionsResponse>("/v1/transactions:categorise", new CategoriseTransactionsRequest { Ids = { paid.Id }, CategoryId = other.Id });
        Assert.Equal((OccurrenceState.Paid, paid.Id), Assert.Single(await DueAsync(home, item, Day(2026, 12, 1), Day(2026, 12, 31))) is var due ? (due.State, due.TransactionId) : default);

        // What the transaction itself says does, as soon as it is changed.
        paid = await home.ReadAsync(paid);
        await home.Client.CallAsync<Transaction>(HttpMethod.Patch, $"/v1/transactions/{paid.Id}", new UpdateTransactionRequest { Version = paid.Version, Description = "Elsewhere" });
        Assert.Equal(OccurrenceState.Late, Assert.Single(await DueAsync(home, item, Day(2026, 12, 1), Day(2026, 12, 31))).State);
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

        await home.PostAsync<Occurrence>($"/v1/recurring/{item.Id}:match", Match(Day(2026, 11, 12), paid));
        await home.PostRawAsync($"/v1/recurring/{item.Id}:match", Match(Day(2026, 12, 12), paid)).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.PostRawAsync($"/v1/recurring/{item.Id}:match", Match(Day(2026, 12, 12), refund)).AssertRefusedAsync(StatusCode.InvalidArgument);
        await home.PostRawAsync($"/v1/recurring/{item.Id}:match", Match(Day(2026, 12, 12), elsewhere)).AssertRefusedAsync(StatusCode.InvalidArgument);
        await home.DeleteRawAsync($"/v1/recurring/{item.Id}").AssertRefusedAsync(StatusCode.FailedPrecondition);

        // When the transaction goes, so does the correction.
        await home.Client.CallAsync<DeleteTransactionResponse>(HttpMethod.Delete, $"/v1/transactions/{paid.Id}");
        Assert.Equal((OccurrenceState.Missed, false), (await DueAsync(home, item, Day(2026, 11, 12), Day(2026, 11, 12))) is [var due] ? (due.State, due.Corrected) : default);
    }

    [Fact]
    public async Task Nothing_is_due_after_an_account_closes()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var account = await home.AddAsync();
        var item = await AddAsync(home, Bill(account, await home.AddCategoryAsync(), Day(2026, 12, 12)));
        account = await home.PostAsync<Account>($"/v1/accounts/{account.Id}:close", new CloseAccountRequest { Version = account.Version, ClosedOn = Day(2026, 12, 20) });

        Assert.Equal(Day(2026, 12, 12), Assert.Single(await DueAsync(home, item, Day(2026, 12, 1), Day(2027, 12, 1))).Due);
        // The item can still be changed, but nothing new can be put on the account.
        var edit = Edit(item);
        edit.Name = "Old internet";
        await home.PutAsync<RecurringItem>($"/v1/recurring/{item.Id}", edit);
        await AssertFieldAsync(home, Bill(account, await home.AddCategoryAsync(), Day(2026, 12, 12)), "account_id");
    }

    [Fact]
    public async Task Stale_version_is_refused()
    {
        using var home = await CreateAsync(fixture);
        var item = await AddAsync(home, Bill(await home.AddAsync(), await home.AddCategoryAsync(), Day(2026, 1, 1)));
        var edit = Edit(item);
        edit.Name = "First";
        await home.PutAsync<RecurringItem>($"/v1/recurring/{item.Id}", edit);
        edit.Name = "Second";

        await home.PutRawAsync($"/v1/recurring/{item.Id}", edit).AssertRefusedAsync(StatusCode.Aborted);
        await home.PostRawAsync($"/v1/recurring/{item.Id}:end", new EndRecurringItemRequest { LastDue = Day(2026, 6, 1), Version = item.Version }).AssertRefusedAsync(StatusCode.Aborted);
    }

    [Fact]
    public async Task Changes_are_recorded()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var item = await AddAsync(home, Bill(await home.AddAsync(), await home.AddCategoryAsync(), Day(2026, 12, 12)));
        await home.PutAsync<RecurringItem>($"/v1/recurring/{item.Id}", Edit(item));
        var edit = Edit(item);
        edit.AmountCents = -9900;
        item = await home.PutAsync<RecurringItem>($"/v1/recurring/{item.Id}", edit);
        for (var i = 0; i < 2; i++) await home.PostAsync<Occurrence>($"/v1/recurring/{item.Id}:skip", new SkipOccurrenceRequest { Due = Day(2026, 12, 12) });
        await home.PostAsync<Occurrence>($"/v1/recurring/{item.Id}:clear", new ClearOccurrenceRequest { Due = Day(2026, 12, 12) });
        await home.Client.CallAsync<DeleteRecurringItemResponse>(HttpMethod.Delete, $"/v1/recurring/{item.Id}");

        var changes = await home.ChangesAsync(item.Id);
        // Saving without a change, or skipping again, isn't one.
        Assert.Equal(["deleted", "cleared", "skipped", "changed", "created"], changes.Select(c => c.Action));
        Assert.All(changes, c => Assert.Equal((home.Alex.Id, "recurring_item"), (c.PersonId, c.RecordType)));
        Assert.Equal(("amount_cents", "-8900", "-9900"), Assert.Single(changes[3].Fields) is var field ? (field.Field, field.OldValue, field.NewValue) : default);
    }
}
