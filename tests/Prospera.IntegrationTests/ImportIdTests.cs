using System.Net;
using System.Text.RegularExpressions;
using Google.Protobuf;
using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>A bank id that turns up again on a row that says something else. The figures are invented.</summary>
[Collection(ProsperaCollection.Name)]
public partial class ImportIdTests(ProsperaFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Ofx(params (string Id, string Date, string Amount, string Name)[] rows) =>
        "OFXHEADER:100\nDATA:OFXSGML\n\n<OFX><BANKMSGSRSV1><STMTTRNRS><STMTRS><BANKTRANLIST>\n"
        + string.Concat(rows.Select(r => $"<STMTTRN><TRNTYPE>DEBIT<DTPOSTED>{r.Date}<TRNAMT>{r.Amount}<FITID>{r.Id}<NAME>{r.Name}</STMTTRN>\n"))
        + "</BANKTRANLIST></STMTRS></STMTTRNRS></BANKMSGSRSV1></OFX>\n";

    private static Task<Import> StartAsync(Household home, Account account, string text) => home.PostAsync<Import>(
        "/prospera/v1/imports", new StartImportRequest { AccountId = account.Id, FileName = "bank.ofx", Content = ByteString.CopyFromUtf8(text) });

    private static Task<ImportPreview> PreviewAsync(Household home, Import draft) => home.GetAsync<ImportPreview>($"/prospera/v1/imports/{draft.Id}/preview");

    private static async Task<Import> ImportAsync(Household home, Account account, string text)
    {
        var preview = await PreviewAsync(home, await StartAsync(home, account, text));
        return await home.PostAsync<Import>($"/prospera/v1/imports/{preview.Import.Id}:confirm",
            new ConfirmImportRequest { Version = preview.Import.Version, PlanToken = preview.PlanToken });
    }

    private static readonly string Pending = Ofx(("B", "20260201", "-50.00", "PENDING Grocer"));
    private static readonly string Posted = Ofx(("B", "20260210", "-52.00", "Invented Grocer"));

    [GeneratedRegex("""<input type="checkbox" name="row" value="\d+"(?<ticked> checked)?""")]
    private static partial Regex Box();

    [Fact]
    public async Task The_page_asks_about_it_with_both_amounts_and_dates_and_leaves_it_unticked()
    {
        using var home = await CreateAsync(fixture);
        using var browser = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var account = await home.AddAsync();
        await ImportAsync(home, account, Pending);
        var draft = await StartAsync(home, account, Posted);

        var row = Assert.Single((await PreviewAsync(home, draft)).Rows);
        Assert.Equal((ImportRowState.PossibleDuplicate, -50_00, true), (row.State, row.Similar.AmountCents, row.Similar.SameBankId));
        var html = await browser.ReadPageAsync($"/prospera/import/{draft.Id}");
        var words = WebUtility.HtmlDecode(Pages.Words(html));
        Assert.Contains("same id as “PENDING Grocer”", words);
        Assert.Contains("$50.00 on 1 Feb 2026", words);
        Assert.Contains("$52.00", words);
        Assert.Contains("10 Feb 2026", words);
        Assert.False(Assert.Single(Box().Matches(html)).Groups["ticked"].Success);
    }

    [Fact]
    public async Task Rows_of_a_file_whose_ids_start_again_are_ticked_and_not_questioned()
    {
        using var home = await CreateAsync(fixture);
        using var browser = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var account = await home.AddAsync();
        await ImportAsync(home, account, Ofx(("1", "20260102", "-1.00", "a"), ("2", "20260103", "-2.00", "b"), ("3", "20260104", "-3.00", "c")));
        var draft = await StartAsync(home, account, Ofx(("1", "20260202", "-4.00", "d"), ("2", "20260203", "-5.00", "e"), ("3", "20260204", "-6.00", "f")));

        Assert.All((await PreviewAsync(home, draft)).Rows, r => Assert.Equal((ImportRowState.New, null), (r.State, r.Similar)));
        var boxes = Box().Matches(await browser.ReadPageAsync($"/prospera/import/{draft.Id}"));
        Assert.Equal([true, true, true], boxes.Select(b => b.Groups["ticked"].Success));
        var preview = await PreviewAsync(home, draft);
        await home.PostAsync<Import>($"/prospera/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest { Version = preview.Import.Version, PlanToken = preview.PlanToken });
        Assert.Equal(6, (await home.TransactionsAsync(account)).Count);
    }

    [Fact]
    public async Task Removing_the_pending_one_leaves_what_was_posted_amount_and_all()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync(opening: 100_00);
        var pending = await ImportAsync(home, account, Pending);
        var posted = await ImportAsync(home, account, Posted);
        var left = Assert.Single((await home.GetAsync<GetImportResponse>($"/prospera/v1/imports/{posted.Id}")).LeftOut);
        Assert.Equal((-52_00, -50_00), (left.AmountCents, left.Similar.AmountCents));

        var keeping = (await home.GetAsync<GetImportResponse>($"/prospera/v1/imports/{pending.Id}")).Keeping;
        Assert.Equal((1, 1, 50_00, 48_00), (keeping.Kept, keeping.AmountsChanged, keeping.BalanceBeforeCents, keeping.BalanceAfterCents));
        await home.RemoveImportAsync(pending);

        var row = Assert.Single(await home.TransactionsAsync(account));
        Assert.Equal((-52_00, Day(2026, 2, 10), "Invented Grocer"), (row.AmountCents, row.Date, row.Description));
        Assert.Equal(48_00, (await home.AccountAsync(account.Id)).BalanceCents);
    }

    [Fact]
    public async Task A_split_row_kept_for_the_other_file_keeps_its_amount()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync(opening: 100_00);
        var pending = await ImportAsync(home, account, Pending);
        await ImportAsync(home, account, Posted);
        var category = await home.AddCategoryAsync();
        var row = Assert.Single(await home.TransactionsAsync(account));
        await home.PostAsync<Transaction>($"/prospera/v1/transactions/{row.Id}:split", new SplitTransactionRequest
        {
            Version = row.Version,
            Parts = { new SplitPart { CategoryId = category.Id, AmountCents = -30_00 }, new SplitPart { CategoryId = category.Id, AmountCents = -20_00 } },
        });

        var keeping = (await home.GetAsync<GetImportResponse>($"/prospera/v1/imports/{pending.Id}")).Keeping;
        Assert.Equal((0, 1, 50_00), (keeping.AmountsChanged, keeping.AmountsHeld, keeping.BalanceAfterCents));
        await home.RemoveImportAsync(pending);

        var after = Assert.Single(await home.TransactionsAsync(account));
        Assert.Equal((-50_00, Day(2026, 2, 10), "Invented Grocer"), (after.AmountCents, after.Date, after.Description));
    }

    [Fact]
    public async Task A_row_kept_that_takes_a_tick_keeps_its_amount_with_it()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var pending = await ImportAsync(home, account, Ofx(("B", "20260201", "-50.00", "PENDING Grocer"), ("C", "20260202", "-50.00", "Chemist")));
        await ImportAsync(home, account, Posted);
        var chemist = (await home.TransactionsAsync(account)).Single(t => t.Description == "Chemist");
        var open = await home.PostAsync<Reconciliation>($"/prospera/v1/accounts/{account.Id}/reconciliation",
            new StartReconciliationRequest { StatementDate = Day(2026, 2, 28), ClosingCents = -50_00 });
        await home.PostAsync<TickTransactionsResponse>($"/prospera/v1/reconciliations/{open.Id}:tick", new TickTransactionsRequest { Ticked = true, TransactionIds = { chemist.Id } });
        await home.PostAsync<Reconciliation>($"/prospera/v1/reconciliations/{open.Id}:finish", new FinishReconciliationRequest
        {
            Version = (await home.GetAsync<AccountReconciliation>($"/prospera/v1/accounts/{account.Id}/reconciliation")).Open.Version,
        });

        var keeping = (await home.GetAsync<GetImportResponse>($"/prospera/v1/imports/{pending.Id}")).Keeping;
        Assert.Equal((1, 0, 1), (keeping.TicksMoved, keeping.AmountsChanged, keeping.AmountsHeld));
        Assert.Empty(keeping.DisagreeingStatements);
    }
}
