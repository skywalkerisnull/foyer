using Prospera.Contracts.V1;
using Prospera.DemoData;

namespace Prospera.UnitTests.DemoData;

public class BudgetDesignTests
{
    private static readonly DateOnly Christmas = new(2026, 12, 25);
    private static readonly IReadOnlyList<DemoRecurring> Items = BudgetDesign.Recurring("Alex", "Sam");

    [Fact]
    public void Every_recurring_item_is_paid_by_the_history_on_each_date_it_is_due()
    {
        var household = HouseholdBuilder.Build(20261225, Christmas, "Alex", "Sam");
        foreach (var item in Items)
        {
            var paid = household[item.Account].Entries.Where(e => e.Description == item.Text).ToList();
            // From July, when both pays rose, to before the days that are still in the draft.
            foreach (var due in item.Schedule.Between(new(2026, 7, 5), Christmas.AddDays(-9)))
            {
                Assert.True(paid.Exists(e => e.Date >= due.AddDays(-4) && e.Date <= due.AddDays(6)
                    && Math.Sign(e.Cents) == Math.Sign(item.Cents) && (item.Varies || Math.Abs(e.Cents - item.Cents) * 20 <= Math.Abs(item.Cents))), $"{item.Name} due {due:yyyy-MM-dd} isn't paid.");
            }
        }
    }

    [Fact]
    public void The_subscriptions_are_left_to_be_suggested() =>
        Assert.All(BudgetDesign.LeftToSuggest, text => Assert.DoesNotContain(Items, i => i.Text == text));

    [Fact]
    public void No_category_or_account_is_in_two_envelopes_of_a_budget()
    {
        foreach (var budget in BudgetDesign.Envelopes.GroupBy(e => e.Budget))
        {
            Assert.Equal(budget.SelectMany(e => e.Categories).Distinct(), budget.SelectMany(e => e.Categories));
            Assert.Equal(budget.SelectMany(e => e.Accounts ?? []).Distinct(), budget.SelectMany(e => e.Accounts ?? []));
        }
    }

    [Theory]
    [InlineData(Frequency.Monthly, "2026-01-31", "2028-02-01", "2028-03-31", "2028-02-29 2028-03-31")]
    [InlineData(Frequency.Quarterly, "2026-02-24", "2025-11-24", "2026-05-23", "2025-11-24 2026-02-24")]
    [InlineData(Frequency.Yearly, "2026-01-17", "2026-12-25", "2028-01-17", "2027-01-17 2028-01-17")]
    [InlineData(Frequency.Fortnightly, "2026-12-17", "2026-11-19", "2027-01-01", "2026-11-19 2026-12-03 2026-12-17 2026-12-31")]
    public void A_schedule_runs_both_ways_from_its_anchor(Frequency frequency, string anchor, string from, string to, string expected) =>
        Assert.Equal(expected.Split(' ').Select(Day), new Schedule(frequency, Day(anchor)).Between(Day(from), Day(to)));

    [Theory]
    [InlineData("Council rates", RecurringKind.Bill, "MARLOW COUNCIL RATES", true)]
    [InlineData("Council rates", RecurringKind.Bill, "Marlow  council rates", true)]
    [InlineData("Council rates", RecurringKind.Bill, "MARLOW COUNCIL", true)]
    [InlineData("Council rates", RecurringKind.Bill, "MARLOW COUNCIL RATES 4/18 CARROW", false)]
    [InlineData("Unit council rates", RecurringKind.Bill, "MARLOW COUNCIL RATES", false)]
    [InlineData("Unit council rates", RecurringKind.Bill, "4/18 CARROW", true)]
    [InlineData("Council rates", RecurringKind.Income, "MARLOW COUNCIL RATES", false)]
    public void Someones_item_is_the_same_when_its_text_finds_the_same_transactions(string design, RecurringKind kind, string text, bool same) =>
        Assert.Equal(same, IsSame(design, new RecurringItem { Kind = kind, AccountId = "Joint", MatchText = text }));

    [Theory]
    [InlineData("Joint", "HomeLoan", true)]
    [InlineData("HomeLoan", "Joint", true)]
    [InlineData("Joint", "UnitLoan", false)]
    public void Someones_transfer_is_the_same_between_the_same_accounts_whatever_its_text(string account, string other, bool same) =>
        Assert.Equal(same, IsSame("Home loan repayment", new RecurringItem { Kind = RecurringKind.Transfer, AccountId = account, OtherAccountId = other, MatchText = "MORTGAGE" }));

    private static bool IsSame(string design, RecurringItem item) =>
        BudgetStage.IsSame(Items.Single(i => i.Name == design), item, Items, Enum.GetValues<AccountKey>().ToDictionary(k => k, k => new Account { Id = k.ToString() }));

    private static DateOnly Day(string text) => DateOnly.ParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
}
