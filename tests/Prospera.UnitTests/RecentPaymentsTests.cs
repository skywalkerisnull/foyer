using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Flows;
using Prospera.Server.Forecasts;
using Prospera.Server.Transactions;

namespace Prospera.UnitTests;

public class RecentPaymentsTests
{
    private static readonly DateOnly Start = new(2026, 12, 28);
    /// <summary>Thirteen, 28 September to 27 December.</summary>
    private static readonly Weeks Recent = new(new(2026, 9, 28), new(2026, 12, 27));
    private static readonly DateOnly Long = new(2025, 1, 1);
    private static readonly Guid Everyday = Guid.NewGuid();

    private static Payment Paid(DateOnly on, long cents, string text, Guid? account = null) => new(Guid.NewGuid(), account ?? Everyday, on, cents, text);

    private static GoingOn Of(bool moneyOut, DateOnly since, params Payment[] all) => RecentPayments.Of([.. all.Where(p => p.On >= Recent.From && p.On <= Recent.To)], all, Recent, moneyOut, since);

    private static IEnumerable<DateOnly> Every(int days, DateOnly first) => Enumerable.Range(0, 92).Select(i => first.AddDays(i * days)).TakeWhile(d => d <= Recent.To);

    [Fact]
    public void Rent_under_each_month_is_no_one_off()
    {
        var months = Of(true, Long, Paid(new(2026, 10, 1), -2_000_00, "Rent Oct"), Paid(new(2026, 11, 1), -2_000_00, "Rent Nov"), Paid(new(2026, 12, 1), -2_000_00, "Rent Dec"));
        var words = Of(true, Long, Paid(new(2026, 10, 1), -2_000_00, "To the agent"), Paid(new(2026, 11, 1), -2_050_00, "House"), Paid(new(2026, 12, 1), -2_000_00, "Lease"));

        Assert.Equal((-6_000_00, 0), (months.Cents, months.Once.Count));
        Assert.Equal((-6_050_00, 0), (words.Cents, words.Once.Count));
    }

    [Theory]
    [InlineData("ANY MOTORS OCT 1234", "any motors", true)]
    [InlineData("Rent September", "Rent sept.", true)]
    [InlineData("Any Motors", "Any Insurer", false)]
    public void Months_and_numbers_are_not_words(string one, string other, bool same) => Assert.Equal(same, RecentPayments.Words(one) == RecentPayments.Words(other));

    [Fact]
    public void A_car_bought_once_is_not_repeated()
    {
        var went = Of(true, Long, Paid(new(2026, 11, 3), -30_000_00, "Any Motors"), Paid(new(2026, 11, 10), -100_00, "Corner store"));

        Assert.Equal(-100_00, went.Cents);
        Assert.Equal([30_000_00], went.Once);
    }

    [Fact]
    public void With_few_records_a_big_payment_counts_and_is_said()
    {
        var went = Of(true, Recent.From.AddDays(-90), Paid(new(2026, 11, 3), -30_000_00, "Any Motors"));

        Assert.Equal((-30_000_00, 0), (went.Cents, went.Once.Count));
        Assert.Equal([30_000_00], went.Unsure);
    }

    /// <summary>$8,000 came a year ago as well. In 13 weeks that is a quarter of it.</summary>
    [Fact]
    public void A_yearly_bonus_is_worth_its_part_of_the_year()
    {
        var came = Of(false, Long, Paid(new(2025, 11, 4), 8_000_00, "Bonus"), Paid(new(2026, 11, 3), 8_000_00, "Bonus"));

        Assert.Equal((2_000_00, 0), (came.Cents, came.Once.Count));
    }

    [Fact]
    public void A_bonus_worded_like_a_pay_is_a_one_off()
    {
        var pays = Every(28, new(2026, 6, 5)).Select(d => Paid(d, 3_000_00, "Any Employer")).ToList();

        Assert.Equal([25_000_00], Of(false, Long, [.. pays, Paid(new(2026, 12, 9), 25_000_00, "Any Employer")]).Once);
        Assert.False(RecentPayments.HasSameWords(Paid(Start, 5_000_00, "Any Employer"), pays[0]));
        Assert.True(RecentPayments.HasSameWords(Paid(Start, 4_400_00, "Any Employer"), pays[0]));
    }

    /// <summary>Seven of them fall in these weeks, and thirteen weeks have six and a half.</summary>
    [Fact]
    public void Seven_fortnightly_pays_count_as_six_and_a_half()
    {
        var pays = Every(14, new(2026, 10, 2)).Select(d => Paid(d, 2_000_00, "Any Employer")).ToArray();

        Assert.Equal(7, pays.Length);
        Assert.InRange(Of(false, Long, pays).Cents, 12_999_00, 13_001_00);
        // Weekly ones are as many as there are, and so are those that ended.
        Assert.Equal(13 * 500_00, Of(false, Long, [.. Every(7, new(2026, 9, 30)).Select(d => Paid(d, 500_00, "Any Employer"))]).Cents);
        Assert.Equal(5 * 500_00, Of(false, Long, [.. Every(7, new(2026, 9, 30)).Take(5).Select(d => Paid(d, 500_00, "Any Employer"))]).Cents);
    }

    [Fact]
    public void Every_date_that_nothing_paid_is_missing_not_only_most_of_them()
    {
        DateOnly[] due = [.. Every(14, new(2026, 10, 2))];

        Assert.Equal([due[2]], RecentPayments.Missing(due, due.Where(d => d != due[2]).Select(d => d.AddDays(1)), [], Start));
        // The last may still come, unless something came around then.
        Assert.Empty(RecentPayments.Missing(due, due[..^1], [], Start));
        Assert.Equal([due[^1]], RecentPayments.Missing(due, due[..^1], [due[^1]], Start));
    }

    [Theory]
    [InlineData(900_00, 0, 0, 0, 900_00)]
    [InlineData(1_000_00, 200_00, 100_00, 0, 700_00)]
    [InlineData(50_00, 200_00, 100_00, 0, -200_00)]
    public void What_moved_by_hand_is_besides_the_recurring_transfers(long forward, long back, long missingForward, long missingBack, long net) =>
        Assert.Equal(net, RecentPayments.NetMoved(forward, back, missingForward, missingBack));

    [Theory]
    [InlineData(AccountKind.Transaction, false, true)]
    [InlineData(AccountKind.Transaction, true, false)]
    [InlineData(AccountKind.Savings, false, false)]
    public void An_everyday_account_that_becomes_an_offset_stays_in_its_budget(AccountKind kind, bool isAnswered, bool stays) =>
        Assert.Equal(stays, OffsetPeriodsOf.StaysInBudget(new() { Name = "Any", Institution = "", Kind = kind, Source = BalanceSource.Transactions }, isAnswered));

    [Theory]
    [InlineData("Any Employer", null, false, true)]
    [InlineData("Bank interest", null, false, false)]
    [InlineData("Any bank", "Interest", false, false)]
    [InlineData("Bank interest", null, true, true)]
    public void Months_can_go_by_any_income_but_interest(string name, string? category, bool isSomeones, bool offered) =>
        Assert.Equal(offered, FlowGrpcService.IsPay(new() { Name = name, MatchText = "", Account = null!, PersonId = isSomeones ? Guid.NewGuid() : null, Category = category is null ? null : new() { Name = category, Group = "" } }));

    /// <summary>
    /// Alex and Sam, by the week. In from outside: Alex's pay of $2,600 a fortnight, $1,300, and $650 that Sam sends from an account that isn't here: $1,950.
    /// Out: $400 of groceries on the joint card and the yearly insurance of $2,600, $50: $450. The loan takes $1,050, in two transfers of $750 and $300.
    /// Between: Alex sends the joint account $100 that recurs and $900 by hand, and two equal moves from the offset are $1,000, $76.93.
    /// </summary>
    [Fact]
    public void A_whole_household_comes_to_what_its_weeks_do()
    {
        var (alexs, joint, card, offset) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (weekly, pays) = (Every(7, new(2026, 9, 30)).ToList(), Every(14, new(2026, 10, 2)).ToList());

        // Two equal moves on one day: as many transfers as there are, whichever is whose.
        Candidate[] moves = [.. new[] { offset, offset }.Select(a => new Candidate(Guid.NewGuid(), a, new(2026, 11, 14), -500_00)), .. new[] { joint, joint }.Select(a => new Candidate(Guid.NewGuid(), a, new(2026, 11, 14), 500_00))];
        var pairs = TransferMatcher.Most(TransferMatcher.Suggest(moves));
        Assert.Equal(4, pairs.SelectMany(p => new[] { p.OutId, p.InId }).Distinct().Count());

        // Alex: one of seven pays came under other words. The item pays it, so it isn't other money.
        var adjusted = Paid(pays[3], 2_600_00, "Salary adjusted", alexs);
        var missing = RecentPayments.Missing(pays, pays.Where(p => p != pays[3]), [adjusted.On], Start).Count * 2_600_00L;
        Assert.Equal(0, Recent.Average(Of(false, Long, adjusted).Cents - missing, moneyOut: false));

        // Joint: Sam's money, the groceries, the insurance and a car.
        var came = Of(false, Long, [.. weekly.Select(d => Paid(d, 650_00, "From Sam", joint))]);
        var went = Of(true, Long, [.. weekly.Select(d => Paid(d, -400_00, "Groceries", card)), Paid(new(2025, 11, 4), -2_600_00, "Any Insurer 1111", joint), Paid(new(2026, 11, 3), -2_600_00, "Any Insurer 2222", joint),
            Paid(new(2026, 10, 20), -20_000_00, "Any Motors", joint)]);
        Assert.Equal([20_000_00], went.Once);

        var alexPay = 2_600_00L * 26 / 52;
        var loan = TermRepayments.Of([new(Guid.NewGuid(), joint, 750_00, 52), new(Guid.NewGuid(), joint, 300_00, 52)], joint, 1_050_00 * 52, 52);
        var byHand = RecentPayments.NetMoved(weekly.Count * 900_00L, 0, RecentPayments.Missing(weekly, weekly, weekly, Start).Count * 100_00L, 0);

        Assert.Equal(1_950_00, alexPay + Recent.Average(came.Cents, moneyOut: false));
        Assert.Equal(450_00, Recent.Average(-went.Cents, moneyOut: true));
        Assert.Equal((1_050_00, 0), (loan.Sum(p => p.TowardCents), loan.Sum(p => p.BesidesCents)));
        Assert.Equal((900_00, 76_93), (Recent.Average(byHand, moneyOut: true), Recent.Average(pairs.Count * 500_00L, moneyOut: true)));
    }
}
