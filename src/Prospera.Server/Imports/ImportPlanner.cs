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

/// <summary>A transaction in the account already.</summary>
public sealed record ExistingRow(Guid Id, DateOnly Date, long AmountCents, string MatchText, string? BankId, int Occurrence);

/// <summary>
/// A row, what importing would do with it, and the occurrence it has or would be saved with. <paramref name="SimilarTo"/> is
/// the transaction a possible duplicate may repeat. <paramref name="RepeatsInFile"/> says that a row already imported is one
/// the file itself has twice. The row has no bank id when its id can't be relied on.
/// </summary>
public sealed record PlannedRow(ParsedRow Row, RowState State, int Occurrence, Guid? SimilarTo, bool RepeatsInFile = false);

/// <summary>Tells a file's new rows from those already in the account.</summary>
public static class ImportPlanner
{
    public const int SimilarDays = 3;

    /// <summary>
    /// Plans the rows, in their order. A bank id decides by itself, and a row that repeats one exactly is passed over. Without
    /// one, identical rows are counted: when the file has three and the account two, one is new. Some banks give one id to
    /// different transactions: those rows are planned, and saved, as if they had none, so that none is lost.
    /// </summary>
    public static IReadOnlyList<PlannedRow> Plan(IReadOnlyList<ParsedRow> rows, IReadOnlyList<ExistingRow> existing)
    {
        var byBankId = existing.Where(e => e.BankId is not null).ToDictionary(e => e.BankId!, StringComparer.Ordinal);
        var identical = existing.Where(e => e.BankId is null).GroupBy(e => (e.Date, e.AmountCents, e.MatchText))
            .ToDictionary(g => g.Key, g => new Identical([.. g.OrderBy(e => e.Occurrence)]));
        var unreliable = rows.Where(r => r.BankId is not null).GroupBy(r => r.BankId!, StringComparer.Ordinal)
            .Where(g => g.Select(Key).Distinct().Skip(1).Any()).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<(string BankId, (DateOnly, long, string) Content)>();
        var matched = new HashSet<Guid>();

        var plan = new PlannedRow[rows.Count];
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.BankId is not null)
            {
                var here = byBankId.GetValueOrDefault(row.BankId);
                var isUnreliable = unreliable.Contains(row.BankId);
                // One that was saved under such an id, from a file that had it once, is still found by it.
                if (isUnreliable && here is not null && (here.Date, here.AmountCents, here.MatchText) != Key(row)) here = null;
                if (here is not null) matched.Add(here.Id);
                var repeats = !seen.Add((row.BankId, Key(row)));
                if (repeats || here is not null || !isUnreliable)
                {
                    plan[i] = new(row, repeats || here is not null ? RowState.AlreadyImported : RowState.New, 1, null, repeats);
                    continue;
                }

                row = row with { BankId = null };
            }

            var key = Key(row);
            if (!identical.TryGetValue(key, out var same)) identical[key] = same = new([]);
            if (same.TakeExisting() is { } match)
            {
                matched.Add(match.Id);
                plan[i] = new(row, RowState.AlreadyImported, match.Occurrence, null);
            }
            else
            {
                plan[i] = new(row, RowState.New, same.NextFree(), null);
            }
        }

        MarkSimilar(plan, existing.Where(e => !matched.Contains(e.Id)));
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

    /// <summary>The transactions in the account identical to some rows, in order, and the occurrence numbers in use.</summary>
    private sealed class Identical(IReadOnlyList<ExistingRow> existing)
    {
        private int taken;
        private int last = existing.Count == 0 ? 0 : existing[^1].Occurrence;

        public ExistingRow? TakeExisting() => taken < existing.Count ? existing[taken++] : null;

        public int NextFree() => ++last;
    }
}
