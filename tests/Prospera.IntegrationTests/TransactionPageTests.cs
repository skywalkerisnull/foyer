using System.Net;
using System.Text.RegularExpressions;
using Prospera.Contracts.V1;
using Prospera.Server.Web;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

public partial class TransactionPageTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private static string PageOf(Account account) => $"/prospera/transactions?account_id={account.Id}";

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
        Assert.Matches("<a [^>]*class=\"tx-desc\"[^>]*>&lt;script&gt;alert\\(1\\)&lt;/script&gt;</a>", raw);
        Assert.Matches("<a [^>]*class=\"tx-desc\"[^>]*>=1\\+1</a>", WebUtility.HtmlDecode(raw));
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
        var more = Link("Show 50 more").Match(first).Groups[1].Value.Split('#')[0];
        var second = await browser.ReadPageAsync(more);

        Assert.Equal(50, RowId().Count(first));
        Assert.Equal(51, RowId().Count(second));
        var last = RowId().Matches(second)[^1].Groups[1].Value;
        Assert.DoesNotContain(last, first);
        Assert.Contains($"account_id={account.Id}", more);
        Assert.Contains("text=paged", more);
        Assert.Contains("28 Feb 2026", second);
        Assert.Contains("value=\"2026-02-28\"", await browser.ReadPageAsync("/prospera/transactions/filter" + more[more.IndexOf('?', StringComparison.Ordinal)..]));

        Assert.Contains("51 found, newest first", second);
        Assert.Contains("51 have no category", second);
        using var saved = await browser.SendAsync(Pages.FormRequest(await ChoicesAsync(browser, last, more), $"/prospera/transactions/{last}/categorise",
            ("category_id", (await home.AddCategoryAsync()).Id)), Ct);
        var back = saved.Headers.Location!.OriginalString;
        Assert.StartsWith(more, back);
        Assert.Contains($"offer={last}", back);
    }

    [Fact]
    public async Task The_longest_page_goes_on_to_older_ones_with_its_filters()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var rows = string.Concat(Enumerable.Range(0, 301).Select(i => $"{1 + (i % 28):00}/02/2026,-{i + 1}.00,Long shop\n"));
        var draft = await home.PostAsync<Import>("/prospera/v1/imports", new StartImportRequest { AccountId = account.Id, FileName = "long.csv", Content = Google.Protobuf.ByteString.CopyFromUtf8(rows) });
        await home.PostAsync<Import>($"/prospera/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest { Version = draft.Version });
        using var browser = await BrowserAsync();

        var most = await browser.ReadPageAsync($"{PageOf(account)}&text=long&show=300");
        var older = Link("Older").Match(most).Groups[1].Value;
        var last = Assert.Single(RowId().Matches(await browser.ReadPageAsync(older))).Groups[1].Value;

        Assert.Equal(300, RowId().Count(most));
        Assert.DoesNotContain(last, most);
        Assert.Contains($"account_id={account.Id}", older);
        Assert.Contains("text=long", older);
    }

    [Fact]
    public async Task A_filter_that_cannot_be_read_says_so()
    {
        using var home = await CreateAsync(fixture);
        await home.AddAsync();
        using var browser = await BrowserAsync();

        Assert.Contains("Enter a real date.", await browser.ReadPageAsync("/prospera/transactions?from=yesterday"));
        Assert.Contains("This is not a valid id.", await browser.ReadPageAsync("/prospera/transactions?account_id=x"));
    }

    [Theory]
    [InlineData("out", -4550)]
    [InlineData("in", 4550)]
    public async Task Adding_takes_a_positive_amount_and_a_direction(string direction, long cents)
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        using var browser = await BrowserAsync();

        using var added = await browser.SendFormAsync(PageOf(account), "/prospera/transactions/add", ("description", "Market"), ("direction", direction),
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

        using var refused = await browser.SendFormAsync(PageOf(account), "/prospera/transactions/add", ("description", ""), ("direction", "in"),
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
        var post = Pages.FormRequest(await ChoicesAsync(browser, row.Id, PageOf(account)), $"/prospera/transactions/{row.Id}/categorise", ("category_id", category.Id));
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

        var rule = $"/prospera/transactions/{row.Id}/rule";
        Assert.Contains(rule, html);
        if (htmx) Assert.Contains("(1 more like it)", html);
        html = await browser.ReadPageAsync(rule);
        Assert.Contains($"value=\"{RuleTextOf(row)}\"", html);
        Assert.Contains("is in 1 other transaction without a category", html);
        Assert.Equal(category.Id, (await home.ReadAsync(row)).CategoryId);
    }

    [Fact]
    public async Task A_new_category_in_the_edit_form_offers_a_rule()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var category = await home.AddCategoryAsync();
        var row = await home.SpendAsync(account, Day(2026, 2, 1), -100, $"Zz{Letters()} store 123");
        using var browser = await BrowserAsync();
        var (page, action) = (PageOf(account), $"/prospera/transactions/{row.Id}");

        using var chosen = await browser.SendFormAsync(page, action, ("category_id", category.Id));
        Assert.Contains($"offer={row.Id}", chosen.Headers.Location!.OriginalString);
        Assert.Contains($"/prospera/transactions/{row.Id}/rule", await browser.ReadPageAsync(chosen.Headers.Location.OriginalString));

        // Only a note changes, so there is nothing to offer.
        using var noted = await browser.SendFormAsync(page, action, ("category_id", category.Id), ("note", "Ours"));
        Assert.DoesNotContain("offer=", noted.Headers.Location!.OriginalString);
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
        var old = await ChoicesAsync(browser, row.Id, PageOf(account));
        using var first = await browser.SendAsync(Pages.FormRequest(old, $"/prospera/transactions/{row.Id}/categorise", ("category_id", one.Id)), Ct);
        var second = Pages.FormRequest(old, $"/prospera/transactions/{row.Id}/categorise", ("category_id", two.Id));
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
        var old = await ChoicesAsync(browser, row.Id, PageOf(account));
        Assert.Contains(category.Name, old);
        await home.PostAsync<Category>($"/prospera/v1/categories/{category.Id}:archive", new ArchiveCategoryRequest { Version = category.Version });

        Assert.DoesNotContain(category.Name, await ChoicesAsync(browser, row.Id, PageOf(account)));
        using var refused = await browser.SendAsync(Pages.FormRequest(old, $"/prospera/transactions/{row.Id}/categorise", ("category_id", category.Id)), Ct);
        var html = await RefusedAsync(refused, HttpStatusCode.UnprocessableEntity);
        Assert.Contains("Choose a category that isn't archived.", html);
        Assert.Contains("tx-cat--none", html);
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
        Assert.Matches("<form [^>]*action=\"/prospera/transactions/categorise[^>]* id=\"bulk\"", page);
        Assert.Equal(3, Regex.Count(page, "name=\"ids\"[^>]* form=\"bulk\""));
        Assert.DoesNotContain("@attributes", page);
        using var none = await browser.SendFormAsync(PageOf(account), "/prospera/transactions/categorise", ("category_id", category.Id));
        Assert.Contains("Tick at least one transaction.", await RefusedAsync(none, HttpStatusCode.UnprocessableEntity));
        using var unchosen = await browser.SendFormAsync(PageOf(account), "/prospera/transactions/categorise", ("ids", rows[0].Id), ("category_id", ""));
        var html = await RefusedAsync(unchosen, HttpStatusCode.UnprocessableEntity);
        Assert.Contains("Choose a category.", html);
        Assert.Single(Ticked().Matches(html));
        Assert.Equal(3, Ticked().Count(await browser.ReadPageAsync(PageOf(account) + "&tick=all")));

        using var saved = await browser.SendFormAsync(PageOf(account), "/prospera/transactions/categorise", ("ids", rows[0].Id), ("ids", rows[2].Id), ("category_id", category.Id));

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
        var (page, action) = (PageOf(account), $"/prospera/transactions/{row.Id}");
        (string, string)[] Typed(string amount) => [("description", "Changed"), ("date", "2026-02-02"), ("direction", "in"), ("amount_cents", amount), ("category_id", ""), ("note", "New note")];
        var old = await browser.ReadPageAsync(action + page[page.IndexOf('?', StringComparison.Ordinal)..]);
        var asked = await browser.ReadPageAsync($"{action}/delete?account_id={account.Id}");

        using var wrong = await browser.SendAsync(Pages.FormRequest(old, action, Typed("lots")), Ct);
        var html = await RefusedAsync(wrong, HttpStatusCode.UnprocessableEntity);
        Assert.Contains("Enter an amount in dollars, such as 45.00.", html);
        Assert.Contains("value=\"lots\"", html);
        Assert.Contains("value=\"Changed\"", html);

        using var saved = await browser.SendAsync(Pages.FormRequest(old, action, Typed("2")), Ct);
        Assert.Equal(PageOf(account) + "&saved=1", saved.Headers.Location!.OriginalString);
        var now = await home.ReadAsync(row);
        Assert.Equal((200, "Changed", "New note", Day(2026, 2, 2)), (now.AmountCents, now.Description, now.Note, now.Date));

        using var stale = await browser.SendAsync(Pages.FormRequest(Pages.InAnotherTab(old), action, Typed("3")), Ct);
        await RefusedAsync(stale, HttpStatusCode.Conflict);

        using var deleted = await browser.SendFormAsync(page, $"/prospera/transactions/{row.Id}/delete");
        Assert.Equal(PageOf(account), deleted.Headers.Location!.OriginalString);
        using var twice = await browser.SendAsync(Pages.FormRequest(asked, $"/prospera/transactions/{row.Id}/delete"), Ct);
        await RefusedAsync(twice, HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task An_imported_transaction_shows_its_fixed_fields_and_keeps_them()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var category = await home.AddCategoryAsync();
        var draft = await home.PostAsync<Import>("/prospera/v1/imports", new StartImportRequest
        {
            AccountId = account.Id, FileName = "bank.csv", Content = Google.Protobuf.ByteString.CopyFromUtf8("01/02/2026,-1.00,Bank text\n"),
        });
        await home.PostAsync<Import>($"/prospera/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest { Version = draft.Version });
        var row = Assert.Single(await home.TransactionsAsync(account));
        using var browser = await BrowserAsync();
        // The filter leaves it out of the list, and its panel opens all the same.
        var page = $"/prospera/transactions/{row.Id}?account_id={account.Id}&category_id={category.Id}";

        var html = await browser.ReadPageAsync(page);
        Assert.Contains("Its date, amount and description are the bank's, so they can't be changed.", html);
        Assert.DoesNotContain("name=\"amount_cents\"", html);
        Assert.DoesNotContain($"/prospera/transactions/{row.Id}/delete", html);
        using var saved = await browser.SendFormAsync(page, $"/prospera/transactions/{row.Id}", ("category_id", category.Id), ("note", "Ours"));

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
        var (page, action) = (PageOf(account), $"/prospera/transactions/{row.Id}/rule");

        using var refused = await browser.SendFormAsync(page, action, ("text", ""), ("account_id", account.Id));
        Assert.Contains("Enter the text to look for.", await RefusedAsync(refused, HttpStatusCode.UnprocessableEntity));
        using var added = await browser.SendFormAsync(page, action, ("text", name), ("account_id", account.Id), ("run", "true"));

        Assert.Matches("&ran=[1-9]", added.Headers.Location!.OriginalString);
        var now = await home.ReadAsync(other);
        Assert.Equal((category.Id, true), (now.CategoryId, now.CategorisedByRule));
        // The rule exists now, so it isn't offered again.
        Assert.DoesNotContain(action, await browser.ReadPageAsync($"{page}&offer={row.Id}"));
    }

    [Fact]
    public async Task The_categories_are_fetched_when_asked_for_and_the_panel_has_them_too()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var row = await home.SpendAsync(account, Day(2026, 2, 1), -100);
        using var browser = await BrowserAsync();
        var page = await browser.ReadPageAsync(PageOf(account));
        Assert.DoesNotContain($"/prospera/transactions/{row.Id}/categorise", page);
        Assert.Contains($"href=\"/prospera/transactions/{row.Id}?account_id={account.Id}\"", page);
        var choices = $"/prospera/transactions/{row.Id}/choices?account_id={account.Id}";
        Assert.Contains($"hx-get=\"{choices}\"", page);

        using var plain = await browser.GetAsync(choices, Ct);
        Assert.Equal($"/prospera/transactions/{row.Id}?account_id={account.Id}", plain.Headers.Location!.OriginalString);
        Assert.Contains("name=\"category_id\"", await browser.ReadPageAsync(plain.Headers.Location.OriginalString));
        var alone = await ChoicesAsync(browser, row.Id, PageOf(account));
        Assert.DoesNotContain("<html", alone);
        Assert.Contains($"action=\"/prospera/transactions/{row.Id}/categorise?account_id={account.Id}\"", alone);
        using var gone = await browser.GetAsync($"/prospera/transactions/{Guid.NewGuid()}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
    }

    [Theory]
    [InlineData("refund", "Refund of what?", MoneyBack.Refund)]
    [InlineData("rebate", "Rebate on what?", MoneyBack.Rebate)]
    public async Task Money_in_is_a_refund_or_a_rebate_in_two_steps_with_a_way_back(string which, string question, MoneyBack kind)
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var spending = await home.AddCategoryAsync();
        var (back, spent) = (await home.SpendAsync(account, Day(2026, 2, 1), 4_000), await home.SpendAsync(account, Day(2026, 2, 2), -100));
        using var browser = await BrowserAsync();
        var (list, own) = (PageOf(account), $"/prospera/transactions/{back.Id}");

        // First the income, and the two apart.
        var first = await ChoicesAsync(browser, back.Id, list);
        Assert.Contains(">Salary<", first);
        Assert.DoesNotContain(spending.Id, first);
        Assert.Contains($"hx-get=\"{own}/choices?account_id={account.Id}&back={which}\"", first);
        Assert.Contains($"href=\"{own}/{which}?account_id={account.Id}\"", first);
        Assert.DoesNotContain("back=", await ChoicesAsync(browser, spent.Id, list));

        // Then what it is of, and the way back.
        var second = await ChoicesAsync(browser, back.Id, $"{list}&back={which}");
        Assert.Contains(question, second);
        Assert.DoesNotContain(">Salary<", second);
        Assert.Contains($"hx-get=\"{own}/choices?account_id={account.Id}&back=no\"", second);
        Assert.Contains(">Salary<", await ChoicesAsync(browser, back.Id, $"{list}&back=no"));

        using var pressed = await browser.SendAsync(Pages.FormRequest(second, $"{own}/categorise", ("category_id", spending.Id)), Ct);
        Assert.Equal((spending.Id, kind), ((await home.ReadAsync(back)).CategoryId, (await home.ReadAsync(back)).MoneyBack));
        Assert.Contains($"{MoneyBackText.Name(kind)}, {spending.Name}", await browser.ReadPageAsync(list));
    }

    [Fact]
    public async Task What_a_rebate_is_on_is_a_page_of_its_own_without_scripts()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var spending = await home.AddCategoryAsync();
        var (back, spent) = (await home.SpendAsync(account, Day(2026, 2, 1), 4_000), await home.SpendAsync(account, Day(2026, 2, 2), -100));
        using var browser = await BrowserAsync();
        var (query, own) = ($"?account_id={account.Id}", $"/prospera/transactions/{back.Id}");

        var page = await browser.ReadPageAsync($"{own}/rebate{query}");
        Assert.Contains("Rebate on what?", page);
        using var saved = await browser.SendAsync(Pages.FormRequest(page, $"{own}/rebate", ("category_id", spending.Id)), Ct);
        Assert.StartsWith(PageOf(account), saved.Headers.Location!.OriginalString);
        Assert.Equal((spending.Id, MoneyBack.Rebate), ((await home.ReadAsync(back)).CategoryId, (await home.ReadAsync(back)).MoneyBack));

        // An older page doesn't choose over it.
        using var stale = await browser.SendAsync(Pages.FormRequest(page, $"{own}/rebate", ("category_id", spending.Id)), Ct);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        // The payment's own panel says which it is, and changes it.
        var panel = await browser.ReadPageAsync(own + query);
        Assert.Matches("<option value=\"rebate\" selected", panel);
        using var changed = await browser.SendAsync(Pages.FormRequest(panel, own, ("money_back", "refund")), Ct);
        Assert.Equal(HttpStatusCode.Redirect, changed.StatusCode);
        Assert.Equal(MoneyBack.Refund, (await home.ReadAsync(back)).MoneyBack);

        // Money out is neither.
        Assert.Contains("Only money that came in", await browser.ReadPageAsync($"/prospera/transactions/{spent.Id}/refund"));
        Assert.DoesNotContain("name=\"money_back\"", await browser.ReadPageAsync($"/prospera/transactions/{spent.Id}"));
    }

    [Fact]
    public async Task A_rule_made_from_a_rebate_says_it_is_one()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var spending = await home.AddCategoryAsync();
        var text = Guid.NewGuid().ToString("N");
        var back = await home.SpendAsync(account, Day(2026, 2, 1), 4_000, text);
        // The same words on money out aren't what the rule is for.
        var (alike, paid) = (await home.SpendAsync(account, Day(2026, 2, 2), 2_000, text), await home.SpendAsync(account, Day(2026, 2, 3), -9_000, text));
        await home.Client.CallAsync<Transaction>(HttpMethod.Patch, $"/prospera/v1/transactions/{back.Id}", new UpdateTransactionRequest { Version = back.Version, CategoryId = spending.Id, MoneyBack = MoneyBack.Rebate });
        using var browser = await BrowserAsync();

        var page = await browser.ReadPageAsync($"/prospera/transactions/{back.Id}/rule?account_id={account.Id}");
        Assert.Contains($"{spending.Name}, a rebate.", page);
        Assert.Contains("is in 1 other transaction without a category", page);
        using var added = await browser.SendAsync(Pages.FormRequest(page, $"/prospera/transactions/{back.Id}/rule", ("text", text), ("run", "true")), Ct);

        Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);
        Assert.Equal((spending.Id, MoneyBack.Rebate, true), ((await home.ReadAsync(alike)).CategoryId, (await home.ReadAsync(alike)).MoneyBack, (await home.ReadAsync(alike)).CategorisedByRule));
        Assert.Equal("", (await home.ReadAsync(paid)).CategoryId);
        Assert.Contains($"Rebate, {spending.Name}", await browser.ReadPageAsync(CategoryForms.Rules));
    }

    [Theory]
    [InlineData("edit", "")]
    [InlineData("choose", "")]
    [InlineData("find", "/transfer")]
    [InlineData("split", "/split")]
    public async Task An_older_address_goes_to_the_panel_it_means(string kind, string panel)
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var row = await home.SpendAsync(account, Day(2026, 2, 1), -100);
        using var browser = await BrowserAsync();

        using var sent = await browser.GetAsync($"{PageOf(account)}&{kind}={row.Id}", Ct);

        Assert.Equal($"/prospera/transactions/{row.Id}{panel}?account_id={account.Id}", sent.Headers.Location!.OriginalString);
        await browser.ReadPageAsync(sent.Headers.Location.OriginalString);
    }

    [Fact]
    public async Task A_full_page_is_light_enough_for_a_phone()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        for (var i = 0; i < 50; i++) await home.SpendAsync(account, Day(2026, 2, 1 + (i % 28)), -100 - i, "GUMLEAF GROCERS NEWTOWN");
        using var browser = await BrowserAsync();

        var page = await browser.GetByteArrayAsync(PageOf(account), Ct);

        // Accounts and people that other tests added are in its selects, and aren't its own weight.
        // The limit is for the 50 rows: choices in every row once made it 291,000. What surrounds them may grow a little; Foyer's own bar and menu aren't counted.
        var own = Regex.Replace(System.Text.Encoding.UTF8.GetString(page).Split("<main")[1], "<option.*?</option>", "", RegexOptions.Singleline);
        Assert.True(own.Length < 75_000, $"{own.Length} characters");
    }

    [Fact]
    public async Task The_other_half_is_found_from_a_transaction_and_linked()
    {
        using var home = await CreateAsync(fixture);
        var (from, to) = (await home.AddAsync(), await home.AddAsync());
        var cents = 91_000_000 + Random.Shared.Next(1_000_000);
        var received = await home.SpendAsync(to, Day(2026, 3, 1), cents, "Arrived late");
        var paid = await home.SpendAsync(from, Day(2026, 2, 1), -cents, "Sent");
        using var browser = await BrowserAsync();
        var list = $"/prospera/transactions?account_id={to.Id}";
        Assert.Contains($"/prospera/transactions/{received.Id}/transfer", await browser.ReadPageAsync($"/prospera/transactions/{received.Id}"));

        var html = await browser.ReadPageAsync($"/prospera/transactions/{received.Id}/transfer?account_id={to.Id}");
        Assert.Contains("28 days earlier", html);
        var action = $"/prospera/transactions/{received.Id}/link/{paid.Id}";
        using var linked = await browser.SendAsync(Pages.FormRequest(html, action), Ct);
        using var twice = await browser.SendAsync(Pages.FormRequest(Pages.InAnotherTab(html), action), Ct);

        Assert.Equal($"{list}&linked=true", linked.Headers.Location!.OriginalString);
        Assert.Contains("This is already a transfer.", await RefusedAsync(twice, HttpStatusCode.UnprocessableEntity));
        Assert.Equal(received.Id, (await home.ReadAsync(paid)).TransferTransactionId);
        Assert.Contains($"/prospera/transactions/{received.Id}/unlink", await browser.ReadPageAsync($"/prospera/transactions/{received.Id}/transfer"));
    }

    [Fact]
    public async Task A_transaction_is_split_from_its_row_and_put_back()
    {
        using var home = await CreateAsync(fixture);
        var (account, food, house) = (await home.AddAsync(), await home.AddCategoryAsync(), await home.AddCategoryAsync());
        var row = await home.SpendAsync(account, Day(2026, 2, 1), -18450, "Big shop");
        using var browser = await BrowserAsync();
        Assert.Contains($"/prospera/transactions/{row.Id}/split", await browser.ReadPageAsync($"/prospera/transactions/{row.Id}"));
        var open = $"/prospera/transactions/{row.Id}/split?account_id={account.Id}";
        var html = await browser.ReadPageAsync(open);
        Assert.Contains("$184.50 left over", html);
        var action = $"/prospera/transactions/{row.Id}/split";

        // The second part is left blank, so the third is the second sent: its error still lands beside it.
        using var short50 = await browser.SendAsync(Pages.FormRequest(html, action, ("parts[0].amount_cents", "120.00"), ("parts[0].category_id", food.Id), ("parts[2].amount_cents", "64.00"), ("parts[2].category_id", house.Id)), Ct);
        var refused = await RefusedAsync(short50, HttpStatusCode.UnprocessableEntity);
        Assert.Contains("The parts have to total $184.50: $0.50 left over.", refused);
        Assert.Contains("<details open", refused);
        Assert.Contains("value=\"64.00\"", refused);
        await home.PostAsync<Category>($"/prospera/v1/categories/{house.Id}:archive", new ArchiveCategoryRequest { Version = house.Version });
        using var archived = await browser.SendAsync(Pages.FormRequest(html, action, ("parts[0].amount_cents", "120.00"), ("parts[0].category_id", food.Id), ("parts[2].amount_cents", "64.50"), ("parts[2].category_id", house.Id)), Ct);
        Assert.Contains($"id=\"transactions-{row.Id}-split-parts[2].category_id-err\"", await RefusedAsync(archived, HttpStatusCode.UnprocessableEntity));
        using var empty = await browser.SendAsync(Pages.FormRequest(html, action, ("parts[1].note", "x")), Ct);
        Assert.Contains("Enter an amount.", await RefusedAsync(empty, HttpStatusCode.UnprocessableEntity));

        using var saved = await browser.SendAsync(Pages.FormRequest(html, action, ("parts[0].amount_cents", "120"), ("parts[0].category_id", food.Id), ("parts[1].amount_cents", "$64.50"), ("parts[1].category_id", food.Id), ("parts[1].note", "Party")), Ct);
        Assert.Equal($"{PageOf(account)}&saved=1", saved.Headers.Location!.OriginalString);
        using var stale = await browser.SendAsync(Pages.FormRequest(Pages.InAnotherTab(html), action, ("parts[0].amount_cents", "100"), ("parts[0].category_id", food.Id), ("parts[1].amount_cents", "84.50"), ("parts[1].category_id", food.Id)), Ct);
        Assert.Contains("This changed since you opened it", await RefusedAsync(stale, HttpStatusCode.Conflict));

        var list = await browser.ReadPageAsync(PageOf(account));
        Assert.Contains("$64.50, Party", list);
        Assert.DoesNotContain("name=\"ids\"", list);
        // Its amount isn't in the edit form, so a note can still be changed.
        using var noted = await browser.SendAsync(Pages.FormRequest(await browser.ReadPageAsync($"/prospera/transactions/{row.Id}"), $"/prospera/transactions/{row.Id}", ("note", "Hello")), Ct);
        Assert.Equal(HttpStatusCode.Redirect, noted.StatusCode);
        using var removed = await browser.SendAsync(Pages.FormRequest(await browser.ReadPageAsync($"/prospera/transactions/{row.Id}/unsplit"), $"/prospera/transactions/{row.Id}/unsplit"), Ct);
        Assert.Equal(HttpStatusCode.Redirect, removed.StatusCode);
        Assert.Empty((await home.ReadAsync(row)).Parts);
    }

    /// <summary>A shop name of letters only, which no other test uses.</summary>
    private static string Letters() => string.Concat(Guid.NewGuid().ToString("N").Select(c => char.IsDigit(c) ? (char)('g' + (c - '0')) : c));

    private static string RuleTextOf(Transaction row) => Server.Categories.RuleText.Suggest(row.Description);

    [GeneratedRegex("""<li class="tx tx--ticks[^"]*" id="tx-([^"]+)""")]
    private static partial Regex RowId();

    private static Regex Link(string words) => new($"href=\"([^\"]+)\"[^>]*>{words}<");

    /// <summary>What a row's category button fetches, on the list at this address.</summary>
    private static async Task<string> ChoicesAsync(HttpClient browser, string id, string list)
    {
        using var asked = new HttpRequestMessage(HttpMethod.Get, $"/prospera/transactions/{id}/choices{list[list.IndexOf('?', StringComparison.Ordinal)..]}");
        asked.Headers.Add("HX-Request", "true");
        using var answer = await browser.SendAsync(asked, Ct);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        return await answer.ReadHtmlAsync();
    }

    [GeneratedRegex("""name="ids"[^>]* checked""")]
    private static partial Regex Ticked();
}
