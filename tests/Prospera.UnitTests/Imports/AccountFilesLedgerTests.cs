using System.Collections.Concurrent;
using System.Globalization;
using Prospera.Contracts.V1;
using Prospera.Server.Imports;
using Prospera.Server.Imports.Parsing;

namespace Prospera.UnitTests.Imports;

/// <summary>
/// Files cut at random from invented ledgers: whole, a single row, or without balances, overlapping or with something missing between them, with several
/// rows a day and accounts that go back to $0. The ledger says what is right, never the plan's own sums. A plan may ask, wait or say that something is
/// missing, but never be wrong without a word. PROSPERA_LEDGERS runs another number of them.
/// </summary>
public class AccountFilesLedgerTests(ITestOutputHelper output)
{
    private enum Into { New, EmptyBefore, EmptyAfter, Given }

    /// <param name="Balances">Before each row, and after the last.</param>
    private sealed record Ledger(IReadOnlyList<ParsedRow> Rows, IReadOnlyList<long> Balances, bool IsDatedBefore = false);

    /// <param name="From">The place of its first row in the ledger.</param>
    /// <param name="To">The place after its last.</param>
    private sealed record Cut(int From, int To, bool HasBalance, bool IsTurned);

    private static Ledger Invent(Random random, bool returnsToZero, bool sharesDays, bool isDatedBefore)
    {
        var (day, balance) = (new DateOnly(2026, 9, 1), returnsToZero ? 0 : random.Next(-2000, 2000) * 100L);
        var (rows, balances) = (new List<ParsedRow>(), new List<long> { balance });
        for (var i = 0; i < random.Next(8, 20) || i < 8; i++)
        {
            day = day.AddDays(random.Next(sharesDays ? 0 : 1, 6));
            var cents = (random.Next(3) > 0 ? -1 : 1) * ((random.Next(1, 400) * 100L) + i);
            if (returnsToZero && balance != 0 && random.Next(6) == 0) cents = -balance;
            // In the order the bank processed them; a card's purchases can have the day they were made on.
            rows.Add(new(i + 1, isDatedBefore && random.Next(3) == 0 ? day.AddDays(-random.Next(1, 4)) : day, cents, $"R{i}", null));
            balances.Add(balance += cents);
        }

        return new(rows, balances, isDatedBefore);
    }

    private static List<Cut> CutUp(Random random, int length, bool joinsUp)
    {
        var (cuts, count, at) = (new List<Cut>(), random.Next(2, 6), 0);
        for (var i = 0; i < count && at < length; i++)
        {
            if (joinsUp)
            {
                var end = i == count - 1 ? length : random.Next(at + 1, length + 1);
                Add(random.Next(2) == 0 ? Math.Max(0, at - random.Next(4)) : at, end);
                at = end;
            }
            else
            {
                var from = random.Next(length);
                Add(from, random.Next(from + 1, Math.Min(length, from + 6) + 1));
            }
        }

        return cuts;

        void Add(int from, int to) => cuts.Add(new(from, to, random.Next(6) > 0, random.Next(2) == 0));
    }

    private static ParsedFile File(Ledger ledger, Cut cut)
    {
        ParsedRow[] rows = [.. ledger.Rows.Take(cut.From..cut.To).Select((r, i) => r with { Line = i + 1 })];
        var (before, after) = (ledger.Balances[cut.From], ledger.Balances[cut.To]);
        // As the parser has it: one that ends where it began doesn't say where that was, and one row alone may be the other way round.
        if (!cut.HasBalance || (rows.Length > 1 && before == after)) return new(rows, [], null, null);
        return rows.Length > 1 ? new(rows, [], after, before) : new ParsedFile(rows, [], cut.IsTurned ? -after : after, cut.IsTurned ? -after - rows[0].AmountCents : before) { Settles = false };
    }

    /// <summary>What came of one ledger's files in one account; an outcome that begins with "WRONG" is one that nothing says.</summary>
    private static string Judge(Ledger ledger, IReadOnlyList<Cut> cuts, Into into)
    {
        var opening = ledger.Balances[0];
        var account = into switch
        {
            Into.New => null,
            Into.EmptyBefore => new AccountNow(new(2026, 8, 1), 0, true),
            Into.EmptyAfter => new AccountNow(new(2026, 12, 31), 0, true),
            _ => new AccountNow(ledger.Rows.Min(r => r.Date), opening, false),
        };
        if (into == Into.Given && opening == 0) return "not run";
        var files = cuts.Select(c => (Cut: c, File: new FileToPlan(Guid.NewGuid(), File(ledger, c), [], into == Into.Given ? opening : null, LatestCents: account?.OpeningCents))).ToList();
        var plan = new AccountFiles(account);
        foreach (var id in AccountFiles.Order(account, files.Select(f => (f.File.Id, (DateOnly?)f.File.File!.Rows.Min(r => r.Date), (DateOnly?)f.File.File!.Rows.Max(r => r.Date))))) plan.Add(files.Single(f => f.File.Id == id).File);
        plan.Finish();

        var kept = files.Where(f => plan.Files.Single(p => p.Id == f.File.Id).Hold == ImportHold.Unspecified).Select(f => f.Cut).ToList();
        if (kept.Count == 0) return "all wait";
        var (first, last) = (kept.Min(c => c.From), kept.Max(c => c.To));
        var covered = kept.SelectMany(c => Enumerable.Range(c.From, c.To - c.From)).ToHashSet();
        // Which rows go in is never in doubt here, whatever is said of the balance.
        if (!plan.Rows.Select(r => r.Description).Order(StringComparer.Ordinal).SequenceEqual(covered.Select(i => ledger.Rows[i].Description).Order(StringComparer.Ordinal))) return "WRONG rows";
        if (into == Into.New && !plan.OpeningKnown) return "asks";
        if (plan.BalanceUnsaid) return "says it isn't settled";
        var has = (plan.Opening?.Cents ?? account!.OpeningCents) + plan.Rows.Sum(r => r.AmountCents);
        if (has == ledger.Balances[last]) return covered.Count == last - first ? "right" : "right, with rows missing";
        if (plan.Ending()?.OutBy is not (null or 0)) return "says it is out";
        if (plan.Gaps().Count > 0) return "says days are missing";
        if (into == Into.Given && kept.Count < files.Count) return "says a file waits";
        // An account that goes on from its own opening, with no file that says what the bank has at the end.
        if (into == Into.Given && plan.Ending() is { OutBy: null }) return "says nothing shows whether rows are missing";
        // Only where dates mislead: otherwise the files show it, and saying so would hide a fault.
        if (ledger.IsDatedBefore && plan.GoesByDates) return "says it goes by dates";
        return covered.Count == last - first ? "WRONG with every row there" : "WRONG with rows missing";
    }

    /// <summary>
    /// $0, to $309, to $236, to $0 on one day, in three files. The last two rows and then the first come to $309 as rightly as the first and then those come to $0.
    /// </summary>
    [Fact]
    public void A_day_that_can_be_read_in_two_orders_waits()
    {
        var day = new DateOnly(2026, 9, 2);
        var ledger = new Ledger([new(1, day, 309_00, "R0", null), new(2, day, -73_01, "R1", null), new(3, day, -235_99, "R2", null)], [0, 309_00, 235_99, 0]);
        Cut[] cuts = [new(1, 3, true, false), new(1, 2, true, false), new(0, 1, true, false)];

        foreach (var into in Enum.GetValues<Into>()) Assert.DoesNotContain("WRONG", Judge(ledger, cuts, into), StringComparison.Ordinal);
    }

    [Fact]
    public void No_balance_is_wrong_without_a_word()
    {
        var count = int.TryParse(Environment.GetEnvironmentVariable("PROSPERA_LEDGERS"), CultureInfo.InvariantCulture, out var asked) ? asked : 40_000;
        var (outcomes, examples) = (new ConcurrentDictionary<string, int>(), new ConcurrentDictionary<string, string>());
        Parallel.For(0, count, new() { MaxDegreeOfParallelism = 4 }, seed =>
        {
            var random = new Random(seed);
            var ledger = Invent(random, returnsToZero: seed % 4 >= 2, sharesDays: seed % 3 == 0, isDatedBefore: seed % 5 == 0);
            var cuts = CutUp(random, ledger.Rows.Count, joinsUp: seed % 2 == 0);
            foreach (var into in Enum.GetValues<Into>())
            {
                var outcome = $"{into}: {Judge(ledger, cuts, into)}";
                outcomes.AddOrUpdate(outcome, 1, (_, n) => n + 1);
                if (outcome.Contains("WRONG", StringComparison.Ordinal))
                {
                    examples.TryAdd(outcome, $"{outcome}, seed {seed}: opens {ledger.Balances[0]}; {string.Join(' ', ledger.Rows.Select((r, i) => $"{i}:{r.Date:MMdd}:{r.AmountCents}>{ledger.Balances[i + 1]}"))}; files {string.Join(' ', cuts)}");
                }
            }
        });

        foreach (var (outcome, times) in outcomes.OrderBy(o => o.Key, StringComparer.Ordinal)) output.WriteLine($"{outcome,-70} {times}");
        Assert.True(examples.IsEmpty, string.Join("\n\n", examples.Values));
        // It isn't by asking about everything.
        Assert.True(outcomes["New: right"] > count * 7 / 10, "Too few come out by themselves.");
    }
}
