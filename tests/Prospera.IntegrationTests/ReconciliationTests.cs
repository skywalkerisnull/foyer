using System.Net;
using Google.Protobuf;
using Grpc.Core;
using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>Reconciling an account with its statements, through the API and on the pages. The figures are invented.</summary>
[Collection(ProsperaCollection.Name)]
public sealed class ReconciliationTests(ProsperaFixture fixture) : IAsyncLifetime
{
    private Household home = null!;
    private Account account = null!;
    private Transaction rent = null!, groceries = null!, pay = null!, late = null!;

    public async ValueTask InitializeAsync()
    {
        home = await CreateAsync(fixture);
        account = await home.AddAsync(opening: 1_000_00);
        rent = await home.SpendAsync(account, Day(2026, 1, 5), -400_00, "Rent");
        groceries = await home.SpendAsync(account, Day(2026, 1, 12), -80_00, "Groceries");
        pay = await home.SpendAsync(account, Day(2026, 1, 20), 900_00, "Pay");
        late = await home.SpendAsync(account, Day(2026, 1, 31), -25_00, "Late that day");
    }

    public ValueTask DisposeAsync()
    {
        home.Dispose();
        return ValueTask.CompletedTask;
    }

    private Task<AccountReconciliation> ReadAsync(Account? of = null, int page = 0) =>
        home.GetAsync<AccountReconciliation>($"/prospera/v1/accounts/{(of ?? account).Id}/reconciliation?page={page}");

    private Task<Reconciliation> StartAsync(int month, int day, long cents) => home.PostAsync<Reconciliation>(
        $"/prospera/v1/accounts/{account.Id}/reconciliation", new StartReconciliationRequest { StatementDate = Day(2026, month, day), ClosingCents = cents });

    private async Task<Reconciliation> TickAsync(bool ticked, params Transaction[] rows)
    {
        var open = (await ReadAsync()).Open;
        await home.PostAsync<TickTransactionsResponse>($"/prospera/v1/reconciliations/{open.Id}:tick",
            new TickTransactionsRequest { Ticked = ticked, TransactionIds = { rows.Select(r => r.Id) } });
        return (await ReadAsync()).Open;
    }

    private Task<HttpResponseMessage> ActAsync(string id, string act, uint version) =>
        home.PostRawAsync($"/prospera/v1/reconciliations/{id}:{act}", new FinishReconciliationRequest { Version = version });

    private async Task DoneAsync(string id, string act, uint version)
    {
        using var response = await ActAsync(id, act, version);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>Ticks all but the last and finishes: 1,000 - 400 - 80 + 900 = 1,420.00 on 31 January.</summary>
    private async Task<string> ReconcileJanuaryAsync()
    {
        await StartAsync(1, 31, 1_420_00);
        var open = await TickAsync(true, rent, groceries, pay);
        await DoneAsync(open.Id, "finish", open.Version);
        return open.Id;
    }

    [Fact]
    public async Task Ticking_to_the_statement_balance_finishes_and_marks_what_was_ticked()
    {
        var started = await StartAsync(1, 31, 1_420_00);
        Assert.Equal((1_000_00, 1_000_00, 420_00), (started.StartCents, started.TickedCents, started.DifferenceCents));

        var open = await TickAsync(true, rent, groceries);
        // Ticking again does nothing.
        open = await TickAsync(true, rent);
        Assert.Equal((520_00, 900_00, 2), (open.TickedCents, open.DifferenceCents, open.TickedCount));
        await ActAsync(open.Id, "finish", open.Version).AssertRefusedAsync(StatusCode.FailedPrecondition);

        open = await TickAsync(true, pay);
        Assert.Equal(0, open.DifferenceCents);
        await DoneAsync(open.Id, "finish", open.Version);

        var done = await ReadAsync();
        Assert.Null(done.Open);
        var statement = Assert.Single(done.Finished);
        Assert.Equal((1_420_00, 0, 3), (statement.ClosingCents, statement.DifferenceCents, statement.TransactionCount));
        // It is the account's recorded balance for the date, and agrees although one of that day is on the next statement.
        var value = Assert.Single((await home.GetAsync<ListValuesResponse>($"/prospera/v1/accounts/{account.Id}/values")).Values);
        Assert.Equal((1_420_00, 1_420_00, true), (value.AmountCents, value.CalculatedCents, value.Reconciled));
        Assert.Equal(Day(2026, 1, 31), (await home.ReadAsync(rent)).ReconciledOn);
        Assert.Null((await home.ReadAsync(late)).ReconciledOn);
        Assert.Equal(["reconciled", "reconcile_started"], (await home.ChangesAsync(account.Id)).Select(c => c.Action).Where(a => a.StartsWith("reconcile", StringComparison.Ordinal)));

        // The one left over is offered for the next.
        await StartAsync(2, 28, 1_395_00);
        var next = await ReadAsync();
        Assert.Equal(["Late that day"], next.Lines.Select(l => l.Description));
        Assert.Equal((1_420_00, -25_00), (next.Open.StartCents, next.Open.DifferenceCents));
        Assert.Equal(HintKind.TickExact, Assert.Single(next.Hints).Kind);
    }

    [Fact]
    public async Task A_reconciled_transaction_changed_or_deleted_leaves_the_statement_out_by_it()
    {
        await ReconcileJanuaryAsync();
        var category = await home.AddCategoryAsync();
        var row = await home.ReadAsync(groceries);

        await home.Client.CallAsync<Transaction>(HttpMethod.Patch, $"/prospera/v1/transactions/{row.Id}", new UpdateTransactionRequest { Version = row.Version, CategoryId = category.Id, Note = "Kept" });
        Assert.Equal(0, (await ReadAsync()).Finished[0].DifferenceCents);

        row = await home.ReadAsync(groceries);
        await home.Client.CallAsync<Transaction>(HttpMethod.Patch, $"/prospera/v1/transactions/{row.Id}", new UpdateTransactionRequest { Version = row.Version, AmountCents = -90_00 });
        // The statement is still 1,420.00 and the ticks now come to 1,410.00.
        Assert.Equal(10_00, (await ReadAsync()).Finished[0].DifferenceCents);
        var listed = (await home.GetAsync<ListReconcileAccountsResponse>("/prospera/v1/reconciliations")).Accounts.Single(a => a.AccountId == account.Id);
        Assert.Equal((Day(2026, 1, 31), 10_00, 1, 1), (listed.DisagreesOn, listed.DisagreesCents, listed.UnreconciledCount, listed.EarlierCount));

        using (var deleted = await home.DeleteRawAsync($"/prospera/v1/transactions/{rent.Id}")) Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        Assert.Equal(-390_00, (await ReadAsync()).Finished[0].DifferenceCents);
    }

    [Fact]
    public async Task A_change_by_someone_else_refuses_an_old_version()
    {
        var open = await StartAsync(1, 31, 1_420_00);
        await home.PostRawAsync($"/prospera/v1/accounts/{account.Id}/reconciliation", new StartReconciliationRequest { StatementDate = Day(2026, 1, 31) })
            .AssertRefusedAsync(StatusCode.FailedPrecondition);
        var seen = await TickAsync(true, rent, groceries, pay);
        await TickAsync(false, pay);
        await TickAsync(true, pay);

        await ActAsync(open.Id, "finish", seen.Version).AssertRefusedAsync(StatusCode.Aborted);
        await ActAsync(open.Id, "discard", seen.Version).AssertRefusedAsync(StatusCode.Aborted);
        await home.PutRawAsync($"/prospera/v1/reconciliations/{open.Id}", new UpdateReconciliationRequest { Version = seen.Version, StatementDate = Day(2026, 1, 31) })
            .AssertRefusedAsync(StatusCode.Aborted);
    }

    [Fact]
    public async Task The_latest_can_be_undone_and_its_value_cant_be_changed_until_then()
    {
        await home.RecordAsync(account, Day(2026, 1, 31), 7_00);
        var id = await ReconcileJanuaryAsync();
        await home.PutRawAsync($"/prospera/v1/accounts/{account.Id}/values", new RecordValueRequest { Date = Day(2026, 1, 31), AmountCents = 1 }).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.DeleteRawAsync($"/prospera/v1/accounts/{account.Id}/values?date.year=2026&date.month=1&date.day=31").AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.PostRawAsync($"/prospera/v1/accounts/{account.Id}/reconciliation", new StartReconciliationRequest { StatementDate = Day(2026, 1, 31) })
            .AssertRefusedAsync(StatusCode.InvalidArgument);

        await DoneAsync(id, "undo", (await ReadAsync()).Finished[0].Version);

        var back = await ReadAsync();
        Assert.Equal((id, 1_420_00, 3), (back.Open.Id, back.Open.ClosingCents, back.Open.TickedCount));
        Assert.Empty(back.Finished);
        Assert.Null((await home.ReadAsync(rent)).ReconciledOn);
        // What was recorded before finishing is back.
        Assert.Equal(7_00, Assert.Single((await home.GetAsync<ListValuesResponse>($"/prospera/v1/accounts/{account.Id}/values")).Values).AmountCents);

        await DoneAsync(id, "discard", back.Open.Version);
        Assert.Null((await ReadAsync()).Open);
    }

    [Fact]
    public async Task Undoing_an_import_says_how_many_are_reconciled_and_breaks_the_statement()
    {
        var content = ByteString.CopyFromUtf8("Date,Amount,Description\n10/02/2026,-30.00,From the file\n");
        var draft = await home.PostAsync<Import>("/prospera/v1/imports", new StartImportRequest { AccountId = account.Id, FileName = "bank.csv", Content = content });
        var import = await home.PostAsync<Import>($"/prospera/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest { Version = draft.Version });
        // 1,000 - 400 - 80 + 900 - 25 - 30 = 1,365.00.
        var open = await StartAsync(2, 28, 1_365_00);
        await home.PostAsync<TickTransactionsResponse>($"/prospera/v1/reconciliations/{open.Id}:tick", new TickTransactionsRequest { Ticked = true, All = true });
        await DoneAsync(open.Id, "finish", (await ReadAsync()).Open.Version);

        var listed = (await home.GetAsync<ListImportsResponse>($"/prospera/v1/imports?account_id={account.Id}")).Imports.Single();
        Assert.Equal(1, listed.ReconciledCount);
        await home.RemoveImportAsync(import);
        // Without it the ticks come to 1,395.00, 30.00 more than the statement.
        Assert.Equal(-30_00, (await ReadAsync()).Finished[0].DifferenceCents);
    }

    [Fact]
    public async Task Older_history_imported_later_goes_on_the_earliest_statement_and_it_still_agrees()
    {
        await ReconcileJanuaryAsync();
        var content = ByteString.CopyFromUtf8("Date,Amount,Description\n15/11/2025,-200.00,Old rent\n10/12/2025,50.00,Old refund\n");
        var draft = await home.PostAsync<Import>("/prospera/v1/imports", new StartImportRequest { AccountId = account.Id, FileName = "old.csv", Content = content });
        // 150.00 more than on 1 January, because the two rows take that much off by then.
        var import = await home.PostAsync<Import>($"/prospera/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest
        {
            Version = draft.Version, NewOpening = new OpeningBalance { Date = Day(2025, 11, 1), BalanceCents = 1_150_00 },
        });

        var statement = Assert.Single((await ReadAsync()).Finished);
        Assert.Equal((0, 5), (statement.DifferenceCents, statement.TransactionCount));
        // Undoing it puts the old opening back, so there is nothing to warn about.
        Assert.Equal(0, import.ReconciledCount);
        await StartAsync(2, 28, 1_395_00);
        Assert.Equal(["Late that day"], (await ReadAsync()).Lines.Select(l => l.Description));

        await home.RemoveImportAsync(import);

        statement = Assert.Single((await ReadAsync()).Finished);
        Assert.Equal((0, 3), (statement.DifferenceCents, statement.TransactionCount));
    }

    [Fact]
    public async Task One_moved_past_its_statement_date_can_go_on_the_next()
    {
        await ReconcileJanuaryAsync();
        var current = await home.ReadAsync(rent);
        await home.Client.CallAsync<Transaction>(HttpMethod.Patch, $"/prospera/v1/transactions/{rent.Id}", new UpdateTransactionRequest { Date = Day(2026, 2, 5), Version = current.Version });
        Assert.Equal(-400_00, (await ReadAsync()).Finished[0].DifferenceCents);
        Assert.Null((await home.ReadAsync(rent)).ReconciledOn);

        // 1,000 - 80 + 900 = 1,820.00 is January's now, and February takes the 400.00 and the 25.00 off it.
        await StartAsync(2, 28, 1_395_00);
        Assert.Equal(["Late that day", "Rent"], (await ReadAsync()).Lines.Select(l => l.Description));
        var open = await TickAsync(true, rent, late);
        Assert.Equal((0, 2), (open.DifferenceCents, open.TickedCount));
        await DoneAsync(open.Id, "finish", open.Version);
        Assert.Equal(Day(2026, 2, 28), (await home.ReadAsync(rent)).ReconciledOn);
    }

    [Fact]
    public async Task Adding_from_the_statement_ticks_it_once_however_often_it_is_sent()
    {
        var open = await StartAsync(1, 31, 1_390_00);
        var request = new AddToReconciliationRequest { TransactionId = Guid.NewGuid().ToString(), Date = Day(2026, 1, 31), AmountCents = -30_00, Description = "Bank fee" };
        Task<AddToReconciliationResponse> AddAsync() => home.PostAsync<AddToReconciliationResponse>($"/prospera/v1/reconciliations/{open.Id}:add", request);

        Assert.True((await AddAsync()).Ticked);
        Assert.True((await AddAsync()).Ticked);
        Assert.Equal((5, 1), ((await ReadAsync()).LineCount, (await ReadAsync()).Open.TickedCount));

        // Discarded in the meantime: a new one is refused and nothing is added.
        await DoneAsync(open.Id, "discard", (await ReadAsync()).Open.Version);
        request.TransactionId = Guid.NewGuid().ToString();
        await home.PostRawAsync($"/prospera/v1/reconciliations/{open.Id}:add", request).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await StartAsync(1, 31, 1_390_00);
        Assert.Equal(5, (await ReadAsync()).LineCount);
    }

    [Fact]
    public async Task Many_transactions_come_a_page_at_a_time_and_can_all_be_ticked()
    {
        for (var i = 0; i < 101; i++) await home.SpendAsync(account, Day(2026, 2, 1), -1_00, $"Coffee {i}");
        // 1,000 - 400 - 80 + 900 - 25 - 101 = 1,294.00.
        var open = await StartAsync(2, 28, 1_294_00);
        var first = await ReadAsync();
        var second = await ReadAsync(page: 2);
        Assert.Equal((105, 100, 5), (first.LineCount, first.Lines.Count, second.Lines.Count));

        await home.PostAsync<TickTransactionsResponse>($"/prospera/v1/reconciliations/{open.Id}:tick", new TickTransactionsRequest { Ticked = true, All = true });

        Assert.Equal((0, 105), ((await ReadAsync()).Open.DifferenceCents, (await ReadAsync()).Open.TickedCount));
    }

    [Fact]
    public async Task The_pages_reconcile_without_scripts()
    {
        using var browser = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var page = $"/prospera/accounts/{account.Id}/reconcile";
        async Task SendAsync(string action, params (string, string)[] fields)
        {
            using var response = await browser.SendFormAsync(page, action, fields);
            Assert.True(response.StatusCode == HttpStatusCode.Redirect, $"{action}: {(int)response.StatusCode} {Pages.Words(await response.ReadHtmlAsync())}");
        }

        await SendAsync($"{page}/start", ("statement_date", "2026-01-31"), ("closing_cents", "1,390.00"));
        foreach (var row in new[] { rent, groceries, pay, late }) await SendAsync($"{page}/tick/{row.Id}");
        // 1,395.00 is ticked, so 5.00 is missing: it is added from the page, and ticked.
        var words = Pages.Words(await browser.ReadPageAsync(page));
        Assert.True(words.Contains("The statement has $5.00 less than your ticks", StringComparison.Ordinal), words);
        await SendAsync($"{page}/add", ("description", "Bank fee"), ("direction", "out"), ("amount_cents", "5.00"), ("date", "2026-01-31"));
        var matching = Pages.Words(await browser.ReadPageAsync(page));
        Assert.Contains("It matches, with 5 transactions ticked", matching);
        await SendAsync($"{page}/finish");

        Assert.Contains("Reconciled to 31 Jan 2026", Pages.Words(await browser.ReadPageAsync(page)));
        Assert.Contains("Reconciled", Pages.Words(await browser.ReadPageAsync($"/prospera/accounts/{account.Id}")));
        Assert.Contains(account.Id, await browser.ReadPageAsync("/prospera/reconcile"));
    }
}
