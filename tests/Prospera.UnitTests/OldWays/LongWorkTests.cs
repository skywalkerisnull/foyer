using System.Diagnostics;
using Prospera.Server.Imports;
using Prospera.Server.Imports.Parsing;
using Prospera.Server.Infrastructure;
using Prospera.Server.Transactions;

namespace Prospera.UnitTests.OldWays;

/// <summary>
/// The largest files, of one amount on few days, are planned and linked by looking at each row a few times and not at each pair of them. It is what is looked at that is counted, so a busy machine
/// changes nothing. Four times the rows may take five times as many looks; with each held against every other it would be sixteen.
/// </summary>
public sealed class LongWorkTests
{
    private const int Quarter = 5_000, Whole = 20_000;
    private static readonly DateOnly Day = new(2026, 2, 3);
    private static readonly Guid Pay = Guid.NewGuid(), Saver = Guid.NewGuid();

    public static TheoryData<string> Works => [.. All.Keys];

    /// <summary>Each with so many rows on each side.</summary>
    private static readonly Dictionary<string, Action<int, LongWork>> All = new()
    {
        ["a file with other words than what is here"] = (n, work) => ImportPlanner.Plan(Rows(n, 1), Here(n, 1, 0), 6, byCount: true, work: work),
        ["a file whose days are all moved"] = (n, work) => ImportPlanner.Plan(Rows(n, 20), Here(n, 20, -9), 6, byCount: true, work: work),
        ["a file with more than is here"] = (n, work) => ImportPlanner.Plan(Rows(n, 20), Here(n / 2, 20, 3), 14, byCount: true, work: work),
        ["a file that was answered for"] = (n, work) => ImportPlanner.Plan([.. Rows(n, 1).Select(r => r with { Description = "Coffee" })],
            [.. Here(n, 1, 90), .. Here(n, 1, 90).Select(e => e with { Date = Day, MatchText = "COFFEE", IsAnswer = true })], 3, work: work),
        ["a file that a balance separates"] = Separates,
        ["one import's repeats, of which there are none"] = (n, work) => Repeats(n, 0, work),
        ["one import's repeats of another"] = (n, work) => Repeats(n, n, work),
        ["what is clear among equal amounts"] = (n, work) => TransferMatcher.Sides([.. Sides(n, 1).Select(s => new Candidate(s.Id, s.AccountId, s.Date, s.AmountCents))], 3, work),
        ["transfers of equal amounts, all linked"] = (n, work) => Assert.Equal(n, Linked(Sides(n, 1), work)),
        ["transfers of equal amounts on many days"] = (n, work) => Assert.Equal(n, Linked(Sides(n, 30), work)),
        ["transfers with other words on each"] = (n, work) => Assert.Equal(0, Linked([.. Sides(n, 1).Select((s, i) => s.AmountCents > 0 ? s with { Words = $"SHOP {i}" } : s)], work)),
        ["what went straight through"] = (n, work) => Through(n, work),
    };

    [Theory]
    [MemberData(nameof(Works))]
    public void Four_times_the_rows_are_about_four_times_the_looks(string what)
    {
        var (quarter, whole) = (Looks(what, Quarter), Looks(what, Whole));

        // Rows that are alike can be one look together, however many they are.
        Assert.True(quarter > 0, "Nothing was counted.");
        Assert.True(whole <= quarter * 5, $"{quarter} looks became {whole}.");
        Assert.True(whole <= Whole * 200L, $"{whole} looks.");
    }

    [Theory]
    [MemberData(nameof(Works))]
    public void It_stops_once_nobody_waits_for_it(string what)
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        var work = new LongWork(stop.Token);

        Assert.Throws<OperationCanceledException>(() => All[what](Quarter, work));
        Assert.Equal(1, work.Steps);
    }

    /// <summary>One read of a description used to take as long as the square of its length. A second is a thousand times what this takes, and much less than the minutes that it took.</summary>
    [Theory]
    [InlineData('X')]
    [InlineData('*')]
    [InlineData('.')]
    [InlineData('#')]
    public void A_long_row_of_marks_is_read_once(char mark)
    {
        var text = "ROW 7 " + new string(mark, 200_000);
        var timer = Stopwatch.StartNew();

        Assert.Equal(text, new TransferWords([(Pay, false, text, 1)]).Of(Pay, false, text));

        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(20), $"{timer.Elapsed}");
    }

    [Fact]
    public void Reading_descriptions_stops_once_nobody_waits_for_it() =>
        Assert.Throws<OperationCanceledException>(() => new TransferWords([(Pay, false, "TO 7", 1)], new(true)));

    private static long Looks(string what, int rows)
    {
        var work = new LongWork(TestContext.Current.CancellationToken);
        All[what](rows, work);
        return work.Steps;
    }

    private static List<ParsedRow> Rows(int count, int days) => [.. Enumerable.Range(0, count).Select(i => new ParsedRow(i + 1, Day.AddDays(i % days), -100, $"Row {i}", null))];

    private static List<ExistingRow> Here(int count, int days, int moved) =>
        [.. Enumerable.Range(0, count).Select(i => new ExistingRow(new Guid(i, 0, 0, new byte[8]), Day.AddDays(i % days + moved), -100, i % 2 == 0 && moved != 0 ? $"ROW {i}" : $"OTHER {i}", null, 1))];

    private static void Separates(int count, LongWork work)
    {
        // Half of a day is here, and by the balance the file has all of it again.
        var rows = Rows(count, 1);
        ExistingRow[] here = [.. Here(count / 2, 1, 0).Select((e, i) => e with { MatchText = $"ROW {i}" })];
        var file = new ParsedFile(rows, [], 100_00 - 100L * count, 100_00) { Settles = true };
        var plan = ImportPlanner.Plan(rows, here, 3);

        var separate = ImportPlanner.Separate(file, plan, here, (Day.AddDays(-9), 0), 100_00, work);

        Assert.Equal(count / 2, separate.Count(p => p.State == RowState.PossibleDuplicate));
    }

    private static void Repeats(int count, int others, LongWork work)
    {
        var (import, other) = (Guid.NewGuid(), Guid.NewGuid());
        var all = Enumerable.Range(0, count + others).Select(i => new HeldRow(new Guid(i, 0, 0, new byte[8]), Pay, i < count ? import : other, Day, -100, false, false, false, false, false)).ToList();

        var found = Lookalikes.Find(all.Take(count), new Dictionary<long, List<HeldRow>> { [-100] = [.. all.OrderBy(r => r.Id)] }, import, 3, work);

        Assert.Equal(others, found.Count);
    }

    private static List<TransferSide> Sides(int count, int days) =>
    [
        .. Enumerable.Range(0, count).Select(i => new TransferSide(new Guid(i, 1, 0, new byte[8]), Pay, Day.AddDays(i % days), -100, "TO SAVER")),
        .. Enumerable.Range(0, count).Select(i => new TransferSide(new Guid(i, 2, 0, new byte[8]), Saver, Day.AddDays(i % days), 100, "DEPOSIT")),
    ];

    private static int Linked(List<TransferSide> sides, LongWork work)
    {
        var routes = new TransferRoutes();
        routes.Confirmed(Pay, false, "TO SAVER", Saver, 3, Day);
        return RouteMatcher.Pair(sides, routes, 3, work).Pairs.Count;
    }

    private static void Through(int count, LongWork work)
    {
        var rows = Sides(count, 1).Select(s => new ThroughRow(s.Id, Pay, s.Date, s.AmountCents, "Transfer Lifeline")).ToList();
        Assert.Empty(StraightThroughMatcher.Find(rows, new([]), 3, new Dictionary<Guid, DateOnly> { [Pay] = Day }, onlyCertain: true, work));
    }
}
