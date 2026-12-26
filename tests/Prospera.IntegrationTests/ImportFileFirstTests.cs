using System.Net;
using System.Text;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>Files uploaded without saying whose they are, and what is remembered of them. Every number is invented.</summary>
[Collection(ProsperaCollection.Name)]
public class ImportFileFirstTests(ProsperaFixture fixture)
{
    private const string Rows = "Date,Amount,Description\n03/02/2026,-20.00,Invented Grocer\n04/02/2026,-5.00,Invented Coffee\n";

    // Numbers are shared by the whole database, so each test has its own.
    private static string NewNumber() => "00" + Random.Shared.Next(1_000_000, 9_999_999);

    private static string Numbered(string number, string rows = Rows) => $"Account Number,062-000 {number}\n{rows}";

    private static Task<Import> UploadAsync(Household home, string text, string name = "bank.csv", Account? account = null) =>
        home.PostAsync<Import>("/v1/imports", new StartImportRequest { AccountId = account?.Id ?? "", FileName = name, Content = ByteString.CopyFromUtf8(text) });

    private static Task<ImportPreview> PreviewAsync(Household home, Import draft) => home.GetAsync<ImportPreview>($"/v1/imports/{draft.Id}/preview");

    private static Task<ImportPreview> ChooseAsync(Household home, Import draft, Account account, bool accept = false) =>
        home.PutAsync<ImportPreview>($"/v1/imports/{draft.Id}/account", new SetImportAccountRequest { Version = draft.Version, AccountId = account.Id, AcceptMismatch = accept });

    private static async Task<Import> ConfirmAsync(Household home, Import draft, params int[] include)
    {
        var preview = await PreviewAsync(home, draft);
        return await home.PostAsync<Import>($"/v1/imports/{draft.Id}:confirm",
            new ConfirmImportRequest { Version = preview.Import.Version, PlanToken = preview.PlanToken, IncludeLines = { include } });
    }

    private Task<Account> AccountEndingAsync(Household home, string lastFour, AccountKind kind = AccountKind.Transaction)
    {
        var request = home.NewAccount(kind);
        request.LastFour = lastFour;
        return home.AddAsync(request);
    }

    private static string Ofx(string account, params string[] transactions) =>
        "<OFX><BANKMSGSRSV1><STMTTRNRS><STMTRS><BANKACCTFROM><BANKID>062000<ACCTID>" + account + "<ACCTTYPE>CHECKING</BANKACCTFROM><BANKTRANLIST>"
        + string.Concat(transactions) + "</BANKTRANLIST></STMTRS></STMTTRNRS></BANKMSGSRSV1></OFX>";

    private static string Txn(string id, string date, string amount, string name) => $"<STMTTRN><DTPOSTED>{date}<TRNAMT>{amount}<FITID>{id}<NAME>{name}</STMTTRN>";

    [Fact]
    public async Task An_unknown_file_waits_to_be_told_and_is_certain_next_time()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync(opening: 100_00);
        var number = NewNumber();

        var draft = await UploadAsync(home, Numbered(number));
        var asked = await PreviewAsync(home, draft);

        Assert.Equal(("", ImportAccountMatch.Unspecified, number[^4..]), (draft.AccountId, draft.AccountMatch, draft.FileAccount.LastFour));
        Assert.Equal((0, 2, 2), (asked.Rows.Count, asked.Summary.RowCount, asked.Summary.FirstRows.Count));
        Assert.Contains(asked.Suggestions, s => s.AccountId == account.Id);
        await home.PostRawAsync($"/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest { Version = draft.Version }).AssertRefusedAsync(StatusCode.FailedPrecondition);

        // Nothing kept in the database holds the number.
        var id = Guid.Parse(draft.Id);
        var held = await fixture.WithDatabaseAsync(db => db.Imports.AsNoTracking().SingleAsync(i => i.Id == id));
        Assert.DoesNotContain(number, Encoding.Latin1.GetString(held.Content!));
        Assert.Equal(64, held.FileNumberPrint!.Length);
        Assert.DoesNotContain(number, held.FileNumberPrint);

        var chosen = await ChooseAsync(home, draft, account);
        Assert.Equal((ImportAccountMatch.Chosen, 2), (chosen.Import.AccountMatch, chosen.Counts.NewRows));
        await ConfirmAsync(home, chosen.Import);

        Assert.Equal(number[^4..], (await home.AccountAsync(account.Id)).LastFour);
        var again = await UploadAsync(home, Numbered(number));
        Assert.Equal((account.Id, ImportAccountMatch.Certain), (again.AccountId, again.AccountMatch));
    }

    [Fact]
    public async Task One_account_with_the_ending_looks_like_it_and_two_or_a_closed_one_are_asked_about()
    {
        using var home = await CreateAsync(fixture);
        var number = NewNumber();
        var account = await AccountEndingAsync(home, number[^4..]);

        var one = await UploadAsync(home, Numbered(number));
        Assert.Equal((account.Id, ImportAccountMatch.LooksLike), (one.AccountId, one.AccountMatch));

        var card = await AccountEndingAsync(home, number[^4..], AccountKind.Savings);
        Assert.Equal("", (await UploadAsync(home, Numbered(number))).AccountId);

        await home.CloseAsync(await home.AccountAsync(card.Id));
        await home.CloseAsync(await home.AccountAsync(account.Id));
        var closed = await UploadAsync(home, Numbered(number));
        Assert.Equal("", closed.AccountId);
        Assert.Contains("can't take a file", (await PreviewAsync(home, closed)).AccountNote);
    }

    [Fact]
    public async Task Choosing_an_account_the_file_disagrees_with_has_to_be_meant()
    {
        using var home = await CreateAsync(fixture);
        var account = await AccountEndingAsync(home, "1111");
        var draft = await UploadAsync(home, Numbered("00222233"));

        await home.PutRawAsync($"/v1/imports/{draft.Id}/account", new SetImportAccountRequest { Version = draft.Version, AccountId = account.Id })
            .AssertRefusedAsync(StatusCode.FailedPrecondition);
        var chosen = await ChooseAsync(home, draft, account, accept: true);
        Assert.Equal("", chosen.Mismatch);
        Assert.Equal(ImportState.Confirmed, (await ConfirmAsync(home, chosen.Import)).State);

        // Aimed at an account from its page, a file that disagrees says so before it can be confirmed.
        var aimed = await UploadAsync(home, Numbered("00333344"), account: account);
        var preview = await PreviewAsync(home, aimed);
        Assert.Contains("ends 3344", preview.Mismatch);
        await home.PostRawAsync($"/v1/imports/{aimed.Id}:confirm", new ConfirmImportRequest { Version = preview.Import.Version }).AssertRefusedAsync(StatusCode.FailedPrecondition);
    }

    [Fact]
    public async Task A_file_with_two_accounts_becomes_two_drafts_each_matched_on_its_own()
    {
        using var home = await CreateAsync(fixture);
        var (first, second) = (NewNumber(), NewNumber());
        var account = await AccountEndingAsync(home, first[^4..]);
        var other = second[^4..] == first[^4..] ? "00000001" : second;

        var draft = await UploadAsync(home, Ofx(first, Txn("a", "20260203", "-1.00", "One")) + Ofx(other, Txn("b", "20260204", "-2.00", "Two")), "both.ofx");

        var both = (await home.GetAsync<ListImportsResponse>("/v1/imports")).Imports.Where(i => i.GroupId == draft.GroupId).ToList();
        Assert.Equal(2, both.Count);
        Assert.Equal([account.Id, ""], both.OrderByDescending(i => i.AccountId.Length).Select(i => i.AccountId));
        var mine = await PreviewAsync(home, draft);
        Assert.Equal(-1_00, Assert.Single(mine.Rows).AmountCents);
    }

    [Fact]
    public async Task Removing_an_import_or_an_account_forgets_what_it_taught()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var number = NewNumber();
        var done = await ConfirmAsync(home, (await ChooseAsync(home, await UploadAsync(home, Numbered(number)), account)).Import);

        await home.PostAsync<Import>($"/v1/imports/{done.Id}:undo", new UndoImportRequest());

        Assert.Equal("", (await home.AccountAsync(account.Id)).LastFour);
        Assert.Equal("", (await UploadAsync(home, Numbered(number))).AccountId);

        var again = await ConfirmAsync(home, (await ChooseAsync(home, await UploadAsync(home, Numbered(number)), account)).Import);
        await home.PostAsync<Import>($"/v1/imports/{again.Id}:undo", new UndoImportRequest());
        using var deleted = await home.DeleteRawAsync($"/v1/accounts/{account.Id}");
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        var id = Guid.Parse(account.Id);
        Assert.False(await fixture.WithDatabaseAsync(db => db.AccountNumbers.AnyAsync(n => n.AccountId == id)));
    }

    [Fact]
    public async Task A_banks_file_after_a_spreadsheet_adds_nothing_and_gives_the_ids()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        await ConfirmAsync(home, await UploadAsync(home, Rows, account: account));
        var ofx = Ofx(NewNumber(), Txn("g1", "20260203", "-20.00", "Invented Grocer"), Txn("g2", "20260204", "-5.00", "Invented Coffee"));

        var draft = await UploadAsync(home, ofx, "bank.ofx", account);
        Assert.Equal((0, 2, 0), await CountsAsync(home, draft));
        var recognised = await ConfirmAsync(home, draft);

        var id = Guid.Parse(account.Id);
        Task<List<string?>> BankIdsAsync() => fixture.WithDatabaseAsync(db => db.Transactions.Where(t => t.AccountId == id).OrderBy(t => t.Date).Select(t => t.BankId).ToListAsync());
        Assert.Equal(["g1", "g2"], await BankIdsAsync());
        // And a spreadsheet again after that.
        Assert.Equal((0, 2, 0), await CountsAsync(home, await UploadAsync(home, Rows, account: account)));

        await home.PostAsync<Import>($"/v1/imports/{recognised.Id}:undo", new UndoImportRequest());
        Assert.Equal([null, null], await BankIdsAsync());
    }

    [Fact]
    public async Task A_possible_repeat_left_out_is_not_asked_about_again()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var typed = await home.SpendAsync(account, Day(2026, 2, 3), -20_00, "Typed in");
        var draft = await UploadAsync(home, Rows, account: account);
        Assert.Equal((1, 0, 1), await CountsAsync(home, draft));
        var done = await ConfirmAsync(home, draft);

        Assert.Equal((0, 2, 0), await CountsAsync(home, await UploadAsync(home, Rows, account: account)));

        await home.PostAsync<Import>($"/v1/imports/{done.Id}:undo", new UndoImportRequest());
        Assert.Equal((1, 0, 1), await CountsAsync(home, await UploadAsync(home, Rows, account: account)));

        await ConfirmAsync(home, await UploadAsync(home, Rows, account: account));
        using var deleted = await home.DeleteRawAsync($"/v1/transactions/{typed.Id}");
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        Assert.Equal((1, 1, 0), await CountsAsync(home, await UploadAsync(home, Rows, account: account)));
    }

    [Fact]
    public async Task One_ticked_as_different_is_saved_and_found_as_itself()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        await home.SpendAsync(account, Day(2026, 2, 3), -20_00, "Typed in");

        await ConfirmAsync(home, await UploadAsync(home, Rows, account: account), 2);

        Assert.Equal(3, (await home.TransactionsAsync(account)).Count);
        Assert.Equal((0, 2, 0), await CountsAsync(home, await UploadAsync(home, Rows, account: account)));
    }

    [Fact]
    public async Task Overlapping_files_confirmed_at_once_save_each_row_once()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var one = await UploadAsync(home, Rows, account: account);
        var other = await UploadAsync(home, Rows + "05/02/2026,-7.00,Invented Bakery\n", account: account);

        // Without a plan token: what each sees under the account's lock is what it saves.
        await Task.WhenAll(new[] { one, other }.Select(d => home.PostAsync<Import>($"/v1/imports/{d.Id}:confirm", new ConfirmImportRequest { Version = d.Version })));

        Assert.Equal(3, (await home.TransactionsAsync(account)).Count);
    }

    [Fact]
    public async Task A_confirm_is_refused_when_the_rows_changed_since_they_were_seen()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var draft = await UploadAsync(home, Rows, account: account);
        var seen = await PreviewAsync(home, draft);
        await ConfirmAsync(home, await UploadAsync(home, Rows, account: account));

        await home.PostRawAsync($"/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest { Version = seen.Import.Version, PlanToken = seen.PlanToken })
            .AssertRefusedAsync(StatusCode.Aborted);
    }

    [Fact]
    public async Task Most_rows_being_in_another_account_is_said()
    {
        using var home = await CreateAsync(fixture);
        var right = await home.AddAsync();
        // Words no other test has: the database is shared.
        var rows = Rows.Replace("Invented", "Elsewhere", StringComparison.Ordinal);
        await ConfirmAsync(home, await UploadAsync(home, rows, account: right));

        var preview = await PreviewAsync(home, await UploadAsync(home, rows, account: await home.AddAsync()));

        Assert.Equal((right.Id, 2), (preview.MostlyInAccountId, preview.MostlyInCount));
    }

    private static async Task<(int New, int Already, int Possible)> CountsAsync(Household home, Import draft)
    {
        var counts = (await PreviewAsync(home, draft)).Counts;
        return (counts.NewRows, counts.AlreadyImported, counts.PossibleDuplicates);
    }
}
