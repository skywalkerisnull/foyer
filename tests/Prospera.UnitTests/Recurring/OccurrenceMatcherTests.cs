using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Recurring;

namespace Prospera.UnitTests.Recurring;

public class OccurrenceMatcherTests
{
    private static readonly Guid Account = Guid.NewGuid();
    private static readonly Guid Item = Guid.NewGuid();
    private static readonly DateOnly Due = new(2026, 12, 12);
    private static readonly DateOnly Today = new(2026, 12, 25);

    private static ItemDue Bill(DateOnly? due = null, long cents = -8900, bool varies = false, Guid? item = null) => new(item ?? Item, due ?? Due, cents, varies, Account, "INTERNET");

    private static Candidate Paid(int day, long cents = -8900, string text = "CARD INTERNET CO", Guid? account = null) =>
        new(Guid.NewGuid(), account ?? Account, new(2026, 12, day), cents, text);

    private static DueOccurrence MatchOne(ItemDue due, params Candidate[] transactions) => Assert.Single(OccurrenceMatcher.Match([due], transactions, [], Today, Usual.Match));

    [Theory]
    [InlineData(7, false)]
    [InlineData(8, true)]
    [InlineData(12, true)]
    [InlineData(18, true)]
    [InlineData(19, false)]
    public void Paid_from_four_days_before_to_six_after(int day, bool paid)
    {
        var transaction = Paid(day);

        var found = MatchOne(Bill(), transaction);

        Assert.Equal(paid ? new DueOccurrence(Item, Due, -8900, OccurrenceState.Paid, transaction.Id, -8900, transaction.Date) : new DueOccurrence(Item, Due, -8900, OccurrenceState.Late), found);
    }

    [Theory]
    [InlineData(-9345, false, true)] // Exactly 5% over.
    [InlineData(-9346, false, false)]
    [InlineData(-8455, false, true)]
    [InlineData(-8454, false, false)]
    [InlineData(-9400, false, false)]
    [InlineData(-9400, true, true)]
    [InlineData(-90000, true, true)]
    [InlineData(8900, false, false)]
    [InlineData(8900, true, false)]
    public void The_amount_must_be_close_unless_it_varies(long cents, bool varies, bool paid) =>
        Assert.Equal(paid ? OccurrenceState.Paid : OccurrenceState.Late, MatchOne(Bill(varies: varies), Paid(12, cents)).State);

    [Fact]
    public void What_is_dated_after_today_pays_nothing_yet_and_is_told_apart()
    {
        var (due, tomorrow) = (Today.AddDays(-1), Paid(26));

        var found = MatchOne(Bill(due), tomorrow);

        Assert.Equal((OccurrenceState.Late, null, tomorrow.Id, tomorrow.Date), (found.State, found.TransactionId, found.Ahead?.TransactionId, found.Ahead?.PaidOn));
        // One that is here already goes first, however near the other is.
        var here = Paid(21);
        Assert.Equal((OccurrenceState.Paid, here.Id), MatchOne(Bill(due), tomorrow, here) is var paid ? (paid.State, paid.TransactionId) : default);
    }

    [Fact]
    public void Another_account_or_text_pays_nothing() =>
        Assert.Equal(OccurrenceState.Late, MatchOne(Bill(), Paid(12, account: Guid.NewGuid()), Paid(12, text: "INTER NET")).State);

    [Fact]
    public void The_nearest_wins_and_a_tie_goes_to_the_earlier()
    {
        var (eleventh, thirteenth, tenth) = (Paid(11), Paid(13), Paid(10));

        Assert.Equal(eleventh.Id, MatchOne(Bill(), thirteenth, tenth, eleventh).TransactionId);
        Assert.Equal(thirteenth.Id, MatchOne(Bill(), thirteenth, tenth).TransactionId);
    }

    [Fact]
    public void One_transaction_pays_one_occurrence()
    {
        var weekly = new[] { Bill(new(2026, 12, 7)), Bill(new(2026, 12, 14)) };
        var (tenth, second) = (Paid(10), Paid(17));

        // The 10th is 3 days after the 7th and 4 before the 14th.
        Assert.Equal([tenth.Id, null], OccurrenceMatcher.Match(weekly, [tenth], [], Today, Usual.Match).Select(o => o.TransactionId));
        Assert.Equal([tenth.Id, second.Id], OccurrenceMatcher.Match(weekly, [second, tenth], [], Today, Usual.Match).Select(o => o.TransactionId));

        // Two items that look alike, due the same day, need two transactions.
        var twins = new[] { Bill(), Bill(item: Guid.NewGuid()) };
        Assert.Single(OccurrenceMatcher.Match(twins, [Paid(12)], [], Today, Usual.Match), o => o.State == OccurrenceState.Paid);
        Assert.Equal(2, OccurrenceMatcher.Match(twins, [Paid(12), Paid(12)], [], Today, Usual.Match).Select(o => o.TransactionId).Distinct().Count());
    }

    [Theory]
    [InlineData("2026-12-26", OccurrenceState.Due)]
    [InlineData("2026-12-25", OccurrenceState.Due)]
    [InlineData("2026-12-24", OccurrenceState.Late)]
    [InlineData("2026-12-11", OccurrenceState.Late)]
    [InlineData("2026-12-10", OccurrenceState.Missed)]
    public void Unpaid_goes_from_due_to_late_to_missed(string due, OccurrenceState state)
    {
        var found = MatchOne(Bill(DateOnly.Parse(due)));

        Assert.Equal((state, state is OccurrenceState.Due or OccurrenceState.Late), (found.State, found.IsOwing));
    }

    [Fact]
    public void Corrections_override_matching()
    {
        var (near, chosen) = (Paid(12), Paid(24, -20000, "SOMETHING ELSE"));

        var skipped = Assert.Single(OccurrenceMatcher.Match([Bill()], [near], [new(Item, Due, ExceptionKind.Skipped, null)], Today, Usual.Match));
        var paid = Assert.Single(OccurrenceMatcher.Match([Bill()], [near, chosen], [new(Item, Due, ExceptionKind.PaidBy, chosen.Id)], Today, Usual.Match));

        Assert.Equal(new DueOccurrence(Item, Due, -8900, OccurrenceState.Skipped, Corrected: true), skipped);
        Assert.Equal(new DueOccurrence(Item, Due, -8900, OccurrenceState.Paid, chosen.Id, -20000, chosen.Date, true), paid);
    }

    [Fact]
    public void A_chosen_transaction_pays_nothing_else_and_a_skipped_date_takes_none()
    {
        var other = Guid.NewGuid();
        var (first, second) = (Bill(), Bill(new(2026, 12, 14), item: other));
        var transaction = Paid(14);

        Assert.Equal([OccurrenceState.Paid, OccurrenceState.Late],
            OccurrenceMatcher.Match([first, second], [transaction], [new(Item, Due, ExceptionKind.PaidBy, transaction.Id)], Today, Usual.Match).Select(o => o.State));
        Assert.Equal([OccurrenceState.Paid, OccurrenceState.Skipped],
            OccurrenceMatcher.Match([first, second], [transaction], [new(other, new(2026, 12, 14), ExceptionKind.Skipped, null)], Today, Usual.Match).Select(o => o.State));
    }

    [Fact]
    public void The_first_and_last_dates_there_are_can_be_due()
    {
        Assert.Equal(OccurrenceState.Missed, MatchOne(Bill(DateOnly.MinValue)).State);
        Assert.Equal(OccurrenceState.Due, MatchOne(Bill(DateOnly.MaxValue)).State);
    }

    private static readonly Guid Joint = Guid.NewGuid();

    private static ItemDue Contribution(DateOnly? due = null, long cents = -230000, bool varies = false, Guid? item = null) =>
        new(item ?? Item, due ?? Due, cents, varies, Account, "TO JOINT", Joint);

    private static Candidate Row(Guid account, int day, long cents, string text = "OSKO", Guid? transfer = null, Guid? pair = null, bool sorted = false) =>
        new(Guid.NewGuid(), account, new(2026, 12, day), cents, text, transfer, pair, sorted);

    private static (bool, bool) Sides(DueOccurrence found) => (found.InAccount, found.Other is not null);

    [Fact]
    public void Each_account_of_a_transfer_shows_its_own_transaction()
    {
        var (left, arrived) = (Row(Account, 11, -230000, "TO JOINT"), Row(Joint, 13, 230000));

        var both = MatchOne(Contribution(), left, arrived);
        Assert.Equal((left.Id, -230000L, left.Date, arrived), (both.TransactionId, both.ActualCents, both.PaidOn, both.Other));
        Assert.Equal((true, false), Sides(MatchOne(Contribution(), left)));
        var only = MatchOne(Contribution(), arrived);
        Assert.Equal((OccurrenceState.Paid, arrived.Id, -230000L, arrived.Date), (only.State, only.TransactionId, only.ActualCents, only.PaidOn));
        Assert.Equal((false, true), Sides(only));
    }

    [Fact]
    public void What_arrives_is_known_by_its_text_its_link_or_its_exact_amount()
    {
        Assert.Equal(OccurrenceState.Paid, MatchOne(Contribution(), Row(Joint, 12, 235000, "TO JOINT")).State);
        Assert.Equal(OccurrenceState.Paid, MatchOne(Contribution(), Row(Joint, 12, 235000, transfer: Account)).State);
        Assert.Equal(OccurrenceState.Late, MatchOne(Contribution(), Row(Joint, 12, 235000)).State);
        Assert.Equal(OccurrenceState.Late, MatchOne(Contribution(), Row(Joint, 12, 230000, sorted: true)).State);
        Assert.Equal(OccurrenceState.Late, MatchOne(Contribution(), Row(Joint, 12, 230000, transfer: Guid.NewGuid())).State);
        Assert.Equal(OccurrenceState.Late, MatchOne(Contribution(), Row(Joint, 12, -230000, "TO JOINT")).State);
    }

    [Fact]
    public void A_transfer_confirmed_to_another_account_pays_nothing()
    {
        Assert.Equal(OccurrenceState.Late, MatchOne(Contribution(), Row(Account, 12, -230000, "TO JOINT", transfer: Guid.NewGuid())).State);
        Assert.Equal(OccurrenceState.Paid, MatchOne(Contribution(), Row(Account, 12, -230000, "TO JOINT", transfer: Joint)).State);
    }

    [Fact]
    public void The_other_half_comes_with_a_chosen_transaction()
    {
        var arrived = Row(Joint, 28, 99900);
        var left = Row(Account, 27, -99900, "SOMETHING ELSE", Joint, arrived.Id);
        arrived = arrived with { TransferAccountId = Account, PairId = left.Id };
        foreach (var chosen in new[] { left, arrived })
        {
            var found = Assert.Single(OccurrenceMatcher.Match([Contribution()], [left, arrived], [new(Item, Due, ExceptionKind.PaidBy, chosen.Id)], new(2026, 12, 28), Usual.Match));
            Assert.Equal((left.Id, arrived.Id, true), (found.TransactionId, found.Other?.Id, found.Corrected));
        }
    }

    [Fact]
    public void One_arrival_settles_one_of_two_contributions_alike()
    {
        ItemDue[] dues = [Contribution(), Contribution(item: Guid.NewGuid()) with { AccountId = Guid.NewGuid() }];

        Assert.Single(OccurrenceMatcher.Match(dues, [Row(Joint, 12, 230000)], [], Today, Usual.Match), o => o.State == OccurrenceState.Paid);
    }
}
