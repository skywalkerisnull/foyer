using Grpc.Core;
using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

[Collection(ProsperaCollection.Name)]
public class CategoryApiTests(ProsperaFixture fixture)
{
    private static Task<CategoryRule> RuleAsync(Household home, string text, Category category, Account account) =>
        home.PostAsync<CategoryRule>("/v1/rules", new CreateRuleRequest { Text = text, CategoryId = category.Id, AccountId = account.Id });

    private static async Task<List<string>> OrderAsync(Household home, Account account) =>
        [.. (await home.GetAsync<ListRulesResponse>("/v1/rules")).Rules.Where(r => r.AccountId == account.Id).Select(r => r.Id)];

    [Fact]
    public async Task An_empty_database_starts_with_a_household_set()
    {
        using var home = await CreateAsync(fixture);

        var categories = (await home.GetAsync<ListCategoriesResponse>("/v1/categories")).Categories;

        Assert.Contains(categories, c => c is { Kind: CategoryKind.Income, Name: "Salary" });
        Assert.Single(categories, c => c is { Kind: CategoryKind.Spending, Group: "Food", Name: "Groceries" });
    }

    [Fact]
    public async Task Rules_never_replace_a_persons_choice()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var (chosen, ruled) = (await home.AddCategoryAsync(), await home.AddCategoryAsync());
        var mine = await home.SpendAsync(account, Day(2026, 2, 1), -1, "Corner store", chosen.Id);
        var open = await home.SpendAsync(account, Day(2026, 2, 2), -1, "the  CORNER store");
        await home.SpendAsync(account, Day(2026, 2, 3), -1, "Elsewhere");
        await RuleAsync(home, "corner store", ruled, account);

        await home.PostAsync<ApplyRulesResponse>("/v1/rules:apply", new ApplyRulesRequest());

        Assert.Equal((chosen.Id, false), ((await home.ReadAsync(mine)).CategoryId, (await home.ReadAsync(mine)).CategorisedByRule));
        Assert.Equal((ruled.Id, true), ((await home.ReadAsync(open)).CategoryId, (await home.ReadAsync(open)).CategorisedByRule));
        Assert.Single(await home.TransactionsAsync(account), t => t.CategoryId.Length == 0);
    }

    [Fact]
    public async Task Rules_leave_closed_accounts_and_archived_categories_alone()
    {
        using var home = await CreateAsync(fixture);
        var closed = await home.AddAsync(opening: 1);
        var open = await home.AddAsync();
        var row = await home.SpendAsync(closed, Day(2026, 2, 1), -1);
        var other = await home.SpendAsync(open, Day(2026, 2, 1), -1);
        var (gone, category) = (await home.AddCategoryAsync(), await home.AddCategoryAsync());
        await RuleAsync(home, "corner", gone, open);
        await RuleAsync(home, "corner", category, open);
        await RuleAsync(home, "corner", category, closed);
        await home.PostAsync<Category>($"/v1/categories/{gone.Id}:archive", new ArchiveCategoryRequest { Version = gone.Version });
        await home.CloseAsync(closed);

        await home.PostAsync<ApplyRulesResponse>("/v1/rules:apply", new ApplyRulesRequest());

        Assert.Empty((await home.ReadAsync(row)).CategoryId);
        Assert.Equal(category.Id, (await home.ReadAsync(other)).CategoryId);
    }

    [Fact]
    public async Task Category_in_use_archives_and_cannot_delete()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var used = await home.AddCategoryAsync();
        var unused = await home.AddCategoryAsync();
        var row = await home.SpendAsync(account, Day(2026, 2, 1), -1, categoryId: used.Id);

        await home.DeleteRawAsync($"/v1/categories/{used.Id}").AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.Client.CallAsync<DeleteCategoryResponse>(HttpMethod.Delete, $"/v1/categories/{unused.Id}");
        var archived = await home.PostAsync<Category>($"/v1/categories/{used.Id}:archive", new ArchiveCategoryRequest { Version = used.Version });

        Assert.True(archived is { Archived: true, InUse: true });
        Assert.DoesNotContain((await home.GetAsync<ListCategoriesResponse>("/v1/categories")).Categories, c => c.Id == used.Id);
        Assert.Contains(archived, (await home.GetAsync<ListCategoriesResponse>("/v1/categories?include_archived=true")).Categories);
        Assert.Equal(used.Id, (await home.ReadAsync(row)).CategoryId);
        await home.PostRawAsync("/v1/transactions:categorise", new CategoriseTransactionsRequest { Ids = { row.Id }, CategoryId = used.Id })
            .AssertRefusedAsync(StatusCode.InvalidArgument);
        Assert.False((await home.PostAsync<Category>($"/v1/categories/{used.Id}:restore", new RestoreCategoryRequest { Version = archived.Version })).Archived);
    }

    [Fact]
    public async Task Two_categories_in_a_group_cannot_share_a_name()
    {
        using var home = await CreateAsync(fixture);
        var category = await home.AddCategoryAsync();

        await home.PostRawAsync("/v1/categories", new CreateCategoryRequest { Name = category.Name.ToUpperInvariant(), Group = category.Group, Kind = category.Kind })
            .AssertRefusedAsync(StatusCode.InvalidArgument);
        await home.PutRawAsync($"/v1/categories/{category.Id}", new UpdateCategoryRequest { Name = "x", Group = "Test", Kind = category.Kind, Version = category.Version - 1 })
            .AssertRefusedAsync(StatusCode.Aborted);
    }

    [Fact]
    public async Task Rules_move_change_and_are_recorded()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var category = await home.AddCategoryAsync();
        var a = await RuleAsync(home, "a", category, account);
        var b = await RuleAsync(home, "b", category, account);
        var c = await RuleAsync(home, "c", category, account);

        await home.PostAsync<MoveRuleResponse>($"/v1/rules/{c.Id}:move", new MoveRuleRequest { BeforeRuleId = a.Id });
        Assert.Equal([c.Id, a.Id, b.Id], await OrderAsync(home, account));
        await home.PostAsync<MoveRuleResponse>($"/v1/rules/{c.Id}:move", new MoveRuleRequest());
        Assert.Equal([a.Id, b.Id, c.Id], await OrderAsync(home, account));

        c = (await home.GetAsync<ListRulesResponse>("/v1/rules")).Rules.Single(r => r.Id == c.Id);
        c = await home.PutAsync<CategoryRule>($"/v1/rules/{c.Id}", new UpdateRuleRequest { Version = c.Version, Text = " C  c ", CategoryId = category.Id, AccountId = account.Id });
        Assert.Equal("C  c", c.Text);
        await home.DeleteRawAsync($"/v1/accounts/{account.Id}").AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.Client.CallAsync<DeleteRuleResponse>(HttpMethod.Delete, $"/v1/rules/{c.Id}");

        Assert.Equal([a.Id, b.Id], await OrderAsync(home, account));
        Assert.Equal(["deleted", "changed", "moved", "moved", "created"], (await home.ChangesAsync(c.Id)).Select(x => x.Action));
    }
}
