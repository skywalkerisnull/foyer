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
        Assert.Equal((new DateOnly(2026, 11, 3), -30_000_00), Assert.Single(went.Unsure) is var one ? (one.On, one.Cents) : default);
    }

    /// <summary>$8,000 came a year ago as well. In 13 weeks that is a quarter of it.</summary>
    [Fact]
    public void A_yearly_bonus_is_worth_its_part_of_the_year()
    {
        var came = Of(false, Long, Paid(new(2025, 11, 4), 8_000_00, "Bonus"), Paid(new(2026, 11, 3), 8_000_00, "Bonus"));

        Assert.Equal((2_000_00, 0), (came.Cents, came.Once.Count));
        Assert.Equal([8_000_00], came.Seldom);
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

    private static GoingOn Moved(params IEnumerable<(DateOnly On, long Cents)> moves) => RecentPayments.Moved([.. moves.Where(m => m.On <= Recent.To).Select(m => Paid(m.On, m.Cents, ""))], Recent, Long);

    /// <summary>What an average of these weeks makes of transfers one way, by the week, and what they really come to.</summary>
    [Fact]
    public void Someone_who_saves_steadily_goes_on_saving_after_a_large_withdrawal()
    {
        var into = Moved(Every(7, new(2025, 10, 1)).Select(d => (d, 200_00L)));
        var from = Moved((new(2026, 11, 30), 6_000_00));

        Assert.Equal([6_000_00], from.Once);
        Assert.Equal(200_00, Recent.Average(RecentPayments.NetMoved(into.Cents, from.Cents, 0, 0), moneyOut: true));
        // A large sum put in once is no more a habit.
        Assert.Equal(200_00, Recent.Average(Moved([.. Every(7, new(2025, 10, 1)).Select(d => (d, 200_00L)), (new(2026, 11, 30), 9_000_00)]).Cents, moneyOut: true));
    }

    /// <summary>
    /// $200 saved a fortnight, and about six of them taken out again a few times a year: over the year the savings rise. Two of those fall in 13 weeks as easily as one, and don't make eight a year.
    /// </summary>
    [Theory]
    [InlineData(-4)]
    [InlineData(-3)]
    [InlineData(-2)]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public void Two_of_a_few_large_withdrawals_a_year_are_no_two_a_quarter(int later)
    {
        (int WeeksAgo, long Cents)[] taken = [(61, 1_300_00), (47, 1_200_00), (24, 1_300_00), (12, 1_150_00), (5, 1_250_00)];
        var into = Moved(Every(14, new DateOnly(2026, 12, 22).AddDays(-14 * 52)).Select(d => (d, 200_00L)));
        var from = Moved(taken.Select(t => (Start.AddDays(-7 * (t.WeeksAgo + later)), t.Cents)));

        // Four in the year, $4,900, are $94.23 a week, and the fifth is a little more than a year ago. It was $184.62.
        Assert.InRange(Recent.Average(from.Cents, moneyOut: true), 94_00, 105_00);
        Assert.True(RecentPayments.NetMoved(into.Cents, from.Cents, 0, 0) > 0);
        Assert.True(from.IsByYear);
        Assert.Empty(from.Once);
    }

    /// <summary>What a year says nothing of goes by these weeks, as it did: each begins so many weeks before today, and is told in days before that.</summary>
    [Theory]
    // An old one, and a habit since: $231 a week.
    [InlineData(230_77, "1120:1000 82:1000 37:1000 19:1000")]
    [InlineData(230_77, "300:1000 82:1000 37:1000 19:1000")]
    // Four weeks of leave from savings, alone and in a year with three others.
    [InlineData(307_70, "40:1000 33:1000 26:1000 19:1000")]
    [InlineData(307_70, "310:1100 220:900 130:1200 40:1000 33:1000 26:1000 19:1000")]
    // Each month since two months ago, alone and after three others.
    [InlineData(230_77, "53:1500 23:1500")]
    [InlineData(230_77, "310:1100 220:1400 130:1200 53:1500 23:1500")]
    // Each month, with days that move.
    [InlineData(346_16, "330:1500 301:1500 268:1500 240:1500 208:1500 181:1500 149:1500 120:1500 88:1500 60:1500 28:1500")]
    // Work on a house in the spring, and then two others: three together don't make a year of it.
    [InlineData(230_77, "170:1500 156:2000 142:1300 70:1500 20:1500")]
    public void What_goes_on_now_goes_by_these_weeks(long weekly, string daysAgoAndDollars)
    {
        var from = Moved(daysAgoAndDollars.Split(' ').Select(m => m.Split(':')).Select(m => (Start.AddDays(-int.Parse(m[0])), long.Parse(m[1]) * 100)));

        Assert.Equal(weekly, Recent.Average(from.Cents, moneyOut: true));
        Assert.False(from.IsByYear);
    }

    /// <summary>With nothing new, four a year aren't eight a year on the day after the oldest was a year ago. It counts for less day by day until it isn't looked for.</summary>
    [Fact]
    public void The_oldest_leaves_the_year_without_a_jump()
    {
        long On(int oldest) => Recent.Average(Moved(new[] { oldest, 330, 200, 65, 19 }.Select(d => (Start.AddDays(-d), 1_250_00L))).Cents, moneyOut: true);
        long[] days = [.. Enumerable.Range(340, 140).Select(On)];

        Assert.All(days.Zip(days.Skip(1)), d => Assert.InRange(d.First - d.Second, -1_00, 1_00));
        Assert.InRange(days[0], 119_00, 121_00);
        Assert.InRange(days[^1], 95_00, 97_00);
    }

    /// <summary>A habit that began part-way through the year goes by how often it came since, and not by the empty months before it. In these weeks alone it was $231 a week.</summary>
    [Theory]
    [InlineData(250_00, 250_01, "182 140 98 56 14")]
    [InlineData(250_00, 250_01, "266 224 182 140 98 56 14")]
    // Each month since June, with November's missed.
    [InlineData(280_00, 290_00, "206 176 145 115 84 23")]
    public void A_habit_begun_within_the_year_goes_by_the_time_since(long least, long most, string daysAgo)
    {
        var from = Moved(daysAgo.Split(' ').Select(d => (Start.AddDays(-int.Parse(d)), 1_500_00L)));

        Assert.InRange(Recent.Average(from.Cents, moneyOut: true), least, most);
        Assert.True(from.IsByYear);
    }

    /// <summary>Quarterly ones a few days early or late come twice in 13 weeks now and then, which was $231 a week for $115.</summary>
    [Fact]
    public void Two_quarters_in_the_weeks_are_no_two_a_quarter()
    {
        var from = Moved(new[] { 360, 274, 181, 90, 2 }.Select(d => (Start.AddDays(-d), 1_500_00L)));

        Assert.InRange(Recent.Average(from.Cents, moneyOut: true), 115_00, 145_00);
    }

    /// <summary>With less than nine months of records nobody can say how many a year there are.</summary>
    [Theory]
    [InlineData(38, false)]
    [InlineData(39, true)]
    public void A_year_needs_nine_months_of_records(int weeks, bool isByYear)
    {
        Payment[] all = [.. new[] { 250, 160, 75, 30 }.Select(d => Paid(Start.AddDays(-d), 1_200_00, ""))];

        Assert.Equal(isByYear, RecentPayments.Moved(all, Recent, Start.AddDays(-7 * weeks)).IsByYear);
    }

    [Fact]
    public void What_is_saved_every_quarter_or_half_year_goes_on()
    {
        var quarters = Moved(Enumerable.Range(0, 5).Select(i => (new DateOnly(2026, 12, 8).AddDays(-91 * i), 1_500_00L)));
        // $4,000 each June and $7,000 each December is $11,000 a year, $211 a week.
        var halves = Moved((new(2024, 12, 10), 7_000_00), (new(2025, 6, 10), 4_000_00), (new(2025, 12, 10), 7_000_00), (new(2026, 6, 10), 4_000_00), (new(2026, 12, 10), 7_000_00));

        Assert.Equal((0, 0), (quarters.Once.Count, halves.Once.Count));
        Assert.InRange(Recent.Average(quarters.Cents, moneyOut: true), 115_00, 116_00);
        Assert.InRange(Recent.Average(halves.Cents, moneyOut: true), 200_00, 235_00);
    }

    /// <summary>What replaces something isn't counted besides it for longer than these weeks show, as before: these are sums, not one-offs.</summary>
    [Fact]
    public void Ordinary_transfers_are_the_sum_of_what_moved()
    {
        var raised = Moved([.. Every(7, new(2025, 10, 1)).Where(d => d < new DateOnly(2026, 11, 23)).Select(d => (d, 200_00L)), .. Every(7, new(2026, 11, 25)).Select(d => (d, 350_00L))]);
        var leave = Moved(Enumerable.Range(0, 4).Select(i => (new DateOnly(2026, 10, 7).AddDays(7 * i), 1_000_00L)));

        Assert.Equal((8 * 200_00) + (5 * 350_00), raised.Cents);
        Assert.Equal(4_000_00, leave.Cents);
    }

    /// <summary>What someone draws from their savings now goes on, whatever single transfer there was years ago.</summary>
    [Fact]
    public void One_old_transfer_does_not_thin_out_what_goes_on_now()
    {
        var uneven = Moved((new(2023, 12, 5), 1_000_00), (new(2026, 10, 6), 1_000_00), (new(2026, 11, 20), 1_000_00), (new(2026, 12, 8), 1_000_00));
        var months = Moved((new(2024, 12, 5), 2_000_00), (new(2026, 11, 5), 1_500_00), (new(2026, 12, 5), 1_500_00));

        Assert.Equal((3_000_00, 3_000_00), (uneven.Cents, months.Cents));
        Assert.Equal((0, 0), (uneven.Seldom.Count, months.Seldom.Count));
    }

    [Fact]
    public void In_the_first_two_months_a_large_one_counts_and_is_said()
    {
        Payment[] one = [Paid(new(2026, 12, 1), 3_000_00, "")];
        var weeks = new Weeks(new(2026, 11, 23), Recent.To);

        var early = RecentPayments.Moved(one, weeks, weeks.From);
        var later = RecentPayments.Moved(one, weeks, Recent.To.AddDays(-70));

        Assert.Equal((3_000_00, 0, 1), (early.Cents, early.Once.Count, early.Unsure.Count));
        Assert.Equal((0, 1, 0), (later.Cents, later.Once.Count, later.Unsure.Count));
    }

    [Fact]
    public void Two_large_ones_in_a_week_are_one_occasion()
    {
        var both = Moved((new(2026, 11, 30), 3_000_00), (new(2026, 12, 2), 2_000_00));

        Assert.Equal((0, 2), (both.Cents, both.Once.Count));
    }

    /// <summary>What someone calls it now, or a pay that rose, is still that pay: the recurring income has it already.</summary>
    [Theory]
    [InlineData(2_600_00, 2_600_00)]
    [InlineData(2_800_00, 2_600_00)]
    [InlineData(2_000_00, 2_000_00)]
    [InlineData(900_00, 0)]
    [InlineData(25_000_00, 0)]
    public void A_pay_under_other_words_comes_off_and_never_for_more_than_it_was(long cents, long off)
    {
        DateOnly[] due = [.. Every(14, new(2026, 10, 2))];

        Assert.Equal(off, RecentPayments.Unrecognised(due, due.Where(d => d != due[2]).Select(d => d.AddDays(1)), 2_600_00, [(due[2].AddDays(1), cents, cents)], Usual.Match));
        // Nothing came then, and one that isn't repeated isn't in the average to come off.
        Assert.Equal(0, RecentPayments.Unrecognised(due, due.Where(d => d != due[2]), 2_600_00, [], Usual.Match));
        Assert.Equal(0, RecentPayments.Unrecognised(due, due.Where(d => d != due[2]), 2_600_00, [(due[2], cents, 0)], Usual.Match));
    }

    /// <summary>$900 a week from someone else, while a pay of $3,000 a fortnight hasn't begun, or began again four weeks ago.</summary>
    [Fact]
    public void A_pay_that_is_new_takes_nothing_from_what_someone_else_pays_in()
    {
        DateOnly[] due = [.. Every(14, new(2026, 10, 2))];
        var others = Every(7, new(2026, 9, 30)).Select(d => (d, 900_00L, 900_00L)).ToList();

        Assert.Equal(0, RecentPayments.Unrecognised(due, [], 3_000_00, others, Usual.Match));
        Assert.Equal(0, RecentPayments.Unrecognised(due, due[^2..], 3_000_00, others, Usual.Match));
    }

    /// <summary>One payment stands for one date.</summary>
    [Fact]
    public void One_payment_comes_off_once()
    {
        DateOnly[] due = [new(2026, 10, 2), new(2026, 10, 9)];

        Assert.Equal(500_00, RecentPayments.Unrecognised(due, [], 500_00, [(new(2026, 10, 6), 500_00, 500_00)], Usual.Match));
    }

    /// <summary>$4,000 on the first of each month, and one a year before them that says nothing of how often it comes now.</summary>
    [Fact]
    public void Regular_payments_go_by_themselves_whatever_came_long_ago()
    {
        var months = new[] { Paid(new(2026, 10, 1), 4_000_00, "Any Client"), Paid(new(2026, 11, 1), 4_000_00, "Any Client"), Paid(new(2026, 12, 1), 4_000_00, "Any Client") };

        Assert.Equal(12_000_00, Of(false, Long, [Paid(new(2025, 11, 1), 4_000_00, "Any Client"), .. months]).Cents);
        Assert.Equal(12_000_00, Of(false, Long, months).Cents);
        Assert.Empty(Of(false, Long, months).Seldom);
        // Two don't show that yet, so they count for less, which is said.
        Assert.Equal(2, Of(false, Long, [Paid(new(2025, 11, 1), 4_000_00, "Any Client"), .. months[1..]]).Seldom.Count);
    }

    [Theory]
    [InlineData(900_00, 0, 0, 0, 900_00)]
    [InlineData(1_000_00, 200_00, 100_00, 0, 700_00)]
    [InlineData(50_00, 200_00, 100_00, 0, -200_00)]
    public void What_moved_by_hand_is_besides_the_recurring_transfers(long forward, long back, long theirsForward, long theirsBack, long net) =>
        Assert.Equal(net, RecentPayments.NetMoved(forward, back, theirsForward, theirsBack));

    /// <summary>An everyday account that is linked stays one, as bills and budgets go through it. Its row says that it is an offset.</summary>
    [Theory]
    [InlineData(AccountKind.Transaction, false)]
    [InlineData(AccountKind.Savings, true)]
    [InlineData(AccountKind.Offset, false)]
    public void Only_a_savings_account_becomes_an_offset_account_by_being_linked(AccountKind kind, bool becomes)
    {
        var account = new AccountEntity { Id = Guid.NewGuid(), Name = "Any", Institution = "", Kind = kind, Source = BalanceSource.Transactions };

        Assert.Equal(becomes, new List<AccountOffsetEntity> { new() { OffsetId = account.Id } }.BecomingOffset([account], new(2026, 12, 5)).Any());
        Assert.Empty(new List<AccountOffsetEntity> { new() { OffsetId = account.Id, To = new(2026, 12, 4) } }.BecomingOffset([account], new(2026, 12, 5)));
    }

    /// <summary>Changing the kind to make it an offset would take an everyday account out of its budget, which the form has to say.</summary>
    [Fact]
    public void An_accounts_form_says_what_changing_its_kind_does()
    {
        string Said(AccountKind kind, bool isOffset, bool hasLoan = true) => string.Join(" ", Prospera.Server.Web.AccountText.OnKindChange(kind, isOffset, hasLoan));

        Assert.Contains("needn't change its kind. Link it to the loan", Said(AccountKind.Transaction, false), StringComparison.Ordinal);
        Assert.Contains("Add the loan's rate and term, then link it", Said(AccountKind.Transaction, false, hasLoan: false), StringComparison.Ordinal);
        Assert.All([false, true], linked => Assert.Contains("takes it out of its budget and safe to spend", Said(AccountKind.Transaction, linked), StringComparison.Ordinal));
        Assert.Contains("to anything but offset, its loan counts it as an offset up to last night. To have it count after that, link it again.", Said(AccountKind.Transaction, true), StringComparison.Ordinal);
        Assert.Contains("If you change its kind, its loan", Said(AccountKind.Offset, true), StringComparison.Ordinal);
        Assert.Contains("puts it in its budget", Said(AccountKind.Savings, false), StringComparison.Ordinal);
        Assert.Empty(Said(AccountKind.CreditCard, false));
    }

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
        var pairs = TransferMatcher.Most(TransferMatcher.Suggest(moves, 3));
        Assert.Equal(4, pairs.SelectMany(p => new[] { p.OutId, p.InId }).Distinct().Count());

        // Alex: one of seven pays came under other words. The item pays it, so it isn't other money.
        var adjusted = Paid(pays[3], 2_600_00, "Salary adjusted", alexs);
        var other = Of(false, Long, adjusted);
        var theirs = RecentPayments.Unrecognised(pays, pays.Where(p => p != pays[3]), 2_600_00, [(adjusted.On, adjusted.Cents, other.Counted.GetValueOrDefault(adjusted.Id))], Usual.Match);
        Assert.Equal(0, Recent.Average(other.Cents - theirs, moneyOut: false));

        // Joint: Sam's money, the groceries, the insurance and a car.
        var came = Of(false, Long, [.. weekly.Select(d => Paid(d, 650_00, "From Sam", joint))]);
        var went = Of(true, Long, [.. weekly.Select(d => Paid(d, -400_00, "Groceries", card)), Paid(new(2025, 11, 4), -2_600_00, "Any Insurer 1111", joint), Paid(new(2026, 11, 3), -2_600_00, "Any Insurer 2222", joint),
            Paid(new(2026, 10, 20), -20_000_00, "Any Motors", joint)]);
        Assert.Equal([20_000_00], went.Once);

        var alexPay = 2_600_00L * 26 / 52;
        var loan = TermRepayments.Of([new(Guid.NewGuid(), joint, 750_00, 52), new(Guid.NewGuid(), joint, 300_00, 52)], joint, 1_050_00 * 52, 52);
        var byHand = RecentPayments.NetMoved(weekly.Count * 900_00L, 0, RecentPayments.Unrecognised(weekly, weekly, 100_00, weekly.Select(d => (d, 900_00L, 900_00L)), Usual.Match), 0);

        Assert.Equal(1_950_00, alexPay + Recent.Average(came.Cents, moneyOut: false));
        Assert.Equal(450_00, Recent.Average(-went.Cents, moneyOut: true));
        Assert.Equal((1_050_00, 0), (loan.Sum(p => p.TowardCents), loan.Sum(p => p.BesidesCents)));
        Assert.Equal((900_00, 76_93), (Recent.Average(byHand, moneyOut: true), Recent.Average(pairs.Count * 500_00L, moneyOut: true)));
    }

    /// <summary>Four weeks of rent at once are neither a one-off nor something that comes once a year, with a gap of four weeks. In an ordinary week, or from someone else, they are.</summary>
    [Theory]
    [InlineData("Any Agent", true, false, true)]
    [InlineData("Any Agent", true, true, true)]
    [InlineData("Any Agent", false, false, false)]
    [InlineData("Any Motors", true, false, false)]
    public void Four_weeks_paid_at_once_count_whole(string words, bool isGap, bool isYearly, bool counts)
    {
        DateOnly on = new(2026, 11, 2);
        bool IsAhead(DateOnly d, DateOnly from) => d >= from && d < from.AddDays(28);
        var each = Every(7, new(2025, 9, 1)).Where(d => !isGap || !(IsAhead(d, on) || (isYearly && IsAhead(d, on.AddDays(-364))))).Select(d => Paid(d, -500_00, "Any Agent"));

        var went = Of(true, Long, [.. each, Paid(on, isGap ? -2_000_00 : -2_100_00, words), .. isYearly ? [Paid(on.AddDays(-364), -2_000_00, words)] : Array.Empty<Payment>()]);

        Assert.Equal(counts ? 0 : 1, went.Once.Count);
        Assert.Empty(went.Seldom);
        Assert.Equal(counts ? 500_00 : isGap ? 9 * 500_00 / 13 : 500_00, Recent.Average(-went.Cents, moneyOut: true), 1.0);
    }

    /// <summary>25,000 that all say the same take well under a second. Each compared with every other took half a minute.</summary>
    [Fact]
    public void A_large_household_is_quick()
    {
        var (quarter, whole) = (Household(6_250), Household(25_000));

        Growth.StaysEven(() => Went(quarter), () => Went(whole));

        Assert.True(Went(whole) is { Cents: < 0, Once.Count: 0 });

        static List<Payment> Household(int count) => [.. Enumerable.Range(0, count).Select(i => Paid(new DateOnly(2026, 1, 1).AddDays(i % 350), -73_910_00 - i, $"Shop {i}"))];
        static GoingOn Went(List<Payment> many) => RecentPayments.Of([.. many.Where(p => p.On >= Recent.From && p.On <= Recent.To)], many, Recent, true, Long);
    }
}
