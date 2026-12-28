using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Foyer;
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
        var shown = (await api.GetImportPlanAsync(ct: Ct)).Accounts;
        // The page says itself that it is a new one when there is nothing else it could be.
        var said = Regex.Matches(await browser.ReadPageAsync(ImportsTogether.Address), "<input type=\"hidden\" name=\"(into_[^\"]*)\"").Select(m => m.Groups[1].Value).ToHashSet();
        var answers = shown.Where(ImportsTogether.Asks).SelectMany((account, i) =>
        {
            var key = ImportsTogether.Key(account);
            (string, string)[] always = [($"into_{key}", "new"), ($"name_{key}", $"Account {i + 1}"), ($"kind_{key}", "Transaction"), ($"owners_{key}", owner ?? home.Alex.Id)];
            // Only one with a single row leaves it open here, and that one's balance is 6.00.
            return account.OpeningKnown || !account.HasNumber || account.TransactionCount > 1 ? always : [.. always, ($"latest_{key}", "6.00")];
        });
        return [.. shown.SelectMany(a => a.Files).Select(f => ("files", f.Import.Id)), .. answers.Where(a => !said.Contains(a.Item1))];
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

        var planned = Assert.Single((await api.GetImportPlanAsync(ct: Ct)).Accounts);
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

        Assert.Equal(1, Assert.Single((await api.GetImportPlanAsync(ct: Ct)).Accounts).TransactionCount);
        await ImportAsync();

        var account = (await api.ListAccountsAsync(true, Ct)).Single(a => a.LastFour == "2223");
        Assert.Equal(5, (await home.TransactionsAsync(account)).Count);
        Assert.Equal(820_60, (await home.AccountAsync(account.Id)).BalanceCents);
        Assert.DoesNotContain(await api.ListImportsAsync(ct: Ct), i => i.State == ImportState.Draft);
    }

    // One file ends at noon, after the first coffee, and the other goes on with the second.
    private static string Noon => File("111122223", 100, Winter[0], Winter[1]);
    private static string Evening => File("111122223", 74.90m, Winter[2], Winter[3]);

    [Fact]
    public async Task The_same_purchase_twice_in_a_day_is_saved_twice_from_two_files_and_never_again()
    {
        await DropTogetherAsync(("noon.csv", Noon), ("evening.csv", Evening));
        Assert.Contains("“Coffee cart” −$5.00 looks like a repeat, but the bank’s balance counts it.", Pages.Words(await browser.ReadPageAsync(ImportsTogether.Address)));
        await ImportAsync();
        await HasBothAsync();

        await DropTogetherAsync(("noon again.csv", Noon), ("evening again.csv", Evening));
        await ImportAsync();
        await HasBothAsync();
        Assert.DoesNotContain(await api.ListImportsAsync(ct: Ct), i => i.State == ImportState.Draft);

        // Without the first file, the other's coffee stays.
        foreach (var name in new[] { "evening again.csv", "noon again.csv", "noon.csv" })
        {
            var id = (await api.ListImportsAsync(ct: Ct)).Single(i => i.FileName == name).Id;
            await api.UndoImportAsync(id, (await api.GetImportAsync(id, Ct)).PlanToken, ct: Ct);
        }

        var left = await home.TransactionsAsync(await OnlyAccountAsync());
        Assert.Equal([-5_00L, 812_40L], left.Select(t => t.AmountCents).Order());

        async Task HasBothAsync()
        {
            var account = await OnlyAccountAsync();
            Assert.Equal([-20_10L, -5_00L, -5_00L, 812_40L], (await home.TransactionsAsync(account)).Select(t => t.AmountCents).Order());
            Assert.Equal((100_00L, 882_30L), (account.OpeningBalanceCents, (await home.AccountAsync(account.Id)).BalanceCents));
        }
    }

    [Fact]
    public async Task The_second_of_two_the_same_is_asked_about_on_its_files_own_page()
    {
        await DropTogetherAsync(("noon.csv", Noon), ("other.csv", File("999988887", 5, ("03 Mar 26", 1, "Interest", ""))));
        await ImportAsync();
        using var one = await DropAsync(("evening.csv", Evening));

        var preview = await api.GetImportPreviewAsync(one.Headers.Location!.OriginalString.Split('/')[^1], Ct);
        var coffee = Assert.Single(preview.Rows, r => r.State == ImportRowState.PossibleDuplicate);
        Assert.Equal((ImportRepeats.Separate, -5_00L), (preview.Repeats, coffee.AmountCents));
        await api.ConfirmImportAsync(new() { Id = preview.Import.Id, Version = preview.Import.Version, PlanToken = preview.PlanToken, IncludeLines = { coffee.Line } }, Ct);

        var account = (await api.ListAccountsAsync(true, Ct)).Single(a => a.LastFour == "2223");
        Assert.Equal((4, 882_30L), ((await home.TransactionsAsync(account)).Count, (await home.AccountAsync(account.Id)).BalanceCents));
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
        Assert.Equal(2, (await api.GetImportPlanAsync(ct: Ct)).Accounts.Count);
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
        var accounts = (await api.GetImportPlanAsync(ct: Ct)).Accounts;
        var (known, unknown) = (accounts.Single(a => a.HasNumber), accounts.Single(a => !a.HasNumber));
        using (var silent = await browser.SendFormAsync(ImportsTogether.Address, Confirm, [.. (await AnswersAsync()).Where(f => f.Item1 != $"into_{ImportsTogether.Key(unknown)}")]))
        {
            Assert.Contains("Say which account this is.", await silent.ReadHtmlAsync());
        }

        await SendAsync(ImportsTogether.SameAs + ImportsTogether.Key(known));

        Assert.Equal(5, (await home.TransactionsAsync(await OnlyAccountAsync())).Count);
        var left = Assert.Single((await api.GetImportPlanAsync(ct: Ct)).Accounts);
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
        // Another that arrives since isn't part of it, but one that goes is.
        using (var another = await DropAsync(("late.csv", Second))) Assert.Equal(HttpStatusCode.Redirect, another.StatusCode);
        await api.DiscardImportAsync((await api.ListImportsAsync(ct: Ct)).Single(i => i.FileName == "b.csv").Id, Ct);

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
        var words = (await api.GetImportPlanAsync(ct: Ct)).BankCategories;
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

    private Task<GetImportPlanResponse> PlanAsync() => api.GetImportPlanAsync(ct: Ct);

    private static PrepareImportsRequest Prepare(GetImportPlanResponse plan, Func<ImportPlanAccount, NewImportAccount> account) => new()
    {
        ImportIds = { plan.Accounts.SelectMany(a => a.Files).Select(f => f.Import.Id) }, PlanToken = plan.PlanToken,
        Answers = { plan.Accounts.Where(ImportsTogether.Asks).Select(a => new ImportAccountAnswer { ImportId = ImportsTogether.Key(a), NewAccount = account(a) }) },
    };

    private NewImportAccount Mine(string name) => new() { Name = name, LatestBalanceCents = 6_00, Kind = AccountKind.Transaction, Owners = { new AccountOwner { PersonId = home.Alex.Id, BasisPoints = 10000 } } };

    private static string Interest => File("999988887", 5, ("03 Mar 26", 1, "Interest", ""));

    [Fact]
    public async Task One_answer_that_is_refused_leaves_nothing_behind()
    {
        await DropTogetherAsync(("a.csv", Whole), ("other.csv", Interest));
        var plan = await PlanAsync();

        await Assert.ThrowsAsync<ApiValidationException>(() => api.PrepareImportsAsync(Prepare(plan, a => a.FileAccount.LastFour == "2223" ? Mine("First") : Mine("")), Ct));
        var words = Prepare(plan, _ => Mine("First"));
        words.BankCategories.Add(new BankCategoryChoice { Name = "Groceries", CategoryId = Guid.NewGuid().ToString() });
        await Assert.ThrowsAsync<ApiValidationException>(() => api.PrepareImportsAsync(words, Ct));

        Assert.Empty(await api.ListAccountsAsync(true, Ct));
        Assert.Equal(plan.PlanToken, (await PlanAsync()).PlanToken);
    }

    [Fact]
    public async Task Files_confirmed_after_a_break_belong_to_the_same_batch()
    {
        await DropTogetherAsync(("a.csv", Whole), ("other.csv", Interest));
        // As if the connection went after the accounts were added.
        var prepared = await api.PrepareImportsAsync(Prepare(await PlanAsync(), a => Mine(a.FileAccount.LastFour)), Ct);
        Assert.Equal(2, prepared.Ready.Count);

        var done = await ImportAsync();

        Assert.Equal(2, (await api.ListAccountsAsync(true, Ct)).Count);
        Assert.Single((await api.ListImportsAsync(ct: Ct)).Select(i => i.BatchId).Distinct());
        using var sent = await browser.SendFormAsync(done + "/undo-all", done + "/undo-all");
        Assert.Empty(await api.ListAccountsAsync(true, Ct));
    }

    [Fact]
    public async Task An_account_someone_gave_a_place_in_the_budget_or_began_to_reconcile_stays()
    {
        await DropTogetherAsync(("a.csv", Whole), ("other.csv", Interest), ("third.csv", File("555566667", 5, ("03 Mar 26", 1, "Interest", ""))));
        var done = await ImportAsync();
        var accounts = await api.ListAccountsAsync(true, Ct);
        var (budgeted, reconciled) = (accounts.Single(a => a.LastFour == "2223"), accounts.Single(a => a.LastFour == "8887"));
        await api.SetBudgetAccountAsync(new() { AccountId = budgeted.Id, InBudget = false }, Ct);
        await fixture.WithDatabaseAsync(async db =>
        {
            db.Reconciliations.Add(new() { Id = Guid.NewGuid(), AccountId = Guid.Parse(reconciled.Id), StatementDate = Today });
            return await db.SaveChangesAsync(Ct);
        }, host);

        using var sent = await browser.SendFormAsync(done + "/undo-all", done + "/undo-all");

        Assert.Equal(new HashSet<string> { budgeted.Id, reconciled.Id }, (await api.ListAccountsAsync(true, Ct)).Select(a => a.Id).ToHashSet());
        Assert.Empty(await home.TransactionsAsync(budgeted));
    }

    [Fact]
    public async Task Removing_them_is_refused_whole_when_something_was_done_to_one_since_the_panel_opened()
    {
        await DropTogetherAsync(("a.csv", Whole), ("other.csv", Interest));
        var done = await ImportAsync();
        var panel = await browser.ReadPageAsync(done + "/undo-all");
        var account = (await api.ListAccountsAsync(true, Ct)).Single(a => a.LastFour == "2223");
        var row = (await home.TransactionsAsync(account))[0];
        await api.UpdateTransactionAsync(new() { Id = row.Id, Version = row.Version, Date = row.Date, Description = row.Description, AmountCents = row.AmountCents, Note = "Asked about" }, Ct);

        using var sent = await browser.SendAsync(Pages.FormRequest(panel, done + "/undo-all"), Ct);

        Assert.Equal(HttpStatusCode.Conflict, sent.StatusCode);
        Assert.Equal(5, (await home.TransactionsAsync(account)).Count);
        Assert.Contains("1 has a note", Pages.Words(await browser.ReadPageAsync(done + "/undo-all")));
    }

    [Fact]
    public async Task Another_persons_files_wait_until_they_are_ticked()
    {
        await DropTogetherAsync(("a.csv", Whole), ("theirs.csv", Interest));
        var theirs = (await api.ListImportsAsync(ct: Ct)).Single(i => i.FileName == "theirs.csv").Id;
        await fixture.WithDatabaseAsync(async db =>
        {
            var draft = db.Imports.Single(i => i.Id == Guid.Parse(theirs));
            draft.CreatedBy = Guid.Parse(home.Sam.Id);
            return await db.SaveChangesAsync(Ct);
        }, host);
        var page = await browser.ReadPageAsync(ImportsTogether.Address);
        Assert.Contains($"Uploaded by {home.Sam.DisplayName}.", Pages.Words(page));
        Assert.Matches($"""value="{theirs}" />""", page); // not ticked

        // Ticking it shows its figures first, and saves nothing.
        using var changed = await browser.SendAsync(Pages.FormRequest(page, Confirm, [.. await AnswersAsync(), ("files", theirs)]), Ct);
        Assert.Contains("these are the figures with the ones you chose", await changed.ReadHtmlAsync());
        Assert.Empty(await api.ListAccountsAsync(true, Ct));

        await ImportAsync();
        Assert.Equal("2223", (await OnlyAccountAsync()).LastFour);
        Assert.Equal((ImportState.Draft, ""), (await api.ListImportsAsync(ct: Ct)).Where(i => i.Id == theirs).Select(i => (i.State, i.BatchId)).Single());
    }

    [Fact]
    public async Task Twenty_files_arrive_in_one_drop()
    {
        await DropTogetherAsync([.. Enumerable.Range(0, 20).Select(i => ($"{i}.csv", Whole))]);
        Assert.Equal(20, Assert.Single((await PlanAsync()).Accounts).Files.Count);
    }

    [Fact]
    public async Task One_that_cannot_be_opened_any_more_waits_and_the_rest_go_on()
    {
        await DropTogetherAsync(("a.csv", Whole), ("lost.csv", Interest));
        await fixture.WithDatabaseAsync(async db =>
        {
            var lost = db.Imports.Single(i => i.FileName == "lost.csv");
            lost.Content = lost.Content![..^1];
            return await db.SaveChangesAsync(Ct);
        }, host);

        Assert.Contains("It can’t be opened any more. Drop it again.", await browser.ReadPageAsync(ImportsTogether.Address));
        await ImportAsync();
        await HasWinterOnceAsync();
    }

    [Fact]
    public async Task Files_whose_balances_leave_a_gap_wait_and_later_balances_stay()
    {
        await DropTogetherAsync(("late.csv", Second), ("late again.csv", Second));
        await ImportAsync();
        await DropTogetherAsync(("gap.csv", File("111122223", 10, Winter[..2])), ("gap again.csv", File("111122223", 10, Winter[..2])));

        Assert.All(Assert.Single((await PlanAsync()).Accounts).Files, f => Assert.Equal(ImportHold.Opening, f.Hold));
        Assert.Contains("every later balance would change by", await browser.ReadPageAsync(ImportsTogether.Address));
        Assert.Equal(820_60, (await OnlyAccountAsync()).BalanceCents);
    }

    [Fact]
    public async Task The_latest_balance_is_asked_for_and_the_opening_worked_back_from_it()
    {
        string plain = string.Join('\n', Whole.Split('\n').Select(l => l.Split(',') is { Length: 10 } c && c[6] != "Balance" ? string.Join(',', c[..6].Append("").Concat(c[7..])) : l));
        await DropTogetherAsync(("a.csv", plain), ("b.csv", plain));
        var page = await browser.ReadPageAsync(ImportsTogether.Address);
        Assert.Matches("Their last transaction is .+ on 10 Apr", Pages.Words(page));
        Assert.DoesNotContain("Opens", Pages.Words(page));

        await ImportAsync(($"latest_{ImportsTogether.Key(Assert.Single((await PlanAsync()).Accounts))}", "820.60"));

        await HasWinterOnceAsync();
        Assert.Equal(100_00, (await OnlyAccountAsync()).OpeningBalanceCents);
    }

    [Fact]
    public async Task A_transfer_the_bank_gave_a_category_is_still_linked_and_unlinking_puts_it_back()
    {
        var categories = await api.ListCategoriesAsync(ct: Ct);
        var groceries = categories.Single(c => c.Name == "Groceries").Id;
        static (string, string)[] Both(string month, decimal amount, decimal everyday, decimal savings) =>
        [
            ($"out {month}.csv", File("111122223", everyday, ($"03 {month} 26", -amount, "Transfer to savings 8887", "Groceries"), ($"04 {month} 26", -1, "Tea", ""))),
            ($"in {month}.csv", File("999988887", savings, ($"03 {month} 26", amount, "Transfer from everyday 2223", ""), ($"04 {month} 26", 2, "Interest", ""))),
        ];
        await DropTogetherAsync(Both("Feb", 30, 100, 5));
        await ImportAsync();
        async Task<Transaction> RowAsync(string account, long cents) => Assert.Single(await home.TransactionsAsync((await api.ListAccountsAsync(true, Ct)).Single(a => a.LastFour == account)), t => t.AmountCents == cents);
        // Someone linked one like it, which is what makes the next one certain.
        if ((await RowAsync("2223", -30_00)).TransferTransactionId.Length == 0) await api.LinkTransferAsync(new() { OutId = (await RowAsync("2223", -30_00)).Id, InId = (await RowAsync("8887", 30_00)).Id }, Ct);
        await api.SetBankCategoriesAsync(new() { Choices = { new BankCategoryChoice { Name = "Groceries", CategoryId = groceries } } }, Ct);
        await DropTogetherAsync(Both("Mar", 40, 69, 37));
        await ImportAsync();

        var row = await RowAsync("2223", -40_00);
        Assert.NotEqual("", row.TransferTransactionId);
        Assert.Equal("", row.CategoryId);
        await api.UnlinkTransferAsync(row.Id, Ct);
        Assert.Equal((groceries, true), ((await home.ReadAsync(row)).CategoryId, (await home.ReadAsync(row)).CategorisedByBank));
    }
}
