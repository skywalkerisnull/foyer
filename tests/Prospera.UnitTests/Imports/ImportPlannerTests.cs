using Prospera.Contracts.V1;
using Prospera.Server;
using Prospera.Server.Imports;
using Prospera.Server.Imports.Parsing;
using Prospera.Server.Transactions;

namespace Prospera.UnitTests.Imports;

public class ImportPlannerTests
{
    private static IReadOnlyList<PlannedRow> Planned(IReadOnlyList<ParsedRow> rows, IReadOnlyList<ExistingRow> existing, IReadOnlySet<int>? insisted = null) =>
        ImportPlanner.Plan(rows, existing, ProsperaSettings.DuplicateDays.Usually(), insisted);

    private static int line;

    private static ParsedRow Row(int day, long cents, string description = "Coffee", string? bankId = null) =>
        new(Interlocked.Increment(ref line), new DateOnly(2026, 2, day), cents, description, bankId);

    private static ExistingRow Here(int day, long cents, string description = "Coffee", string? bankId = null, int occurrence = 1) =>
        new(Guid.NewGuid(), new DateOnly(2026, 2, day), cents, MatchText.From(description), bankId, occurrence);

    private static IEnumerable<(RowState, int)> States(IEnumerable<PlannedRow> plan) => plan.Select(p => (p.State, p.Occurrence));

    [Fact]
    public void The_last_row_is_the_newest_whichever_way_round_the_file_is()
    {
        ParsedRow[] rows = [Row(3, -1, "Top"), Row(3, -2), Row(1, -3)];

        Assert.Equal(("Top", 2), (ImportPlanner.Last(rows).Row.Description, ImportPlanner.Last(rows).SameDay));
        Assert.Equal("Top", ImportPlanner.Last([.. rows.Reverse()]).Row.Description);
    }

    [Fact]
    public void The_total_is_of_the_rows_that_are_saved()
    {
        ParsedRow[] rows = [Row(1, -500, bankId: "a"), Row(1, -500, bankId: "a"), Row(2, -300, bankId: "a"), Row(1, -100), Row(1, -100)];

        Assert.Equal(-1000, ImportPlanner.Total(rows));
        Assert.Equal(-1000, Planned(rows, []).Where(p => p.State == RowState.New).Sum(p => p.Row.AmountCents));
    }

    [Fact]
    public void Identical_rows_are_counted()
    {
        var plan = Planned([Row(1, -500), Row(1, -500, " COFFEE "), Row(1, -500)], [Here(1, -500), Here(1, -500, occurrence: 2)]);

        Assert.Equal([(RowState.AlreadyImported, 1), (RowState.AlreadyImported, 2), (RowState.New, 3)], States(plan));
    }

    [Fact]
    public void A_new_occurrence_takes_a_free_number()
    {
        // The first of two was deleted by hand, which left the second.
        var plan = Planned([Row(1, -500), Row(1, -500), Row(1, -500)], [Here(1, -500, occurrence: 2)]);

        Assert.Equal(RowState.AlreadyImported, plan[0].State);
        Assert.Equal([3, 4], plan.Skip(1).Select(p => p.Occurrence));
    }

    [Fact]
    public void Leaving_one_of_several_out_leaves_no_gap()
    {
        var plan = Planned([Row(1, -500), Row(1, -500), Row(1, -500), Row(1, -500)], [Here(1, -500)]);

        var chosen = ImportPlanner.Choose(plan, p => p.State == RowState.New && p.Occurrence != 2);

        Assert.Equal([2, 3], chosen.Select(p => p.Occurrence));
        Assert.Equal([plan[2].Row, plan[3].Row], chosen.Select(p => p.Row));
    }

    [Fact]
    public void The_banks_id_decides_when_there_is_one()
    {
        var plan = Planned(
            [Row(1, -500, "Reworded", "a"), Row(9, -500, bankId: "b"), Row(9, -500, bankId: "c"), Row(9, -500, bankId: "c")],
            [Here(4, -500, bankId: "a")]);

        Assert.Equal([RowState.AlreadyImported, RowState.New, RowState.New, RowState.AlreadyImported], plan.Select(p => p.State));
    }

    [Fact]
    public void A_bank_id_repeated_with_other_content_is_ignored()
    {
        ParsedRow[] file = [Row(9, -500, "Coffee", "x"), Row(9, -700, "Coffee", "x"), Row(9, -500, "coffee", "x"), Row(9, -900, "Tea", "y")];

        var first = Planned(file, []);

        // Both transactions are kept; the exact repeat isn't.
        Assert.Equal([RowState.New, RowState.New, RowState.AlreadyImported, RowState.New], first.Select(p => p.State));
        Assert.Equal([null, null, "y"], first.Where(p => p.State == RowState.New).Select(p => p.Row.BankId));

        // The same file again adds nothing, however it was stored; and once undone it plans as it did at first.
        var stored = first.Where(p => p.State == RowState.New)
            .Select(p => new ExistingRow(Guid.NewGuid(), p.Row.Date, p.Row.AmountCents, MatchText.From(p.Row.Description), p.Row.BankId, p.Occurrence)).ToList();
        Assert.All(Planned(file, stored), p => Assert.Equal(RowState.AlreadyImported, p.State));
        Assert.Equal(first, Planned(file, []));
    }

    [Fact]
    public void A_repeated_bank_id_still_finds_the_transaction_saved_under_it()
    {
        // An earlier, shorter file had the id only once.
        var plan = Planned([Row(9, -500, bankId: "x"), Row(9, -700, bankId: "x")], [Here(9, -500, bankId: "x")]);

        Assert.Equal([RowState.AlreadyImported, RowState.New], plan.Select(p => p.State));
    }

    [Theory]
    [InlineData(3, RowState.PossibleDuplicate)]
    [InlineData(7, RowState.PossibleDuplicate)]
    [InlineData(8, RowState.PossibleDuplicate)]
    [InlineData(9, RowState.New)]
    [InlineData(1, RowState.New)]
    public void The_same_amount_within_three_days_may_be_a_duplicate(int day, RowState expected)
    {
        var manual = Here(5, -500, "Typed in");

        var planned = Assert.Single(Planned([Row(day, -500)], [manual]));

        Assert.Equal((expected, expected == RowState.New ? null : (Guid?)manual.Id), (planned.State, planned.SimilarTo));
    }

    [Fact]
    public void A_transaction_matched_to_another_row_is_not_similar()
    {
        var plan = Planned([Row(5, -500), Row(6, -500, "Tea")], [Here(5, -500)]);

        Assert.Equal([RowState.AlreadyImported, RowState.New], plan.Select(p => p.State));
    }

    [Fact]
    public void One_transaction_makes_only_the_nearest_row_a_possible_duplicate()
    {
        var plan = Planned([Row(3, -500), Row(5, -500), Row(6, -500)], [Here(5, -500, "Typed in")]);

        Assert.Equal([RowState.New, RowState.PossibleDuplicate, RowState.New], plan.Select(p => p.State));
    }

    [Fact]
    public void Ofx_after_csv_recognises_what_is_there_and_gives_it_the_banks_id()
    {
        ExistingRow[] here = [Here(5, -500)];

        // Two real coffees in the bank's file, one saved from the CSV before: one is recognised, one is new.
        var plan = Planned([Row(5, -500, bankId: "a"), Row(5, -500, bankId: "b")], here);

        Assert.Equal([RowState.AlreadyImported, RowState.New], plan.Select(p => p.State));
        Assert.Equal([here[0].Id, null], plan.Select(p => p.Recognised));
        Assert.Equal([true, false], plan.Select(p => p.GivesId));
    }

    [Fact]
    public void Csv_after_ofx_recognises_what_is_there()
    {
        var plan = Planned([Row(5, -500), Row(5, -500), Row(5, -500)], [Here(5, -500, bankId: "a"), Here(5, -500, bankId: "b")]);

        Assert.Equal([RowState.AlreadyImported, RowState.AlreadyImported, RowState.New], plan.Select(p => p.State));
        Assert.DoesNotContain(plan, p => p.GivesId);
    }

    [Fact]
    public void A_bank_file_never_takes_a_transaction_with_another_id_for_its_own()
    {
        // The second coffee of the day, in a later file that starts after the first: both are real.
        var planned = Assert.Single(Planned([Row(5, -500, bankId: "b")], [Here(5, -500, bankId: "a")]));

        Assert.Equal(RowState.PossibleDuplicate, planned.State);
    }

    [Fact]
    public void A_row_found_by_its_id_is_not_taken_twice()
    {
        var plan = Planned([Row(5, -500), Row(5, -500, bankId: "a")], [Here(5, -500, bankId: "a")]);

        Assert.Equal([RowState.New, RowState.AlreadyImported], plan.Select(p => p.State));
    }

    [Fact]
    public void An_unreliable_id_is_never_given_to_a_transaction()
    {
        var plan = Planned([Row(5, -500, bankId: "x"), Row(5, -700, bankId: "x")], [Here(5, -500)]);

        Assert.Equal([RowState.AlreadyImported, RowState.New], plan.Select(p => p.State));
        Assert.DoesNotContain(plan, p => p.GivesId);
    }

    [Fact]
    public void A_remembered_answer_passes_the_row_over()
    {
        var typed = Here(5, -500, "Typed in");
        var answer = new ExistingRow(typed.Id, new DateOnly(2026, 2, 6), -500, MatchText.From("Coffee"), null, 0, IsAnswer: true);

        var plan = Planned([Row(6, -500), Row(6, -500)], [typed, answer]);

        // One answer stands for one row. The other is real, and nothing is left for it to repeat.
        Assert.Equal([RowState.AlreadyImported, RowState.New], plan.Select(p => p.State));
        // It is numbered as the only one of its kind that is saved.
        Assert.Equal(1, plan[1].Occurrence);
    }

    [Fact]
    public void A_remembered_answer_is_found_by_the_banks_id_too()
    {
        var typed = Here(5, -500, "Typed in");
        var answer = new ExistingRow(typed.Id, new DateOnly(2026, 2, 6), -500, MatchText.From("Coffee"), "a", 0, IsAnswer: true);

        var planned = Assert.Single(Planned([Row(6, -500, "Reworded", "a")], [typed, answer]));

        Assert.Equal((RowState.AlreadyImported, (Guid?)typed.Id), (planned.State, planned.Recognised));
    }

    [Fact]
    public void An_answer_takes_nothing_when_its_transaction_is_matched_already()
    {
        var typed = Here(5, -500, "Typed in");
        var answer = new ExistingRow(typed.Id, new DateOnly(2026, 2, 6), -500, MatchText.From("Coffee"), null, 0, IsAnswer: true);

        var plan = Planned([Row(5, -500, "Typed in"), Row(6, -500)], [typed, answer]);

        Assert.Equal([RowState.AlreadyImported, RowState.New], plan.Select(p => p.State));
    }

    [Fact]
    public void Twenty_thousand_equal_amounts_are_planned_quickly()
    {
        var rows = Enumerable.Range(0, 20_000).Select(i => Row(1 + (i % 28), -500, $"Row {i}")).ToList();
        var existing = Enumerable.Range(0, 20_000).Select(i => Here(1 + (i % 28), -500, $"Other {i}")).ToList();
        var watch = System.Diagnostics.Stopwatch.StartNew();

        Assert.All(Planned(rows, existing), p => Assert.Equal(RowState.PossibleDuplicate, p.State));

        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 5);

    }

    private static ExistingRow Answer(ExistingRow of, int day, string description, string? bankId = null) =>
        new(of.Id, new DateOnly(2026, 2, day), of.AmountCents, MatchText.From(description), bankId, 0, true);

    // A is saved; B, the next day, was left out as a repeat of it. A later file has both.
    [Theory]
    [InlineData(true, null)]
    [InlineData(false, null)]
    [InlineData(true, "b")]
    [InlineData(false, "b")]
    public void A_remembered_answer_never_takes_what_another_row_is(bool newestFirst, string? id)
    {
        var a = Here(1, -500, "Cafe");
        var (rowA, rowB) = (Row(1, -500, "Cafe", id is null ? null : "a"), Row(2, -500, "Cafe again", id));
        var rows = newestFirst ? new[] { rowB, rowA } : [rowA, rowB];

        var plan = Planned(rows, [a, Answer(a, 2, "Cafe again", id)]);

        Assert.Equal(a.Id, plan.Single(p => p.Row.Line == rowA.Line).Recognised);
        Assert.Equal(RowState.New, plan.Single(p => p.Row.Line == rowB.Line).State);
    }

    [Fact]
    public void Answers_wait_for_every_real_match_in_a_mixed_file()
    {
        var (a, c) = (Here(1, -500, "Cafe"), Here(3, -500, "Kiosk"));
        var rows = new[] { Row(2, -500, "Cafe again"), Row(3, -500, "Kiosk"), Row(1, -500, "Cafe") };

        var plan = Planned(rows, [a, c, Answer(a, 2, "Cafe again"), Answer(c, 1, "Cafe")]);

        Assert.Equal([RowState.New, RowState.AlreadyImported, RowState.AlreadyImported], plan.Select(p => p.State));
        Assert.Equal([c.Id, a.Id], plan.Skip(1).Select(p => p.Recognised!.Value));
    }

    [Theory]
    [InlineData(1, -900)]
    [InlineData(20, -500)]
    public void A_bank_id_used_again_for_something_else_is_asked_about_and_not_saved_under_it(int day, long cents)
    {
        var here = Here(1, -500, bankId: "a");

        var row = Assert.Single(Planned([Row(day, cents, "Other", "a")], [here]));

        Assert.Equal((RowState.PossibleDuplicate, here.Id, null), (row.State, row.SimilarTo, row.Row.BankId));
    }

    [Fact]
    public void A_pending_row_posted_later_with_another_amount_is_asked_about()
    {
        var pending = Here(1, -50_00, "PENDING Grocer", bankId: "b");

        var row = Assert.Single(Planned([Row(10, -52_00, "Grocer", "b")], [pending]));

        Assert.Equal((RowState.PossibleDuplicate, pending.Id), (row.State, row.SimilarTo));
    }

    [Fact]
    public void A_few_changed_ids_among_many_are_each_asked_about()
    {
        ExistingRow[] here = [Here(1, -100, bankId: "1"), Here(2, -200, bankId: "2"), Here(3, -300, bankId: "3")];

        var plan = Planned(
            [Row(10, -101, bankId: "1"), Row(11, -201, bankId: "2"), Row(12, -301, bankId: "3"),
                Row(13, -400, bankId: "4"), Row(14, -500, bankId: "5"), Row(15, -600, bankId: "6"), Row(16, -700, bankId: "7")], here);

        Assert.Equal(here.Select(h => (Guid?)h.Id), plan.Take(3).Select(p => p.SimilarTo));
        Assert.All(plan.Skip(3), p => Assert.Equal((RowState.New, null), (p.State, p.SimilarTo)));
    }

    [Fact]
    public void Ids_a_bank_starts_again_in_each_file_are_not_gone_by()
    {
        ExistingRow[] here = [Here(1, -100, bankId: "1"), Here(1, -200, bankId: "2"), Here(1, -300, bankId: "3"), Here(2, -900, "Cafe", bankId: "4")];

        // The last has the id, the amount and, nearly, the date of the cafe, and is something else.
        var plan = Planned(
            [Row(10, -111, "Fuel", "1"), Row(11, -222, "Books", "2"), Row(12, -333, "Parking", "3"), Row(7, -900, "Bakery", "4")], here);

        Assert.All(plan, p => Assert.Equal((RowState.New, null, null), (p.State, p.SimilarTo, p.Row.BankId)));
    }

    [Fact]
    public void Pending_rows_that_all_posted_at_other_amounts_are_each_asked_about()
    {
        ExistingRow[] here =
        [
            Here(1, -50_00, "PENDING Grocer", "a"), Here(2, -80_00, "PENDING Fuel Stop 0412", "b"),
            Here(2, -20_00, "Cafe", "c"), Here(3, -30_00, "Chemist Online", "d"),
        ];

        var plan = Planned(
            [Row(4, -52_00, "Grocer", "a"), Row(5, -81_50, "Fuel Stop", "b"), Row(16, -22_00, "Cafe Invented St", "c"), Row(4, -31_00, "chemist  online", "d")], here);

        Assert.All(plan, p => Assert.Equal((RowState.PossibleDuplicate, true, null), (p.State, p.SameBankId, p.Row.BankId)));
        Assert.Equal(here.Select(h => (Guid?)h.Id), plan.Select(p => p.SimilarTo));
    }

    [Fact]
    public void Restarted_ids_are_asked_about_only_where_they_land_on_the_same_purchase()
    {
        ExistingRow[] here =
        [
            Here(1, -100, "Cafe", "1"), Here(1, -200, "Grocer", "2"), Here(1, -300, "Fuel", "3"), Here(1, -400, "Books", "4"),
            Here(1, -500, "Parking", "5"), Here(1, -600, "Bakery", "6"),
        ];

        // The first two look like what their ids point to. Then: more than 14 days on, money the other way, another shop.
        var plan = Planned(
            [Row(8, -110, "Cafe", "1"), Row(15, -220, "Grocer Invented St", "2"), Row(16, -330, "Fuel", "3"), Row(8, 440, "Books", "4"),
                Row(8, -550, "Chemist", "5"), Row(8, -660, "Florist", "6")], here);

        Assert.Equal([here[0].Id, here[1].Id, null, null, null, null], plan.Select(p => p.SimilarTo));
        Assert.All(plan.Skip(2), p => Assert.Equal((RowState.New, null), (p.State, p.Row.BankId)));
    }

    [Fact]
    public void A_restarted_file_still_finds_what_it_has_by_what_it_says()
    {
        ExistingRow[] here = [Here(1, -100, bankId: "1"), Here(1, -200, bankId: "2"), Here(1, -300, bankId: "3"), Here(9, -900, "Cafe", bankId: "9")];

        var plan = Planned(
            [Row(10, -111, "Fuel", "1"), Row(11, -222, "Books", "2"), Row(12, -333, "Parking", "3"), Row(9, -900, "Cafe", "5")], here);

        Assert.Equal((RowState.AlreadyImported, here[3].Id), (plan[3].State, plan[3].Recognised!.Value));
    }

    [Fact]
    public void A_purchase_the_balance_counts_again_is_saved_beside_the_other_and_found_next_time()
    {
        var here = Here(5, -500);
        ParsedFile file = new([Row(5, -500), Row(5, -500), Row(6, 700)], [], 92_00, 95_00);

        var plan = ImportPlanner.Separate(file, Planned(file.Rows, [here]), [here], (new(2026, 2, 1), 100_00), 95_00);

        Assert.Equal([RowState.PossibleDuplicate, RowState.New, RowState.New], plan.Select(p => p.State));
        Assert.Equal((here.Id, null), (plan[0].SimilarTo, plan[0].Recognised));
        Assert.Equal([2], ImportPlanner.Choose(plan, p => p.State == RowState.New && p.Row.AmountCents < 0).Select(p => p.Occurrence));

        var saved = ImportPlanner.Choose(plan, _ => true);
        Assert.Equal([2, 3], saved.Where(p => p.Row.AmountCents < 0).Select(p => p.Occurrence).Order());

        // Both files again: each finds what it has, and neither has anything more to say.
        List<ExistingRow> all = [here, .. saved.Select(p => new ExistingRow(Guid.NewGuid(), p.Row.Date, p.Row.AmountCents, MatchText.From(p.Row.Description), null, p.Occurrence))];
        foreach (var again in new[] { file, new ParsedFile([Row(4, -100), Row(5, -500)], [], 95_00, 101_00) })
        {
            var found = ImportPlanner.Separate(again, Planned(again.Rows, all), all, (new(2026, 2, 1), 100_00), 92_00);
            Assert.DoesNotContain(found, p => p.State == RowState.PossibleDuplicate);
            Assert.Equal(again == file ? 0 : 1, found.Count(p => p.State == RowState.New));
        }

        // With the first file's removed, the other's is still there.
        Assert.All(Planned(file.Rows, all[1..]), p => Assert.Equal(RowState.AlreadyImported, p.State));
    }

    /// <summary>One five days off is asked about only by a household that says so, and then no balance settles it: a person does.</summary>
    [Fact, Setting("prospera.duplicate_days")]
    public void Further_apart_is_asked_about_where_the_household_says_so_and_never_settled_by_a_balance()
    {
        List<ParsedRow> rows = [new(1, new(2026, 9, 10), -12_00, "Lunch", null)];
        List<ExistingRow> here = [new(Guid.NewGuid(), new(2026, 9, 5), -12_00, MatchText.From("Cinema"), null, 1)];

        var (usual, more) = (ImportPlanner.Plan(rows, here, 3), ImportPlanner.Plan(rows, here, 6));

        Assert.Equal((RowState.New, RowState.PossibleDuplicate, true), (usual[0].State, more[0].State, more[0].IsFar));
        Assert.Equal((ImportRepeats.Unspecified, ImportRepeats.Unspecified), (AccountFiles.Settle(-12_00, more), AccountFiles.Settle(0, more)));
        Assert.Equal(ImportRepeats.Separate, AccountFiles.Settle(-12_00, ImportPlanner.Plan(rows, [here[0] with { Date = new(2026, 9, 8) }], 6)));
    }
}
