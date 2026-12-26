using Prospera.Server.Imports;
using Prospera.Server.Imports.Parsing;
using Prospera.Server.Transactions;

namespace Prospera.UnitTests.Imports;

public class ImportPlannerTests
{
    private static int line;

    private static ParsedRow Row(int day, long cents, string description = "Coffee", string? bankId = null) =>
        new(Interlocked.Increment(ref line), new DateOnly(2026, 2, day), cents, description, bankId);

    private static ExistingRow Here(int day, long cents, string description = "Coffee", string? bankId = null, int occurrence = 1) =>
        new(Guid.NewGuid(), new DateOnly(2026, 2, day), cents, MatchText.From(description), bankId, occurrence);

    private static IEnumerable<(RowState, int)> States(IEnumerable<PlannedRow> plan) => plan.Select(p => (p.State, p.Occurrence));

    [Fact]
    public void Identical_rows_are_counted()
    {
        var plan = ImportPlanner.Plan([Row(1, -500), Row(1, -500, " COFFEE "), Row(1, -500)], [Here(1, -500), Here(1, -500, occurrence: 2)]);

        Assert.Equal([(RowState.AlreadyImported, 1), (RowState.AlreadyImported, 2), (RowState.New, 3)], States(plan));
    }

    [Fact]
    public void A_new_occurrence_takes_a_free_number()
    {
        // The first of two was deleted by hand, which left the second.
        var plan = ImportPlanner.Plan([Row(1, -500), Row(1, -500), Row(1, -500)], [Here(1, -500, occurrence: 2)]);

        Assert.Equal(RowState.AlreadyImported, plan[0].State);
        Assert.Equal([3, 4], plan.Skip(1).Select(p => p.Occurrence));
    }

    [Fact]
    public void Leaving_one_of_several_out_leaves_no_gap()
    {
        var plan = ImportPlanner.Plan([Row(1, -500), Row(1, -500), Row(1, -500), Row(1, -500)], [Here(1, -500)]);

        var chosen = ImportPlanner.Choose(plan, p => p.State == RowState.New && p.Occurrence != 2);

        Assert.Equal([2, 3], chosen.Select(p => p.Occurrence));
        Assert.Equal([plan[2].Row, plan[3].Row], chosen.Select(p => p.Row));
    }

    [Fact]
    public void The_banks_id_decides_when_there_is_one()
    {
        var plan = ImportPlanner.Plan(
            [Row(1, -500, "Reworded", "a"), Row(9, -500, bankId: "b"), Row(9, -500, bankId: "c"), Row(9, -500, bankId: "c")],
            [Here(4, -500, bankId: "a")]);

        Assert.Equal([RowState.AlreadyImported, RowState.New, RowState.New, RowState.AlreadyImported], plan.Select(p => p.State));
    }

    [Fact]
    public void A_bank_id_repeated_with_other_content_is_ignored()
    {
        ParsedRow[] file = [Row(9, -500, "Coffee", "x"), Row(9, -700, "Coffee", "x"), Row(9, -500, "coffee", "x"), Row(9, -900, "Tea", "y")];

        var first = ImportPlanner.Plan(file, []);

        // Both transactions are kept; the exact repeat isn't.
        Assert.Equal([RowState.New, RowState.New, RowState.AlreadyImported, RowState.New], first.Select(p => p.State));
        Assert.Equal([null, null, "y"], first.Where(p => p.State == RowState.New).Select(p => p.Row.BankId));

        // The same file again adds nothing, however it was stored; and once undone it plans as it did at first.
        var stored = first.Where(p => p.State == RowState.New)
            .Select(p => new ExistingRow(Guid.NewGuid(), p.Row.Date, p.Row.AmountCents, MatchText.From(p.Row.Description), p.Row.BankId, p.Occurrence)).ToList();
        Assert.All(ImportPlanner.Plan(file, stored), p => Assert.Equal(RowState.AlreadyImported, p.State));
        Assert.Equal(first, ImportPlanner.Plan(file, []));
    }

    [Fact]
    public void A_repeated_bank_id_still_finds_the_transaction_saved_under_it()
    {
        // An earlier, shorter file had the id only once.
        var plan = ImportPlanner.Plan([Row(9, -500, bankId: "x"), Row(9, -700, bankId: "x")], [Here(9, -500, bankId: "x")]);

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

        var planned = Assert.Single(ImportPlanner.Plan([Row(day, -500)], [manual]));

        Assert.Equal((expected, expected == RowState.New ? null : (Guid?)manual.Id), (planned.State, planned.SimilarTo));
    }

    [Fact]
    public void A_transaction_matched_to_another_row_is_not_similar()
    {
        var plan = ImportPlanner.Plan([Row(5, -500), Row(6, -500, "Tea")], [Here(5, -500)]);

        Assert.Equal([RowState.AlreadyImported, RowState.New], plan.Select(p => p.State));
    }

    [Fact]
    public void One_transaction_makes_only_the_nearest_row_a_possible_duplicate()
    {
        var plan = ImportPlanner.Plan([Row(3, -500), Row(5, -500), Row(6, -500)], [Here(5, -500, "Typed in")]);

        Assert.Equal([RowState.New, RowState.PossibleDuplicate, RowState.New], plan.Select(p => p.State));
    }

    [Fact]
    public void Ofx_after_csv_recognises_what_is_there_and_gives_it_the_banks_id()
    {
        ExistingRow[] here = [Here(5, -500)];

        // Two real coffees in the bank's file, one saved from the CSV before: one is recognised, one is new.
        var plan = ImportPlanner.Plan([Row(5, -500, bankId: "a"), Row(5, -500, bankId: "b")], here);

        Assert.Equal([RowState.AlreadyImported, RowState.New], plan.Select(p => p.State));
        Assert.Equal([here[0].Id, null], plan.Select(p => p.Recognised));
        Assert.Equal([true, false], plan.Select(p => p.GivesId));
    }

    [Fact]
    public void Csv_after_ofx_recognises_what_is_there()
    {
        var plan = ImportPlanner.Plan([Row(5, -500), Row(5, -500), Row(5, -500)], [Here(5, -500, bankId: "a"), Here(5, -500, bankId: "b")]);

        Assert.Equal([RowState.AlreadyImported, RowState.AlreadyImported, RowState.New], plan.Select(p => p.State));
        Assert.DoesNotContain(plan, p => p.GivesId);
    }

    [Fact]
    public void A_bank_file_never_takes_a_transaction_with_another_id_for_its_own()
    {
        // The second coffee of the day, in a later file that starts after the first: both are real.
        var planned = Assert.Single(ImportPlanner.Plan([Row(5, -500, bankId: "b")], [Here(5, -500, bankId: "a")]));

        Assert.Equal(RowState.PossibleDuplicate, planned.State);
    }

    [Fact]
    public void A_row_found_by_its_id_is_not_taken_twice()
    {
        var plan = ImportPlanner.Plan([Row(5, -500), Row(5, -500, bankId: "a")], [Here(5, -500, bankId: "a")]);

        Assert.Equal([RowState.New, RowState.AlreadyImported], plan.Select(p => p.State));
    }

    [Fact]
    public void An_unreliable_id_is_never_given_to_a_transaction()
    {
        var plan = ImportPlanner.Plan([Row(5, -500, bankId: "x"), Row(5, -700, bankId: "x")], [Here(5, -500)]);

        Assert.Equal([RowState.AlreadyImported, RowState.New], plan.Select(p => p.State));
        Assert.DoesNotContain(plan, p => p.GivesId);
    }

    [Fact]
    public void A_remembered_answer_passes_the_row_over()
    {
        var typed = Here(5, -500, "Typed in");
        var answer = new ExistingRow(typed.Id, new DateOnly(2026, 2, 6), -500, MatchText.From("Coffee"), null, 0, IsAnswer: true);

        var plan = ImportPlanner.Plan([Row(6, -500), Row(6, -500)], [typed, answer]);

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

        var planned = Assert.Single(ImportPlanner.Plan([Row(6, -500, "Reworded", "a")], [typed, answer]));

        Assert.Equal((RowState.AlreadyImported, (Guid?)typed.Id), (planned.State, planned.Recognised));
    }

    [Fact]
    public void An_answer_takes_nothing_when_its_transaction_is_matched_already()
    {
        var typed = Here(5, -500, "Typed in");
        var answer = new ExistingRow(typed.Id, new DateOnly(2026, 2, 6), -500, MatchText.From("Coffee"), null, 0, IsAnswer: true);

        var plan = ImportPlanner.Plan([Row(5, -500, "Typed in"), Row(6, -500)], [typed, answer]);

        Assert.Equal([RowState.AlreadyImported, RowState.New], plan.Select(p => p.State));
    }

    [Fact]
    public void Twenty_thousand_equal_amounts_are_planned_quickly()
    {
        var rows = Enumerable.Range(0, 20_000).Select(i => Row(1 + (i % 28), -500, $"Row {i}")).ToList();
        var existing = Enumerable.Range(0, 20_000).Select(i => Here(1 + (i % 28), -500, $"Other {i}")).ToList();
        var watch = System.Diagnostics.Stopwatch.StartNew();

        Assert.All(ImportPlanner.Plan(rows, existing), p => Assert.Equal(RowState.PossibleDuplicate, p.State));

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

        var plan = ImportPlanner.Plan(rows, [a, Answer(a, 2, "Cafe again", id)]);

        Assert.Equal(a.Id, plan.Single(p => p.Row.Line == rowA.Line).Recognised);
        Assert.Equal(RowState.New, plan.Single(p => p.Row.Line == rowB.Line).State);
    }

    [Fact]
    public void Answers_wait_for_every_real_match_in_a_mixed_file()
    {
        var (a, c) = (Here(1, -500, "Cafe"), Here(3, -500, "Kiosk"));
        var rows = new[] { Row(2, -500, "Cafe again"), Row(3, -500, "Kiosk"), Row(1, -500, "Cafe") };

        var plan = ImportPlanner.Plan(rows, [a, c, Answer(a, 2, "Cafe again"), Answer(c, 1, "Cafe")]);

        Assert.Equal([RowState.New, RowState.AlreadyImported, RowState.AlreadyImported], plan.Select(p => p.State));
        Assert.Equal([c.Id, a.Id], plan.Skip(1).Select(p => p.Recognised!.Value));
    }

    [Theory]
    [InlineData(1, -900)]
    [InlineData(20, -500)]
    public void A_bank_id_used_again_for_something_else_loses_nothing(int day, long cents)
    {
        var plan = ImportPlanner.Plan([Row(day, cents, "Other", "a")], [Here(1, -500, bankId: "a")]);

        var row = Assert.Single(plan);
        Assert.Equal((RowState.New, null), (row.State, row.Row.BankId));
    }
}
