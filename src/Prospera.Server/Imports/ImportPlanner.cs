using Prospera.Server.Imports.Parsing;
using Prospera.Server.Transactions;

namespace Prospera.Server.Imports;

/// <summary>What importing would do with a row.</summary>
public enum RowState
{
    New,
    AlreadyImported,
    /// <summary>New, but an existing transaction that no row in the file accounts for looks the same.</summary>
    PossibleDuplicate,
}

/// <summary>
/// A transaction in the account already. With <paramref name="IsAnswer"/>, it is how a file once wrote that transaction, which
/// someone said was the same one: the id is the transaction's, the rest is the file's.
/// </summary>
public sealed record ExistingRow(Guid Id, DateOnly Date, long AmountCents, string MatchText, string? BankId, int Occurrence, bool IsAnswer = false);

/// <summary>
/// A row, what importing would do with it, and the occurrence it has or would be saved with. <paramref name="SimilarTo"/> is
/// the transaction a possible duplicate may repeat. <paramref name="RepeatsInFile"/> says that a row already imported is one
/// the file itself has twice. The row has no bank id when its id can't be relied on. <paramref name="Recognised"/> is the
/// transaction a row already imported is, and <paramref name="GivesId"/> says that it has no bank id yet and can take the row's.
/// </summary>
public sealed record PlannedRow(
    ParsedRow Row, RowState State, int Occurrence, Guid? SimilarTo, bool RepeatsInFile = false, Guid? Recognised = null, bool GivesId = false);

/// <summary>Tells a file's new rows from those already in the account.</summary>
public static class ImportPlanner
{
    public const int SimilarDays = 3;

    /// <summary>
    /// Plans the rows, in their order. A bank id decides by itself, and a row that repeats one exactly is passed over. Otherwise
    /// identical rows are counted: when the file has three and the account two, one is new. A row with an id is only counted
    /// against transactions saved without one, since another id means another transaction; a row without one is counted against
    /// those too whose id the file doesn't have. Some banks give one id to different transactions: those rows are planned, and
    /// saved, as if they had none, so that none is lost. Each transaction accounts for one row at most.
    /// </summary>
    public static IReadOnlyList<PlannedRow> Plan(IReadOnlyList<ParsedRow> rows, IReadOnlyList<ExistingRow> existing)
    {
        var byBankId = new Dictionary<string, ExistingRow>(StringComparer.Ordinal);
        foreach (var e in existing.Where(e => e.BankId is not null).OrderBy(e => e.IsAnswer)) byBankId.TryAdd(e.BankId!, e);
        var unreliable = rows.Where(r => r.BankId is not null).GroupBy(r => r.BankId!, StringComparer.Ordinal)
            .Where(g => g.Select(Key).Distinct().Skip(1).Any()).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<(string BankId, (DateOnly, long, string) Content)>();
        var matched = new HashSet<Guid>();

        var plan = new PlannedRow[rows.Count];
        var rest = new List<(int Index, ParsedRow Row)>(rows.Count);
        // Every id first, so that nothing found by its id is also counted as some other row.
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.BankId is not null)
            {
                var here = byBankId.GetValueOrDefault(row.BankId);
                var isUnreliable = unreliable.Contains(row.BankId);
                // One that was saved under such an id, from a file that had it once, is still found by it.
                if (isUnreliable && here is not null && (here.Date, here.AmountCents, here.MatchText) != Key(row)) here = null;
                var repeats = !seen.Add((row.BankId, Key(row)));
                if (repeats || here is not null)
                {
                    if (here is not null) matched.Add(here.Id);
                    plan[i] = new(row, RowState.AlreadyImported, 1, null, repeats, Recognised: here?.Id);
                    continue;
                }

                if (isUnreliable) row = row with { BankId = null };
            }

            rest.Add((i, row));
        }

        // Then by what they say: saved without an id first, then with one the file lacks, then as some file once wrote them.
        var fileIds = rows.Select(r => r.BankId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var identical = existing.GroupBy(e => (e.Date, e.AmountCents, e.MatchText))
            .ToDictionary(g => g.Key, g => new Identical(g));
        foreach (var (i, row) in rest)
        {
            var key = Key(row);
            if (!identical.TryGetValue(key, out var same)) identical[key] = same = new([]);
            if (same.TakeExisting(row.BankId is not null, fileIds, matched) is { } match)
            {
                matched.Add(match.Id);
                plan[i] = new(row, RowState.AlreadyImported, match.Occurrence, null,
                    Recognised: match.Id, GivesId: row.BankId is not null && match is { BankId: null, IsAnswer: false });
            }
            else
            {
                plan[i] = new(row, RowState.New, row.BankId is null ? same.NextFree() : 1, null);
            }
        }

        MarkSimilar(plan, existing.Where(e => !e.IsAnswer && !matched.Contains(e.Id)));
        return plan;
    }

    /// <summary>
    /// The chosen rows of a plan, none of them already imported. Identical rows are numbered again without the gaps that the
    /// ones not chosen would leave, so a later import counts them right.
    /// </summary>
    public static IReadOnlyList<PlannedRow> Choose(IReadOnlyList<PlannedRow> plan, Func<PlannedRow, bool> isChosen)
    {
        var numbers = plan.Where(p => p.State != RowState.AlreadyImported && p.Row.BankId is null).GroupBy(p => Key(p.Row))
            .ToDictionary(g => g.Key, g => new Queue<int>(g.Select(p => p.Occurrence)));
        return [.. plan.Where(isChosen).Select(p => p.Row.BankId is null ? p with { Occurrence = numbers[Key(p.Row)].Dequeue() } : p)];
    }

    private static (DateOnly Date, long AmountCents, string MatchText) Key(ParsedRow row) => (row.Date, row.AmountCents, MatchText.From(row.Description));

    /// <summary>Pairs new rows with transactions the file doesn't account for: the nearest dates first, and each only once.</summary>
    private static void MarkSimilar(PlannedRow[] plan, IEnumerable<ExistingRow> unmatched)
    {
        var free = unmatched.GroupBy(e => (e.AmountCents, e.Date)).ToDictionary(g => g.Key, g => new Queue<Guid>(g.Select(e => e.Id)));
        foreach (var offset in Enumerable.Range(0, SimilarDays + 1).SelectMany(d => d == 0 ? [0] : new[] { -d, d }))
        {
            if (free.Count == 0) return;
            for (var i = 0; i < plan.Length; i++)
            {
                if (plan[i].State == RowState.New && free.TryGetValue((plan[i].Row.AmountCents, plan[i].Row.Date.AddDays(offset)), out var similar)
                    && similar.TryDequeue(out var id))
                {
                    plan[i] = plan[i] with { State = RowState.PossibleDuplicate, SimilarTo = id };
                }
            }
        }
    }

    /// <summary>The transactions identical to some rows, and the occurrence numbers in use among those without a bank id.</summary>
    private sealed class Identical(IEnumerable<ExistingRow> existing)
    {
        private readonly Queue<ExistingRow> plain = new(existing.Where(e => e is { IsAnswer: false, BankId: null }).OrderBy(e => e.Occurrence));
        private readonly Queue<ExistingRow> withId = new(existing.Where(e => e is { IsAnswer: false, BankId: not null }));
        private readonly Queue<ExistingRow> answers = new(existing.Where(e => e.IsAnswer));
        private int last = existing.Where(e => e is { IsAnswer: false, BankId: null }).Select(e => e.Occurrence).DefaultIfEmpty().Max();

        /// <summary>The next one no row has taken. A row with a bank id takes none that has one of its own.</summary>
        public ExistingRow? TakeExisting(bool rowHasId, HashSet<string> fileIds, HashSet<Guid> matched)
        {
            while (plain.TryDequeue(out var e))
            {
                if (!matched.Contains(e.Id)) return e;
            }

            while (!rowHasId && withId.TryDequeue(out var e))
            {
                if (!matched.Contains(e.Id) && !fileIds.Contains(e.BankId!)) return e;
            }

            while (answers.TryDequeue(out var e))
            {
                // With an id of its own, an answer is for that id only.
                if (!matched.Contains(e.Id) && (!rowHasId || e.BankId is null)) return e;
            }

            return null;
        }

        public int NextFree() => ++last;
    }
}
