using System.Net;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Imports;
using Prospera.Server.Imports.Parsing;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>What a review of imports found: each of these once lost, doubled or gave away something.</summary>
public class ImportReviewTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    private const string Header = "Date,Amount,Description\n";
    private static readonly string[] Orders = ["ABC", "ACB", "BAC", "BCA", "CAB", "CBA"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> EveryOrder => [.. Orders];

    private static Task<Import> StartAsync(Household home, Account? account, string text, string name = "bank.csv") =>
        home.PostAsync<Import>("/prospera/v1/imports", new StartImportRequest { AccountId = account?.Id ?? "", FileName = name, Content = ByteString.CopyFromUtf8(text) });

    private static Task<ImportPreview> PreviewAsync(Household home, Import draft) => home.GetAsync<ImportPreview>($"/prospera/v1/imports/{draft.Id}/preview");

    private static async Task<Import> ImportAsync(Household home, Account account, string text, string name, OpeningBalance? opening = null)
    {
        var preview = await PreviewAsync(home, await StartAsync(home, account, text, name));
        return await home.PostAsync<Import>($"/prospera/v1/imports/{preview.Import.Id}:confirm",
            new ConfirmImportRequest { Version = preview.Import.Version, PlanToken = preview.PlanToken, NewOpening = opening });
    }

    private static Task<GetImportResponse> ReadAsync(Household home, Import import) => home.GetAsync<GetImportResponse>($"/prospera/v1/imports/{import.Id}");

    private static Task<Import> RemoveAsync(Household home, Import import, string token = "") =>
        token.Length == 0 ? home.RemoveImportAsync(import) : home.PostAsync<Import>($"/prospera/v1/imports/{import.Id}:undo", new UndoImportRequest { PlanToken = token });

    [Fact]
    public async Task The_pages_list_what_was_left_out_let_it_be_ticked_and_refuse_a_stale_removal()
    {
        using var home = await CreateAsync(fixture);
        using var browser = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var account = await home.AddAsync();
        var first = await ImportAsync(home, account, Header + "03/02/2026,-5.00,Cafe\n", "one.csv");
        var second = await ImportAsync(home, account, Header + "04/02/2026,-5.00,Cafe again\n", "two.csv");

        var words = Pages.Words(await browser.ReadPageAsync($"/prospera/import/{second.Id}"));
        Assert.Contains("1 row left out as a repeat", words);
        Assert.Contains("Taken for “Cafe”", WebUtility.HtmlDecode(words));

        var draft = await StartAsync(home, account, Header + "04/02/2026,-5.00,Cafe again\n", "three.csv");
        var page = $"/prospera/import/{draft.Id}";
        var html = await browser.ReadPageAsync(page);
        Assert.Contains("Left out before as a repeat", html);
        var row = System.Text.RegularExpressions.Regex.Match(html, "name=\"row\" value=\"(\\d+)\"");
        Assert.True(row.Success);

        var removal = await browser.ReadPageAsync($"/prospera/import/{first.Id}/undo");
        using var confirmed = await browser.SendAsync(Pages.FormRequest(html, page + "/confirm", ("row", row.Groups[1].Value)), Ct);
        Assert.Equal(HttpStatusCode.Redirect, confirmed.StatusCode);
        Assert.Equal(2, (await home.TransactionsAsync(account)).Count);

        var category = await home.AddCategoryAsync();
        var saved = await home.TransactionsAsync(account);
        await home.PostAsync<CategoriseTransactionsResponse>("/prospera/v1/transactions:categorise",
            new CategoriseTransactionsRequest { CategoryId = category.Id, Ids = { saved.Select(t => t.Id) } });
        using var stale = await browser.SendAsync(Pages.FormRequest(removal, $"/prospera/import/{first.Id}/undo"), Ct);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(2, (await home.TransactionsAsync(account)).Count);
    }

    [Fact]
    public async Task A_purchase_a_later_file_had_in_another_form_is_not_lost_with_the_first()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var pending = await ImportAsync(home, account, Header + "03/02/2026,-20.00,PENDING Grocer\n", "pending.csv");
        var posted = await ImportAsync(home, account, Header + "05/02/2026,-20.00,Invented Grocer Pty\n", "posted.csv");
        Assert.Equal(1, posted.Result.DuplicatesLeftOut);
        var left = Assert.Single((await ReadAsync(home, posted)).LeftOut);
        Assert.Equal(("Invented Grocer Pty", "PENDING Grocer"), (left.Description, left.Similar.Description));

        var keeping = (await ReadAsync(home, pending)).Keeping;
        Assert.Equal((0, 1, 1), (keeping.Removed, keeping.Kept, keeping.SharedWith.Single().SimilarCount));
        await RemoveAsync(home, pending);

        var row = Assert.Single(await home.TransactionsAsync(account));
        Assert.Equal(("Invented Grocer Pty", Day(2026, 2, 5)), (row.Description, row.Date));
    }

    [Fact]
    public async Task One_left_out_before_is_passed_over_but_can_still_be_ticked()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        await ImportAsync(home, account, Header + "03/02/2026,-5.00,Cafe\n", "one.csv");
        await ImportAsync(home, account, Header + "04/02/2026,-5.00,Cafe again\n", "two.csv");

        var preview = await PreviewAsync(home, await StartAsync(home, account, Header + "04/02/2026,-5.00,Cafe again\n", "three.csv"));
        var row = Assert.Single(preview.Rows);
        Assert.Equal((ImportRowState.AlreadyImported, true), (row.State, row.CanInclude));
        await home.PostAsync<Import>($"/prospera/v1/imports/{preview.Import.Id}:confirm",
            new ConfirmImportRequest { Version = preview.Import.Version, PlanToken = preview.PlanToken, IncludeLines = { row.Line } });

        Assert.Equal(2, (await home.TransactionsAsync(account)).Count);
    }

    // Opens on 1 July at $100. Each import needs an earlier opening than the one before.
    [Theory]
    [MemberData(nameof(EveryOrder))]
    public async Task Removing_three_that_each_moved_the_opening_ends_where_it_began(string order)
    {
        using var home = await CreateAsync(fixture);
        var request = home.NewAccount(opening: 100_00);
        request.OpeningDate = Day(2026, 7, 1);
        var account = await home.AddAsync(request);
        var made = new Dictionary<char, Import>
        {
            ['A'] = await ImportAsync(home, account, Header + "01/05/2026,60.00,May\n", "a.csv", new() { Date = Day(2026, 4, 1), BalanceCents = 40_00 }),
            ['B'] = await ImportAsync(home, account, Header + "01/02/2026,30.00,February\n", "b.csv", new() { Date = Day(2026, 1, 1), BalanceCents = 10_00 }),
            ['C'] = await ImportAsync(home, account, Header + "01/11/2025,5.00,November\n", "c.csv", new() { Date = Day(2025, 10, 1), BalanceCents = 5_00 }),
        };

        foreach (var each in order) await RemoveAsync(home, made[each]);

        var after = await home.AccountAsync(account.Id);
        Assert.Equal((Day(2026, 7, 1), 100_00, 100_00L), (after.OpeningDate, after.OpeningBalanceCents, after.BalanceCents));
    }

    [Fact]
    public async Task The_earlier_opening_goes_with_rows_that_pass_to_another_import()
    {
        using var home = await CreateAsync(fixture);
        var request = home.NewAccount(opening: 100_00);
        request.OpeningDate = Day(2026, 7, 1);
        var account = await home.AddAsync(request);
        const string rows = Header + "01/05/2026,60.00,May\n";
        var first = await ImportAsync(home, account, rows, "first.csv", new() { Date = Day(2026, 4, 1), BalanceCents = 40_00 });
        var second = await ImportAsync(home, account, rows, "second.csv");

        await RemoveAsync(home, first);
        await RemoveAsync(home, second);

        var after = await home.AccountAsync(account.Id);
        Assert.Equal((Day(2026, 7, 1), 100_00), (after.OpeningDate, after.OpeningBalanceCents));
    }

    [Fact]
    public async Task A_file_with_two_account_numbers_in_a_column_becomes_two_drafts()
    {
        using var home = await CreateAsync(fixture);
        var draft = await StartAsync(home, null,
            "Date,Amount,Description,Account Number\n03/02/2026,-1.00,One,10001111\n04/02/2026,-2.00,Two,10002222\n05/02/2026,-3.00,Three,10001111\n", "export 1111.csv");

        var both = (await home.GetAsync<ListImportsResponse>("/prospera/v1/imports")).Imports.Where(i => i.GroupId.Length > 0 && i.GroupId == draft.GroupId).ToList();

        Assert.Equal(["1111", "2222"], both.Select(i => i.FileAccount.LastFour).Order());
        Assert.Equal(2, (await PreviewAsync(home, draft)).Summary.RowCount);
        // The file is held once, and goes when no draft needs it.
        var group = Guid.Parse(draft.GroupId);
        Assert.Equal(0, await fixture.WithDatabaseAsync(db => db.Imports.CountAsync(i => i.GroupId == group && i.Content != null)));
        Assert.Equal(1, await fixture.WithDatabaseAsync(db => db.ImportFiles.CountAsync(f => f.Id == group)));
        foreach (var each in both) await home.PostAsync<DiscardImportResponse>($"/prospera/v1/imports/{each.Id}:discard", new DiscardImportRequest());
        Assert.Equal(0, await fixture.WithDatabaseAsync(db => db.ImportFiles.CountAsync(f => f.Id == group)));
    }

    [Fact]
    public async Task Removing_what_has_changed_since_it_was_looked_at_is_refused()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var category = await home.AddCategoryAsync();
        var done = await ImportAsync(home, account, Header + "03/02/2026,-20.00,Grocer\n", "one.csv");
        var seen = (await ReadAsync(home, done)).PlanToken;
        var row = Assert.Single(await home.TransactionsAsync(account));
        await home.PostAsync<CategoriseTransactionsResponse>("/prospera/v1/transactions:categorise", new CategoriseTransactionsRequest { Ids = { row.Id }, CategoryId = category.Id });

        await home.PostRawAsync($"/prospera/v1/imports/{done.Id}:undo", new UndoImportRequest { PlanToken = seen }).AssertRefusedAsync(StatusCode.Aborted);
        await RemoveAsync(home, done, (await ReadAsync(home, done)).PlanToken);

        Assert.Empty(await home.TransactionsAsync(account));
    }

    [Fact]
    public async Task A_refusal_names_no_account_and_no_digits()
    {
        using var home = await CreateAsync(fixture);
        var request = home.NewAccount();
        (request.Name, request.LastFour) = ("Secretive savings", "1111");
        var account = await home.AddAsync(request);
        var draft = await StartAsync(home, null, "Account Number,99992222\n" + Header + "03/02/2026,-20.00,Grocer\n");

        using var refused = await home.PutRawAsync($"/prospera/v1/imports/{draft.Id}/account", new SetImportAccountRequest { Version = draft.Version, AccountId = account.Id });
        var said = await refused.Content.ReadAsStringAsync(Ct);

        Assert.False(refused.IsSuccessStatusCode);
        Assert.DoesNotContain("Secretive", said);
        Assert.DoesNotContain("1111", said.WithoutIds());
        Assert.DoesNotContain("2222", said.WithoutIds());
    }

    [Fact]
    public async Task A_server_with_other_keys_deletes_nothing_it_cannot_read()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var draft = await StartAsync(home, null, "Account Number,77778888\n" + Header + "03/02/2026,-20.00,Grocer\n");
        var chosen = await home.PutAsync<ImportPreview>($"/prospera/v1/imports/{draft.Id}/account", new SetImportAccountRequest { Version = draft.Version, AccountId = account.Id });
        await home.PostAsync<Import>($"/prospera/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest { Version = chosen.Import.Version });
        var id = Guid.Parse(account.Id);

        await fixture.WithDatabaseAsync(async db =>
        {
            await new ImportSecrets(db, new EphemeralDataProtectionProvider()).PrintsAsync(FileAccount.Of("12341234", null, null, null, null), Ct);
            return 0;
        });

        Assert.Equal(1, await fixture.WithDatabaseAsync(db => db.AccountNumbers.CountAsync(n => n.AccountId == id)));
        Assert.Equal(account.Id, (await StartAsync(home, null, "Account Number,77778888\n" + Header + "04/02/2026,-1.00,Kiosk\n")).AccountId);
    }
}
