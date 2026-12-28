using System.Collections.Concurrent;
using System.Globalization;
using Prospera.Contracts.V1;
using Prospera.Server;
using Prospera.Server.Imports;
using Prospera.Server.Imports.Parsing;
using Prospera.Server.Transactions;

namespace Prospera.UnitTests.Imports;

/// <summary>
/// Files cut at random from invented ledgers: whole, a single row, or without balances, overlapping or with something missing between them, with several
/// rows a day and accounts that go back to $0. The ledger says what is right, never the plan's own sums. A plan may ask, wait or say that something is
/// missing, but never be wrong without a word, nor count anything twice, then or when the same files come again. PROSPERA_LEDGERS runs another number of them.
/// </summary>
public class AccountFilesLedgerTests(ITestOutputHelper output)
{
    /// <summary>The balance settled what a possible repeat is, and the page names the row and says so.</summary>
    private const string Told = "and says that the balance settled a repeat";

    private enum Into { New, EmptyBefore, EmptyAfter, Given }

    /// <param name="Balances">Before each row, and after the last.</param>
    private sealed record Ledger(IReadOnlyList<ParsedRow> Rows, IReadOnlyList<long> Balances, bool IsDatedBefore = false);

    /// <param name="From">The place of its first row in the ledger.</param>
    /// <param name="To">The place after its last.</param>
    /// <param name="Moved">A row that the bank gives another day in this file than in the others, and by how many days.</param>
    private sealed record Cut(int From, int To, bool HasBalance, bool IsTurned, (int Row, int Days)? Moved = null);

    private static Ledger Invent(Random random, bool returnsToZero, bool sharesDays, bool isDatedBefore, bool repeats, bool comesBack = false)
    {
        var (day, balance) = (new DateOnly(2026, 9, 1), returnsToZero ? 0 : random.Next(-2000, 2000) * 100L);
        var (rows, balances) = (new List<ParsedRow>(), new List<long> { balance });
        for (var i = 0; i < random.Next(8, 20) || i < 8; i++)
        {
            day = day.AddDays(random.Next(sharesDays ? 0 : 1, 6));
            var cents = (random.Next(3) > 0 ? -1 : 1) * ((random.Next(1, 400) * 100L) + i);
            if (returnsToZero && balance != 0 && random.Next(6) == 0) cents = -balance;
            // Another purchase, by its words, that costs the same as one of the last few.
            if (comesBack && i > 0 && random.Next(3) == 0) cents = rows[^random.Next(1, Math.Min(4, rows.Count + 1))].AmountCents;
            // In the order the bank processed them; a card's purchases can have the day they were made on.
            rows.Add(new(i + 1, isDatedBefore && random.Next(3) == 0 ? day.AddDays(-random.Next(1, 4)) : day, cents, $"R{i}", null));
            balances.Add(balance += cents);
            // The same again on the same day, with nothing that tells the two apart.
            while (repeats && random.Next(3) == 0)
            {
                rows.Add(rows[^1] with { Line = rows.Count + 1 });
                balances.Add(balance += cents);
            }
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
        ParsedRow[] rows = [.. ledger.Rows.Take(cut.From..cut.To).Select((r, i) => r with { Line = i + 1, Date = cut.Moved is { } moved && moved.Row == cut.From + i ? r.Date.AddDays(moved.Days) : r.Date })];
        var (before, after) = (ledger.Balances[cut.From], ledger.Balances[cut.To]);
        // As the parser has it: one that ends where it began doesn't say where that was, and one row alone may be the other way round.
        if (!cut.HasBalance || (rows.Length > 1 && before == after)) return new(rows, [], null, null);
        return rows.Length > 1 ? new(rows, [], after, before) : new ParsedFile(rows, [], cut.IsTurned ? -after : after, cut.IsTurned ? -after - rows[0].AmountCents : before) { Settles = false };
    }

    /// <summary>What came of one ledger's files in one account; an outcome that begins with "WRONG" is one that nothing says.</summary>
    private static string Judge(Ledger ledger, IReadOnlyList<Cut> cuts, Into into, int days)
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
        var plan = new AccountFiles(account, days);
        foreach (var id in AccountFiles.Order(account, files.Select(f => (f.File.Id, (DateOnly?)f.File.File!.Rows.Min(r => r.Date), (DateOnly?)f.File.File!.Rows.Max(r => r.Date))))) plan.Add(files.Single(f => f.File.Id == id).File);
        plan.Finish();

        var kept = files.Where(f => plan.Files.Single(p => p.Id == f.File.Id).Hold == ImportHold.Unspecified).Select(f => f.Cut).ToList();
        if (kept.Count == 0) return "all wait";
        var (first, last) = (kept.Min(c => c.From), kept.Max(c => c.To));
        var covered = kept.SelectMany(c => Enumerable.Range(c.From, c.To - c.From)).ToHashSet();
        var due = covered.CountBy(i => ledger.Rows[i].Description).ToDictionary();
        var saved = plan.Rows.CountBy(r => r.Description).ToDictionary();
        // One more of several that are the same is as right as the one a file has: the bank has them all.
        if (saved.Any(s => s.Value > ledger.Rows.Count(r => r.Description == s.Key) || !due.ContainsKey(s.Key)) || due.Keys.Except(saved.Keys).Any()) return plan.Files.Any(f => f.Hold == ImportHold.Unspecified && f.Repeats != ImportRepeats.Unspecified) ? "WRONG rows, " + Told : "WRONG rows";
        // Where files wait or the balance isn't settled, the account can be out by just what a row is. Someone was told of that.
        var isRight = into == Into.New || (plan.Opening?.Cents ?? account!.OpeningCents) + plan.Rows.Sum(r => r.AmountCents) == ledger.Balances[last];
        if (isRight && AddsAgain(ledger, files.ConvertAll(f => f.Cut), plan, account, ledger.Balances[last], days) is { } again) return again;
        // Only one of several that are the same may be left out, and never without a word.
        if (saved.Values.Sum() < covered.Count)
        {
            // It was before the first of the others, which open with it paid.
            if (plan.OpeningKnown && plan.Opening is { } opens && Enumerable.Range(first, last - first).Any(i => opens.Cents == ledger.Balances[i] && last - i == plan.Rows.Count)) return "right, and opens after one of several";
            // It is the same as one that was there, by all that the files say.
            if (kept.Exists(c => !c.HasBalance)) return "leaves one of several out, and a file has no balance";
            return into == Into.New && !plan.OpeningKnown ? "asks" : plan.BalanceUnsaid ? "says it isn't settled" : kept.Count < files.Count ? "leaves one of several out, and says a file waits"
                : plan.Ending()?.OutBy is not (null or 0) ? "leaves one of several out, and says it is out" : plan.GoesByDates ? "leaves one of several out, and says it goes by dates"
                : plan.Gaps().Count > 0 ? "leaves one of several out, and says days are missing" : plan.Ending() is { OutBy: null } ? "leaves one of several out, and says nothing shows it" : "WRONG with one of several left out";
        }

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

    /// <summary>Each file by itself into the account as the plan leaves it. What is there is never more than the bank has; null when it isn't.</summary>
    private static string? AddsAgain(Ledger ledger, List<Cut> cuts, AccountFiles plan, AccountNow? account, long latest, int days)
    {
        // A new account whose files don't say is given the latest balance by a person.
        var (date, cents) = plan.Opening ?? (account is null ? (plan.Rows.Min(r => r.Date), latest - plan.Rows.Sum(r => r.AmountCents)) : (account.Opened, account.OpeningCents));
        List<ExistingRow> here = [.. plan.Rows.Select((r, i) => new ExistingRow(Guid.NewGuid(), r.Date, r.AmountCents, MatchText.From(r.Description), null, i + 1))];
        foreach (var cut in cuts)
        {
            var file = File(ledger, cut);
            var last = file.Rows.Max(r => r.Date);
            var again = new AccountFiles(new(date, cents, false), days);
            again.Add(new(Guid.NewGuid(), file, here, last < date ? null : cents + plan.Rows.Where(r => r.Date <= last).Sum(r => r.AmountCents), LatestCents: cents + plan.Rows.Sum(r => r.AmountCents)));
            again.Finish();
            if (again.Rows.Concat(plan.Rows).CountBy(r => r.Description).Any(c => c.Value > ledger.Rows.Count(r => r.Description == c.Key))) return again.Files.Any(f => f.Repeats != ImportRepeats.Unspecified) ? "WRONG when a file comes again, " + Told : "WRONG when a file comes again";
        }

        return null;
    }

    /// <summary>
    /// $0, to $309, to $236, to $0 on one day, in three files. The last two rows and then the first come to $309 as rightly as the first and then those come to $0.
    /// </summary>
    [Theory, MemberData(nameof(Days))]
    public void A_day_that_can_be_read_in_two_orders_waits(int days)
    {
        var day = new DateOnly(2026, 9, 2);
        var ledger = new Ledger([new(1, day, 309_00, "R0", null), new(2, day, -73_01, "R1", null), new(3, day, -235_99, "R2", null)], [0, 309_00, 235_99, 0]);
        Cut[] cuts = [new(1, 3, true, false), new(1, 2, true, false), new(0, 1, true, false)];

        foreach (var into in Enum.GetValues<Into>()) Assert.DoesNotContain("WRONG", Judge(ledger, cuts, into, days), StringComparison.Ordinal);
    }

    /// <summary>The least that can be chosen, what is usual, and the most.</summary>
    public static TheoryData<int> Days => [.. new HashSet<int> { ProsperaSettings.DuplicateDays.Least, ProsperaSettings.DuplicateDays.Usually(), ProsperaSettings.DuplicateDays.Most }];

    [Theory, MemberData(nameof(Days))]
    public void No_balance_is_wrong_without_a_word(int days)
    {
        // Those that were wrong once, and then as many as asked for.
        var (outcomes, count) = Run(days, [69_049, 204_787, 245_161, 7_054_758, 7_230_435, 7_483_443, 7_485_003], (random, seed) =>
        {
            var ledger = Invent(random, returnsToZero: seed % 4 >= 2, sharesDays: seed % 3 == 0, isDatedBefore: seed % 5 == 0, repeats: seed % 7 < 3);
            return (ledger, CutUp(random, ledger.Rows.Count, joinsUp: seed % 2 == 0));
        });

        // It isn't by asking about everything.
        Assert.True(outcomes["New: right"] > count * 7 / 10, "Too few come out by themselves.");
    }

    /// <summary>
    /// What the days are for: other purchases that cost the same, and the same one on another day in another file. Neither is dropped nor saved twice without
    /// a word, whatever the days. With three days a balance can already settle such a repeat wrongly, by chance, and the page then says which row and why.
    /// </summary>
    [Theory, MemberData(nameof(Days))]
    [Setting("prospera.duplicate_days")]
    public void The_same_amount_near_by_is_never_dropped_or_saved_twice_without_a_word(int days) => Run(days, [], (random, seed) =>
    {
        var ledger = Invent(random, returnsToZero: false, sharesDays: seed % 3 == 0, isDatedBefore: false, repeats: false, comesBack: seed % 4 != 0);
        var cuts = CutUp(random, ledger.Rows.Count, joinsUp: seed % 2 == 0);
        if (seed % 4 < 2 && random.Next(cuts.Count) is var at) cuts[at] = cuts[at] with { Moved = (random.Next(cuts[at].From, cuts[at].To), random.Next(1, ImportPlanner.AroundDays + 1)) };
        return (ledger, cuts);
    }, maySay: true);

    private (IReadOnlyDictionary<string, int> Outcomes, int Count) Run(int days, int[] once, Func<Random, int, (Ledger Ledger, List<Cut> Cuts)> invent, bool maySay = false)
    {
        var count = int.TryParse(Environment.GetEnvironmentVariable("PROSPERA_LEDGERS"), CultureInfo.InvariantCulture, out var asked) ? asked : 40_000;
        var (outcomes, examples) = (new ConcurrentDictionary<string, int>(), new ConcurrentDictionary<string, string>());
        Parallel.For(0, count + once.Length, new() { MaxDegreeOfParallelism = 4 }, at =>
        {
            var seed = at < count ? at : once[at - count];
            var (ledger, cuts) = invent(new(seed), seed);
            foreach (var into in Enum.GetValues<Into>())
            {
                var outcome = $"{into}: {Judge(ledger, cuts, into, days)}";
                outcomes.AddOrUpdate(outcome, 1, (_, n) => n + 1);
                if (outcome.Contains("WRONG", StringComparison.Ordinal) && !(maySay && outcome.EndsWith(Told, StringComparison.Ordinal)))
                {
                    examples.TryAdd(outcome, $"{outcome}, seed {seed}: opens {ledger.Balances[0]}; {string.Join(' ', ledger.Rows.Select((r, i) => $"{i}:{r.Date:MMdd}:{r.AmountCents}>{ledger.Balances[i + 1]}"))}; files {string.Join(' ', cuts)}");
                }
            }
        });

        foreach (var (outcome, times) in outcomes.OrderBy(o => o.Key, StringComparer.Ordinal)) output.WriteLine($"{outcome,-70} {times}");
        Assert.True(examples.IsEmpty, string.Join("\n\n", examples.Values));
        return (outcomes, count);
    }
}
