using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Flows;
using Prospera.Server.Infrastructure;
using Prospera.Server.Recurring;
using Prospera.Server.Web;

namespace Prospera.UnitTests.Flows;

public sealed class PlannedRouteTests
{
    private static readonly AccountEntity Everyday = Account("Everyday"), Holding = Account("Holding"), Super = Account("Super", BalanceSource.Values);
    private static readonly CategoryEntity Salary = new() { Id = Guid.NewGuid(), Name = "Salary", Group = "Income", Kind = CategoryKind.Income }, Energy = new() { Id = Guid.NewGuid(), Name = "Energy", Group = "Home", Kind = CategoryKind.Spending };

    [Fact]
    public void Each_item_goes_the_way_its_money_does_and_a_skipped_one_nowhere()
    {
        var route = PlannedRoute.Of(
            [
                Due(Everyday, 3_000_00, OccurrenceState.Paid, category: Salary), Due(Everyday, 3_000_00, OccurrenceState.Due, category: Salary),
                Due(Everyday, -650_00, OccurrenceState.Missed, Holding), Due(Holding, 100_00, OccurrenceState.Paid, Everyday),
                Due(Holding, -391_20, OccurrenceState.Paid, category: Energy), Due(Everyday, -50_00, OccurrenceState.Paid, Super), Due(Everyday, -999_00, OccurrenceState.Skipped, Holding),
            ], new[] { Salary, Energy }.ToDictionary(c => c.Id));

        Assert.Equal(
            [
                (FlowEndKind.Income, "Salary", "Everyday", 6_000_00, 2), (FlowEndKind.Account, "Everyday", "Holding", 750_00, 2),
                (FlowEndKind.Account, "Holding", "Home", 391_20, 1), (FlowEndKind.Account, "Everyday", "Super", 50_00, 1),
            ], route.Movements.Select(m => (m.From.Kind, m.From.Name, m.To.Name, m.Cents, m.Dues.Count)));
        Assert.Equal(FlowEndKind.ValuedAccount, route.Movements[3].To.Kind);
        Assert.Empty(route.Loops);
    }

    [Fact]
    public void What_is_planned_to_come_back_is_taken_off_the_picture()
    {
        var route = PlannedRoute.Of([Due(Everyday, -500_00, OccurrenceState.Due, Holding), Due(Holding, -200_00, OccurrenceState.Due, Everyday)], new Dictionary<Guid, CategoryEntity>());

        Assert.Equal([(500_00, 300_00), (200_00, 0)], route.Movements.Select(m => (m.Cents, m.OneWayCents)));
        Assert.Equal(200_00, Assert.Single(route.Loops).Cents);
    }

    [Fact]
    public void A_band_is_an_outline_until_it_is_seen_and_says_when_it_was_not()
    {
        PlannedMovement[] planned = [Move("a", "b", 650_00, OccurrenceState.Missed), Move("b", "c", 600_00, OccurrenceState.Paid, OccurrenceState.Late), Move("a", "c", 300_00, OccurrenceState.Due), Move("a", "d", 200_00, OccurrenceState.Paid)];
        var flow = new GetFlowResponse { Period = FlowPeriod.Month, From = Day(1), To = Day(30), Movements = { planned.Select(p => p.Movement) } };

        var picture = FlowPicture.Of(flow, planned)!;

        var bands = picture.Bands.Where(b => b.Kind != BandKind.Balance).OrderByDescending(b => b.Thickness).ToList();
        Assert.Equal([(BandLook.NotSeen, "$650.00 not seen"), (BandLook.NotSeen, "$600.00, 1 of 2 not seen"), (BandLook.ToCome, "$300.00"), (BandLook.Seen, "$200.00")], bands.Select(b => (b.Look, b.Label)));
        Assert.Equal("Account a to Account b: Planned $650.00, 1 transfer, 5 Nov. Not seen", bands[0].Title);
        Assert.All(FlowPicture.Of(flow)!.Bands, b => Assert.Equal(BandLook.Seen, b.Look));
    }

    [Fact]
    public void What_is_planned_to_come_back_has_a_lane_of_its_own_when_both_ways_are_drawn()
    {
        PlannedMovement[] planned = [Move("a", "b", 500_00, OccurrenceState.Paid), Move("b", "a", 200_00, OccurrenceState.Due)];
        (planned[0].Movement.OneWayCents, planned[1].Movement.OneWayCents) = (300_00, 0);
        var flow = new GetFlowResponse { Period = FlowPeriod.Month, From = Day(1), To = Day(30), Movements = { planned.Select(p => p.Movement) } };

        var back = Assert.Single(FlowPicture.Of(flow, planned, both: true)!.Bands, b => b.IsBack);
        Assert.Equal((BandLook.ToCome, "$200.00 back"), (back.Look, back.Label));
        Assert.StartsWith("Account b to Account a: Planned $200.00 back, 1 transfer, 5 Nov", back.Title, StringComparison.Ordinal);
        Assert.DoesNotContain(FlowPicture.Of(flow, planned)!.Bands, b => b.IsBack);
    }

    private static PlannedMovement Move(string from, string to, long cents, params OccurrenceState[] states) => new()
    {
        Movement = new() { From = End(from), To = End(to), AmountCents = cents, OneWayCents = cents, Count = states.Length, FirstDate = Day(5), LastDate = Day(5) },
        Dues = { states.Select(s => new Occurrence { State = s, Due = Day(5) }) },
    };

    private static FlowEnd End(string name) => new() { Kind = FlowEndKind.Account, AccountId = new Guid(name[0], 0, 0, new byte[8]).ToString(), Name = "Account " + name };
    private static Google.Type.Date Day(int day) => new DateOnly(2026, 11, day).ToProto();
    private static AccountEntity Account(string name, BalanceSource source = BalanceSource.Transactions) => new() { Id = Guid.NewGuid(), Name = name, Institution = "", Source = source };

    private static ItemOccurrence Due(AccountEntity account, long cents, OccurrenceState state, AccountEntity? other = null, CategoryEntity? category = null)
    {
        var item = new RecurringItemEntity { Id = Guid.NewGuid(), Name = "Item", MatchText = "ITEM", Account = account, AccountId = account.Id, OtherAccount = other, OtherAccountId = other?.Id, CategoryId = category?.Id };
        return new(item, new(item.Id, new(2026, 11, 5), cents, state));
    }
}
