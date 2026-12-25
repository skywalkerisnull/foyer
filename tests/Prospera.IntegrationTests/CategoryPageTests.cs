using System.Net;
using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

[Collection(ProsperaCollection.Name)]
public class CategoryPageTests(ProsperaFixture fixture)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private const string Page = "/categories";

    private Task<HttpClient> BrowserAsync() => fixture.PageClientAsync(ProsperaFixture.NewSubject());

    private static async Task<string> RefusedAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        return await response.ReadHtmlAsync();
    }

    private static async Task<Category> CategoryAsync(Household home, string name) =>
        (await home.GetAsync<ListCategoriesResponse>("/v1/categories?include_archived=true")).Categories.Single(c => c.Name == name);

    private static async Task<List<CategoryRule>> RulesAsync(Household home) => [.. (await home.GetAsync<ListRulesResponse>("/v1/rules")).Rules];

    private static Task<CategoryRule> AddRuleAsync(Household home, Category category, string? text = null) =>
        home.PostAsync<CategoryRule>("/v1/rules", new CreateRuleRequest { Text = text ?? Guid.NewGuid().ToString("N"), CategoryId = category.Id });

    [Fact]
    public async Task A_category_is_added_changed_and_deleted()
    {
        using var home = await CreateAsync(fixture);
        using var browser = await BrowserAsync();
        var name = "<b>" + Guid.NewGuid().ToString("N");

        using var refused = await browser.SendFormAsync(Page, "/categories/add", ("name", ""), ("group", "Typed group"), ("kind", "income"));
        var html = await RefusedAsync(refused, HttpStatusCode.UnprocessableEntity);
        Assert.Contains("Enter a name.", html);
        Assert.Contains("value=\"Typed group\"", html);

        using var added = await browser.SendFormAsync(Page, "/categories/add", ("name", name), ("group", "Page tests"), ("kind", "income"));
        Assert.Equal(Page, added.Headers.Location!.OriginalString);
        var category = await CategoryAsync(home, name);
        Assert.Equal(CategoryKind.Income, category.Kind);
        Assert.DoesNotContain("<b>", await browser.GetStringAsync(Page, Ct));

        var old = await browser.ReadPageAsync(Page);
        var action = $"/categories/{category.Id}/edit";
        using var changed = await browser.SendAsync(Pages.FormRequest(old, action, ("name", name + "2"), ("group", "Page tests"), ("kind", "spending")), Ct);
        Assert.Equal(Page, changed.Headers.Location!.OriginalString);
        using var stale = await browser.SendAsync(Pages.FormRequest(old, action, ("name", name + "3"), ("group", "Page tests"), ("kind", "spending")), Ct);
        Assert.Contains("This changed since you opened it", await RefusedAsync(stale, HttpStatusCode.Conflict));
        Assert.Equal(CategoryKind.Spending, (await CategoryAsync(home, name + "2")).Kind);

        using var deleted = await browser.SendFormAsync(Page, $"/categories/{category.Id}/delete");
        Assert.Equal(Page, deleted.Headers.Location!.OriginalString);
        Assert.DoesNotContain(category.Id, await browser.ReadPageAsync(Page));
    }

    [Fact]
    public async Task A_category_in_use_is_archived_and_restored()
    {
        using var home = await CreateAsync(fixture);
        var category = await home.AddCategoryAsync();
        await AddRuleAsync(home, category);
        using var browser = await BrowserAsync();
        var old = await browser.ReadPageAsync(Page);
        Assert.DoesNotContain($"/categories/{category.Id}/delete", old);

        using var archived = await browser.SendAsync(Pages.FormRequest(old, $"/categories/{category.Id}/archive"), Ct);
        Assert.Equal(Page, archived.Headers.Location!.OriginalString);
        Assert.True((await CategoryAsync(home, category.Name)).Archived);
        using var stale = await browser.SendAsync(Pages.FormRequest(old, $"/categories/{category.Id}/archive"), Ct);
        Assert.Contains("Does nothing: its category is archived.", await RefusedAsync(stale, HttpStatusCode.Conflict));

        using var restored = await browser.SendFormAsync(Page, $"/categories/{category.Id}/restore");
        Assert.Equal(Page, restored.Headers.Location!.OriginalString);
        Assert.False((await CategoryAsync(home, category.Name)).Archived);
    }

    [Fact]
    public async Task A_rule_is_added_changed_and_deleted()
    {
        using var home = await CreateAsync(fixture);
        var (account, category) = (await home.AddAsync(), await home.AddCategoryAsync());
        var text = Guid.NewGuid().ToString("N");
        using var browser = await BrowserAsync();

        using var refused = await browser.SendFormAsync(Page, "/rules/add", ("text", text), ("account_id", account.Id), ("category_id", ""));
        var html = await RefusedAsync(refused, HttpStatusCode.UnprocessableEntity);
        Assert.Contains("rules-add-category_id-err", html);
        Assert.Contains($"value=\"{text}\"", html);

        using var added = await browser.SendFormAsync(Page, "/rules/add", ("text", text), ("account_id", account.Id), ("category_id", category.Id));
        Assert.Equal(Page, added.Headers.Location!.OriginalString);
        var rule = (await RulesAsync(home)).Single(r => r.Text == text);
        Assert.Equal((account.Id, category.Id), (rule.AccountId, rule.CategoryId));

        var old = await browser.ReadPageAsync(Page);
        var action = $"/rules/{rule.Id}/edit";
        using var changed = await browser.SendAsync(Pages.FormRequest(old, action, ("text", text + "x"), ("account_id", ""), ("category_id", category.Id)), Ct);
        Assert.Equal(Page, changed.Headers.Location!.OriginalString);
        using var stale = await browser.SendAsync(Pages.FormRequest(old, action, ("text", text + "y"), ("account_id", ""), ("category_id", category.Id)), Ct);
        await RefusedAsync(stale, HttpStatusCode.Conflict);
        Assert.Equal((text + "x", ""), (await RulesAsync(home)).Where(r => r.Id == rule.Id).Select(r => (r.Text, r.AccountId)).Single());

        using var deleted = await browser.SendFormAsync(Page, $"/rules/{rule.Id}/delete");
        Assert.Equal(Page, deleted.Headers.Location!.OriginalString);
        Assert.DoesNotContain(await RulesAsync(home), r => r.Id == rule.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rules_move_up_and_down(bool htmx)
    {
        using var home = await CreateAsync(fixture);
        var category = await home.AddCategoryAsync();
        var (one, two, three) = (await AddRuleAsync(home, category), await AddRuleAsync(home, category), await AddRuleAsync(home, category));
        string[] ids = [one.Id, two.Id, three.Id];
        using var browser = await BrowserAsync();
        if (htmx) browser.DefaultRequestHeaders.Add("HX-Request", "true");
        async Task<string[]> MoveAsync(CategoryRule rule, string direction)
        {
            using var moved = await browser.SendFormAsync(Page, $"/rules/{rule.Id}/move", ("direction", direction));
            Assert.Equal(Page, moved.Headers.Location!.OriginalString);
            return [.. (await RulesAsync(home)).Select(r => r.Id).Where(ids.Contains)];
        }

        Assert.Equal([one.Id, three.Id, two.Id], await MoveAsync(three, "up"));
        Assert.Equal([three.Id, one.Id, two.Id], await MoveAsync(one, "down"));
        Assert.Equal([three.Id, two.Id, one.Id], await MoveAsync(one, "down"));
        Assert.Equal([three.Id, two.Id, one.Id], await MoveAsync(one, "down"));
    }

    [Fact]
    public async Task Running_the_rules_says_how_many_changed()
    {
        using var home = await CreateAsync(fixture);
        var (account, category, text) = (await home.AddAsync(), await home.AddCategoryAsync(), Guid.NewGuid().ToString("N"));
        await AddRuleAsync(home, category, text);
        var row = await home.SpendAsync(account, Day(2026, 2, 1), -100, text);
        using var browser = await BrowserAsync();

        using var run = await browser.SendFormAsync(Page, "/rules/run");

        Assert.Matches("^/categories\\?ran=[1-9]", run.Headers.Location!.OriginalString);
        Assert.Contains("given a category.", await browser.ReadPageAsync(run.Headers.Location!.OriginalString));
        Assert.Equal(category.Id, (await home.ReadAsync(row)).CategoryId);
    }

    [Fact]
    public async Task The_kind_of_a_category_in_use_is_shown_but_not_offered()
    {
        using var home = await CreateAsync(fixture);
        var category = await home.AddCategoryAsync();
        using var browser = await BrowserAsync();
        var (action, old) = ($"/categories/{category.Id}/edit", await browser.ReadPageAsync(Page));
        await AddRuleAsync(home, category);

        // Used since the page was opened.
        using var refused = await browser.SendAsync(Pages.FormRequest(old, action, ("name", category.Name), ("group", category.Group), ("kind", "income")), Ct);
        Assert.Contains("Make a new category instead", await RefusedAsync(refused, HttpStatusCode.UnprocessableEntity));

        using var renamed = await browser.SendFormAsync(Page, action, ("name", category.Name + "2"), ("group", category.Group), ("kind", "spending"));
        Assert.Equal(Page, renamed.Headers.Location!.OriginalString);
        Assert.Equal(CategoryKind.Spending, (await CategoryAsync(home, category.Name + "2")).Kind);
    }
}
