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
    private static InventedLedger Going()
    {
        var ledger = new InventedLedger();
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
        Assert.Equal([FeedDoubt.Unreadable], Going().Fetch(read with { Unreadable = 1 }, Start.AddDays(11)).Plan!.Doubts);
        Assert.Equal([FeedDoubt.NotWhole], Going().Fetch(read with { IsWhole = false }, Start.AddDays(11)).Plan!.Doubts);

        var ledger = Going();
        ledger.Fetch(read with { Unreadable = 1 }, Start.AddDays(11), person: AsPlanned);
        Assert.False(ledger.Fetch(read with { Unreadable = 1 }, Start.AddDays(12)).Waits);
        Assert.True(ledger.Fetch(read with { Unreadable = 2 }, Start.AddDays(13)).Waits);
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
        if (why == "waited") Assert.True(ledger.Fetch(Read(0, 11, all[0], ("odd", 1, -7_00, "GROCER")), Start.AddDays(11)).Waits);
        if (why == "failed") ledger.Fetch(Read(30, 40) with { IsWhole = false }, Start.AddDays(40));

        // Counted from how far it was whole and not from today.
        var from = ledger.From(Start.AddDays(50));
        Assert.Equal(Start, from);
        Assert.Equal(Start.AddDays(9), ledger.CoveredTo);

        ledger.Fetch(Read(0, 50, all), Start.AddDays(50), person: AsPlanned);
        Assert.Equal(41, ledger.All.Count);
        Assert.Equal(Start.AddDays(49), ledger.CoveredTo);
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
    public void Which_way_round_a_card_is_written_is_learnt_from_what_is_here_or_asked()
    {
        FeedLine[] lines = [.. Enumerable.Range(1, 3).Select(i => new FeedLine(i, $"example:{i}", Start.AddDays(i), i * 100, "SHOP"))];
        List<FeedExisting> Here(int sign) => [.. Enumerable.Range(1, 3).Select(i => new FeedExisting(Guid.NewGuid(), Start.AddDays(i), sign * i * 100, "SHOP", 1, []))];
        Assert.Equal((false, true, null), (FeedSigns.Amounts(lines, Here(1)), FeedSigns.Amounts(lines, Here(-1)), FeedSigns.Amounts(lines[..2], Here(1))));
        Assert.Equal((false, true, null, false), (FeedSigns.Balance(5, 5, true), FeedSigns.Balance(5, -5, true), FeedSigns.Balance(5, 7, true), FeedSigns.Balance(5, 7, false)));

        var ledger = Going();
        ledger.AmountsTurned = null;
        Assert.Equal([FeedDoubt.Signs], ledger.Fetch(Read(0, 11, ("a", 1, -5_00, "BAKER")), Start.AddDays(11)).Plan!.Doubts);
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
