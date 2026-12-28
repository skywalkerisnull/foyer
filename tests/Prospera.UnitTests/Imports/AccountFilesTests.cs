using Prospera.Contracts.V1;
using Prospera.Server.Imports;
using Prospera.Server.Imports.Parsing;
using Prospera.Server.Transactions;

namespace Prospera.UnitTests.Imports;

/// <summary>What the files of one account would do to it, one after the other. Every row is invented.</summary>
public class AccountFilesTests
{
    private static readonly AccountNow April = new(new(2026, 4, 1), 500_00, false);

    private static DateOnly Day(int month, int day) => new(2026, month, day);

    /// <summary>A file whose balances come out, unless it has no opening.</summary>
    private static ParsedFile File(long? opening, params (int Month, int Day, long Cents, string Text)[] rows) =>
        new([.. rows.Select((r, i) => new ParsedRow(i + 1, Day(r.Month, r.Day), r.Cents, r.Text, null))], [], opening + rows.Sum(r => r.Cents), opening);

    private static ExistingRow Here(int month, int day, long cents, string text) => new(Guid.NewGuid(), Day(month, day), cents, MatchText.From(text), null, 1);

    private static AccountFiles Plan(AccountNow? account, params FileToPlan[] files)
    {
        var plan = new AccountFiles(account);
        var byId = files.ToDictionary(f => f.Id);
        foreach (var id in AccountFiles.Order(account, files.Select(f => (f.Id, f.File?.Rows.Min(r => (DateOnly?)r.Date), f.File?.Rows.Max(r => (DateOnly?)r.Date))))) plan.Add(byId[id]);
        plan.Finish();
        return plan;
    }

    private static FileToPlan New(ParsedFile file) => new(Guid.NewGuid(), file, []);

    private static IEnumerable<ImportHold> Holds(AccountFiles plan) => plan.Files.Select(f => f.Hold);

    [Fact]
    public void An_earlier_file_with_a_gap_after_it_waits_and_says_what_it_would_do()
    {
        var plan = Plan(April, New(File(100_00, (3, 1, 200_00, "Pay"), (3, 15, -50_00, "Shoes"))));

        var file = Assert.Single(plan.Files);
        Assert.Equal((ImportHold.Opening, -250_00L), (file.Hold, file.OutByCents));
        Assert.Empty(plan.Rows);
        Assert.Null(plan.Ending());
        Assert.Null(plan.Opening);
    }

    [Fact]
    public void Earlier_files_that_lead_up_to_the_opening_move_it_back_the_nearest_first()
    {
        var february = New(File(50_00, (2, 3, 50_00, "Gift")));
        var march = New(File(100_00, (3, 1, 450_00, "Pay"), (3, 15, -50_00, "Shoes")));
        var plan = Plan(April, february, march);

        Assert.Equal([march.Id, february.Id], plan.Files.Select(f => f.Id));
        Assert.Equal([(Day(3, 1), 100_00L), (Day(2, 3), 50_00L)], plan.Files.Select(f => f.NewOpening!.Value));
        Assert.Equal((Day(2, 3), 50_00L), plan.Opening);
        Assert.Equal((Day(3, 15), 500_00L, 0L), plan.Ending());
    }

    [Fact]
    public void An_earlier_file_without_a_balance_waits() => Assert.Equal([ImportHold.Opening], Holds(Plan(April, New(File(null, (3, 1, 200_00, "Pay"))))));

    [Fact]
    public void The_balance_is_compared_on_the_files_last_date_when_the_newest_rows_are_here_already()
    {
        // The account has the 20th, and 700 since; the file adds the 10th, which was missing.
        var file = File(500_00, (4, 10, 30_00, "Refund"), (4, 20, 200_00, "Pay"));
        var plan = Plan(April, new FileToPlan(Guid.NewGuid(), file, [Here(4, 20, 200_00, "Pay")], 700_00));

        Assert.Equal((1, 1), (plan.Files[0].NewRows, plan.Files[0].AlreadyHere));
        Assert.Equal((Day(4, 20), 730_00L, 0L), plan.Ending());
    }

    [Fact]
    public void A_later_file_whose_balance_does_not_come_out_waits()
    {
        var plan = Plan(April, new FileToPlan(Guid.NewGuid(), File(650_00, (5, 10, 30_00, "Refund")), [], 700_00));

        Assert.Equal((ImportHold.Balance, -50_00L), (plan.Files[0].Hold, plan.Files[0].OutByCents));
        Assert.Empty(plan.Rows);
    }

    [Fact]
    public void One_whose_rows_are_all_here_does_not_wait_for_its_balance()
    {
        var plan = Plan(April, new FileToPlan(Guid.NewGuid(), File(650_00, (4, 10, 30_00, "Refund")), [Here(4, 10, 30_00, "Refund")], 700_00));

        Assert.Equal([ImportHold.Unspecified], Holds(plan));
        Assert.Empty(plan.Rows);
    }

    [Fact]
    public void What_two_files_share_is_counted_once_and_two_the_same_in_one_file_are_two()
    {
        var early = New(File(100_00, (3, 1, -5_00, "Coffee"), (3, 1, -5_00, "Coffee"), (4, 1, 20_00, "Refund")));
        var late = New(File(90_00, (4, 1, 20_00, "Refund"), (4, 2, -1_00, "Bus")));
        var plan = Plan(null, late, early);

        Assert.Equal([3, 1], plan.Files.Select(f => f.NewRows));
        Assert.Equal((Day(3, 1), 100_00L), plan.Opening);
        Assert.Equal((Day(4, 2), 109_00L, 0L), plan.Ending());
        Assert.Equal((20_00L, 11_00L), (plan.Files.Sum(f => f.InCents), plan.Files.Sum(f => f.OutCents)));
    }

    [Fact]
    public void With_something_missing_between_the_files_of_a_new_account_the_earlier_ones_wait()
    {
        var plan = Plan(null, New(File(0, (1, 5, 10_00, "Pay"))), New(File(80_00, (3, 5, 10_00, "Pay"))), New(File(90_00, (4, 5, 10_00, "Pay"))));

        Assert.Equal([ImportHold.Opening, ImportHold.Unspecified, ImportHold.Unspecified], Holds(plan));
        Assert.Equal(70_00, plan.Files[0].OutByCents);
        Assert.Equal((Day(3, 5), 80_00L), plan.Opening);
        Assert.Equal((Day(4, 5), 100_00L, 0L), plan.Ending());
    }

    [Fact]
    public void A_gap_is_only_said_where_no_balance_shows_that_nothing_is_missing()
    {
        Assert.Equal([(Day(1, 6), Day(3, 4))], Plan(null, New(File(null, (1, 5, 10_00, "Pay"))), New(File(null, (3, 5, 10_00, "Pay")))).Gaps());
        Assert.Empty(Plan(null, New(File(null, (3, 1, 10_00, "Pay"))), New(File(null, (3, 9, 10_00, "Pay")))).Gaps());
        Assert.Empty(Plan(null, New(File(0, (1, 5, 10_00, "Pay"))), New(File(10_00, (3, 5, 10_00, "Pay")))).Gaps());
    }

    [Fact]
    public void An_empty_account_nobody_gave_a_balance_takes_the_first_files()
    {
        var plan = Plan(new(Day(6, 1), 0, true), New(File(40_00, (3, 1, 5_00, "Pay"))), New(File(45_00, (3, 2, 5_00, "Pay"))));

        Assert.Equal([(Day(3, 1), 40_00L), null], plan.Files.Select(f => f.NewOpening));
        Assert.Equal((Day(3, 2), 50_00L, 0L), plan.Ending());
    }

    [Fact]
    public void What_is_wrong_with_a_file_makes_it_wait()
    {
        var file = File(500_00, (4, 10, 30_00, "Refund"));
        FileToPlan Told(ParsedFile? told, bool disagrees = false, int elsewhere = 0, bool canOpen = true) => new(Guid.NewGuid(), told, [], 500_00, disagrees, elsewhere, canOpen);

        Assert.Equal([ImportHold.Unspecified], Holds(Plan(April, Told(file))));
        Assert.Equal([ImportHold.Mismatch], Holds(Plan(April, Told(file, disagrees: true))));
        Assert.Equal([ImportHold.Elsewhere], Holds(Plan(April, Told(file, elsewhere: 1))));
        Assert.Equal([ImportHold.Unreadable], Holds(Plan(April, Told(null, canOpen: false))));
        Assert.Equal([ImportHold.Columns], Holds(Plan(April, Told(null))));
        Assert.Equal([ImportHold.Problems], Holds(Plan(April, Told(file with { Problems = [new(9, "Lost")] }))));
        Assert.Equal([ImportHold.Balance], Holds(Plan(April, Told(file with { ClosingBalanceCents = 540_00 }))));
    }

    /// <summary>A card's rows by the day of the purchase, while its balance runs by the day it was processed: some of the later file's are dated in the earlier's days.</summary>
    [Fact]
    public void Files_are_joined_by_their_balances_whatever_their_rows_are_dated()
    {
        var early = File(-100_00, (3, 2, -10_00, "Shoes"), (3, 30, -20_00, "Fuel"));
        var late = File(-130_00, (3, 28, -5_00, "Train"), (4, 9, -7_00, "Lunch"));
        var plan = Plan(null, New(late), New(early));
        Assert.Equal([ImportHold.Unspecified, ImportHold.Unspecified], Holds(plan));
        Assert.Equal((Day(4, 9), -142_00L, 0L), plan.Ending());
        Assert.Equal(-100_00, plan.Opening!.Value.Cents);

        // The later one is here already, and opens on the day of its earliest purchase.
        AccountNow here = new(Day(3, 28), -130_00, false);
        plan = Plan(here, new FileToPlan(Guid.NewGuid(), early, [], -135_00, LatestCents: -142_00));
        Assert.Equal((ImportHold.Unspecified, (Day(3, 2), -100_00L)), (plan.Files[0].Hold, plan.Files[0].NewOpening!.Value));

        // Or the earlier one is, with a purchase of the 12th that was processed before these: by date the balance on the 9th doesn't have it.
        late = File(-133_00, (3, 28, -5_00, "Train"), (4, 9, -7_00, "Lunch"));
        plan = Plan(new(Day(3, 2), -100_00, false), new FileToPlan(Guid.NewGuid(), late, [], -130_00, LatestCents: -133_00));
        Assert.Equal((2, ImportHold.Unspecified), (plan.Rows.Count, plan.Files[0].Hold));
    }

    [Fact]
    public void The_opening_is_worked_back_from_the_latest_balance_and_asked_for_without_one()
    {
        // The earlier file has none, and what it holds comes off the later one's.
        var plan = Plan(null, New(File(null, (3, 1, 10_00, "Gift"))), New(File(50_00, (3, 5, 20_00, "Pay"))));
        Assert.Equal(((Day(3, 1), 40_00L), (Day(3, 5), 70_00L, 0L)), (plan.Opening!.Value, plan.Ending()!.Value));

        // The latest file has none: an older balance isn't the latest, so it is asked for.
        plan = Plan(null, New(File(50_00, (3, 1, 10_00, "Gift"))), New(File(null, (3, 5, 20_00, "Pay"))));
        Assert.Equal((false, null, 2), (plan.OpeningKnown, plan.Opening, plan.Rows.Count));
        Assert.Equal((Day(3, 5), null, null), plan.Ending());

        // Rows of days that the other covers but doesn't have can't be placed.
        plan = Plan(null, New(File(50_00, (3, 1, 10_00, "Gift"), (3, 9, 1_00, "Interest"))), New(File(null, (3, 5, 20_00, "Pay"))));
        Assert.Equal([ImportHold.Unspecified, ImportHold.Opening], Holds(plan));
    }

    [Theory]
    [InlineData(500_00, ImportHold.Unspecified, ImportRepeats.Separate, 1)]
    [InlineData(490_00, ImportHold.Unspecified, ImportRepeats.TheSame, 0)]
    [InlineData(480_00, ImportHold.Repeats, ImportRepeats.Unspecified, 0)]
    public void Repeats_are_settled_by_the_balance_or_wait(long opening, ImportHold hold, ImportRepeats repeats, int saved)
    {
        // It has the same amount two days away, under another name.
        var plan = Plan(April, new FileToPlan(Guid.NewGuid(), File(opening, (4, 10, 10_00, "Refund shoes")), [Here(4, 8, 10_00, "Shoe shop")], 500_00));
        Assert.Equal((hold, repeats, saved), (plan.Files[0].Hold, plan.Files[0].Repeats, plan.Rows.Count));
    }

    [Theory]
    [InlineData(100_00, -250_00)]
    [InlineData(350_00, 0)]
    public void The_shift_is_how_far_the_earlier_rows_are_from_the_opening(long earlier, long shift) =>
        Assert.Equal(shift, AccountFiles.Shift((April.Opened, April.OpeningCents), earlier, File(null, (3, 1, 200_00, "Pay"), (3, 15, -50_00, "Shoes"), (4, 2, 9_00, "After")).Rows));

    [Fact]
    public void A_draft_is_read_by_the_columns_its_account_has_unless_someone_chose_others()
    {
        var content = "Date,Amount,Details\n03/02/2026,20.00,Corner store\n"u8.ToArray();
        var today = Day(6, 1);
        var guessed = CsvMappingGuesser.Guess(content)!;
        var remembered = guessed with { FlipSigns = true };

        Assert.Equal(remembered, ImportReader.MappingFor(guessed, false, remembered, content, today));
        Assert.Equal(guessed, ImportReader.MappingFor(guessed, true, remembered, content, today));
        Assert.Equal(guessed, ImportReader.MappingFor(null, false, null, content, today));
    }

    /// <summary>A card that shows its debt as positive: 100 owed, a purchase of 10, 110 shown. Read as it stands, it says the card is 110 in credit.</summary>
    [Theory]
    [InlineData(110_00, 120_00)]
    [InlineData(-110_00, -100_00)]
    public void One_rows_balance_never_says_what_an_account_nobody_gave_an_opening_opens_with(long shown, long before)
    {
        var one = new ParsedFile([new(1, Day(12, 5), -10_00, "Fuel", null)], [], shown, before) { Settles = false };

        foreach (var account in new[] { null, new AccountNow(new(2026, 12, 1), 0, true) })
        {
            var plan = Plan(account, New(one));

            Assert.Null(plan.Opening);
            Assert.Null(Assert.Single(plan.Files).NewOpening);
            Assert.False(plan.Files[0].HasOpening);
            Assert.Equal(-10_00, Assert.Single(plan.Rows).AmountCents);
            Assert.Null(plan.Ending()!.Value.OutBy);
        }
    }

    [Fact]
    public void One_rows_balance_counts_once_another_file_bears_it_out()
    {
        var before = File(100_00, (12, 1, 50_00, "Pay"), (12, 2, -20_00, "Shop"));
        var one = new ParsedFile([new(1, Day(12, 5), -10_00, "Fuel", null)], [], 120_00, 130_00) { Settles = false };
        Assert.Equal((Day(12, 1), 100_00L), Plan(null, New(before), New(one)).Opening);

        // The other way round it does too, as a card that shows its debt as positive has it.
        Assert.Equal((Day(12, 1), 100_00L), Plan(null, New(before), New(one with { ClosingBalanceCents = -120_00, ImpliedOpeningCents = -110_00 })).Opening);

        // Neither way: it waits, and what the other settled stays.
        var plan = Plan(null, New(before), New(one with { ClosingBalanceCents = 99_00, ImpliedOpeningCents = 109_00 }));
        Assert.Equal([ImportHold.Unspecified, ImportHold.Balance], Holds(plan));
        Assert.Equal((-21_00L, (Day(12, 1), 100_00L)), (plan.Files[1].OutByCents!.Value, plan.Opening!.Value));
    }

    [Fact]
    public void One_rows_balance_checks_an_account_with_an_opening()
    {
        var one = new ParsedFile([new(1, Day(4, 5), -10_00, "Fuel", null)], [], 490_00, 500_00) { Settles = false };
        Assert.Equal([ImportHold.Unspecified], Holds(Plan(April, New(one))));
        Assert.Equal([ImportHold.Balance], Holds(Plan(April, New(one with { ClosingBalanceCents = 480_00, ImpliedOpeningCents = 490_00 }))));
    }

    [Fact]
    public void Of_files_that_end_the_same_day_the_one_with_more_of_it_gives_the_last_row()
    {
        var whole = New(File(null, (12, 1, 1_00, "A"), (12, 5, 2_00, "B"), (12, 5, 3_00, "Latest")));
        var part = New(File(null, (12, 2, 4_00, "C"), (12, 5, 2_00, "B")));

        Assert.Equal("Latest", Plan(null, whole, part).LastRow!.Description);
    }
}
