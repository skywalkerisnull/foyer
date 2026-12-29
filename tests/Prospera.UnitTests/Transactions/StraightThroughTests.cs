using Prospera.Server.Transactions;

namespace Prospera.UnitTests.Transactions;

/// <summary>Money that came into an account and was sent straight on. Every name, shop and amount is invented.</summary>
public class StraightThroughTests
{
    private const string Sender = "ALEXANDRA M EXAMPLE";
    private static readonly Guid Joint = Guid.NewGuid();
    private static readonly DateOnly First = new(2026, 3, 2);
    private static readonly Dictionary<(Guid, string), DateOnly> NoneBefore = [];
    private static readonly Dictionary<(Guid, string), DateOnly> Before = new() { [(Joint, Sender)] = new(2026, 1, 3) };

    private static ThroughRow Row(int day, long cents, string text, ThroughHold hold = ThroughHold.None, Guid? account = null) => new(Guid.NewGuid(), account ?? Joint, First.AddDays(day), cents, text, hold);

    private static IReadOnlyList<ThroughPair> Find(IReadOnlyList<ThroughRow> rows, Dictionary<(Guid, string), DateOnly>? confirmed = null, int days = 3) =>
        StraightThroughMatcher.Find(rows, new(rows.Where(r => r.AmountCents > 0).Select(r => r.Description)), days, confirmed ?? NoneBefore);

    private static ThroughDoubt DoubtOf(IReadOnlyList<ThroughRow> rows, Dictionary<(Guid, string), DateOnly>? confirmed = null, int days = 3) => Assert.Single(Find(rows, confirmed, days)).Doubt;

    [Fact]
    public void What_came_in_and_left_with_the_same_words_is_certain()
    {
        var (arrived, left) = (Row(0, 13_50, "ALEXANDRA M EXAMPLELifeline"), Row(0, -13_50, "ONLINE D7217 Lifeline EXAMPLE S"));

        Assert.Equal([new ThroughPair(left.Id, arrived.Id, ThroughDoubt.None, "both say Lifeline")], Find([left, arrived]));
    }

    [Theory]
    [InlineData("ALEXANDRA M EXAMPLELifeline", Sender)]
    [InlineData("ALEXANDRA M EXAMPLE Lifeline", Sender)]
    [InlineData("TRANSFER FROM ALEXANDRA M EXAMPLELifeline", Sender)]
    [InlineData("ALEXANDRA M EXAMPLELIFELINE", Sender)] // Known from the others.
    [InlineData("ALEXANDRA M EXAMPLElifeline", Sender)]
    [InlineData("ALEXANDRA M EXAMPLE", Sender)]
    [InlineData("SAM T INVENTED", null)]
    [InlineData("TRANSFER Lifeline", null)]
    [InlineData("Lifeline", null)]
    public void The_sender_is_the_name_in_capitals_before_what_was_written(string text, string? sender) =>
        Assert.Equal(sender, new StraightThroughWords([text, "ALEXANDRA M EXAMPLEDentist"]).SenderOf(text));

    [Theory]
    [InlineData("ALEXANDRA M EXAMPLELifeline", "ONLINE D7217 Lifeline EXAMPLE S", "LIFELINE")]
    [InlineData("ALEXANDRA M EXAMPLEKidsSwimming", "ONLINE D7217 Kids swimming", "SWIMMING")]
    [InlineData("ALEXANDRA M EXAMPLEDentist", "ONLINE D7217 EXAMPLE S", null)] // Only the name.
    [InlineData("ALEXANDRA M EXAMPLEInternet transfer", "INTERNET TRANSFER 4411", null)] // Only the bank's words.
    [InlineData("ALEXANDRA M EXAMPLEGym", "ONLINE D7217 Gym", null)] // Too short.
    [InlineData("SAM INVENTED", "ONLINE D7217 INVENTED", null)] // Where the name ends isn't known.
    public void What_both_say_leaves_out_the_name_and_the_banks_words(string arrived, string left, string? shared) =>
        Assert.Equal(shared, new StraightThroughWords([arrived]).Shared(arrived, left));

    [Theory]
    [InlineData("ONLINE D7217 Lifeline", Leaving.Sent)]
    [InlineData("INTERNET TRANSFER 123", Leaving.Sent)]
    [InlineData("OSKO Lifeline", Leaving.Sent)]
    [InlineData("ANY SHOP ONLINE", Leaving.Unclear)]
    [InlineData("ANY SHOP 1234", Leaving.Unclear)]
    [InlineData("VISA DEBIT PURCHASE ANY SHOP", Leaving.Bought)]
    [InlineData("EFTPOS TRANSFER STATION", Leaving.Bought)]
    public void How_it_left_goes_by_the_banks_words(string text, object how) => Assert.Equal(how, StraightThroughWords.Of(text));

    [Fact]
    public void Without_shared_words_an_earlier_one_from_the_same_sender_makes_an_odd_amount_certain_on_the_same_day()
    {
        ThroughRow[] rows = [Row(0, 81_35, "ALEXANDRA M EXAMPLEGym"), Row(0, -81_35, "ONLINE D7217 ANY CLUB")];
        // The next day, or a round amount, says nothing: money for groceries, and the cleaner.
        Assert.Equal(ThroughDoubt.NoOtherSign, DoubtOf([rows[0], rows[1] with { Date = First.AddDays(1) }], Before));
        Assert.Equal(ThroughDoubt.NoOtherSign, DoubtOf([rows[0] with { AmountCents = 150_00 }, rows[1] with { AmountCents = -150_00 }], Before));
        // Money for a pot, or into one.
        Assert.Equal(ThroughDoubt.NoOtherSign, DoubtOf([rows[0] with { Description = "ALEXANDRA M EXAMPLEFebruary contribution" }, rows[1]], Before));
        Assert.Equal(ThroughDoubt.NoOtherSign, DoubtOf([rows[0], rows[1] with { Description = "ONLINE D7217 Savings" }], Before));
        Assert.Equal(ThroughDoubt.NoOtherSign, DoubtOf([Row(0, 150_00, "ALEXANDRA M EXAMPLEGroceries"), Row(2, -150_00, "ONLINE D7217 Cleaner")], Before));

        Assert.Equal(ThroughDoubt.NoOtherSign, DoubtOf(rows));
        Assert.True(Assert.Single(Find(rows)).IsLikely);
        Assert.Equal((ThroughDoubt.None, "as on 3 Jan, from the same sender"), (DoubtOf(rows, Before), Assert.Single(Find(rows, Before)).Reason));
        Assert.Equal(ThroughDoubt.NoOtherSign, DoubtOf([rows[0] with { Description = "SAM T INVENTEDGym" }, rows[1]], Before));
    }

    [Fact]
    public void Two_equal_pairs_on_one_day_are_two_to_ask_about_each_with_its_own_words()
    {
        var (one, other) = (Row(0, 20_00, "ALEXANDRA M EXAMPLELifeline"), Row(0, 20_00, "ALEXANDRA M EXAMPLESwimming"));
        var (swimming, lifeline) = (Row(0, -20_00, "ONLINE D1111 Swimming"), Row(0, -20_00, "ONLINE D2222 Lifeline"));

        var pairs = Find([one, other, swimming, lifeline], Before);

        Assert.All(pairs, p => Assert.Equal(ThroughDoubt.Several, p.Doubt));
        Assert.Equal([(lifeline.Id, one.Id), (swimming.Id, other.Id)], pairs.Select(p => (p.OutId, p.InId)).OrderBy(p => p.InId != one.Id));
    }

    [Fact]
    public void Three_equal_ins_and_one_out_are_one_to_ask_about()
    {
        var left = Row(1, -20_00, "ONLINE D1111 Lifeline");
        ThroughRow[] rows = [Row(0, 20_00, "ALEXANDRA M EXAMPLERent"), Row(0, 20_00, "ALEXANDRA M EXAMPLELifeline"), Row(1, 20_00, "ALEXANDRA M EXAMPLEFood"), left];

        var pair = Assert.Single(Find(rows, Before));

        Assert.Equal((left.Id, rows[1].Id, ThroughDoubt.Several, false), (pair.OutId, pair.InId, pair.Doubt, pair.IsLikely));
    }

    [Fact]
    public void A_contribution_each_fortnight_and_savings_of_the_same_amount_never_pair_by_themselves()
    {
        // The same words, and one confirmed from the same sender: everything else would say yes.
        var rows = Enumerable.Range(0, 6).SelectMany(i => new[] { Row(14 * i, 500_00, "ALEXANDRA M EXAMPLEHoliday"), Row((14 * i) + 1, -500_00, "ONLINE D7217 Holiday savings") }).ToList();

        var pairs = Find(rows, Before);

        Assert.Equal(6, pairs.Count);
        Assert.All(pairs, p => Assert.Equal((ThroughDoubt.Repeats, false), (p.Doubt, p.IsLikely)));
        // Also when only the savings were sent before.
        Assert.Equal(ThroughDoubt.Repeats, DoubtOf([rows[1], rows[4], rows[5]], Before));
    }

    [Theory]
    [InlineData("February contribution", "February piano")]
    [InlineData("Holiday savings", "Holiday savings")]
    [InlineData("HolidaySavings", "HolidaySavings")]
    [InlineData("Invoice 1234", "Invoice 99")]
    [InlineData("Groceries", "Groceries")]
    [InlineData("Contributions", "Contribution")]
    public void Words_that_say_only_when_or_which_pot_make_nothing_certain(string wrote, string left) =>
        Assert.Equal(ThroughDoubt.NoOtherSign, DoubtOf([Row(0, 150_00, "ALEXANDRA M EXAMPLE" + wrote), Row(1, -150_00, "ONLINE D7217 " + left)], Before));

    [Fact]
    public void An_amount_that_was_there_at_any_time_before_is_asked()
    {
        Assert.Equal(ThroughDoubt.Repeats, DoubtOf([Row(-122, 500_00, "ALEXANDRA M EXAMPLERates"), Row(0, 500_00, "ALEXANDRA M EXAMPLELifeline"), Row(1, -500_00, "ONLINE D7217 Lifeline")], Before));
        Assert.Equal(ThroughDoubt.Repeats, DoubtOf([Row(-1000, -500_00, "ONLINE D1111 Rates"), Row(0, 500_00, "ALEXANDRA M EXAMPLELifeline"), Row(1, -500_00, "ONLINE D7217 Lifeline")], Before));
    }

    [Fact]
    public void Pay_that_goes_out_as_rent_starts_unticked()
    {
        var rent = Row(1, -1_900_00, "ONLINE D7217 Rent");
        foreach (var pay in new[] { "EXAMPLE WORKS PTY LTD", "SALARY EXAMPLE WORKS", "EXAMPLE WORKS PAY 0412" }) Assert.Equal(ThroughDoubt.Pay, DoubtOf([Row(0, 1_900_00, pay), rent], Before));
        var pair = Assert.Single(Find([Row(0, 1_900_00, "EXAMPLE WORKS") with { IsRegular = true }, rent]));
        Assert.Equal((ThroughDoubt.Pay, false), (pair.Doubt, pair.IsLikely));
        Assert.Equal(ThroughDoubt.NoOtherSign, DoubtOf([Row(0, 81_35, "PAY ANYONE ALEXANDRA M EXAMPLELunch"), Row(1, -81_35, "ONLINE D7217 ANY CAFE")]));
    }

    [Fact]
    public void Prosperas_own_is_taken_back_once_both_have_come_again()
    {
        var (came, left) = (Row(0, 512_35, "ALEXANDRA M EXAMPLEKitty"), Row(0, -512_35, "ONLINE D7217 Rainy day"));
        ThroughPair[] made = [new(left.Id, came.Id, ThroughDoubt.None)];

        Assert.Empty(StraightThroughMatcher.CameAgain([came, left], made));
        // Only the one so far: next week's file may have the other.
        Assert.Empty(StraightThroughMatcher.CameAgain([came, left, Row(31, 512_35, "ALEXANDRA M EXAMPLEKitty")], made));
        Assert.Equal(made, StraightThroughMatcher.CameAgain([came, left, Row(31, 512_35, "ALEXANDRA M EXAMPLEKitty"), Row(31, -512_35, "ONLINE D9999 Rainy day")], made));
    }

    [Theory]
    [InlineData(0, "VISA PURCHASE ANY SHOP", 2, "ANY SHOP")]
    [InlineData(0, "VISA PURCHASE ANY SHOP", 0, "ANY SHOP")]
    [InlineData(2, "VISA PURCHASE ANY SHOP", 0, "ALEXANDRA M EXAMPLEAny shop")]
    [InlineData(0, "ANY SHOP 1234 SOMEWHERE", 2, "ANY SHOP 1234 SOMEWHERE")]
    [InlineData(0, "ANY SHOP 1234 SOMEWHERE", 0, "ANY SHOP 1234 SOMEWHERE")]
    [InlineData(0, "ANY SHOP 1234 SOMEWHERE", 1, "OTHER WORDS")]
    [InlineData(0, "ONLINE D7217 Any shop", 0, "ANY SHOP REFUND")]
    [InlineData(0, "ONLINE D7217 Any shop", 1, "RETURNED PAYMENT D7217")]
    public void A_purchase_and_its_refund_are_neither_paired_nor_asked_about(int outDay, string left, int inDay, string arrived) =>
        Assert.Empty(Find([Row(outDay, -45_00, left), Row(inDay, 45_00, arrived)], Before));

    [Fact]
    public void One_that_left_first_or_by_words_that_do_not_say_how_is_asked()
    {
        Assert.Equal(ThroughDoubt.DayBefore, DoubtOf([Row(1, 13_50, "ALEXANDRA M EXAMPLELifeline"), Row(0, -13_50, "ONLINE D7217 Lifeline")], Before));
        Assert.Equal(ThroughDoubt.Days, DoubtOf([Row(2, 13_50, "ALEXANDRA M EXAMPLELifeline"), Row(0, -13_50, "ONLINE D7217 Lifeline")], Before));
        Assert.Equal(ThroughDoubt.HowItLeft, DoubtOf([Row(0, 13_50, "ALEXANDRA M EXAMPLELifeline"), Row(0, -13_50, "SOMETHING ELSE")], Before));
    }

    [Fact]
    public void One_linked_to_another_account_is_left_alone_and_makes_its_equal_unclear()
    {
        var (arrived, linked) = (Row(0, 500_00, "ALEXANDRA M EXAMPLEHoliday"), Row(0, -500_00, "ONLINE D7217 Holiday", ThroughHold.Taken));

        Assert.Empty(Find([arrived, linked], Before));
        Assert.Equal(ThroughDoubt.Several, DoubtOf([arrived, linked, Row(1, -500_00, "ONLINE D9999 Holiday")], Before));
        Assert.Empty(Find([arrived with { Hold = ThroughHold.Taken }, linked with { Hold = ThroughHold.None }], Before));
    }

    [Fact]
    public void One_that_a_person_undid_is_only_asked()
    {
        var rows = new[] { Row(0, 13_50, "ALEXANDRA M EXAMPLELifeline", ThroughHold.Undone), Row(0, -13_50, "ONLINE D7217 Lifeline", ThroughHold.Undone) };

        Assert.Equal((ThroughDoubt.Undone, false), (DoubtOf(rows, Before), Assert.Single(Find(rows, Before)).IsLikely));
        // Only one of them: it was a transfer with another account that was undone, which says nothing against this.
        Assert.Equal(ThroughDoubt.NoOtherSign, DoubtOf([rows[0], rows[1] with { Hold = ThroughHold.None }], Before));
    }

    [Fact]
    public void What_an_import_took_leaves_nothing_to_pair_until_it_is_here_again()
    {
        var (arrived, left) = (Row(0, 13_50, "ALEXANDRA M EXAMPLELifeline"), Row(0, -13_50, "ONLINE D7217 Lifeline"));

        Assert.Empty(Find([arrived], Before));
        Assert.Empty(Find([left], Before));
        Assert.Equal(ThroughDoubt.None, DoubtOf([arrived, left with { Id = Guid.NewGuid() }]));
    }

    [Fact]
    public void Only_the_same_account_and_the_days_the_home_chose()
    {
        var arrived = Row(0, 13_50, "ALEXANDRA M EXAMPLELifeline");

        Assert.Empty(Find([arrived, Row(0, -13_50, "ONLINE D7217 Lifeline", account: Guid.NewGuid())]));
        Assert.Empty(Find([arrived, Row(0, -13_51, "ONLINE D7217 Lifeline")]));
        Assert.Empty(Find([arrived, Row(4, -13_50, "ONLINE D7217 Lifeline")]));
        // More days ask more, and never do more by themselves. Fewer hide nothing that makes one unclear.
        Assert.Equal(ThroughDoubt.Days, DoubtOf([arrived, Row(4, -13_50, "ONLINE D7217 Lifeline")], days: 6));
        Assert.Equal(ThroughDoubt.Several, DoubtOf([arrived, Row(0, -13_50, "ONLINE D7217 Lifeline"), Row(3, -13_50, "ONLINE D8888 Other")], days: 1));
    }

    [Fact]
    public void The_order_of_the_rows_changes_nothing()
    {
        var rows = Enumerable.Range(0, 4).SelectMany(i => new[] { Row(i, 20_00, "ALEXANDRA M EXAMPLELifeline"), Row(i, -20_00, $"ONLINE D{1000 + i} Lifeline") }).ToList();

        Assert.Equal(Find(rows), Find([.. rows.AsEnumerable().Reverse()]));
        Assert.Equal(4, Find(rows).Count);
    }

    /// <summary>Paying somebody back looks like this, so it starts ticked, but only while nothing else speaks against it. It is never made by itself.</summary>
    [Fact]
    public void What_left_the_day_before_starts_ticked_unless_something_speaks_against_it()
    {
        ThroughRow[] rows = [Row(1, 13_50, "ALEXANDRA M EXAMPLELifeline"), Row(0, -13_50, "ONLINE D7217 Lifeline")];
        var pair = Assert.Single(Find(rows, Before));
        Assert.Equal((false, true), (pair.IsCertain, pair.IsLikely));

        Assert.Equal(ThroughDoubt.Several, Find([.. rows, Row(2, -13_50, "ONLINE D7219 Lifeline")], Before)[0].Doubt);
        Assert.Equal(ThroughDoubt.Repeats, Find([.. rows, Row(30, 13_50, "ALEXANDRA M EXAMPLELifeline")], Before)[0].Doubt);
        Assert.Equal(ThroughDoubt.Undone, DoubtOf([.. rows.Select(r => r with { Hold = ThroughHold.Undone })], Before));
        // Not said to be sent, it may be a purchase whose money came back.
        Assert.Empty(Find([rows[0], rows[1] with { Description = "LIFELINE SHOP" }], Before));
    }

    /// <summary>Whatever the rows are: each is in one pair at most, both sides are on one account and come to nothing, so every balance and income less spending over all time stay as they were.</summary>
    [Fact]
    public void Zeroing_out_changes_no_balance_and_not_what_is_left_of_income()
    {
        var random = new Random(20_261_229);
        string[] texts = ["ALEXANDRA M EXAMPLELifeline", "ALEXANDRA M EXAMPLEDentist", "ONLINE D7217 Lifeline EXAMPLE S", "ONLINE D7217 Dentist", "CORNER STORE 12", "REFUND CORNER STORE", "SAM T INVENTED", ""];
        Guid[] accounts = [Joint, Guid.NewGuid()];
        var found = 0;
        for (var round = 0; round < 2000; round++)
        {
            var rows = Enumerable.Range(0, random.Next(2, 40)).Select(_ => Row(random.Next(0, 20), random.Next(1, 5) * 10_00 * (random.Next(2) == 0 ? 1 : -1), texts[random.Next(texts.Length)],
                (ThroughHold)random.Next(3), accounts[random.Next(2)])).ToList();
            var byId = rows.ToDictionary(r => r.Id);

            var pairs = Find(rows, random.Next(2) == 0 ? Before : null, random.Next(0, 8));

            var aside = pairs.SelectMany(p => new[] { p.OutId, p.InId }).ToList();
            Assert.Equal(aside.Count, aside.Distinct().Count());
            Assert.All(pairs, p =>
            {
                var (left, came) = (byId[p.OutId], byId[p.InId]);
                Assert.True(left.AmountCents < 0 && left.AmountCents == -came.AmountCents && left.AccountId == came.AccountId);
                Assert.True(left.Hold != ThroughHold.Taken && came.Hold != ThroughHold.Taken);
            });
            var rest = rows.Where(r => !aside.Contains(r.Id)).ToList();
            foreach (var account in accounts) Assert.Equal(rows.Where(r => r.AccountId == account).Sum(r => r.AmountCents), rest.Where(r => r.AccountId == account).Sum(r => r.AmountCents));
            found += pairs.Count;
        }

        Assert.True(found > 1000, $"Only {found} pairs in all, so this says little.");
    }

    [Fact]
    public void Both_ends_of_what_was_zeroed_out_are_one_question()
    {
        var (sent, came, went, got) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        Dictionary<Guid, Guid> aside = new() { [went] = came };
        Suggestion first = new(sent, came, false), second = new(went, got, false), direct = new(sent, got, false);

        // Straight from one end to the other is still there to choose.
        Assert.Equal([(first, second), (direct, null)], StraightThrough.Joined([first, direct, second], aside));
        // One end only, or two that could be it: each is its own question.
        Assert.Equal([(first, null)], StraightThrough.Joined([first], aside));
        Suggestion rival = new(Guid.NewGuid(), came, false);
        Assert.Equal([(first, null), (rival, null), (second, null)], StraightThrough.Joined([first, rival, second], aside));
        Assert.Equal([(first with { Undone = true }, null), (second, null)], StraightThrough.Joined([first with { Undone = true }, second], aside));
        Assert.Equal([(first, null), (second, null)], StraightThrough.Joined([first, second], new Dictionary<Guid, Guid>()));
    }
}
