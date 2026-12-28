using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Google.Protobuf;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>The import pages, used as a browser without scripts would.</summary>
public partial class ImportPageTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    private const string Header = "Date,Amount,Description,Balance\n";
    private const string February = Header + "03/02/2026,-20.00,Corner store,80.00\n04/02/2026,-5.00,Coffee,75.00\n04/02/2026,-5.00,Coffee,70.00\n";
    private const string TooLarge = "The file is larger than 5 MB.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<HttpClient> BrowserAsync() => fixture.PageClientAsync(ProsperaFixture.NewSubject());

    /// <summary>Sends the upload form, with its file.</summary>
    private static async Task<HttpResponseMessage> UploadAsync(HttpClient browser, Account? account, byte[] file, string name = "bank.csv")
    {
        using var token = Pages.FormRequest(await browser.ReadPageAsync("/prospera/import"), "/prospera/import/upload");
        var hidden = Uri.UnescapeDataString((await token.Content!.ReadAsStringAsync(Ct)).Split('=', 2)[1]);
        using var form = new MultipartFormDataContent
        {
            { new StringContent(hidden), "__RequestVerificationToken" },
            { new StringContent(account?.Id ?? ""), "account_id" },
            { new ByteArrayContent(file), "content", name },
        };
        return await browser.PostAsync("/prospera/import/upload", form, Ct);
    }

    /// <summary>Uploads a file and returns its page's address.</summary>
    private static async Task<string> DraftAsync(HttpClient browser, Account account, string text, string name = "bank.csv")
    {
        using var sent = await UploadAsync(browser, account, Encoding.UTF8.GetBytes(text), name);
        Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);
        return sent.Headers.Location!.OriginalString;
    }

    private static IEnumerable<string> Ticked(string html) => Tick().Matches(html).Where(t => t.Groups["ticked"].Success).Select(t => t.Groups["row"].Value);

    /// <summary>Sends the rows' form as a browser would: its ticks, less and plus some, to confirm or (with a page) to show the rows again.</summary>
    private static Task<HttpResponseMessage> SendRowsAsync(HttpClient browser, string html, int? go = null, int[]? untick = null, int[]? tick = null, params (string Name, string Value)[] fields)
    {
        static IEnumerable<string> Text(int[]? rows) => (rows ?? []).Select(r => r.ToString(CultureInfo.InvariantCulture));
        var action = ConfirmAction().Match(html).Groups["path"].Value;
        var rows = Ticked(html).Except(Text(untick)).Union(Text(tick)).Select(r => ("row", r));
        var request = Pages.FormRequest(html, action, [.. rows, .. fields, .. go is { } page ? new[] { ("go", page.ToString(CultureInfo.InvariantCulture)) } : []]);
        if (go is not null) request.RequestUri = new Uri(request.RequestUri!.OriginalString.Replace("/confirm", "/rows", StringComparison.Ordinal), UriKind.Relative);
        return browser.SendAsync(request, Ct);
    }

    private static string AddressOf(HttpResponseMessage sent)
    {
        Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);
        return sent.Headers.Location!.OriginalString;
    }

    [Theory]
    [InlineData("70.00", null, 70_00, "Transaction")] // the file's own
    [InlineData("", "1,070.00", 1070_00, "Transaction")] // it gives none, so it is asked for
    [InlineData("-930.00", null, -930_00, "CreditCard")] // owed, so a card is guessed
    [InlineData("-930.00", null, -930_00, "CreditCard", "Transaction")] // overdrawn, once it is said to be no card
    [InlineData("930.00", null, 930_00, "Transaction", "CreditCard")] // in credit, once it is said to be a card
    [InlineData("70.00", "50", 50_00, "Transaction")] // what the bank says instead
    public async Task A_new_account_from_a_file_ends_at_its_latest_balance(string latest, string? typed, long cents, string kind, string? chosen = null)
    {
        using var home = await CreateAsync(fixture);
        using var browser = await BrowserAsync();
        string At(decimal more) => latest.Length == 0 ? "" : (decimal.Parse(latest, CultureInfo.InvariantCulture) + more).ToString(CultureInfo.InvariantCulture);
        var file = $"{Header}04/02/2026,-5.00,Coffee,{At(0)}\n04/02/2026,-5.00,Coffee,{At(5)}\n03/02/2026,-20.00,Corner store,{At(10)}\n";
        using var sent = await UploadAsync(browser, null, Encoding.UTF8.GetBytes(file));
        var draft = AddressOf(sent);
        var form = await browser.ReadPageAsync($"{draft}/new-account");
        Assert.DoesNotContain("name=\"opening_balance_cents\"", form);
        var shown = Regex.Match(form, "<input(?=[^>]*name=\"latest_balance_cents\")[^>]*value=\"(?<value>[^\"]*)").Groups["value"].Value;
        Assert.Equal(latest.TrimStart('-'), shown); // never a minus beside "How much was owed"
        Assert.Matches($"<option value=\"{kind}\"[^>]* selected", form);

        var name = $"New {Guid.NewGuid():N}";
        using var added = await browser.SendAsync(Pages.FormRequest(form, $"{draft}/new-account", [("name", name), ("kind", chosen ?? kind), ("owners", home.Alex.Id), ("latest_balance_cents", typed ?? shown)]), Ct);
        Assert.Equal(draft, AddressOf(added));
        using var confirmed = await SendRowsAsync(browser, await browser.ReadPageAsync(draft));
        Assert.Equal(HttpStatusCode.Redirect, confirmed.StatusCode);

        var account = (await home.GetAsync<ListAccountsResponse>("/prospera/v1/accounts")).Accounts.Single(a => a.Name == name);
        Assert.Equal((cents, cents + 30_00, Day(2026, 2, 3)), (account.BalanceCents, account.OpeningBalanceCents, account.OpeningDate));
        Assert.Matches("the first day in <a[^>]*>bank.csv</a>", await browser.ReadPageAsync($"/prospera/accounts/{account.Id}"));
    }

    [Fact]
    public async Task A_balance_is_asked_for_when_a_row_cant_be_read()
    {
        using var browser = await BrowserAsync();
        // What is left joins up, from 80.00 owed to 50.00 owed. The bank's own went from nothing to nothing.
        using var sent = await UploadAsync(browser, null, Encoding.UTF8.GetBytes(Header + "01/12/2026,-50.00,A,-50.00\nnonsense,-30.00,B,-80.00\n03/12/2026,80.00,C,0.00\n"));

        var form = await browser.ReadPageAsync($"{AddressOf(sent)}/new-account");

        Assert.Contains("The file doesn’t settle its balance", form);
        Assert.Contains("1 row in the file can’t be read.", form);
        Assert.Contains("The file’s last transaction is C, $80.00 on 3 Dec 2026.", Pages.Words(form));
        Assert.DoesNotMatch("<input(?=[^>]*name=\"latest_balance_cents\")[^>]*value=\"[^\"]", form);
    }

    [Fact]
    public async Task Preview_shows_every_state_and_the_balance_difference()
    {
        using var home = await CreateAsync(fixture);
        using var browser = await BrowserAsync();
        var account = await home.AddAsync(opening: 100_00);
        await home.SpendAsync(account, Day(2026, 2, 3), -20_00, "corner  STORE");
        await home.SpendAsync(account, Day(2026, 2, 5), -5_00, "Typed in");

        var page = await DraftAsync(browser, account, February + "nonsense,1.00,secret text,\n");
        var html = await browser.ReadPageAsync(page);

        Assert.Contains("1 new. 1 already here, left out. 1 may be a repeat, left out unless you tick it. 1 can't be read.", html);
        Assert.Contains("Looks like “Typed in” on 5 Feb 2026", html);
        Assert.Contains("Line 5 of the file", html);
        Assert.Contains("Already in the account.", html);
        Assert.Contains("The date can't be read.", html);
        Assert.Contains("Balance is out by <span class=\"money\">$5.00</span>", html);
        // Only the new row is ticked, and only it and the possible duplicate have a tick.
        Assert.Equal(["2"], Ticked(html));
        Assert.Equal(2, Tick().Count(html));

        // The sums follow the ticks: with the possible duplicate, the file is right.
        var updated = AddressOf(await SendRowsAsync(browser, html, go: 1, tick: [1]));
        html = await browser.ReadPageAsync(updated);
        Assert.Contains("The balance matches the file", html);
        Assert.Contains("2 ticked rows", html);
        Assert.Equal(2, (await home.TransactionsAsync(account)).Count);

        Assert.Equal(page, AddressOf(await SendRowsAsync(browser, html)));
        html = await browser.ReadPageAsync(page);
        Assert.Contains("2 transactions saved", html);
        Assert.Contains($"href=\"/prospera/transactions?account_id={account.Id}&uncategorised=true\"", html);
        Assert.Equal(4, (await home.TransactionsAsync(account)).Count);
    }

    [Fact]
    public async Task A_large_file_keeps_its_ticks_across_pages()
    {
        using var home = await CreateAsync(fixture);
        using var browser = await BrowserAsync();
        var account = await home.AddAsync();
        await home.SpendAsync(account, Day(2026, 2, 10), -99_99, "Typed in");
        var file = new StringBuilder("Date,Amount,Description\n");
        // An amount each, so none looks like a transfer to or from another test's account.
        for (var i = 0; i < 4_999; i++) file.Append(CultureInfo.InvariantCulture, $"{1 + (i / 200):00}/01/2026,-{70_000 + i}.37,Shop {i}\n");
        file.Append("10/02/2026,-99.99,Looks the same\n");

        var page = await DraftAsync(browser, account, file.ToString());
        var first = await browser.ReadPageAsync(page);
        // What needs a decision comes first, and a page's form stays far below the 1,024 values a form may have.
        Assert.Contains("1 to 100 of 5,000", first);
        Assert.Equal(100, Tick().Count(first));
        Assert.StartsWith("4999", Tick().Matches(first)[0].Groups["row"].Value);

        var second = AddressOf(await SendRowsAsync(browser, first, go: 2, untick: [0], tick: [4999]));
        var html = await browser.ReadPageAsync(second);
        Assert.Contains("101 to 200 of 5,000", html);
        var back = AddressOf(await SendRowsAsync(browser, html, go: 1, untick: [150]));
        html = await browser.ReadPageAsync(back);
        Assert.Contains("4999", Ticked(html));
        Assert.DoesNotContain("0", Ticked(html));

        AddressOf(await SendRowsAsync(browser, html));

        var import = Assert.Single((await home.GetAsync<ListImportsResponse>($"/prospera/v1/imports?account_id={account.Id}")).Imports);
        Assert.Equal(new ImportResult { Saved = 4_998, LeftOut = 2 }, import.Result);
        Assert.Contains("New, left out by you", await browser.ReadPageAsync(page));

        // Until PostgreSQL has counted this many new rows, which it does by itself within minutes, finding transfers takes it
        // many seconds. The tests after this one share the database.
        await fixture.WithDatabaseAsync(db => db.Database.ExecuteSqlRawAsync("ANALYZE transactions", Ct));
    }

    [Fact]
    public async Task Confirming_twice_imports_once_and_shows_the_result()
    {
        using var home = await CreateAsync(fixture);
        using var browser = await BrowserAsync();
        var account = await home.AddAsync();
        var page = await DraftAsync(browser, account, February);
        var html = await browser.ReadPageAsync(page);

        var answers = await Task.WhenAll(SendRowsAsync(browser, html), SendRowsAsync(browser, html));
        using var late = await SendRowsAsync(browser, html);

        Assert.All([.. answers, late], a => Assert.Equal(page, AddressOf(a)));
        Assert.Contains("3 transactions saved", await browser.ReadPageAsync(page));
        Assert.Equal(3, (await home.TransactionsAsync(account)).Count);
    }

    [Fact]
    public async Task Nothing_ticked_is_refused()
    {
        using var home = await CreateAsync(fixture);
        using var browser = await BrowserAsync();
        var account = await home.AddAsync();
        var html = await browser.ReadPageAsync(await DraftAsync(browser, account, February));

        using var refused = await SendRowsAsync(browser, html, untick: [0, 1, 2]);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        html = await refused.ReadHtmlAsync();
        Assert.Contains("Nothing to import. Tick at least one row.", html);
        Assert.Empty(Ticked(html));
    }

    [Fact]
    public async Task Changing_the_columns_reads_the_file_again()
    {
        using var home = await CreateAsync(fixture);
        using var browser = await BrowserAsync();
        var account = await home.AddAsync();
        var page = await DraftAsync(browser, account, "When,What,In or out,Other\n03/02/2026,Corner store,-20.00,Left\n04/02/2026,Coffee,-5.00,Right\n");
        var before = await browser.ReadPageAsync(page);
        var withChoice = AddressOf(await SendRowsAsync(browser, before, go: 1, untick: [0]));
        (string, string)[] mapping =
        [
            ("mapping.date_column", "0"), ("mapping.date_format", "dd/MM/yyyy"), ("mapping.description_column", "3"), ("mapping.has_header", "true"), ("mapping.flip_signs", "true"),
        ];

        using var refused = await browser.SendFormAsync(page, page + "/mapping", mapping);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        var html = await refused.ReadHtmlAsync();
        Assert.Contains("Choose one amount column, or a debit and a credit column.", html);
        Assert.Contains("name=\"mapping.flip_signs\" value=\"true\" checked", html);
        Assert.Contains("Corner store · Coffee", html);

        Assert.Equal(page, AddressOf(await browser.SendFormAsync(page, page + "/mapping", [.. mapping, ("mapping.amount_column", "2")])));
        html = await browser.ReadPageAsync(page);
        Assert.Contains(">Left<small>3 Feb 2026", html);
        Assert.Contains("+$20.00", html);

        // Ticks were for the rows as they were: they aren't applied to others, and a page open since is refused.
        html = await browser.ReadPageAsync(withChoice);
        Assert.Contains("the rows are ticked afresh", html);
        Assert.Equal(["0", "1"], Ticked(html));
        Assert.Equal(HttpStatusCode.Conflict, (await SendRowsAsync(browser, before)).StatusCode);
    }

    [Fact]
    public async Task A_file_that_cannot_be_guessed_asks_for_its_columns()
    {
        using var home = await CreateAsync(fixture);
        using var browser = await BrowserAsync();
        var page = await DraftAsync(browser, await home.AddAsync(), "colour,shape\nred,round\n");

        var html = await browser.ReadPageAsync(page);

        Assert.Contains("What do the columns hold?", html);
        Assert.DoesNotContain("Import ticked rows", html);
        using var refused = await browser.SendFormAsync(page, page + "/mapping", ("mapping.date_format", "dd/MM/yyyy"));
        Assert.Contains("Choose a column.", await refused.ReadHtmlAsync());
    }

    [Fact]
    public async Task The_suggested_opening_is_only_used_when_ticked()
    {
        using var home = await CreateAsync(fixture);
        using var browser = await BrowserAsync();
        var account = await home.AddAsync(opening: 42);
        var page = await DraftAsync(browser, account, February);
        var html = await browser.ReadPageAsync(page);
        Assert.Contains("The file suggests it had <span class=\"money\">$100.00</span> at the start of 3 Feb 2026", html);
        Assert.Contains("name=\"set_opening\" value=\"true\" />", html);

        // Edited but not ticked: nothing is dropped silently.
        (string, string)[] edited = [("new_opening", "2026-02-02"), ("new_opening.balance_cents", "101.50")];
        using var refused = await SendRowsAsync(browser, html, fields: edited);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);

        // What was typed stays when the rows are shown again, and is kept out of the address.
        using var again = await SendRowsAsync(browser, html, go: 1, fields: [.. edited, ("set_opening", "true")]);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        html = await again.ReadHtmlAsync();
        Assert.Contains("value=\"101.50\"", html);
        Assert.Contains("name=\"set_opening\" value=\"true\" checked", html);

        AddressOf(await SendRowsAsync(browser, html, fields: [.. edited, ("set_opening", "true")]));
        account = await home.AccountAsync(account.Id);
        Assert.Equal((Day(2026, 2, 2), 101_50), (account.OpeningDate, account.OpeningBalanceCents));
    }

    [Fact]
    public async Task An_account_nobody_gave_an_opening_takes_the_files_and_shows_both_balances()
    {
        using var home = await CreateAsync(fixture);
        using var browser = await BrowserAsync();
        var account = await home.AddAsync();
        var page = await DraftAsync(browser, account, February);

        var html = await browser.ReadPageAsync(page);

        Assert.Contains("name=\"set_opening\" value=\"true\" checked", html);
        Assert.Contains("The balance matches the file", html);
        AddressOf(await SendRowsAsync(browser, html, fields: [("set_opening", "true"), ("new_opening", "2026-02-03"), ("new_opening.balance_cents", "100.00")]));
        account = await home.AccountAsync(account.Id);
        Assert.Equal((100_00, 70_00), (account.OpeningBalanceCents, account.BalanceCents));
    }

    [Fact]
    public async Task Rows_that_cannot_be_read_are_said_beside_a_balance_that_agrees()
    {
        using var home = await CreateAsync(fixture);
        using var browser = await BrowserAsync();
        var page = await DraftAsync(browser, await home.AddAsync(opening: 100_00), February + "nonsense,-7.00,Bus,63.00\n");

        var html = Pages.Words(await browser.ReadPageAsync(page));

        Assert.Contains("The balance matches the file", html);
        Assert.Contains("1 row couldn’t be read, so the file’s own last balance may differ.", html);
    }

    [Fact]
    public async Task Rows_before_the_opening_ask_for_an_earlier_one()
    {
        using var home = await CreateAsync(fixture);
        using var browser = await BrowserAsync();
        var request = home.NewAccount(opening: 500);
        request.OpeningDate = Day(2026, 2, 4);
        var account = await home.AddAsync(request);
        var page = await DraftAsync(browser, account, February);
        var html = await browser.ReadPageAsync(page);
        Assert.Contains("1 ticked row is before the account's opening date, 4 Feb 2026.", html);
        // Checked with the opening the file leads up to, which is filled in.
        Assert.Contains("The balance matches the file", html);

        using var unread = await SendRowsAsync(browser, html, fields: [("new_opening", ""), ("new_opening.balance_cents", "lots")]);
        html = await unread.ReadHtmlAsync();
        Assert.Contains("Enter the opening date.", html);
        Assert.Contains("value=\"lots\"", html);
        using var tooLate = await SendRowsAsync(browser, html, fields: [("new_opening", "2026-02-04"), ("new_opening.balance_cents", "100")]);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooLate.StatusCode);
        Assert.Contains("The opening date must not be after the earliest transaction.", await tooLate.ReadHtmlAsync());

        AddressOf(await SendRowsAsync(browser, html, fields: [("new_opening", "2026-02-03"), ("new_opening.balance_cents", "100")]));
        account = await home.AccountAsync(account.Id);
        Assert.Equal((Day(2026, 2, 3), 100_00, 70_00), (account.OpeningDate, account.OpeningBalanceCents, account.BalanceCents));
    }

    [Fact]
    public async Task Undo_says_how_many_categorised_rows_are_lost()
    {
        using var home = await CreateAsync(fixture);
        using var browser = await BrowserAsync();
        var account = await home.AddAsync();
        var category = await home.AddCategoryAsync();
        var page = await DraftAsync(browser, account, February);
        AddressOf(await SendRowsAsync(browser, await browser.ReadPageAsync(page)));
        var saved = await home.TransactionsAsync(account);
        await home.PostAsync<CategoriseTransactionsResponse>("/prospera/v1/transactions:categorise", new CategoriseTransactionsRequest { CategoryId = category.Id, Ids = { saved.Take(2).Select(t => t.Id) } });

        foreach (var from in new[] { "/prospera/import", page }) Assert.Contains($"href=\"{page}/undo\"", await browser.ReadPageAsync(from));
        using (var older = await browser.GetAsync(page + "?remove=true", Ct)) Assert.Equal(page + "/undo", AddressOf(older));
        var html = await browser.ReadPageAsync(page + "/undo");
        Assert.Contains("3 transactions will be removed", html);
        Assert.Contains("Of those, 2 have been sorted into categories", html);
        Assert.Equal(page, AddressOf(await browser.SendFormAsync(page, page + "/undo")));

        Assert.Empty(await home.TransactionsAsync(account));
        Assert.Contains("3 transactions removed", await browser.ReadPageAsync(page));
    }

    [Fact]
    public async Task A_file_alone_asks_which_account_and_can_make_one()
    {
        using var home = await CreateAsync(fixture);
        using var browser = await BrowserAsync();
        var account = await home.AddAsync();
        var sent = await UploadAsync(browser, null, Encoding.UTF8.GetBytes("Account Number,062-000 55667788\n" + February));
        var page = AddressOf(sent);

        var html = await browser.ReadPageAsync(page);
        Assert.Contains("Which account is this file from?", html);
        Assert.Contains($"value=\"{account.Id}\"", html);
        Assert.Contains("7788", html);
        Assert.DoesNotContain("55667788", html);
        Assert.DoesNotContain("667788", html);

        Assert.Equal(page, AddressOf(await browser.SendFormAsync(page, page + "/account", ("account_id", account.Id))));
        html = await browser.ReadPageAsync(page);
        Assert.Contains("Check before importing", html);
        Assert.Contains("You chose it.", html);
        Assert.Contains("Change account", html);
    }

    [Fact]
    public async Task A_refused_undo_says_why()
    {
        using var home = await CreateAsync(fixture);
        using var browser = await BrowserAsync();
        var account = await home.AddAsync(opening: 30_00); // which the file spends, so the account can close
        var page = await DraftAsync(browser, account, February);
        AddressOf(await SendRowsAsync(browser, await browser.ReadPageAsync(page)));
        await home.CloseAsync(await home.AccountAsync(account.Id));

        using var refused = await browser.SendFormAsync(page, page + "/undo");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("role=\"alert\"", await refused.ReadHtmlAsync());
        Assert.Equal(3, (await home.TransactionsAsync(account)).Count);
    }

    [Fact]
    public async Task A_dropped_draft_says_so()
    {
        using var home = await CreateAsync(fixture);
        using var browser = await BrowserAsync();
        var page = await DraftAsync(browser, await home.AddAsync(), February);
        var html = await browser.ReadPageAsync(page);

        Assert.Equal("/prospera/import", AddressOf(await browser.SendFormAsync(page, page + "/discard")));

        Assert.Equal(page, AddressOf(await SendRowsAsync(browser, html)));
        Assert.Contains("This file is no longer held", await browser.ReadPageAsync(page));
        Assert.DoesNotContain(page, await browser.ReadPageAsync("/prospera/import"));
        using var unknown = await browser.GetAsync($"/prospera/import/{Guid.NewGuid()}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task Files_that_cannot_be_uploaded_say_why()
    {
        using var home = await CreateAsync(fixture);
        using var browser = await BrowserAsync();
        var account = await home.AddAsync();

        await RefusedAsync([], "The file is empty.");
        await RefusedAsync([0x25, 0x50, 0x44, 0x46, 0x00, 0x01], "Use CSV, OFX or QIF.");
        await RefusedAsync(new byte[(5 * 1024 * 1024) + 1], TooLarge);
        using var none = await browser.SendFormAsync("/prospera/import", "/prospera/import/upload", ("account_id", account.Id));
        Assert.Contains("Choose a file.", await none.ReadHtmlAsync());

        // Past the request's own limit it isn't read as a form at all.
        var address = AddressOf(await UploadAsync(browser, account, new byte[42 * 1024 * 1024]));
        Assert.Contains("That is more than 40 MB.", await browser.ReadPageAsync(address));

        async Task RefusedAsync(byte[] file, string message)
        {
            using var refused = await UploadAsync(browser, account, file);
            var html = await refused.ReadHtmlAsync();
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
            Assert.Contains(message, html);
        }
    }

    [Fact]
    public async Task Text_from_a_file_is_shown_as_text()
    {
        using var home = await CreateAsync(fixture);
        using var browser = await BrowserAsync();
        var page = await DraftAsync(browser, await home.AddAsync(), Header + "03/02/2026,-20.00,<script>alert(1)</script>,\n04/02/2026,-5.00,=1+1,\n", "<b>.csv");

        var raw = await browser.GetStringAsync(page, Ct);

        Assert.DoesNotContain("<script>alert", raw);
        Assert.DoesNotContain("<b>", raw);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", raw);
        Assert.Contains("=1&#x2B;1", raw);
    }

    [Fact]
    public async Task Rows_that_share_a_line_have_ticks_of_their_own()
    {
        using var home = await CreateAsync(fixture);
        using var browser = await BrowserAsync();
        var account = await home.AddAsync();
        const string ofx = "OFXHEADER:100 <OFX><BANKMSGSRSV1><STMTTRNRS><STMTRS><BANKTRANLIST>"
            + "<STMTTRN><TRNTYPE>DEBIT<DTPOSTED>20260203<TRNAMT>-20.00<FITID>a1<NAME>Corner store</STMTTRN>"
            + "<STMTTRN><TRNTYPE>DEBIT<DTPOSTED>20260204<TRNAMT>-5.00<FITID>a2<NAME>Coffee</STMTTRN>"
            + "<STMTTRN><TRNTYPE>DEBIT<DTPOSTED>nonsense<TRNAMT>-1.00<FITID>a3<NAME>Bus</STMTTRN>"
            + "<STMTTRN><TRNTYPE>DEBIT<DTPOSTED>20260204<TRNAMT>-5.00<FITID>a2<NAME>Coffee</STMTTRN>"
            + "</BANKTRANLIST></STMTRS></STMTTRNRS></BANKMSGSRSV1></OFX>";
        var page = await DraftAsync(browser, account, ofx, "bank.ofx");

        var html = await browser.ReadPageAsync(page);
        Assert.Equal(2, Tick().Count(html));
        Assert.Contains("Transaction 3 of the file", html);
        Assert.Contains("The file has this transaction twice.", html);
        AddressOf(await SendRowsAsync(browser, html));

        Assert.Equal(2, (await home.TransactionsAsync(account)).Count);
    }

    [GeneratedRegex("""<input type="checkbox" name="row" value="(?<row>\d+)"(?<ticked> checked)?""")]
    private static partial Regex Tick();

    [GeneratedRegex("""action="(?<path>/prospera/import/[^"?]+/confirm)""")]
    private static partial Regex ConfirmAction();
}
