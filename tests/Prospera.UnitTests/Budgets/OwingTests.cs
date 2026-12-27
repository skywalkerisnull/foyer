using Prospera.Contracts.V1;
using Prospera.Server.Budgets;

namespace Prospera.UnitTests.Budgets;

/// <summary>
/// What is owed, with figures worked out by hand from the design's month: from 2 to 28 November Sam's card took $1,615.00,
/// of which $1,240.00 was for the household, and it was paid on 14 December.
/// </summary>
public class OwingTests
{
    private static readonly Guid Joint = new("00000000-0000-0000-0000-00000000000a"), Sam = new("00000000-0000-0000-0000-00000000000b"), Aubrey = new("00000000-0000-0000-0000-00000000000c");
    private static readonly DateOnly Start = new(2026, 11, 2);

    private static DateOnly On(int month, int day) => new(2026, month, day);

    private static Bought OnSamsCard(DateOnly date, long cents) => new(date, Joint, Sam, cents);

    private static Crossing Pay(DateOnly date, Guid from, Guid to, long cents) => new(Guid.NewGuid(), date, from, to, cents);

    private static readonly Bought[] November = [OnSamsCard(On(11, 7), 820_00), OnSamsCard(On(11, 14), 260_00), OnSamsCard(On(11, 21), 160_00)];

    [Theory]
    [InlineData(1_615_00, 1_240_00, 0)] // (a) all of the bill: $375.00 of it was Sam's own
    [InlineData(1_000_00, 1_000_00, 240_00)] // (b) part of it
    [InlineData(2_000_00, 1_240_00, 0)] // (c) more than it
    public void A_payment_pays_back_what_is_owed_and_the_rest_is_a_contribution(long pays, long paidBack, long left)
    {
        var payment = Pay(On(12, 14), Joint, Sam, pays);

        var owing = new Owing([], November, [payment]);

        Assert.Equal(1_240_00, owing.Owes(Joint, Sam, On(11, 30))); // (d)
        Assert.Equal(-1_240_00, owing.Owes(Sam, Joint, On(11, 30)));
        Assert.Equal(paidBack, owing.PaidBack(payment.Id));
        Assert.Equal(left, owing.Owes(Joint, Sam, On(12, 14)));
    }

    [Fact]
    public void A_refund_after_the_bill_was_paid_is_owed_the_other_way_and_the_next_contribution_pays_it()
    {
        var (bill, contribution) = (Pay(On(12, 14), Joint, Sam, 1_615_00), Pay(new(2027, 1, 15), Sam, Joint, 4_200_00));

        var owing = new Owing([], [.. November, OnSamsCard(On(12, 18), -60_00)], [bill, contribution]);

        Assert.Equal(-60_00, owing.Owes(Joint, Sam, On(12, 31))); // (e) Sam owes the household
        Assert.Equal(60_00, owing.PaidBack(contribution.Id)); // so $4,140.00 of the $4,200.00 is contributed
        Assert.Equal(0, owing.Owes(Joint, Sam, new(2027, 1, 15)));
    }

    [Fact]
    public void What_was_owed_on_the_first_day_is_paid_back_too()
    {
        var bill = Pay(On(12, 14), Joint, Sam, 1_710_00);

        var owing = new Owing([new(Start, Joint, Sam, 95_00, OwedKind.Opening)], November, [bill]);

        Assert.Equal(1_335_00, owing.PaidBack(bill.Id)); // (h) $1,240.00 and the $95.00; $375.00 is a contribution less
    }

    [Fact]
    public void The_order_things_came_in_changes_nothing_and_a_day_s_purchases_come_before_its_transfers()
    {
        Bought[] bought = [.. November, new(On(11, 21), Sam, Joint, 45_00)];
        Crossing[] paid = [Pay(On(11, 21), Joint, Sam, 700_00), Pay(On(11, 10), Joint, Sam, 500_00), Pay(On(12, 1), Joint, Sam, 900_00)];

        var (one, other) = (new Owing([], bought, paid), new Owing([], bought.Reverse(), paid.Reverse()));

        // $820.00 less $500.00 is $320.00. Then $260.00, $160.00 and $45.00 the other way: $695.00, which the $700.00 more than pays.
        Assert.Equal([695_00, 500_00, 0], paid.Select(p => one.PaidBack(p.Id)));
        Assert.Equal(paid.Select(p => one.PaidBack(p.Id)), paid.Select(p => other.PaidBack(p.Id)));
    }

    [Fact]
    public void Each_person_has_a_figure_of_their_own()
    {
        var toAubrey = Pay(On(11, 20), Joint, Aubrey, 300_00);

        var owing = new Owing([], [.. November, new(On(11, 9), Joint, Aubrey, 120_00), new(On(11, 9), Aubrey, Sam, 30_00)], [toAubrey]);

        Assert.Equal((120_00, 0, 1_240_00, 30_00),
            (owing.PaidBack(toAubrey.Id), owing.Owes(Joint, Aubrey, On(11, 30)), owing.Owes(Joint, Sam, On(11, 30)), owing.Owes(Aubrey, Sam, On(11, 30))));
    }

    [Fact]
    public void Who_a_purchase_is_for_goes_by_the_first_that_says_so()
    {
        var (card, everyday, groceries, hobbies) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var late = new DateOnly(2026, 12, 7);
        var sharing = new Sharing(Start, new Dictionary<Guid, Guid> { [card] = Sam, [everyday] = Joint }, new Dictionary<Guid, DateOnly> { [Joint] = Start, [Sam] = Start, [Aubrey] = late },
            new Dictionary<Guid, Guid> { [card] = Joint }, new Dictionary<Guid, Guid> { [hobbies] = Sam }, new Dictionary<(Guid, Guid), long>());
        var day = On(11, 20);

        Assert.Equal((Aubrey, ForReason.Purchase), sharing.Resolve(card, hobbies, Aubrey, late));
        Assert.Equal((Sam, ForReason.Category), sharing.Resolve(card, hobbies, null, day));
        Assert.Equal((Joint, ForReason.Account), sharing.Resolve(card, groceries, null, day));
        Assert.Equal((Joint, ForReason.Owner), sharing.Resolve(everyday, null, null, day));
        // Not before it starts, not for a budget that hasn't, and not while it is off.
        Assert.Equal((Sam, ForReason.Owner), sharing.Resolve(card, groceries, Joint, Start.AddDays(-1)));
        Assert.Equal((Sam, ForReason.Owner), sharing.Resolve(card, groceries, Aubrey, day));
        Assert.Equal((Sam, ForReason.Owner), (sharing with { From = null }).Resolve(card, groceries, Joint, day));
    }
}
