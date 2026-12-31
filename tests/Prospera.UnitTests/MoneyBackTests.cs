using System.Text.RegularExpressions;
using Prospera.Contracts.V1;
using Prospera.Server.Budgets;
using Prospera.Server.Forecasts;
using Prospera.Server.Infrastructure;
using Prospera.Server.Web;
using Prospera.Server.Web.Components.Budgets;
using Prospera.Server.Web.Components.Flows;
using Prospera.Server.Web.Components.Home;
using static Prospera.UnitTests.Rendering;

namespace Prospera.UnitTests;

/// <summary>Refunds and rebates: how they are said, and that a category with more back than was spent, as when a rebate comes before its bill, breaks nothing that is drawn from it.</summary>
public sealed partial class MoneyBackTests
{
    private static readonly DateOnly Monday = new(2026, 12, 21), Today = new(2026, 12, 25);

    [Fact]
    public void Which_it_is_goes_before_its_category_in_a_list_and_after_it_in_a_sentence()
    {
        Assert.Equal(("Refund, Groceries", "Rebate, Medical", "Groceries"),
            (MoneyBackText.Before(MoneyBack.Refund, "Groceries"), MoneyBackText.Before(MoneyBack.Rebate, "Medical"), MoneyBackText.Before(MoneyBack.Unspecified, "Groceries")));
        Assert.Equal(("Medical, a rebate", "Medical"), (MoneyBackText.After("Medical", MoneyBack.Rebate), MoneyBackText.After("Medical", MoneyBack.Unspecified)));
        Assert.Equal([MoneyBack.Refund, MoneyBack.Rebate, MoneyBack.Unspecified, MoneyBack.Unspecified, MoneyBack.Unspecified], new[] { "refund", "rebate", "no", "", null }.Select(MoneyBackText.Of));
    }

    [Theory]
    [InlineData("category_cleared", null, "took the category Health: Medical off a transaction, which became a transfer")]
    [InlineData("category_cleared", "Rebate", "took the category Health: Medical, a rebate, off a transaction, which became a transfer")]
    [InlineData("category_restored", "Refund", "gave a transaction that is no longer a transfer its category Health: Medical, a refund, back")]
    public void The_change_record_says_which_it_was(string action, string? back, string said)
    {
        var isCleared = action == "category_cleared";
        var change = new Change { RecordType = "transaction", Action = action, Fields = { Field("category", "Health: Medical") } };
        if (back is not null) change.Fields.Add(Field("money_back", back));

        Assert.Equal(said, ChangeText.Describe(change, new Dictionary<string, string>()).Text);

        ChangedField Field(string name, string value) => isCleared ? new() { Field = name, OldValue = value } : new() { Field = name, NewValue = value };
    }

    [Fact]
    public void An_envelope_with_more_back_than_was_spent_has_that_much_more_left()
    {
        var envelope = new EnvelopeInput(Monday, 0, [(Monday, 90_00)], [(Monday.AddDays(1), -50_00), (Monday.AddDays(2), 20_00)], [], null);
        Assert.Equal(new EnvelopeFigures(0, 90_00, -30_00, 0, 120_00), EnvelopeLedger.Figures(envelope, Monday, Monday.AddDays(6), Today));
        Assert.Equal(("$30.00 more came back than was spent", "Spent $0.00", "Spent $20.00"), (BudgetText.Spent(-30_00), BudgetText.Spent(0), BudgetText.Spent(20_00)));
    }

    /// <summary>Whatever it had to spend, nothing at all or less than that included.</summary>
    [Theory]
    [InlineData(90_00)]
    [InlineData(0)]
    [InlineData(-10_00)]
    public async Task Its_bar_is_empty_and_never_below_that(long budget)
    {
        var line = new EnvelopeLine { EnvelopeId = Guid.NewGuid().ToString(), Name = "Medical", Kind = EnvelopeKind.Spending, BudgetCents = budget, SpentCents = -30_00, LeftCents = budget + 30_00 };
        Assert.Equal(["0%"], Widths(await RenderAsync<EnvelopeBar>(new() { ["Line"] = line })));

        var at = new BudgetAddress(new Budget { Id = Guid.NewGuid().ToString(), Name = "Joint", WeekStarts = Google.Type.DayOfWeek.Monday }, BudgetView.Week, Today, Today, new("joint", BudgetView.Week));
        var home = await RenderAsync<LowEnvelopes>(new() { ["At"] = at, ["Week"] = new BudgetPeriod { Envelopes = { line } } });
        Assert.Equal(["0%"], Widths(home));
        Assert.Contains("Envelopes this week", home);
    }

    [Theory]
    [InlineData(-120_00, "100%")]
    [InlineData(0, "")]
    public async Task By_category_it_shows_below_zero_with_no_bar(long groceries, string bar)
    {
        var now = new GetMoneyInOutResponse { SpendingCents = groceries + 80_00, Spending = { new CategoryAmount { CategoryId = "medical", Name = "Medical", AmountCents = 80_00 } } };
        if (groceries != 0) now.Spending.Insert(0, new CategoryAmount { CategoryId = "groceries", Name = "Groceries", AmountCents = groceries });
        var flow = new GetFlowResponse { From = Monday.ToProto(), To = Today.ToProto() };

        var html = await RenderAsync<CategoryAmounts>(new() { ["Flow"] = flow, ["Now"] = now });

        Assert.Equal([.. bar.Length > 0 ? [bar] : Array.Empty<string>(), "0%"], Widths(html));
        Assert.Contains("−$80.00", html);
    }

    [Fact]
    public void The_forecast_takes_no_week_to_pay_anyone_back()
    {
        var weeks = new Weeks(new(2026, 9, 28), new(2026, 12, 20));
        Assert.Equal((0, 0), (weeks.Average(-500_00, moneyOut: true), weeks.Average(0, moneyOut: true)));

        // The one account with money back has no part of what the others usually spend.
        var (everyday, card) = (Guid.NewGuid(), Guid.NewGuid());
        var covered = MissingDays.Of(weeks, [(everyday, weeks.From, 1_200_00, false), (card, weeks.From, -300_00, false)], new Dictionary<Guid, DateOnly> { [card] = weeks.To.AddDays(-14) });
        Assert.Equal((0, 0), (covered.Stretched.Count, covered.AddedCents));
        Assert.Empty(MissingDays.Lacking(100_00, covered, new Dictionary<Guid, int> { [card] = 14 }, everyday, moneyOut: true));
    }

    private static List<string> Widths(string html) => [.. Width().Matches(html).Select(m => m.Groups[1].Value)];

    [GeneratedRegex("width:([^\";]+)")]
    private static partial Regex Width();
}
