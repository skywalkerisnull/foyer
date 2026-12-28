using System.Net;
using Google.Protobuf;
using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;
using Date = Google.Type.Date;

namespace Prospera.IntegrationTests;

/// <summary>Removing imports whose transactions have been reconciled. The figures are invented.</summary>
public class ImportReconcileTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    private const string Header = "Date,Amount,Description\n";
    private static readonly string[] Orders = ["ABC", "ACB", "BAC", "BCA", "CAB", "CBA"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> EveryOrder => [.. Orders];

    private static async Task<Import> ImportAsync(Household home, Account account, string rows, string name, OpeningBalance? opening = null, int[]? include = null)
    {
        var draft = await home.PostAsync<Import>("/prospera/v1/imports", new StartImportRequest { AccountId = account.Id, FileName = name, Content = ByteString.CopyFromUtf8(Header + rows) });
        var preview = await home.GetAsync<ImportPreview>($"/prospera/v1/imports/{draft.Id}/preview");
        var request = new ConfirmImportRequest { Version = preview.Import.Version, PlanToken = preview.PlanToken, NewOpening = opening };
        request.IncludeLines.AddRange(include ?? []);
        return await home.PostAsync<Import>($"/prospera/v1/imports/{draft.Id}:confirm", request);
    }

    private static Task<AccountReconciliation> StatementsAsync(Household home, Account account) =>
        home.GetAsync<AccountReconciliation>($"/prospera/v1/accounts/{account.Id}/reconciliation");

    /// <summary>Finishes a statement with these descriptions ticked.</summary>
    private static async Task ReconcileAsync(Household home, Account account, Date date, long cents, params string[] ticked)
    {
        var open = await home.PostAsync<Reconciliation>($"/prospera/v1/accounts/{account.Id}/reconciliation", new StartReconciliationRequest { StatementDate = date, ClosingCents = cents });
        var rows = (await home.TransactionsAsync(account)).Where(t => ticked.Contains(t.Description)).Select(t => t.Id);
        await home.PostAsync<TickTransactionsResponse>($"/prospera/v1/reconciliations/{open.Id}:tick", new TickTransactionsRequest { Ticked = true, TransactionIds = { rows } });
        open = (await StatementsAsync(home, account)).Open;
        using var finished = await home.PostRawAsync($"/prospera/v1/reconciliations/{open.Id}:finish", new FinishReconciliationRequest { Version = open.Version });
        Assert.Equal(HttpStatusCode.OK, finished.StatusCode);
    }

    private static Task<GetImportResponse> ReadAsync(Household home, Import import) => home.GetAsync<GetImportResponse>($"/prospera/v1/imports/{import.Id}");

    private static Task<Import> RemoveAsync(Household home, Import import, string token = "") =>
        token.Length == 0 ? home.RemoveImportAsync(import) : home.PostAsync<Import>($"/prospera/v1/imports/{import.Id}:undo", new UndoImportRequest { PlanToken = token });

    private static async Task<Date[]> DisagreeingAsync(Household home, Account account) =>
        [.. (await StatementsAsync(home, account)).Finished.Where(s => s.DifferenceCents != 0).Select(s => s.StatementDate)];

    [Fact]
    public async Task Removal_counts_the_reconciled_rows_that_go_and_names_the_statements()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync(opening: 1_000_00);
        var one = await ImportAsync(home, account, "03/02/2026,-20.00,Grocer\n04/02/2026,-5.00,Coffee\n", "one.csv");
        await ImportAsync(home, account, "04/02/2026,-5.00,Coffee\n", "two.csv");
        await ReconcileAsync(home, account, Day(2026, 2, 28), 975_00, "Grocer", "Coffee");

        var keeping = (await ReadAsync(home, one)).Keeping;

        Assert.Equal((1, 1, 1), (keeping.Removed, keeping.Kept, keeping.Reconciled));
        Assert.Equal([Day(2026, 2, 28)], keeping.DisagreeingStatements);
        await RemoveAsync(home, one);
        Assert.Equal([Day(2026, 2, 28)], await DisagreeingAsync(home, account));
    }

    [Fact]
    public async Task The_tick_moves_to_the_copy_that_stays()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync(opening: 1_000_00);
        var one = await ImportAsync(home, account, "03/02/2026,-20.00,Grocer\n", "one.csv");
        await ImportAsync(home, account, "04/02/2026,-20.00,GROCER PTY\n", "two.csv", include: [2]);
        await ReconcileAsync(home, account, Day(2026, 2, 28), 980_00, "Grocer");

        var keeping = (await ReadAsync(home, one)).Keeping;

        Assert.Equal((1, 1, 1), (keeping.Removed, keeping.Reconciled, keeping.TicksMoved));
        Assert.Empty(keeping.DisagreeingStatements);
        await RemoveAsync(home, one);
        Assert.Empty(await DisagreeingAsync(home, account));
        Assert.Equal(Day(2026, 2, 28), Assert.Single(await home.TransactionsAsync(account)).ReconciledOn);
    }

    [Fact]
    public async Task A_tick_does_not_move_to_another_purchase_of_the_same_amount()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync(opening: 1_000_00);
        var one = await ImportAsync(home, account, "03/02/2026,-20.00,Subscription\n", "one.csv");
        await ImportAsync(home, account, "20/02/2026,-20.00,Something else\n", "two.csv");
        await ReconcileAsync(home, account, Day(2026, 2, 28), 980_00, "Subscription");

        var keeping = (await ReadAsync(home, one)).Keeping;

        Assert.Equal(0, keeping.TicksMoved);
        Assert.Equal([Day(2026, 2, 28)], keeping.DisagreeingStatements);
    }

    [Fact]
    public async Task A_kept_row_is_not_given_a_date_past_its_statement()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync(opening: 1_000_00);
        var pending = await ImportAsync(home, account, "27/02/2026,-20.00,PENDING Grocer\n", "pending.csv");
        await ImportAsync(home, account, "02/03/2026,-20.00,Grocer Pty\n", "posted.csv");
        await ReconcileAsync(home, account, Day(2026, 2, 28), 980_00, "PENDING Grocer");

        Assert.Empty((await ReadAsync(home, pending)).Keeping.DisagreeingStatements);
        await RemoveAsync(home, pending);

        var row = Assert.Single(await home.TransactionsAsync(account));
        Assert.Equal(("Grocer Pty", Day(2026, 2, 27), Day(2026, 2, 28)), (row.Description, row.Date, row.ReconciledOn));
        Assert.Empty(await DisagreeingAsync(home, account));
    }

    [Theory]
    [MemberData(nameof(EveryOrder))]
    public async Task Statements_agree_again_however_three_that_moved_the_opening_are_removed(string order)
    {
        using var home = await CreateAsync(fixture);
        var request = home.NewAccount(AccountKind.Transaction, 100_00);
        request.OpeningDate = Day(2026, 7, 1);
        var account = await home.AddAsync(request);
        await home.SpendAsync(account, Day(2026, 7, 5), -10_00, "July");
        await ReconcileAsync(home, account, Day(2026, 7, 31), 90_00, "July");
        var imports = new Dictionary<char, Import>
        {
            ['A'] = await ImportAsync(home, account, "01/05/2026,60.00,a\n", "a.csv", new() { Date = Day(2026, 4, 1), BalanceCents = 40_00 }),
            ['B'] = await ImportAsync(home, account, "01/02/2026,30.00,b\n", "b.csv", new() { Date = Day(2026, 1, 1), BalanceCents = 10_00 }),
            ['C'] = await ImportAsync(home, account, "01/11/2025,5.00,c\n", "c.csv", new() { Date = Day(2025, 10, 1), BalanceCents = 5_00 }),
        };
        Assert.Empty(await DisagreeingAsync(home, account));

        foreach (var name in order)
        {
            var keeping = (await ReadAsync(home, imports[name])).Keeping;
            var before = await DisagreeingAsync(home, account);
            await RemoveAsync(home, imports[name]);
            // What the page said would newly disagree is what does.
            Assert.Equal((await DisagreeingAsync(home, account)).Except(before), keeping.DisagreeingStatements);
        }

        var statement = Assert.Single((await StatementsAsync(home, account)).Finished);
        Assert.Equal((0, 1), (statement.DifferenceCents, statement.TransactionCount));
    }

    [Fact]
    public async Task Correcting_a_balance_says_first_how_many_statements_stop_agreeing()
    {
        using var home = await CreateAsync(fixture);
        using var browser = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var request = home.NewAccount(AccountKind.Transaction, 100_00);
        request.OpeningDate = Day(2026, 7, 1);
        var account = await home.AddAsync(request);
        await home.SpendAsync(account, Day(2026, 7, 5), -10_00, "July");
        var page = $"/prospera/accounts/{account.Id}/balance";
        Assert.DoesNotContain("finished reconciliation", await browser.ReadPageAsync(page));
        await ReconcileAsync(home, account, Day(2026, 7, 31), 90_00, "July");
        Assert.Contains("1 finished reconciliation agrees now", await browser.ReadPageAsync(page));

        using var saved = await browser.SendFormAsync(page, page, ("balance_cents", "70"));

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal([Day(2026, 7, 31)], await DisagreeingAsync(home, account));
        Assert.DoesNotContain("finished reconciliation", await browser.ReadPageAsync(page));
    }

    [Fact]
    public async Task A_tick_made_since_the_page_was_looked_at_refuses_the_removal()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync(opening: 1_000_00);
        var one = await ImportAsync(home, account, "03/02/2026,-20.00,Grocer\n", "one.csv");
        var seen = (await ReadAsync(home, one)).PlanToken;
        await ReconcileAsync(home, account, Day(2026, 2, 28), 980_00, "Grocer");

        using var refused = await home.PostRawAsync($"/prospera/v1/imports/{one.Id}:undo", new UndoImportRequest { PlanToken = seen });

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_removal_page_says_what_happens_to_statements(bool closed)
    {
        using var home = await CreateAsync(fixture);
        using var browser = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var account = await home.AddAsync(opening: 20_00);
        var one = await ImportAsync(home, account, "03/02/2026,-20.00,Grocer\n", "one.csv");
        await ReconcileAsync(home, account, Day(2026, 2, 28), 0, "Grocer");
        if (closed) await home.CloseAsync(await home.AccountAsync(account.Id));

        var words = WebUtility.HtmlDecode(Pages.Words(await browser.ReadPageAsync($"/prospera/import/{one.Id}/undo")));

        Assert.Contains("1 of the rows removed is reconciled", words);
        Assert.Contains("The statement of 28 Feb 2026 will no longer agree", words);
        Assert.Contains("come back unticked", words);
        Assert.Contains("undone and reconciled again", words);
        Assert.Equal(closed, words.Contains("must be reopened first", StringComparison.Ordinal));
    }
}
