using Prospera.Contracts.V1;
using Prospera.Server.Web;

namespace Prospera.UnitTests;

public class AccountGroupsTests
{
    private const string Alex = "00000000-0000-0000-0000-00000000000a", Sam = "00000000-0000-0000-0000-00000000000b";

    private static AccountRow Row(string name, AccountKind kind, long? cents, string bank = "")
    {
        var account = new Account { Id = name, Name = name, Kind = kind, Institution = bank };
        if (cents is { } known) account.BalanceCents = known;
        return new(account, cents);
    }

    private static GoalProgress Goal(string name, string account, long target, GoalStatus status, int position = 1, bool debt = false, string envelope = "") =>
        new() { Goal = new() { Name = name, AccountId = account, EnvelopeId = envelope, TargetCents = target, Position = position }, Status = status, IsDebt = debt };

    /// <summary>Each group as "Name: rows = total".</summary>
    private static string[] Said(IEnumerable<AccountRow> rows, AccountGrouping by) =>
        [.. AccountGroups.Of(rows, by).Select(g => $"{g.Name}: {string.Join(", ", g.Rows.Select(r => r.Account.Name))} = {g.TotalCents}")];

    private static readonly AccountRow[] Household =
    [
        Row("Card", AccountKind.CreditCard, 2_000, "harbour bank"), // in credit
        Row("Daily", AccountKind.Transaction, -500, "Harbour Bank"), // overdrawn
        Row("House", AccountKind.Property, 80_000_000),
        Row("Loan", AccountKind.Mortgage, -30_000_000, " Harbour  Bank "),
        Row("Rainy day", AccountKind.Savings, 100_000, "Acorn Mutual"),
        Row("Super", AccountKind.Super, null, "Wattle Super"),
        Row("Old loan", AccountKind.OtherLoan, 0),
    ];

    [Fact]
    public void Kind_keeps_the_usual_groups() =>
        Assert.Equal(["Everyday and savings: Daily, Rainy day = 99500", "Super and shares: Super = 0", "Property and vehicles: House = 80000000", "Debts: Card, Loan, Old loan = -29998000"],
            Said(Household, AccountGrouping.Kind));

    [Fact]
    public void One_bank_written_two_ways_is_one_group_and_no_bank_is_last() =>
        Assert.Equal(["Acorn Mutual: Rainy day = 100000", "Harbour Bank: Daily, Card, Loan = -29998500", "Wattle Super: Super = 0", "No bank given: House, Old loan = 80000000"],
            Said(Household, AccountGrouping.Bank));

    [Fact]
    public void Each_type_has_a_group_with_debts_last() =>
        Assert.Equal(["Transaction", "Savings", "Super", "Property", "Credit card", "Mortgage", "Other loan"], AccountGroups.Of(Household, AccountGrouping.Type).Select(g => g.Name));

    [Fact]
    public void Own_or_owe_goes_by_the_balance_then_the_kind()
    {
        Assert.Equal(["What you own: House, Rainy day, Card, Super = 80102000", "What you owe: Loan, Daily, Old loan = -30000500"], Said(Household, AccountGrouping.Owe));
        Assert.Equal(["In credit", "Overdrawn", "", "", "", "", ""], Household.Select(r => r.Surprise));
    }

    [Fact]
    public void Every_grouping_adds_up_to_the_same()
    {
        // 80,000,000 + 100,000 + 2,000 - 500 - 30,000,000
        foreach (var by in Enum.GetValues<AccountGrouping>())
        {
            var groups = AccountGroups.Of(Household.WithGoals([Goal("Fund", "Rainy day", 1, GoalStatus.Reached)]), by);
            Assert.Equal((50_101_500, 7), (groups.Sum(g => g.TotalCents), groups.Sum(g => g.Rows.Count)));
        }
    }

    [Fact]
    public void Shares_of_odd_cents_add_up_in_every_grouping()
    {
        // Half of $1.01 and of 3 cents owed: the odd cent goes to the first owner.
        Account Joint(string name, AccountKind kind, long cents) =>
            new() { Id = name, Name = name, Kind = kind, BalanceCents = cents, Owners = { new AccountOwner { PersonId = Alex, BasisPoints = 5_000 }, new AccountOwner { PersonId = Sam, BasisPoints = 5_000 } } };
        Account[] joint = [Joint("Daily", AccountKind.Transaction, 101), Joint("Card", AccountKind.CreditCard, -3)];
        AccountRow[] Of(string person) => [.. joint.Select(a => new AccountRow(a, AccountText.Parts(a, a.BalanceCents)[person]))];

        foreach (var by in Enum.GetValues<AccountGrouping>())
        {
            Assert.Equal((49, 49), (AccountGroups.Of(Of(Alex), by).Sum(g => g.TotalCents), AccountGroups.Of(Of(Sam), by).Sum(g => g.TotalCents)));
        }

        Assert.Equal(["What you own: Daily = 51", "What you owe: Card = -2"], Said(Of(Alex), AccountGrouping.Owe));
        Assert.Equal(["What you own: Daily = 50", "What you owe: Card = -1"], Said(Of(Sam), AccountGrouping.Owe));
    }

    [Fact]
    public void Goals_go_by_the_worst_standing()
    {
        GoalProgress[] goals =
        [
            Goal("Fund", "Rainy day", 60_000, GoalStatus.Reached, 1), Goal("Trip", "Rainy day", 50_000, GoalStatus.Behind, 2), Goal("Clear it", "Loan", 0, GoalStatus.OnTrack, 3, debt: true),
            Goal("Retire", "Super", 1, GoalStatus.Unknown, 4), Goal("Someday", "Daily", 1, GoalStatus.NoDate, 5), Goal("Paid", "Card", 0, GoalStatus.Reached, 6, debt: true),
            Goal("Heater", "", 1, GoalStatus.Behind, 7, envelope: "e"),
        ];
        var rows = Household.WithGoals(goals).ToList();

        Assert.Equal(["Behind: Rainy day = 100000", "On track: Loan = -30000000", "No date or forecast: Super, Daily = -500", "Reached: Card = 2000", "No goal: House, Old loan = 80000000"],
            Said(rows, AccountGrouping.Goals));
        // $1,000 is there: $600 for the first, which leaves $400 of the $500 for the second.
        var both = rows.Single(r => r.Account.Name == "Rainy day");
        Assert.Equal(["All of $600 is there", "$100 short of $500"], both.Goals.Select(g => AccountGroups.Position(both, g)));
    }

    [Theory]
    [InlineData(1_380_000L, 1_500_000, false, "$1,200 short of $15,000")]
    [InlineData(1_530_050L, 1_500_000, false, "$300.50 above $15,000")]
    [InlineData(1_500_000L, 1_500_000, false, "All of $15,000 is there")]
    [InlineData(-20_000L, 100_000, false, "$1,200 short of $1,000")]
    [InlineData(null, 100_000, false, "")]
    [InlineData(-1_620_000L, 1_500_000, true, "$1,200 still to pay to get down to $15,000")]
    [InlineData(-1_400_000L, 1_500_000, true, "$1,000 below $15,000 owed")]
    [InlineData(-1_500_000L, 1_500_000, true, "Down to $15,000")]
    [InlineData(-30_000_000L, 0, true, "$300,000 still to pay off")]
    [InlineData(0L, 0, true, "Nothing owed")]
    [InlineData(2_000L, 0, true, "Nothing owed, $20 in credit")]
    public void A_row_says_how_far_it_is_from_its_goal(long? balance, long target, bool debt, string words)
    {
        var goal = Goal("Goal", "A", target, GoalStatus.OnTrack, debt: debt);
        var row = Assert.Single(new[] { Row("A", debt ? AccountKind.Mortgage : AccountKind.Savings, balance) }.WithGoals([goal]));

        Assert.Equal(words, AccountGroups.Position(row, goal));
    }
}
