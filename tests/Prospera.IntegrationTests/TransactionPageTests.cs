using System.Net;
using System.Text.RegularExpressions;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Transactions;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

[Collection(ProsperaCollection.Name)]
public partial class TransactionPageTests(ProsperaFixture fixture)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private static string PageOf(Account account) => $"/transactions?account_id={account.Id}";

    private Task<HttpClient> BrowserAsync() => fixture.PageClientAsync(ProsperaFixture.NewSubject());

    private static async Task<string> RefusedAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        return await response.ReadHtmlAsync();
    }

    [Fact]
    public async Task Description_html_is_escaped()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        await home.SpendAsync(account, Day(2026, 2, 1), -100, "<script>alert(1)</script>");
        await home.SpendAsync(account, Day(2026, 2, 1), -100, "=1+1");
        using var browser = await BrowserAsync();

        var raw = await browser.GetStringAsync(PageOf(account), Ct);

        Assert.DoesNotContain("<script>alert", raw);
        Assert.Contains("<span class=\"tx-desc\">&lt;script&gt;alert(1)&lt;/script&gt;</span>", raw);
        Assert.Contains("<span class=\"tx-desc\">=1+1</span>", WebUtility.HtmlDecode(raw));
    }

    [Fact]
    public async Task Filters_survive_paging_and_a_save()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        for (var i = 0; i < 51; i++) await home.SpendAsync(account, Day(2026, 2, 1 + (i % 28)), -100 - i, "Paged shop");
        await home.SpendAsync(account, Day(2026, 2, 1), -100, "Something else");
        using var browser = await BrowserAsync();
        var filters = $"{PageOf(account)}&from=2026-02-01&to=2026-02-28&text=paged";

        var first = await browser.ReadPageAsync(filters);
        var older = Older().Match(first).Groups[1].Value;
        var second = await browser.ReadPageAsync(older);

        Assert.Equal(50, RowId().Count(first));
        var last = Assert.Single(RowId().Matches(second)).Groups[1].Value;
        Assert.DoesNotContain(last, first);
        Assert.Contains($"account_id={account.Id}", older);
        Assert.Contains("text=paged", older);
        Assert.Contains("value=\"2026-02-28\"", second);

        using var saved = await browser.SendAsync(Pages.FormRequest(second, $"/transactions/{last}/categorise",
            ("category_id", (await home.AddCategoryAsync()).Id)), Ct);
        var back = saved.Headers.Location!.OriginalString;
        Assert.StartsWith(older, back);
        Assert.Contains($"offer={last}", back);
    }

    [Fact]
    public async Task A_filter_that_cannot_be_read_says_so()
    {
        using var home = await CreateAsync(fixture);
        await home.AddAsync();
        using var browser = await BrowserAsync();

        Assert.Contains("Enter a real date.", await browser.ReadPageAsync("/transactions?from=yesterday"));
        Assert.Contains("This is not a valid id.", await browser.ReadPageAsync("/transactions?account_id=x"));
    }

    [Theory]
    [InlineData("out", -4550)]
    [InlineData("in", 4550)]
    public async Task Adding_takes_a_positive_amount_and_a_direction(string direction, long cents)
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        using var browser = await BrowserAsync();

        using var added = await browser.SendFormAsync(PageOf(account), "/transactions/add", ("description", "Market"), ("direction", direction),
            ("amount_cents", "$45.50"), ("date", "2026-02-03"), ("account_id", account.Id), ("category_id", ""), ("note", "Cash"));

        Assert.StartsWith(PageOf(account), added.Headers.Location!.OriginalString);
        var row = Assert.Single(await home.TransactionsAsync(account));
        Assert.Equal((cents, "Market", "Cash", Day(2026, 2, 3)), (row.AmountCents, row.Description, row.Note, row.Date));
    }

    [Fact]
    public async Task Adding_shows_every_field_error_and_keeps_what_was_typed()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        using var browser = await BrowserAsync();

        using var refused = await browser.SendFormAsync(PageOf(account), "/transactions/add", ("description", ""), ("direction", "in"),
            ("amount_cents", "-5"), ("date", ""), ("account_id", account.Id), ("note", "typed note"));
        var html = await RefusedAsync(refused, HttpStatusCode.UnprocessableEntity);

        Assert.Contains("Enter an amount above zero, without a minus sign.", html);
        Assert.Contains("Enter a date.", html);
        Assert.Contains("Enter a description.", html);
        Assert.Contains("value=\"typed note\"", html);
        Assert.Matches("value=\"in\" checked", html);
        Assert.Empty(await home.TransactionsAsync(account));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task One_tap_gives_a_category_and_offers_a_rule(bool htmx)
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var category = await home.AddCategoryAsync();
        var row = await home.SpendAsync(account, Day(2026, 2, 1), -100, $"Zz{Letters()} store 123");
        await home.SpendAsync(account, Day(2026, 2, 2), -200, row.Description.Replace("123", "456", StringComparison.Ordinal));
        using var browser = await BrowserAsync();
        var post = Pages.FormRequest(await browser.ReadPageAsync(PageOf(account)), $"/transactions/{row.Id}/categorise", ("category_id", category.Id));
        if (htmx) post.Headers.Add("HX-Request", "true");

        using var saved = await browser.SendAsync(post, Ct);
        var html = htmx ? await saved.ReadHtmlAsync() : await browser.ReadPageAsync(saved.Headers.Location!.OriginalString);

        Assert.Equal(htmx ? HttpStatusCode.OK : HttpStatusCode.Redirect, saved.StatusCode);
        if (htmx)
        {
            Assert.DoesNotContain("<html", html);
            Assert.Single(RowId().Matches(html));
            Assert.Contains("hx-swap-oob=\"true\"", html);
        }

        Assert.Contains($"/transactions/{row.Id}/rule", html);
        Assert.Contains($"value=\"{RuleTextOf(row)}\"", html);
        Assert.Contains("is in 1 other transaction without a category", html);
        Assert.Equal(category.Id, (await home.ReadAsync(row)).CategoryId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_category_chosen_from_an_old_page_is_refused(bool htmx)
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var (one, two) = (await home.AddCategoryAsync(), await home.AddCategoryAsync());
        var row = await home.SpendAsync(account, Day(2026, 2, 1), -100);
        using var browser = await BrowserAsync();
        var old = await browser.ReadPageAsync(PageOf(account));
        using var first = await browser.SendAsync(Pages.FormRequest(old, $"/transactions/{row.Id}/categorise", ("category_id", one.Id)), Ct);
        var second = Pages.FormRequest(old, $"/transactions/{row.Id}/categorise", ("category_id", two.Id));
        if (htmx) second.Headers.Add("HX-Request", "true");

        using var stale = await browser.SendAsync(second, Ct);

        Assert.Contains("This changed since you opened it", await RefusedAsync(stale, HttpStatusCode.Conflict));
        Assert.Equal(htmx, stale.Headers.Contains("HX-Retarget"));
        Assert.Equal(one.Id, (await home.ReadAsync(row)).CategoryId);
    }

    [Fact]
    public async Task An_archived_category_is_not_offered_and_is_refused_in_the_row()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var category = await home.AddCategoryAsync();
        var row = await home.SpendAsync(account, Day(2026, 2, 1), -100);
        using var browser = await BrowserAsync();
        var old = await browser.ReadPageAsync(PageOf(account));
        Assert.Contains(category.Name, old);
        await home.PostAsync<Category>($"/v1/categories/{category.Id}:archive", new ArchiveCategoryRequest { Version = category.Version });

        Assert.DoesNotContain(category.Name, await browser.ReadPageAsync(PageOf(account)));
        using var refused = await browser.SendAsync(Pages.FormRequest(old, $"/transactions/{row.Id}/categorise", ("category_id", category.Id)), Ct);
        var html = await RefusedAsync(refused, HttpStatusCode.UnprocessableEntity);
        Assert.Contains("Choose a category that isn't archived.", html);
        Assert.Contains("<details class=\"tx-cat tx-cat--none\" open", html);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Many_ticked_rows_get_a_category_at_once(bool htmx)
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var category = await home.AddCategoryAsync();
        var rows = new[] { await home.SpendAsync(account, Day(2026, 2, 1), -100), await home.SpendAsync(account, Day(2026, 2, 2), -100), await home.SpendAsync(account, Day(2026, 2, 3), -100) };
        using var browser = await BrowserAsync();
        if (htmx) browser.DefaultRequestHeaders.Add("HX-Request", "true");

        // The ticks are outside the form, which they name by its id.
        var page = await browser.ReadPageAsync(PageOf(account));
        Assert.Matches("<form [^>]*action=\"/transactions/categorise[^>]* id=\"bulk\"", page);
        Assert.Equal(3, Regex.Count(page, "name=\"ids\"[^>]* form=\"bulk\""));
        Assert.DoesNotContain("@attributes", page);
        using var none = await browser.SendFormAsync(PageOf(account), "/transactions/categorise", ("category_id", category.Id));
        Assert.Contains("Tick at least one transaction.", await RefusedAsync(none, HttpStatusCode.UnprocessableEntity));
        using var unchosen = await browser.SendFormAsync(PageOf(account), "/transactions/categorise", ("ids", rows[0].Id), ("category_id", ""));
        var html = await RefusedAsync(unchosen, HttpStatusCode.UnprocessableEntity);
        Assert.Contains("Choose a category.", html);
        Assert.Single(Ticked().Matches(html));
        Assert.Equal(3, Ticked().Count(await browser.ReadPageAsync(PageOf(account) + "&tick=all")));

        using var saved = await browser.SendFormAsync(PageOf(account), "/transactions/categorise", ("ids", rows[0].Id), ("ids", rows[2].Id), ("category_id", category.Id));

        Assert.Equal(PageOf(account) + "&saved=2", saved.Headers.Location!.OriginalString);
        Assert.Contains("2 transactions were saved.", await browser.ReadPageAsync(PageOf(account) + "&saved=2"));
        Assert.Equal([category.Id, "", category.Id], (await home.TransactionsAsync(account)).Select(t => t.CategoryId));
    }

    [Fact]
    public async Task Editing_a_manual_transaction()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var row = await home.SpendAsync(account, Day(2026, 2, 1), -100);
        using var browser = await BrowserAsync();
        var (page, action) = ($"{PageOf(account)}&edit={row.Id}", $"/transactions/{row.Id}/edit");
        (string, string)[] Typed(string amount) => [("description", "Changed"), ("date", "2026-02-02"), ("direction", "in"), ("amount_cents", amount), ("category_id", ""), ("note", "New note")];
        var old = await browser.ReadPageAsync(page);

        using var wrong = await browser.SendAsync(Pages.FormRequest(old, action, Typed("lots")), Ct);
        var html = await RefusedAsync(wrong, HttpStatusCode.UnprocessableEntity);
        Assert.Contains("Enter an amount in dollars, such as 45.00.", html);
        Assert.Contains("value=\"lots\"", html);
        Assert.Contains("value=\"Changed\"", html);

        using var saved = await browser.SendAsync(Pages.FormRequest(old, action, Typed("2")), Ct);
        Assert.Equal(PageOf(account) + "&saved=1", saved.Headers.Location!.OriginalString);
        var now = await home.ReadAsync(row);
        Assert.Equal((200, "Changed", "New note", Day(2026, 2, 2)), (now.AmountCents, now.Description, now.Note, now.Date));

        using var stale = await browser.SendAsync(Pages.FormRequest(old, action, Typed("3")), Ct);
        await RefusedAsync(stale, HttpStatusCode.Conflict);

        using var deleted = await browser.SendFormAsync(page, $"/transactions/{row.Id}/delete");
        Assert.Equal(PageOf(account), deleted.Headers.Location!.OriginalString);
        using var twice = await browser.SendAsync(Pages.FormRequest(old, $"/transactions/{row.Id}/delete"), Ct);
        await RefusedAsync(twice, HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task An_imported_transaction_shows_its_fixed_fields_and_keeps_them()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var category = await home.AddCategoryAsync();
        await fixture.WithDatabaseAsync(db =>
        {
            db.Add(new TransactionEntity
            {
                Id = Guid.CreateVersion7(), AccountId = Guid.Parse(account.Id), Date = new(2026, 2, 1), AmountCents = -100,
                Description = "Bank text", MatchText = MatchText.From("Bank text"), Note = "", ImportId = Guid.CreateVersion7(), Occurrence = 1,
            });
            return db.SaveChangesAsync();
        });
        var row = Assert.Single(await home.TransactionsAsync(account));
        using var browser = await BrowserAsync();
        // Without the category filter's row in the list, its date finds it.
        var page = $"{PageOf(account)}&category_id={category.Id}&edit={row.Id}&day=2026-02-01";

        var html = await browser.ReadPageAsync(page);
        Assert.Contains("From a bank file, so its date, amount and description are fixed.", html);
        Assert.DoesNotContain($"transactions-{row.Id}-edit-amount_cents", html);
        Assert.DoesNotContain($"/transactions/{row.Id}/delete", html);
        using var saved = await browser.SendFormAsync(page, $"/transactions/{row.Id}/edit", ("category_id", category.Id), ("note", "Ours"));

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var now = await home.ReadAsync(row);
        Assert.Equal((-100, "Bank text", "Ours", category.Id), (now.AmountCents, now.Description, now.Note, now.CategoryId));
    }

    [Fact]
    public async Task A_rule_from_a_transaction_can_run_at_once()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var category = await home.AddCategoryAsync();
        var name = $"Zz{Letters()} store";
        var row = await home.SpendAsync(account, Day(2026, 2, 1), -100, name + " 1", category.Id);
        var other = await home.SpendAsync(account, Day(2026, 2, 2), -100, name + " 2");
        using var browser = await BrowserAsync();
        var (page, action) = ($"{PageOf(account)}&offer={row.Id}&day=2026-02-01", $"/transactions/{row.Id}/rule");

        using var refused = await browser.SendFormAsync(page, action, ("text", ""), ("account_id", account.Id));
        Assert.Contains("Enter the text to look for.", await RefusedAsync(refused, HttpStatusCode.UnprocessableEntity));
        using var added = await browser.SendFormAsync(page, action, ("text", name), ("account_id", account.Id), ("run", "true"));

        Assert.Matches("&ran=[1-9]", added.Headers.Location!.OriginalString);
        var now = await home.ReadAsync(other);
        Assert.Equal((category.Id, true), (now.CategoryId, now.CategorisedByRule));
        // The rule exists now, so it isn't offered again.
        Assert.DoesNotContain(action, await browser.ReadPageAsync(page));
    }

    /// <summary>A shop name of letters only, which no other test uses.</summary>
    private static string Letters() => string.Concat(Guid.NewGuid().ToString("N").Select(c => char.IsDigit(c) ? (char)('g' + (c - '0')) : c));

    private static string RuleTextOf(Transaction row) => Server.Categories.RuleText.Suggest(row.Description);

    [GeneratedRegex("""<li class="tx tx--ticks" id="tx-([^"]+)""")]
    private static partial Regex RowId();

    [GeneratedRegex("""href="([^"]+)"[^>]*>Older<""")]
    private static partial Regex Older();

    [GeneratedRegex("""name="ids"[^>]* checked""")]
    private static partial Regex Ticked();
}
