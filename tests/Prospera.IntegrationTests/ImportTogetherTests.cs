using System.Net;
using System.Text;
using Prospera.Contracts.V1;
using Prospera.Server.Web;

namespace Prospera.IntegrationTests;

/// <summary>Several files in one drop, from an empty Prospera, as a browser without scripts would send them. Every row is invented.</summary>
public sealed class ImportTogetherTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>, IAsyncLifetime
{
    private const string Header = "Date,Amount,Account Number,,Transaction Type,Transaction Details,Balance,Category,Merchant Name,Processed On\n";
    private const string Confirm = "/prospera/import/together/confirm";
    private static readonly DateOnly Today = new(2026, 6, 15);

    private ProsperaFactory host = null!;
    private Household home = null!;
    private HttpClient browser = null!;
    private ProsperaApiClient api = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var alex = ProsperaFixture.NewSubject();
        host = fixture.OnNewDatabase(Today);
        home = await Household.CreateAsync(fixture, host, alex);
        browser = await ProsperaFixture.PageClientAsync(host, alex);
        api = new ProsperaApiClient(home.Client);
    }

    public async ValueTask DisposeAsync()
    {
        browser.Dispose();
        home.Dispose();
        await host.DisposeAsync();
    }

    /// <summary>A file of one account, newest first as the bank has it, its balances worked out from what it opened with.</summary>
    private static string File(string number, decimal opening, params (string Day, decimal Amount, string Text, string Category)[] rows)
    {
        var lines = new List<string>();
        foreach (var (day, amount, text, category) in rows)
        {
            opening += amount;
            lines.Insert(0, FormattableString.Invariant($"{day},{amount:0.00},{number},,EFTPOS,{text},{opening:0.00},{category},,{day}\n"));
        }

        return Header + string.Concat(lines);
    }

    // Two coffees on one day are two; the rest is told apart by day.
    private static readonly (string, decimal, string, string)[] Winter =
    [
        ("03 Mar 26", -20.10m, "Corner store", "Groceries"), ("04 Mar 26", -5.00m, "Coffee cart", "Restaurants & takeaway"), ("04 Mar 26", -5.00m, "Coffee cart", "Restaurants & takeaway"),
        ("09 Apr 26", 812.40m, "Pay", "Income"), ("10 Apr 26", -61.70m, "Moved", "Internal transfers"),
    ];

    private static string First => File("111122223", 100, Winter[..4]);
    private static string Whole => File("111122223", 100, Winter);
    private static string Second => File("111122223", 69.90m, Winter[3..]);

    private async Task<HttpResponseMessage> DropAsync(params (string Name, string Text)[] files)
    {
        using var token = Pages.FormRequest(await browser.ReadPageAsync("/prospera/import"), "/prospera/import/upload");
        using var form = new MultipartFormDataContent { { new StringContent(Uri.UnescapeDataString((await token.Content!.ReadAsStringAsync(Ct)).Split('=', 2)[1])), "__RequestVerificationToken" } };
        foreach (var (name, text) in files) form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(text)), "content", name);
        return await browser.PostAsync("/prospera/import/upload", form, Ct);
    }

    private async Task DropTogetherAsync(params (string Name, string Text)[] files)
    {
        using var sent = await DropAsync(files);
        Assert.Equal(ImportsTogether.Address, sent.Headers.Location?.OriginalString);
    }

    /// <summary>The answers for every account the page asks about, each Alex's unless <paramref name="owner"/> says.</summary>
    private async Task<(string, string)[]> AnswersAsync(string? owner = null)
    {
        var asked = (await api.GetImportPlanAsync(Ct)).Accounts.Where(ImportsTogether.Asks).Select(ImportsTogether.Key);
        return [.. asked.SelectMany((key, i) => new[] { ($"into_{key}", "new"), ($"name_{key}", $"Account {i + 1}"), ($"kind_{key}", "Transaction"), ($"owners_{key}", owner ?? home.Alex.Id) })];
    }

    /// <summary>Imports everything on the page, and returns where it went.</summary>
    private async Task<string> ImportAsync(params (string, string)[] more)
    {
        using var sent = await browser.SendFormAsync(ImportsTogether.Address, Confirm, [.. await AnswersAsync(), .. more]);
        Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);
        return sent.Headers.Location!.OriginalString;
    }

    private async Task<Account> OnlyAccountAsync() => Assert.Single(await api.ListAccountsAsync(true, Ct));

    private async Task HasWinterOnceAsync()
    {
        var account = await OnlyAccountAsync();
        var saved = await home.TransactionsAsync(account);
        Assert.Equal(Winter.Select(w => (long)(w.Item2 * 100)).Order(), saved.Select(t => t.AmountCents).Order());
        Assert.Equal(820_60, (await home.AccountAsync(account.Id)).BalanceCents);
    }

    [Theory]
    [InlineData("the same file twice")]
    [InlineData("one file under two names")]
    [InlineData("overlapping")]
    public async Task What_two_files_of_one_drop_share_is_saved_once(string how)
    {
        (string, string)[] files = how switch
        {
            "the same file twice" => [("a.csv", Whole), ("a.csv", Whole)],
            "one file under two names" => [("a.csv", Whole), ("b.csv", Whole)],
            _ => [("late.csv", Second), ("early.csv", First)],
        };
        await DropTogetherAsync(files);

        var planned = Assert.Single((await api.GetImportPlanAsync(Ct)).Accounts);
        Assert.Equal((5, 812_40L, 91_80L, 820_60L, 0L), (planned.TransactionCount, planned.MoneyInCents, planned.MoneyOutCents, planned.EndingCents, planned.DifferenceCents));
        Assert.Equal(100_00, planned.Opening.BalanceCents);
        await ImportAsync();

        await HasWinterOnceAsync();
        Assert.Equal(100_00, (await OnlyAccountAsync()).OpeningBalanceCents);
    }

    [Theory]
    [InlineData("the same file")]
    [InlineData("another name")]
    [InlineData("overlapping")]
    public async Task What_a_later_drop_has_again_is_not_saved_again(string how)
    {
        await DropTogetherAsync(("a.csv", First), ("other.csv", File("999988887", 5, ("03 Mar 26", 1, "Interest", ""))));
        await ImportAsync();
        await DropTogetherAsync(how switch
        {
            "the same file" => [("a.csv", First), ("whole.csv", Whole)],
            "another name" => [("b.csv", First), ("whole.csv", Whole)],
            _ => [("late.csv", Second), ("early.csv", First)],
        });

        Assert.Equal(1, Assert.Single((await api.GetImportPlanAsync(Ct)).Accounts).TransactionCount);
        await ImportAsync();

        var account = (await api.ListAccountsAsync(true, Ct)).Single(a => a.LastFour == "2223");
        Assert.Equal(5, (await home.TransactionsAsync(account)).Count);
        Assert.Equal(820_60, (await home.AccountAsync(account.Id)).BalanceCents);
        Assert.DoesNotContain(await api.ListImportsAsync(ct: Ct), i => i.State == ImportState.Draft);
    }

    [Fact]
    public async Task An_earlier_file_dropped_later_moves_the_opening_back()
    {
        await DropTogetherAsync(("late.csv", Second), ("late again.csv", Second));
        await ImportAsync();
        await DropTogetherAsync(("early.csv", First), ("early again.csv", First));
        await ImportAsync();

        await HasWinterOnceAsync();
        Assert.Equal(100_00, (await OnlyAccountAsync()).OpeningBalanceCents);
    }

    [Fact]
    public async Task One_file_that_cannot_be_read_is_named_and_the_others_go_on()
    {
        using var sent = await DropAsync(("a.csv", Whole), ("holiday.csv", "%PDF\0\u0001"), ("empty.csv", ""), ("b.csv", File("999988887", 5, ("03 Mar 26", 1, "Interest", ""))));
        var html = await sent.ReadHtmlAsync();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, sent.StatusCode);
        Assert.Contains("2 files couldn't be read. holiday.csv: The file isn't a bank file Prospera can read. Use CSV, OFX or QIF. empty.csv: The file is empty. The other 2 files are ready to check.", Pages.Words(html));
        Assert.Contains($"data-drop-next href=\"{ImportsTogether.Address}\"", html);
        Assert.Equal(2, (await api.GetImportPlanAsync(Ct)).Accounts.Count);
    }

    [Fact]
    public async Task Too_many_files_are_refused_before_any_is_read()
    {
        using var sent = await DropAsync([.. Enumerable.Range(0, 21).Select(i => ($"{i}.csv", Whole))]);
        Assert.Contains("Choose up to 20 files at a time.", await sent.ReadHtmlAsync());
        Assert.Empty(await api.ListImportsAsync(ct: Ct));
    }

    [Fact]
    public async Task Whose_an_account_is_has_to_be_said_and_nothing_is_saved_until_then()
    {
        await DropTogetherAsync(("a.csv", Whole), ("b.csv", Whole));
        var page = await browser.ReadPageAsync(ImportsTogether.Address);
        Assert.DoesNotMatch("""name="owners_[^>]*checked""", page);
        Assert.Contains("Transaction account 2223", page, StringComparison.OrdinalIgnoreCase);

        using var refused = await browser.SendFormAsync(ImportsTogether.Address, Confirm, await AnswersAsync(owner: ""));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("Say whose Account 1 is.", await refused.ReadHtmlAsync());
        Assert.Empty(await api.ListAccountsAsync(true, Ct));

        using var joint = await browser.SendFormAsync(ImportsTogether.Address, Confirm, await AnswersAsync(owner: "equal"));
        Assert.Equal(HttpStatusCode.Redirect, joint.StatusCode);
        Assert.Equal([5000, 5000], (await OnlyAccountAsync()).Owners.Select(o => o.BasisPoints));
    }

    [Fact]
    public async Task A_file_that_says_no_account_is_asked_about_and_looked_at_again()
    {
        const string plain = "Date,Amount,Description,Balance\n12/04/2026,-9.00,Newsagent,811.60\n";
        await DropTogetherAsync(("a.csv", Whole), ("plain.csv", plain));
        var accounts = (await api.GetImportPlanAsync(Ct)).Accounts;
        var (known, unknown) = (accounts.Single(a => a.HasNumber), accounts.Single(a => !a.HasNumber));
        using (var silent = await browser.SendFormAsync(ImportsTogether.Address, Confirm, [.. (await AnswersAsync()).Where(f => f.Item1 != $"into_{ImportsTogether.Key(unknown)}")]))
        {
            Assert.Contains("Say which account this is.", await silent.ReadHtmlAsync());
        }

        await SendAsync(ImportsTogether.SameAs + ImportsTogether.Key(known));

        Assert.Equal(5, (await home.TransactionsAsync(await OnlyAccountAsync())).Count);
        var left = Assert.Single((await api.GetImportPlanAsync(Ct)).Accounts);
        Assert.Equal((1, 811_60L), (left.TransactionCount, left.EndingCents));
        await ImportAsync();
        Assert.Equal(811_60, (await home.AccountAsync((await OnlyAccountAsync()).Id)).BalanceCents);

        async Task SendAsync(string into)
        {
            var answers = (await AnswersAsync()).Select(f => f.Item1 == $"into_{ImportsTogether.Key(unknown)}" ? (f.Item1, into) : f);
            using var sent = await browser.SendFormAsync(ImportsTogether.Address, Confirm, [.. answers]);
            Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);
        }
    }

    [Fact]
    public async Task What_needs_a_person_stays_a_draft()
    {
        var odd = File("999988887", 5, ("03 Mar 26", 1, "Interest", "")) + "nonsense,1.00,999988887,,EFTPOS,Lost,,,,\n";
        await DropTogetherAsync(("a.csv", Whole), ("odd.csv", odd));
        Assert.Contains("1 row can’t be read.", await browser.ReadPageAsync(ImportsTogether.Address));

        var done = await browser.ReadPageAsync(await ImportAsync());

        Assert.Equal("odd.csv", Assert.Single(await api.ListImportsAsync(ct: Ct), i => i.State == ImportState.Draft).FileName);
        Assert.Contains("1 file still waits to be checked.", Pages.Words(done));
        await HasWinterOnceAsync();
    }

    [Fact]
    public async Task Figures_that_changed_since_the_page_was_opened_save_nothing()
    {
        await DropTogetherAsync(("a.csv", First), ("b.csv", First));
        var html = await browser.ReadPageAsync(ImportsTogether.Address);
        var answers = await AnswersAsync();
        using (var another = await DropAsync(("late.csv", Second))) Assert.Equal(HttpStatusCode.Redirect, another.StatusCode);

        using var sent = await browser.SendAsync(Pages.FormRequest(html, Confirm, answers), Ct);

        Assert.Equal(HttpStatusCode.Conflict, sent.StatusCode);
        Assert.Empty(await api.ListAccountsAsync(true, Ct));
    }

    [Fact]
    public async Task The_banks_words_sort_what_no_rule_does_and_are_remembered()
    {
        var categories = await api.ListCategoriesAsync(ct: Ct);
        string Id(string name) => categories.Single(c => c.Name == name).Id;
        await DropTogetherAsync(("a.csv", Whole), ("b.csv", Whole));
        var words = (await api.GetImportPlanAsync(Ct)).BankCategories;
        Assert.Equal(["Groceries", "Income", "Restaurants & takeaway"], words.Select(w => w.Name).Order(StringComparer.Ordinal));
        Assert.Equal((Id("Eating out"), BankCategoryAnswer.Offered, 2), words.Where(w => w.Name.StartsWith('R')).Select(w => (w.CategoryId, w.Answer, w.TransactionCount)).Single());
        Assert.Equal(BankCategoryAnswer.Unspecified, words.Single(w => w.Name == "Income").Answer);

        var chosen = words.Index().Select(w => ($"category_{w.Index}", w.Item.Name switch { "Income" => ImportsTogether.Unsorted, "Groceries" => Id("Groceries"), _ => Id("Eating out") }));
        await ImportAsync([.. chosen]);

        var saved = await home.TransactionsAsync(await OnlyAccountAsync());
        Assert.Equal(2, saved.Count(t => t.CategoryId == Id("Eating out") && t.CategorisedByBank));
        Assert.All(saved.Where(t => t.Description is "Pay" or "Moved"), t => Assert.Equal("", t.CategoryId));

        // A single file uses the answers too, and a rule goes before them.
        await api.CreateRuleAsync(new() { Text = "corner store", CategoryId = Id("Gifts") }, Ct);
        using var one = await DropAsync(("may.csv", File("111122223", 820.60m, ("02 May 26", -3, "Corner store", "Groceries"), ("03 May 26", -4, "Fruit stall", "groceries"))));
        var preview = await api.GetImportPreviewAsync(one.Headers.Location!.OriginalString.Split('/')[^1], Ct);
        Assert.Equal(BankCategoryAnswer.Chosen, Assert.Single(preview.BankCategories).Answer);
        await api.ConfirmImportAsync(new() { Id = preview.Import.Id, Version = preview.Import.Version }, Ct);
        saved = await home.TransactionsAsync(await OnlyAccountAsync());
        Assert.Equal((Id("Gifts"), true), saved.Where(t => t.AmountCents == -3_00).Select(t => (t.CategoryId, t.CategorisedByRule)).Single());
        Assert.Equal((Id("Groceries"), true), saved.Where(t => t.AmountCents == -4_00).Select(t => (t.CategoryId, t.CategorisedByBank)).Single());

        // Running the rules replaces the bank's word, though not a person's choice.
        Assert.Equal(1, await api.ApplyRulesAsync(Ct));
        saved = await home.TransactionsAsync(await OnlyAccountAsync());
        Assert.All(saved.Where(t => t.Description == "Corner store"), t => Assert.Equal(Id("Gifts"), t.CategoryId));
    }

    [Fact]
    public async Task All_of_them_are_removed_in_one_go_and_so_are_the_accounts_added_for_them()
    {
        await DropTogetherAsync(("early.csv", First), ("late.csv", Second), ("other.csv", File("999988887", 5, ("03 Mar 26", 1, "Interest", ""))));
        var done = await ImportAsync();
        var kept = (await api.ListAccountsAsync(true, Ct)).Single(a => a.LastFour == "8887");
        await home.SpendAsync(kept, Household.Day(2026, 5, 1), -1_00, "Added by hand");
        Assert.Contains("6 transactions will be removed.", Pages.Words(await browser.ReadPageAsync(done + "/undo-all")));

        using var sent = await browser.SendFormAsync(done + "/undo-all", done + "/undo-all");

        Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);
        Assert.Equal(kept.Id, (await OnlyAccountAsync()).Id);
        Assert.Equal("Added by hand", Assert.Single(await home.TransactionsAsync(kept)).Description);
    }

    [Fact]
    public async Task An_account_that_was_there_before_goes_back_to_how_it_was()
    {
        using (var one = await DropAsync(("late.csv", Second)))
        {
            var id = one.Headers.Location!.OriginalString.Split('/')[^1];
            var account = await home.AddAsync(home.NewAccount(opening: 69_90));
            var preview = await api.SetImportAccountAsync(new() { Id = id, Version = (await api.GetImportPreviewAsync(id, Ct)).Import.Version, AccountId = account.Id, AcceptMismatch = true }, Ct);
            await api.ConfirmImportAsync(new() { Id = id, Version = preview.Import.Version, NewOpening = preview.SuggestedOpening }, Ct);
        }

        var before = await OnlyAccountAsync();
        await DropTogetherAsync(("early.csv", First), ("whole.csv", Whole));
        var done = await ImportAsync();
        await HasWinterOnceAsync();

        using var sent = await browser.SendFormAsync(done + "/undo-all", done + "/undo-all");

        var after = await OnlyAccountAsync();
        Assert.Equal((before.OpeningBalanceCents, before.OpeningDate, before.BalanceCents), (after.OpeningBalanceCents, after.OpeningDate, after.BalanceCents));
        Assert.Equal(2, (await home.TransactionsAsync(after)).Count);
        Assert.Contains("Removed.", await browser.ReadPageAsync(done));
    }
}
