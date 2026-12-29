using Prospera.Server.Forecasts;

namespace Prospera.UnitTests;

/// <summary>What accounts with old records lack, worked out by hand.</summary>
public class MissingDaysTests
{
    private static readonly Guid Everyday = Guid.Parse("00000000-0000-0000-0000-000000000001"), Card = Guid.Parse("00000000-0000-0000-0000-000000000002");
    /// <summary>13 weeks up to Sunday 27 December. The card's records end four weeks before.</summary>
    private static readonly Weeks Weeks = new(new(2026, 9, 28), new(2026, 12, 27));
    private static readonly DateOnly CardEnds = new(2026, 11, 29);

    private static List<(Guid, DateOnly, long, bool)> Weekly(Guid account, long cents, int from, int to) => [.. Enumerable.Range(from, to - from).Select(w => (account, Weeks.From.AddDays((7 * w) + 3), cents, false))];

    [Fact]
    public void An_account_that_ends_before_the_others_has_its_own_weeks_and_lacks_its_own_part()
    {
        // $300 a week in all 13, and $350 in nine: 3,900 + 3,150 x 13 / 9 = 3,900 + 4,550 = 8,450, which is 650 a week and not 542.31.
        var covered = MissingDays.Of(Weeks, [.. Weekly(Everyday, 300_00, 0, 13), .. Weekly(Card, 350_00, 0, 9)], new Dictionary<Guid, DateOnly> { [Card] = CardEnds });

        Assert.Equal((3_900_00L, 4_550_00L, 1_400_00L), (covered.ByAccount[Everyday], covered.ByAccount[Card], covered.AddedCents));
        Assert.Equal([Card], covered.Stretched);
        // 28 days of its 350 of the 650.
        Assert.Equal([KeyValuePair.Create(Card, 1_400_00L)], MissingDays.Lacking(650_00, covered, new Dictionary<Guid, int> { [Card] = 28 }, Everyday, moneyOut: true));
    }

    /// <summary>One category's part of it, $100 a week on the card for nine weeks: 900 x 13 / 9 = 1,300, so 400 more. What was paid from the account that goes on is as it is.</summary>
    [Fact]
    public void A_part_of_what_was_spent_is_stretched_by_its_own_payments() =>
        Assert.Equal(400_00, MissingDays.Added(Weeks, [.. Weekly(Everyday, 300_00, 0, 13), .. Weekly(Card, 100_00, 0, 9)], new Dictionary<Guid, DateOnly> { [Card] = CardEnds }, [Card]));

    /// <summary>$280 for 28 days, 27 of them in December, which has twice a usual day, and one in November, which has nine tenths: 27 x 20 + 9 = 549.</summary>
    [Fact]
    public void Days_in_a_dear_month_lack_more() =>
        Assert.Equal(549_00, MissingDays.InMonths(280_00, 28, new(2026, 12, 28), [.. Enumerable.Repeat(9_000, 11), 20_000]));

    [Fact]
    public void The_week_that_the_records_end_in_is_left_out()
    {
        // The card ends on Wednesday 2 December, with $50 in that week: it goes by the nine before.
        var covered = MissingDays.Of(Weeks, [.. Weekly(Everyday, 300_00, 0, 13), .. Weekly(Card, 350_00, 0, 9), (Card, new(2026, 12, 2), 50_00, false)], new Dictionary<Guid, DateOnly> { [Card] = new(2026, 12, 2) });

        Assert.Equal((4_550_00L, 1_350_00L), (covered.ByAccount[Card], covered.AddedCents));
    }

    /// <summary>The others went from $300 to so much a week. The card had $350, and half of that is $175.</summary>
    [Theory]
    [InlineData(474_99, true)]
    [InlineData(475_00, false)]
    public void One_that_the_others_took_over_from_is_not_stretched(long after, bool isStretched)
    {
        var covered = MissingDays.Of(Weeks, [.. Weekly(Everyday, 300_00, 0, 9), .. Weekly(Everyday, after, 9, 13), .. Weekly(Card, 350_00, 0, 9)], new Dictionary<Guid, DateOnly> { [Card] = CardEnds });

        Assert.Equal(isStretched ? 1_400_00L : 0, covered.AddedCents);
        // And nothing is filled in for it: the others have shown what was spent since.
        Assert.Equal(isStretched ? [Card] : [], MissingDays.Lacking(650_00, covered, new Dictionary<Guid, int> { [Card] = 28 }, Everyday, moneyOut: true).Keys);
    }

    /// <summary>With three weeks left nobody can say what a fourth would have been, so an account that isn't used any more fades out as its weeks go by.</summary>
    [Theory]
    [InlineData(4, 350_00L * 13)]
    [InlineData(3, 350_00L * 3)]
    [InlineData(0, 0L)]
    public void An_unused_account_fades_out(int weeks, long comesTo)
    {
        var covered = MissingDays.Of(Weeks, [.. Weekly(Everyday, 300_00, 0, 13), .. Weekly(Card, 350_00, 0, weeks)], new Dictionary<Guid, DateOnly> { [Card] = Weeks.From.AddDays((7 * weeks) - 1) });

        Assert.Equal(comesTo, covered.ByAccount.GetValueOrDefault(Card));
    }

    /// <summary>
    /// All files are eight weeks old, the card's from a few days before everyday's, whose week after that was a dear one. Nothing says that either took over from the other.
    /// </summary>
    [Fact]
    public void Accounts_that_are_all_old_take_over_from_none()
    {
        var ends = new Dictionary<Guid, DateOnly> { [Everyday] = Weeks.From.AddDays((7 * 5) + 5), [Card] = Weeks.From.AddDays((7 * 5) - 2) };
        // The card has four full weeks, everyday five, and $900 in the fifth.
        var covered = MissingDays.Of(Weeks, [.. Weekly(Everyday, 300_00, 0, 4), .. Weekly(Everyday, 900_00, 4, 5), .. Weekly(Card, 350_00, 0, 4)], ends);

        Assert.Empty(covered.Moved);
        // 2,100 x 13 / 5 and 1,400 x 13 / 4.
        Assert.Equal((5_460_00L, 4_550_00L), (covered.ByAccount[Everyday], covered.ByAccount[Card]));
        // Eight weeks of the card's 350, in 770 a week.
        Assert.Equal(2_800_00, MissingDays.Lacking(770_00, covered, new Dictionary<Guid, int> { [Everyday] = 51, [Card] = 56 }, Everyday, moneyOut: true)[Card]);
    }

    /// <summary>The card's file is a month old, so the $1,400 that paid it since has no other side and counts as spending: it stands for what the card bought.</summary>
    [Fact]
    public void A_card_payment_that_is_not_marked_stands_for_what_the_card_bought()
    {
        var covered = MissingDays.Of(Weeks, [.. Weekly(Everyday, 300_00, 0, 13), (Everyday, Weeks.From.AddDays(80), 1_400_00, false), .. Weekly(Card, 350_00, 0, 9)], new Dictionary<Guid, DateOnly> { [Card] = CardEnds });

        Assert.Equal([Card], covered.Moved);
        Assert.Equal((5_300_00L, 3_150_00L, 0L), (covered.ByAccount[Everyday], covered.ByAccount[Card], covered.AddedCents));
        Assert.Empty(MissingDays.Lacking(650_00, covered, new Dictionary<Guid, int> { [Card] = 28 }, Everyday, moneyOut: true));
    }

    /// <summary>Two weeks are too few to stretch, and enough to see that the others took over.</summary>
    [Fact]
    public void One_that_stopped_long_ago_is_taken_over_too()
    {
        var covered = MissingDays.Of(Weeks, [.. Weekly(Everyday, 300_00, 0, 2), .. Weekly(Everyday, 650_00, 2, 13), .. Weekly(Card, 350_00, 0, 2)], new Dictionary<Guid, DateOnly> { [Card] = Weeks.From.AddDays(13) });

        Assert.Equal([Card], covered.Moved);
        Assert.Empty(MissingDays.Lacking(650_00, covered, new Dictionary<Guid, int> { [Card] = 77 }, Everyday, moneyOut: true));
    }

    /// <summary>A yearly bill of $900 on the card counts for $225 of the 13 weeks already: 350 x 13 + 225.</summary>
    [Fact]
    public void What_counts_for_all_the_weeks_already_is_not_stretched()
    {
        var covered = MissingDays.Of(Weeks, [.. Weekly(Everyday, 300_00, 0, 13), .. Weekly(Card, 350_00, 0, 9), (Card, Weeks.From.AddDays(9), 225_00, true)], new Dictionary<Guid, DateOnly> { [Card] = CardEnds });

        Assert.Equal((4_775_00L, 1_400_00L), (covered.ByAccount[Card], covered.AddedCents));
    }

    [Fact]
    public void Nothing_changes_where_no_records_are_old()
    {
        var covered = MissingDays.Of(Weeks, [.. Weekly(Everyday, 300_00, 0, 13), .. Weekly(Card, 350_00, 0, 9)], new Dictionary<Guid, DateOnly>());

        Assert.Equal((0L, 0), (covered.AddedCents, covered.Stretched.Count));
        Assert.Empty(MissingDays.Lacking(543_00, covered, new Dictionary<Guid, int>(), Everyday, moneyOut: true));
    }

    /// <summary>$100.00 a week for 10 days is $142.857: a cent more going out and less coming in. With no records it is all the main account's.</summary>
    [Theory]
    [InlineData(true, 142_86)]
    [InlineData(false, 142_85)]
    public void It_errs_towards_caution(bool moneyOut, long cents)
    {
        Assert.Equal(cents, MissingDays.Lacking(100_00, null, new Dictionary<Guid, int> { [Everyday] = 10 }, Everyday, moneyOut)[Everyday]);
        Assert.Equal(cents, MissingDays.Part(100_00, 10, moneyOut));
    }
}
