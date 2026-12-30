using Prospera.Contracts.V1;
using Prospera.Server.Accounts;
using Prospera.Server.Feeds;
using Prospera.Server.Imports;
using Prospera.Server.Imports.Parsing;

namespace Prospera.UnitTests.Feeds;

/// <summary>What a fetch would do, and when it waits for somebody: the same payment from a file and a feed, whichever comes first, and everything that isn't certain.</summary>
public class FeedPlanTests
{
    private static readonly DateOnly Start = new(2026, 3, 2);

    private static (IEnumerable<int>, IEnumerable<int>) AsPlanned(IReadOnlyList<PlannedRow> rows) => ([], []);

    private static string Its(string id) => FeedIds.Of(InventedLedger.Provider, id)!;

    private static FeedRead Read(int from, int to, params (string Id, int Day, long Cents, string Words)[] rows) =>
        new([.. rows.Select(r => InventedLedger.Row(r.Id, Start.AddDays(r.Day), r.Cents, r.Words))], Start.AddDays(from), Start.AddDays(to));

    private static ParsedFile File(long? closing, params (int Day, long Cents, string Words, string? Id)[] rows) =>
        new([.. rows.Select((r, i) => new ParsedRow(i + 1, Start.AddDays(r.Day), r.Cents, r.Words, r.Id))], [], closing, null);

    /// <summary>An account that a feed goes to already, with one payment, whole up to day 9.</summary>
    private static InventedLedger Going(bool isDebt = false)
    {
        var ledger = new InventedLedger(isDebt: isDebt);
        ledger.Fetch(Read(0, 10, ("a", 1, -5_00, "BAKER")), Start.AddDays(10), person: AsPlanned);
        Assert.Equal(Start.AddDays(9), ledger.CoveredTo);
        return ledger;
    }

    [Fact]
    public void The_first_fetch_is_always_shown()
    {
        var ledger = new InventedLedger();
        var first = ledger.Fetch(Read(0, 10, ("a", 1, -5_00, "BAKER")), Start.AddDays(10));
        Assert.Equal([FeedDoubt.First], first.Plan!.Doubts);
        Assert.Empty(ledger.All);
    }

    [Fact]
    public void A_new_payment_goes_in_by_itself_and_only_once()
    {
        var ledger = Going();
        var read = Read(0, 11, ("a", 1, -5_00, "BAKER"), ("b", 10, -7_00, "GROCER"));
        Assert.False(ledger.Fetch(read, Start.AddDays(11)).Waits);
        Assert.Empty(ledger.Fetch(read, Start.AddDays(12)).Saved);
        Assert.Equal(2, ledger.All.Count);
    }

    [Fact]
    public void Two_of_the_same_on_a_day_are_two()
    {
        var ledger = Going();
        var two = ledger.Fetch(Read(0, 11, ("a", 1, -5_00, "BAKER"), ("b", 10, -4_50, "COFFEE"), ("c", 10, -4_50, "COFFEE")), Start.AddDays(11));
        Assert.Equal((false, 2), (two.Waits, two.Saved.Count));
    }

    [Fact]
    public void A_payment_from_a_file_takes_the_feeds_id_and_keeps_its_own()
    {
        var ledger = new InventedLedger();
        ledger.File(File(null, (3, -5_00, "BAKER", "F1")), _ => []);
        ledger.Fetch(Read(0, 10, ("a", 3, -5_00, "BAKER")), Start.AddDays(10), person: AsPlanned);

        var one = Assert.Single(ledger.All);
        Assert.Equal(("F1", Its("a")), (one.BankId, Assert.Single(one.FeedIds)));
        // Whatever the bank writes from now on, it's the same.
        Assert.False(ledger.Fetch(Read(0, 11, ("a", 5, -5_00, "BAKER PTY LTD")), Start.AddDays(11)).Waits);
        Assert.Equal(RowState.AlreadyImported, Assert.Single(ledger.File(File(null, (3, -5_00, "BAKER", "F1")), _ => []).Rows).State);
        Assert.Single(ledger.All);
    }

    [Fact]
    public void A_file_after_a_feed_brings_nothing_twice_and_leaves_its_id()
    {
        var ledger = Going();
        var file = ledger.File(File(null, (1, -5_00, "BAKER", "F1")), _ => []);
        Assert.Empty(file.Saved);
        Assert.Equal("F1", Assert.Single(ledger.All).BankId);
    }

    [Fact]
    public void Other_words_and_another_day_are_asked_about_unless_the_balance_settles_it()
    {
        foreach (var (balance, waits, saved) in new (long?, bool, int)[] { (null, true, 0), (-12_00, false, 0), (-19_00, false, 1) })
        {
            var ledger = Going();
            ledger.Add(Start.AddDays(8), -7_00, "Fruit and vegetables");
            var fetched = ledger.Fetch(Read(0, 12, ("a", 1, -5_00, "BAKER"), ("b", 11, -7_00, "GROCER")), Start.AddDays(12),
                balance is { } cents ? new(cents, new DateTimeOffset(2026, 3, 14, 5, 0, 0, TimeSpan.Zero)) : null);
            Assert.Equal((waits, saved), (fetched.Waits, fetched.Saved.Count));
            if (waits) Assert.Equal([FeedDoubt.MayBeHere], fetched.Plan!.Doubts);
        }
    }

    /// <summary>A feed that gives the day of the purchase and a file that gave the day of posting, for a coffee every day.</summary>
    [Fact]
    public void The_same_again_every_day_is_counted_and_not_only_held_against_the_nearest_day()
    {
        var rows = Enumerable.Range(0, 5).Select(i => new ParsedRow(i + 1, Start.AddDays(i + 2), -4_50, "COFFEE", $"example:{i}")).ToList();
        var here = Enumerable.Range(0, 5).Select(i => new ExistingRow(Guid.NewGuid(), Start.AddDays(i), -4_50, "COFFEE", null, 1)).ToList();

        Assert.Equal(2, ImportPlanner.Plan(rows, here, 0).Count(p => p.State == RowState.New));
        var counted = ImportPlanner.Plan(rows, here, FeedPlan.ApartDays, byCount: true);
        Assert.DoesNotContain(counted, p => p.State == RowState.New);
        Assert.Equal(5, counted.Select(p => p.Recognised ?? p.SimilarTo).Distinct().Count());
    }

    /// <summary>The first fetch begins in the middle of what is here, and the last week's is new: the week before's isn't it, and none is moved along to make room.</summary>
    [Fact]
    public void What_is_paid_every_week_isnt_taken_for_the_week_befores()
    {
        var rows = Enumerable.Range(2, 3).Select(i => new ParsedRow(i, Start.AddDays(7 * i), 50_00, "SAVINGS", $"example:{i}")).ToList();
        var here = Enumerable.Range(0, 4).Select(i => new ExistingRow(Guid.NewGuid(), Start.AddDays(7 * i), 50_00, "SAVINGS", null, 1)).ToList();

        Assert.Equal([RowState.AlreadyImported, RowState.AlreadyImported, RowState.New], ImportPlanner.Plan(rows, here, FeedPlan.ApartDays, byCount: true).Select(p => p.State));
    }

    /// <summary>A weekend or a holiday moves a day, and what was on its way settles later: up to six days it is asked about. A week on it is another payment.</summary>
    [Theory]
    [InlineData(5, RowState.PossibleDuplicate)]
    [InlineData(6, RowState.PossibleDuplicate)]
    [InlineData(-6, RowState.PossibleDuplicate)]
    [InlineData(7, RowState.New)]
    public void The_same_amount_is_asked_about_up_to_six_days_apart(int apart, RowState state)
    {
        var here = new ExistingRow(Guid.NewGuid(), Start.AddDays(10), -45_00, "SHOP", null, 1);
        Assert.Equal(state, Assert.Single(ImportPlanner.Plan([new(1, Start.AddDays(10 + apart), -45_00, "SHOP", "example:1")], [here], FeedPlan.ApartDays, byCount: true)).State);
    }

    [Fact]
    public void Two_of_one_amount_on_one_day_are_two()
    {
        var here = new ExistingRow(Guid.NewGuid(), Start, -45_00, "SHOP", null, 1);
        ParsedRow[] rows = [new(1, Start, -45_00, "SHOP", "example:1"), new(2, Start, -45_00, "SHOP", "example:2")];
        Assert.Equal([RowState.AlreadyImported, RowState.New], ImportPlanner.Plan(rows, [here], FeedPlan.ApartDays, byCount: true).Select(p => p.State));
    }

    [Fact]
    public void One_that_an_earlier_fetch_passed_over_isnt_taken_for_a_later_one_without_a_word()
    {
        var ledger = new InventedLedger();
        ledger.File(File(null, (3, -4_50, "COFFEE", null), (5, -9_00, "LUNCH", null)), _ => []);
        // The bank has the whole of day 3, and no coffee on it.
        ledger.Fetch(Read(0, 10, ("a", 5, -9_00, "LUNCH")), Start.AddDays(10), person: AsPlanned);

        var later = ledger.Fetch(Read(0, 11, ("a", 5, -9_00, "LUNCH"), ("b", 3, -4_50, "COFFEE")), Start.AddDays(11));
        Assert.Equal([FeedDoubt.MayBeHere], later.Plan!.Doubts);
    }

    [Fact]
    public void What_the_bank_changed_is_asked_about()
    {
        var ledger = Going();
        Assert.Equal([FeedDoubt.Changed], ledger.Fetch(Read(0, 11, ("a", 1, -6_00, "BAKER")), Start.AddDays(11)).Plan!.Doubts);
    }

    [Fact]
    public void New_ids_for_the_same_payments_bring_nothing_twice()
    {
        var ledger = Going();
        var again = ledger.Fetch(Read(0, 11, ("other", 1, -5_00, "BAKER")), Start.AddDays(11));
        Assert.Equal((false, 0), (again.Waits, again.Saved.Count));
        Assert.Equal([Its("a"), Its("other")], Assert.Single(ledger.All).FeedIds);
    }

    [Fact]
    public void Nothing_that_couldnt_be_read_or_is_missing_goes_by_without_a_word()
    {
        var read = Read(0, 11, ("a", 1, -5_00, "BAKER"), ("b", 10, -7_00, "GROCER"));
        Assert.Equal([FeedDoubt.Unreadable], Going().Fetch(read with { Unread = ["one"] }, Start.AddDays(11)).Plan!.Doubts);
        Assert.Equal([FeedDoubt.NotWhole], Going().Fetch(read with { IsWhole = false }, Start.AddDays(11)).Plan!.Doubts);

        var ledger = Going();
        ledger.Fetch(read with { Unread = ["one"] }, Start.AddDays(11), person: AsPlanned);
        Assert.False(ledger.Fetch(read with { Unread = ["one"] }, Start.AddDays(12)).Waits);
        Assert.True(ledger.Fetch(read with { Unread = ["one", "two"] }, Start.AddDays(13)).Waits);
    }

    [Fact]
    public void One_from_days_that_were_here_whole_long_ago_waits()
    {
        var ledger = Going();
        Assert.Equal([FeedDoubt.Old], ledger.Fetch(Read(0, 11, ("a", 1, -5_00, "BAKER"), ("b", 1, -7_00, "GROCER")), Start.AddDays(11)).Plan!.Doubts);
    }

    /// <summary>The feed stops for forty days: because a fetch waits, because it's paused, or because the bank can't be read.</summary>
    [Theory]
    [InlineData("waited")]
    [InlineData("paused")]
    [InlineData("failed")]
    public void After_forty_days_it_goes_on_from_where_it_was_without_a_gap(string why)
    {
        var ledger = Going();
        (string, int, long, string)[] all = [("a", 1, -5_00, "BAKER"), .. Enumerable.Range(10, 40).Select(d => ($"d{d}", d, -1_00L * d, "GROCER"))];
        if (why == "waited")
        {
            all = [.. all, ("odd", 1, -7_00, "GROCER")];
            Assert.True(ledger.Fetch(Read(0, 11, all[0], all[^1]), Start.AddDays(11)).Waits);
        }

        if (why == "failed") ledger.Fetch(Read(30, 40) with { IsWhole = false }, Start.AddDays(40));

        // Counted from how far it was whole and not from today.
        var from = ledger.From(Start.AddDays(50));
        Assert.Equal(Start, from);
        Assert.Equal(Start.AddDays(9), ledger.CoveredTo);

        ledger.Fetch(Read(0, 50, all), Start.AddDays(50), person: AsPlanned);
        Assert.Equal(all.Length, ledger.All.Count);
        // So many days on, it is believed when it says so again.
        Assert.Equal(Start.AddDays(9), ledger.CoveredTo);
        ledger.Fetch(Read(0, 51, all), Start.AddDays(51), person: AsPlanned);
        Assert.Equal(Start.AddDays(50), ledger.CoveredTo);
    }

    [Fact]
    public void A_fetch_that_begins_after_a_gap_doesnt_say_that_the_days_between_are_here()
    {
        var read = Read(30, 40);
        Assert.Null(FeedDays.CoversTo(read, Start.AddDays(9), Start.AddDays(40), null, Start.AddDays(40)));
        Assert.Equal(Start.AddDays(39), FeedDays.CoversTo(read, Start.AddDays(29), Start.AddDays(40), null, Start.AddDays(40)));
        Assert.Null(FeedDays.CoversTo(read with { IsWhole = false }, Start.AddDays(29), Start.AddDays(40), null, Start.AddDays(40)));
    }

    [Fact]
    public void It_is_here_no_further_than_the_banks_balance_or_a_week_after_anything_moved()
    {
        var read = Read(0, 40);
        Assert.Equal(Start.AddDays(24), FeedDays.CoversTo(read, Start, Start.AddDays(40), Start.AddDays(25), Start.AddDays(40)));
        Assert.Equal(Start.AddDays(20 + FeedDays.Still), FeedDays.CoversTo(read, Start, Start.AddDays(40), null, Start.AddDays(20)));
    }

    [Fact]
    public void The_first_fetch_begins_where_somebody_said_or_two_weeks_before_the_last_payment()
    {
        var today = Start.AddDays(100);
        Assert.Equal(today.AddDays(-FeedDays.NewLookBack), FeedDays.From(true, null, null, null, today));
        Assert.Equal(Start, FeedDays.From(true, Start, null, null, today));
        Assert.Equal(today.AddDays(-20 - FeedDays.FirstLookBack), FeedDays.From(true, null, today.AddDays(-20), null, today));
        // Never before it began: what is older came some other way.
        Assert.Equal(today.AddDays(-5), FeedDays.From(false, today.AddDays(-5), today, today.AddDays(-1), today));
        Assert.Equal(today.AddDays(-1 - FeedDays.LookBack), FeedDays.From(false, Start, today, today.AddDays(-1), today));

        // Further back for a while after a long stop, and while the balance differs; never without an end, nor before the first fetch began.
        var (covered, early) = (today.AddDays(-1), today.AddDays(-200));
        Assert.Equal(early, FeedDays.From(false, null, today, covered, today, new(null, early, today)));
        Assert.Equal(covered.AddDays(-FeedDays.LookBack), FeedDays.From(false, null, today, covered, today, new(null, early, today.AddDays(-1))));
        Assert.Equal(today.AddDays(-FeedDays.WhileOff), FeedDays.From(false, null, today, covered, today, agreedTo: early));
        Assert.Equal(today.AddDays(-50 - FeedDays.LookBack), FeedDays.From(false, null, today, covered, today, agreedTo: today.AddDays(-50)));
        Assert.Equal(today.AddDays(-30), FeedDays.From(false, today.AddDays(-30), today, covered, today, new(null, early, today), early));
    }

    /// <summary>A balance is as of a moment. It is what a day closed on only when that day is over and nothing here was made since.</summary>
    [Fact]
    public void Only_a_balance_from_a_day_without_payments_is_the_closing_one_of_the_day_before()
    {
        var read = Read(0, 10, ("a", 1, -5_00, "BAKER"), ("b", 9, -6_00, "GROCER"));
        FeedContent At(int? day, FeedRead? of = null, FeedContent? waiting = null) => FeedContent.Of(of ?? read, null, 412_00, day is { } on ? Start.AddDays(on) : null, waiting);

        Assert.Equal((412_00, Start.AddDays(9)), At(10).Closing(false));
        // The same way round as the account's payments: what is owed is below nothing.
        Assert.Equal((-412_00, Start.AddDays(9)), At(10).Closing(true));
        Assert.Null(At(10).Closing(null));
        // In the middle of the day of the last payment, from a day after what was asked for, and when nobody says when.
        Assert.Null(At(9).Closing(false));
        Assert.Null(At(11).Closing(false));
        Assert.Null(At(null).Closing(false));
        // Not all there was.
        Assert.Null(At(10, read with { IsWhole = false }).Closing(false));
        Assert.Null(At(10, read with { Unread = ["x"] }).Closing(false));
        Assert.Null(At(10, Read(0, 10, ("a", 1, -5_00, "BAKER")), At(10)).Closing(false));
    }

    [Fact]
    public void A_waiting_fetch_that_is_replaced_keeps_its_lines_and_says_what_is_gone()
    {
        var first = FeedContent.Of(Read(0, 10, ("a", 1, -5_00, "BAKER"), ("b", 2, -6_00, "GROCER")), null, null, null, null);
        var second = FeedContent.Of(Read(0, 11, ("c", 3, -7_00, "BUTCHER"), ("b", 2, -6_00, "GROCER")), null, null, null, FeedContent.Read(first.ToBytes()));

        string? Id(int line) => second.IdOf(line);
        Assert.Equal((Its("b"), Its("a"), Its("c")), (Id(1), Id(2), Id(3)));
        var file = second.ToFile(false, false, new HashSet<string>(), Start.AddDays(11));
        Assert.Equal([1, 3], file.Rows.Select(r => r.Line).Order());
        Assert.Equal(FeedContent.Gone, Assert.Single(file.Problems).Reason);
    }

    [Fact]
    public void What_somebody_left_out_isnt_brought_back()
    {
        var ledger = Going();
        var read = Read(0, 11, ("a", 1, -5_00, "BAKER"), ("b", 1, -7_00, "GROCER"));
        ledger.Fetch(read, Start.AddDays(11), person: rows => ([], rows.Where(r => r.State == RowState.New).Select(r => r.Row.Line)));
        Assert.Single(ledger.All);
        Assert.Equal((false, 0), (ledger.Fetch(read, Start.AddDays(12)).Waits, ledger.All.Count - 1));
    }

    [Fact]
    public void One_that_says_two_things_about_its_way_waits_until_somebody_looked()
    {
        var ledger = Going();
        var read = Read(0, 11, ("a", 1, -5_00, "BAKER"), ("b", 10, -7_00, "GROCER"));
        read = read with { Rows = [read.Rows[0], read.Rows[1] with { IsDisputed = true }] };
        Assert.Equal([FeedDoubt.Disputed], ledger.Fetch(read, Start.AddDays(11)).Plan!.Doubts);
        ledger.Fetch(read, Start.AddDays(11), person: AsPlanned);
        Assert.False(ledger.Fetch(read, Start.AddDays(12)).Waits);
        Assert.Equal(2, ledger.All.Count);
    }

    /// <summary>The same provider with the bank's own words under a new id, and another provider with its own words and day.</summary>
    [Theory]
    [InlineData(InventedLedger.Provider, 1, "GROCER")]
    [InlineData("another", 3, "Card purchase GROCER")]
    public void What_somebody_left_out_comes_unticked_under_another_id_and_is_asked_about_once(string provider, int day, string words)
    {
        InventedLedger LeftOut()
        {
            var ledger = Going();
            ledger.Fetch(Read(0, 11, ("a", 1, -5_00, "BAKER"), ("b", 1, -7_00, "GROCER")), Start.AddDays(11), person: rows => ([], rows.Where(r => r.State == RowState.New).Select(r => r.Row.Line)));
            return ledger;
        }

        FeedRow Row(string id, int on, long cents, string said) => new(FeedIds.Of(provider, id)!, Start.AddDays(on), cents, said);
        var again = new FeedRead([Row("a2", 1, -5_00, "BAKER"), Row("b2", day, -7_00, words)], Start, Start.AddDays(12));
        var left = LeftOut();
        var asked = left.Fetch(again, Start.AddDays(12), provider: provider);
        Assert.Contains(FeedDoubt.LeftOut, asked.Plan!.Doubts);
        Assert.True(Assert.Single(asked.Rows, r => r.Row.AmountCents == -7_00).WasLeftOut);

        left.Fetch(again, Start.AddDays(12), person: AsPlanned, provider: provider);
        Assert.Equal((false, 1), (left.Fetch(again, Start.AddDays(13), provider: provider).Waits, left.All.Count));

        var ticked = LeftOut();
        ticked.Fetch(again, Start.AddDays(12), person: rows => (rows.Where(r => r.WasLeftOut).Select(r => r.Row.Line), []), provider: provider);
        Assert.Equal((false, 2), (ticked.Fetch(again, Start.AddDays(13), provider: provider).Waits, ticked.All.Count));
    }

    [Fact]
    public void One_that_was_deleted_stays_away_and_what_is_brought_back_is_shown_first()
    {
        var ledger = Going();
        var read = Read(0, 11, ("a", 1, -5_00, "BAKER"), ("b", 10, -7_00, "GROCER"));
        ledger.Fetch(read, Start.AddDays(11));
        ledger.Delete(ledger.All.Single(k => k.Cents == -7_00));
        Assert.Equal((false, 1), (ledger.Fetch(read, Start.AddDays(12)).Waits, ledger.All.Count));

        // On a day past what is here whole, where a new one would otherwise go in by itself.
        ledger.CoveredTo = Start.AddDays(9);
        ledger.BringBack(Its("b"));
        Assert.Equal([FeedDoubt.Asked], ledger.Fetch(read, Start.AddDays(12)).Plan!.Doubts);
        ledger.Fetch(read, Start.AddDays(12), person: AsPlanned);
        Assert.Equal((false, 2), (ledger.Fetch(read, Start.AddDays(13)).Waits, ledger.All.Count));
    }

    [Fact]
    public void One_empty_answer_changes_nothing_and_the_next_day_it_is_believed()
    {
        var read = Read(0, 11);
        Assert.True(FeedDays.IsDoubted(read, Start.AddDays(5), null, Start.AddDays(11)));
        Assert.True(FeedDays.IsDoubted(read, Start.AddDays(5), Start.AddDays(11), Start.AddDays(11)));
        Assert.False(FeedDays.IsDoubted(read, Start.AddDays(5), Start.AddDays(11), Start.AddDays(12)));
        // Nothing lately, so nothing is what there would be.
        Assert.False(FeedDays.IsDoubted(read, Start.AddDays(-FeedDays.LookBack - 1), null, Start.AddDays(11)));
        Assert.False(FeedDays.IsDoubted(read, null, null, Start.AddDays(11)));
    }

    [Fact]
    public void An_answer_without_what_a_waiting_fetch_had_doesnt_drop_it_the_first_time()
    {
        var ledger = Going();
        var all = Read(0, 11, ("a", 1, -5_00, "BAKER"), ("late", 1, -7_00, "GROCER"));
        Assert.Equal([FeedDoubt.Old], ledger.Fetch(all, Start.AddDays(11)).Plan!.Doubts);

        var less = Read(0, 12, ("a", 1, -5_00, "BAKER"));
        Assert.Equal([FeedDoubt.NotWhole], ledger.Fetch(less, Start.AddDays(12)).Plan!.Doubts);
        Assert.Equal(Start.AddDays(9), ledger.CoveredTo);
        Assert.False(ledger.Fetch(less with { To = Start.AddDays(13) }, Start.AddDays(13)).Waits);
        Assert.Equal(Start.AddDays(12), ledger.CoveredTo);
    }

    [Fact]
    public void Days_arent_here_whole_by_an_answer_that_lacks_what_was_here_until_it_does_so_again()
    {
        var ledger = Going();
        ledger.Fetch(Read(0, 11, ("a", 1, -5_00, "BAKER"), ("b", 10, -7_00, "GROCER")), Start.AddDays(11));
        Assert.Equal(Start.AddDays(10), ledger.CoveredTo);

        ledger.Fetch(Read(0, 14, ("a", 1, -5_00, "BAKER")), Start.AddDays(14));
        Assert.Equal(Start.AddDays(10), ledger.CoveredTo);
        ledger.Fetch(Read(0, 15, ("a", 1, -5_00, "BAKER")), Start.AddDays(15));
        Assert.Equal(Start.AddDays(14), ledger.CoveredTo);
        Assert.Equal(2, ledger.All.Count);

        // Another id for the same isn't something that lacks.
        ledger.Fetch(Read(0, 16, ("a", 1, -5_00, "BAKER"), ("b9", 10, -7_00, "GROCER")), Start.AddDays(16));
        Assert.Equal(Start.AddDays(15), ledger.CoveredTo);
    }

    [Fact]
    public void Another_one_that_cant_be_read_is_asked_about_though_there_are_as_many()
    {
        var ledger = Going();
        var read = Read(0, 11, ("a", 1, -5_00, "BAKER"));
        ledger.Fetch(read with { Unread = ["one"] }, Start.AddDays(11), person: AsPlanned);
        Assert.False(ledger.Fetch(read with { Unread = ["one"] }, Start.AddDays(12)).Waits);
        Assert.Equal([FeedDoubt.Unreadable], ledger.Fetch(read with { Unread = ["two"] }, Start.AddDays(13)).Plan!.Doubts);
    }

    [Fact]
    public void After_what_a_feed_brought_was_taken_out_it_begins_where_it_did_or_earlier()
    {
        Assert.Equal(Start, FeedDays.Again(Start, null));
        Assert.Equal(Start, FeedDays.Again(Start, Start.AddDays(3)));
        Assert.Equal(Start.AddDays(-3), FeedDays.Again(Start, Start.AddDays(-3)));
        Assert.Equal(Start, FeedDays.Again(null, Start));
        Assert.Null(FeedDays.Again(null, null));
    }

    [Fact]
    public void Which_way_round_a_card_is_written_is_learnt_from_what_is_here_or_asked()
    {
        FeedLine[] lines = [.. Enumerable.Range(1, 3).Select(i => new FeedLine(i, $"example:{i}", Start.AddDays(i), i * 100, "SHOP"))];
        List<FeedExisting> Here(int sign) => [.. Enumerable.Range(1, 3).Select(i => new FeedExisting(Guid.NewGuid(), Start.AddDays(i), sign * i * 100, "SHOP", 1, []))];
        Assert.Equal((false, true, null), (FeedSigns.Amounts(lines, Here(1), true), FeedSigns.Amounts(lines, Here(-1), true), FeedSigns.Amounts(lines[..2], Here(1), true)));
        Assert.Equal((false, true, null, false), (FeedSigns.Balance(5, 5, true), FeedSigns.Balance(5, -5, true), FeedSigns.Balance(5, 7, true), FeedSigns.Balance(5, 7, false)));

        var ledger = Going(isDebt: true);
        ledger.AmountsTurned = null;
        Assert.Equal([FeedDoubt.Signs], ledger.Fetch(Read(0, 11, ("a", 1, -5_00, "BAKER")), Start.AddDays(11)).Plan!.Doubts);
    }

    /// <summary>A bank's card matched to an account that is an everyday one here is a card all the same.</summary>
    [Theory]
    [InlineData(AccountKind.Transaction, null, false)]
    [InlineData(AccountKind.Transaction, AccountKind.Savings, false)]
    [InlineData(AccountKind.Transaction, AccountKind.CreditCard, true)]
    [InlineData(AccountKind.Savings, AccountKind.OtherLoan, true)]
    [InlineData(AccountKind.CreditCard, null, true)]
    [InlineData(AccountKind.Mortgage, AccountKind.Transaction, true)]
    public void Which_way_round_is_asked_when_either_side_is_a_card_or_a_loan(AccountKind here, AccountKind? atBank, bool asks)
    {
        FeedLine[] lines = [new(1, "example:1", Start.AddDays(1), -5_00, "BAKER")];
        var isDebt = FeedSigns.IsDebt(here, atBank);
        Assert.Equal(asks ? (null, null) : (false, false), (FeedSigns.Amounts(lines, [], isDebt), FeedSigns.Balance(-5_00, null, isDebt)));
    }

    /// <summary>Elsewhere than on a card or a loan the sign is documented, so nobody is asked unless something here says otherwise.</summary>
    [Fact]
    public void On_an_everyday_account_the_sign_is_as_documented_unless_a_payment_here_contradicts_it()
    {
        FeedLine[] lines = [new(1, "example:1", Start.AddDays(1), -5_00, "BAKER")];
        List<FeedExisting> Here(long cents) => [new FeedExisting(Guid.NewGuid(), Start.AddDays(1), cents, "BAKER", 1, [])];
        Assert.Equal((false, false, null), (FeedSigns.Amounts(lines, [], false), FeedSigns.Amounts(lines, Here(-5_00), false), FeedSigns.Amounts(lines, Here(5_00), false)));

        var ledger = new InventedLedger { AmountsTurned = null, BalanceTurned = null };
        var first = ledger.Fetch(Read(0, 10, ("a", 1, -5_00, "BAKER")), Start.AddDays(10), new(95_00, null));
        Assert.Equal([FeedDoubt.First], first.Plan!.Doubts);
    }

    [Fact]
    public void An_account_that_a_feed_covers_isnt_said_to_have_no_new_records()
    {
        var by = RecordDays.Of(new(new Chosen()));
        DateOnly[] days = [Start, Start.AddDays(1), Start.AddDays(2)];
        Assert.Equal(Start.AddDays(2), AccountRecords.Of(Start, days, Start.AddDays(60), by).Latest);
        Assert.Equal(Start.AddDays(59), AccountRecords.Of(Start, days, Start.AddDays(60), by, Start.AddDays(59)).Latest);
    }
}

/// <summary>When banks are asked.</summary>
public class FeedTimesTests
{
    [Fact]
    public void A_turn_that_is_far_off_is_come_back_for_and_not_waited_for()
    {
        Assert.Equal(TimeSpan.FromSeconds(3), FeedPace.Wait(TimeSpan.FromSeconds(3)));
        var later = Assert.Throws<FeedException>(() => FeedPace.Wait(TimeSpan.FromHours(20)));
        Assert.Equal((FeedTrouble.TryLater, TimeSpan.FromHours(20)), (later.Trouble, later.After));
    }

    private static readonly TimeZoneInfo Home = TimeZoneInfo.FindSystemTimeZoneById("Australia/Sydney");
    private static readonly Guid Connection = Guid.Parse("00000000-0000-0000-0000-000000000000");

    private static DateTimeOffset At(int day, int hour, int minute = 0) => new(new DateTime(2026, 3, day, hour, minute, 0), TimeSpan.FromHours(11));

    [Fact]
    public void Once_a_day_at_the_homes_time()
    {
        Assert.Equal(At(2, 6), FeedTimes.Next(At(2, 5), Home, new(6, 0), Connection));
        Assert.Equal(At(3, 6), FeedTimes.Next(At(2, 6), Home, new(6, 0), Connection));
        // The clocks go back on 5 April: still six in the morning.
        Assert.Equal(new DateTimeOffset(2026, 4, 5, 6, 0, 0, TimeSpan.FromHours(10)), FeedTimes.Next(new(2026, 4, 4, 7, 0, 0, TimeSpan.FromHours(11)), Home, new(6, 0), Connection));
    }

    /// <summary>Booked at six for the 3rd, and it is noon on the 2nd: the home chooses another time.</summary>
    [Fact]
    public void Another_time_of_day_moves_the_ordinary_turn_and_no_other()
    {
        Prospera.Server.Data.FeedTurnEntity Turn(DateTimeOffset due, int failures = 0, DateTimeOffset? claimed = null) => new() { ConnectionId = Connection, DueAt = due, Failures = failures, ClaimedUntil = claimed };
        DateTimeOffset Due(Prospera.Server.Data.FeedTurnEntity turn, int hour, bool isPaused = false, DateTimeOffset? now = null, DateTimeOffset? since = null) => FeedTimes.Due(turn, isPaused, now ?? At(2, 12), Home, new(hour, 0), since);
        var booked = Turn(At(3, 6));
        Assert.Equal((At(3, 9), At(2, 18), At(3, 6)), (Due(booked, 9), Due(booked, 18), Due(booked, 6)));
        // Never to a later day, which would pass over today: this one is asked at ten tonight, and the one after at the new time.
        Assert.Equal(At(2, 22), Due(Turn(At(2, 22)), 10));
        Assert.Equal(At(3, 10), FeedTimes.Next(At(2, 22), Home, new(10, 0), Connection));
        Assert.Equal(At(2, 14), Due(Turn(At(2, 22)), 14));

        // Waiting after a round without an answer, paused, being asked, and due.
        Assert.Equal(At(3, 6), Due(Turn(At(3, 6), failures: 1), 9));
        Assert.Equal(At(3, 6), Due(booked, 9, isPaused: true));
        Assert.Equal(At(3, 6), Due(Turn(At(3, 6), claimed: At(2, 12, 5)), 9));
        Assert.Equal(At(2, 11), Due(Turn(At(2, 11)), 18));
        // One that a round left behind long ago is an ordinary one.
        Assert.Equal(At(3, 9), Due(Turn(At(3, 6), claimed: At(2, 6, 5)), 9));

        // The new time came between two looks: it is now, and not a day later.
        Assert.Equal(At(2, 11, 0), Due(booked, 11, now: At(2, 11, 3), since: At(2, 10, 58)));
        // What was booked since the last look stays.
        Assert.Equal(At(3, 6), Due(booked, 6, now: At(2, 6, 4), since: At(2, 5, 59)));
    }

    [Fact]
    public void Again_soon_then_later_then_the_next_day_and_never_before_the_provider_said()
    {
        DateTimeOffset Retry(int failures, TimeSpan? after = null) => FeedTimes.Retry(At(2, 6), Home, new(6, 0), Connection, failures, after);
        Assert.Equal([At(2, 6, 15), At(2, 7), At(2, 9), At(3, 6), At(3, 6)], Enumerable.Range(1, 5).Select(f => Retry(f)));
        Assert.Equal(At(2, 11), Retry(1, TimeSpan.FromHours(5)));
        Assert.Equal(At(2, 6, 15), Retry(1, TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public void Not_while_the_backup_is_made() =>
        Assert.Equal([false, true, true, false], new[] { 1, 2, 3, 4 }.Select(h => FeedTimes.IsQuiet(At(2, h), Home)));
}
