using Grpc.Core;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>Whether money in is a refund or a rebate: what it may be said of, what takes it off, and that it counts as less spent, also when that is less than nothing.</summary>
public sealed class MoneyBackTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    private static Task<HttpResponseMessage> ChangeRawAsync(Household home, Transaction row, UpdateTransactionRequest change)
    {
        change.Version = row.Version;
        return home.Client.CallRawAsync(HttpMethod.Patch, $"/prospera/v1/transactions/{row.Id}", change);
    }

    private static Task<Transaction> ChangeAsync(Household home, Transaction row, UpdateTransactionRequest change)
    {
        change.Version = row.Version;
        return home.Client.CallAsync<Transaction>(HttpMethod.Patch, $"/prospera/v1/transactions/{row.Id}", change);
    }

    private static async Task<(Transaction Row, Category Category)> RebateAsync(Household home, Account? account = null, long cents = 40_00)
    {
        var category = await home.AddCategoryAsync();
        var row = await home.SpendAsync(account ?? await home.AddAsync(), Day(2026, 2, 3), cents);
        return (await ChangeAsync(home, row, new() { CategoryId = category.Id, MoneyBack = MoneyBack.Rebate }), category);
    }

    [Fact]
    public async Task Only_money_in_with_a_spending_category_is_money_back()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var (spending, income) = (await home.AddCategoryAsync(), await home.AddCategoryAsync(CategoryKind.Income));
        var (back, paid) = (await home.SpendAsync(account, Day(2026, 2, 1), 40_00), await home.SpendAsync(account, Day(2026, 2, 1), -40_00, categoryId: spending.Id));

        await AssertWrongAsync(paid, new() { MoneyBack = MoneyBack.Refund });
        await AssertWrongAsync(back, new() { MoneyBack = MoneyBack.Refund });
        await AssertWrongAsync(back, new() { CategoryId = income.Id, MoneyBack = MoneyBack.Rebate });
        await AssertWrongAsync(back, new() { CategoryId = spending.Id, AmountCents = -1, MoneyBack = MoneyBack.Rebate });
        // Nothing of what was refused stayed.
        Assert.Equal(back, await home.ReadAsync(back));

        back = await ChangeAsync(home, back, new() { CategoryId = spending.Id, MoneyBack = MoneyBack.Refund });
        Assert.Equal((spending.Id, MoneyBack.Refund), (back.CategoryId, back.MoneyBack));
        back = await ChangeAsync(home, back, new() { MoneyBack = MoneyBack.Rebate });
        back = await ChangeAsync(home, back, new() { Note = "Kept" });
        Assert.Equal((spending.Id, MoneyBack.Rebate), (back.CategoryId, back.MoneyBack));
        Assert.Equal((spending.Id, MoneyBack.Unspecified), (await ChangeAsync(home, back, new() { MoneyBack = MoneyBack.Unspecified }) is var none ? (none.CategoryId, none.MoneyBack) : default));

        async Task AssertWrongAsync(Transaction row, UpdateTransactionRequest change) =>
            Assert.Contains("money_back", (await ChangeRawAsync(home, row, change).AssertRefusedAsync(StatusCode.InvalidArgument)).ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("another category")]
    [InlineData("no category")]
    [InlineData("many at once")]
    [InlineData("money out")]
    [InlineData("split")]
    public async Task What_it_was_goes_with_what_it_was_of(string change)
    {
        using var home = await CreateAsync(fixture);
        var (row, _) = await RebateAsync(home);
        var other = await home.AddCategoryAsync();
        await (change switch
        {
            "another category" => ChangeAsync(home, row, new() { CategoryId = other.Id }),
            "no category" => ChangeAsync(home, row, new() { CategoryId = "" }),
            "many at once" => home.PostAsync<CategoriseTransactionsResponse>("/prospera/v1/transactions:categorise", new CategoriseTransactionsRequest { Ids = { row.Id }, CategoryId = other.Id }),
            "money out" => ChangeAsync(home, row, new() { AmountCents = -40_00 }),
            _ => (Task)home.PostAsync<Transaction>($"/prospera/v1/transactions/{row.Id}:split", new SplitTransactionRequest
            {
                Version = row.Version, Parts = { new SplitPart { AmountCents = 10_00, CategoryId = other.Id }, new SplitPart { AmountCents = 30_00, CategoryId = other.Id } },
            }),
        });
        Assert.Equal(MoneyBack.Unspecified, (await home.ReadAsync(row)).MoneyBack);
    }

    [Fact]
    public async Task A_transfer_takes_it_off_and_undoing_that_gives_it_back()
    {
        using var home = await CreateAsync(fixture);
        const long cents = 8_123_457;
        var (row, category) = await RebateAsync(home, cents: cents);
        var paid = await home.SpendAsync(await home.AddAsync(), Day(2026, 2, 1), -cents);

        await home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", new LinkTransferRequest { OutId = paid.Id, InId = row.Id });
        Assert.Equal(("", MoneyBack.Unspecified), ((await home.ReadAsync(row)).CategoryId, (await home.ReadAsync(row)).MoneyBack));
        Assert.Contains(await home.ChangesAsync(row.Id), c => c.Action == "category_cleared" && c.Fields.Any(f => f is { Field: "money_back", OldValue: "Rebate" }));

        await home.PostAsync<Transaction>($"/prospera/v1/transactions/{row.Id}:unlinkTransfer", new UnlinkTransferRequest());
        Assert.Equal((category.Id, MoneyBack.Rebate), ((await home.ReadAsync(row)).CategoryId, (await home.ReadAsync(row)).MoneyBack));
    }

    [Fact]
    public async Task A_rule_says_it_of_money_in_and_leaves_money_out_alone()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var (spending, income) = (await home.AddCategoryAsync(), await home.AddCategoryAsync(CategoryKind.Income));
        var text = Guid.NewGuid().ToString("N");
        var (back, paid) = (await home.SpendAsync(account, Day(2026, 2, 1), 40_00, text), await home.SpendAsync(account, Day(2026, 2, 1), -90_00, text));
        var wrong = await home.PostRawAsync("/prospera/v1/rules", new CreateRuleRequest { Text = text, CategoryId = income.Id, MoneyBack = MoneyBack.Rebate }).AssertRefusedAsync(StatusCode.InvalidArgument);
        Assert.Contains("money_back", wrong.ToString(), StringComparison.Ordinal);

        var rule = await home.PostAsync<CategoryRule>("/prospera/v1/rules", new CreateRuleRequest { Text = text, CategoryId = spending.Id, MoneyBack = MoneyBack.Rebate });
        Assert.Equal(1, (await home.GetAsync<ListTransactionsResponse>($"/prospera/v1/transactions?rule_text={text}&rule_money_back=2")).TotalCount);
        await home.PostAsync<ApplyRulesResponse>("/prospera/v1/rules:apply", new ApplyRulesRequest());

        Assert.Equal((spending.Id, MoneyBack.Rebate, true), ((await home.ReadAsync(back)).CategoryId, (await home.ReadAsync(back)).MoneyBack, (await home.ReadAsync(back)).CategorisedByRule));
        Assert.Equal("", (await home.ReadAsync(paid)).CategoryId);
        Assert.Contains(await home.ChangesAsync(rule.Id), c => c.Action == "created" && c.Fields.Any(f => f is { Field: "money_back", NewValue: "Rebate" }));

        // Not sent, it stays while the category does.
        rule = await home.PutAsync<CategoryRule>($"/prospera/v1/rules/{rule.Id}", new UpdateRuleRequest { Version = rule.Version, Text = text + "x", CategoryId = spending.Id });
        Assert.Equal(MoneyBack.Rebate, rule.MoneyBack);
        rule = await home.PutAsync<CategoryRule>($"/prospera/v1/rules/{rule.Id}", new UpdateRuleRequest { Version = rule.Version, Text = text, CategoryId = income.Id });
        Assert.Equal(MoneyBack.Unspecified, rule.MoneyBack);
        await home.Client.CallAsync<DeleteRuleResponse>(HttpMethod.Delete, $"/prospera/v1/rules/{rule.Id}");
    }

    /// <summary>A rebate that came before its bill. Everything that is drawn from the category has to stand it.</summary>
    [Fact]
    public async Task More_back_than_was_spent_is_less_than_nothing_spent_and_breaks_no_page()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var (envelope, category) = await scene.EnvelopeAsync(10_00, name: "Medical");
        var row = await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 22), 40_00);
        await ChangeAsync(scene.Home, row, new() { CategoryId = category.Id, MoneyBack = MoneyBack.Rebate });

        var line = (await scene.WeekAsync()).Envelopes.Single();
        Assert.Equal((-40_00, 0), (line.SpentCents, line.OverCents));
        var month = await scene.Home.GetAsync<GetMoneyInOutResponse>("/prospera/v1/money-in-out?year=2026&month=12");
        // Less spent, and no income.
        Assert.Equal((40_00, 0), (month.SpendingCents, month.IncomeCents));

        var subject = ProsperaFixture.NewSubject();
        using var api = await fixture.ApiClientAsync(scene.Host, ProsperaRoles.Member, subject);
        await api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = "Kim" });
        using var browser = await ProsperaFixture.PageClientAsync(scene.Host, subject);
        string[] pages =
        [
            "/prospera/overview", "/prospera/week", "/prospera/week?view=month", "/prospera/week/plan", "/prospera/week/plan?view=month", "/prospera/week/setup", $"/prospera/week/envelopes/{envelope.Id}",
            "/prospera/in-and-out", "/prospera/flow", "/prospera/flow?period=month", "/prospera/forecast", $"/prospera/accounts/{scene.Everyday.Id}",
        ];
        foreach (var address in pages)
        {
            var html = await browser.ReadPageAsync(address);
            Assert.DoesNotMatch("(width|left|flex|height):\\s*(-|\u2212|NaN|∞)", html);
            Assert.DoesNotMatch("(width|height)=\"-", html);
        }

        Assert.Contains("$40.00 more came back than was spent", await browser.ReadPageAsync("/prospera/week"));
        Assert.Contains("More came back than was spent", await browser.ReadPageAsync(pages[6]));
    }
}
