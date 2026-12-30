using Prospera.Server.Imports;
using Prospera.Server.Imports.Parsing;
using Prospera.Server.Transactions;

namespace Prospera.UnitTests.OldWays;

/// <summary>How a file was planned while it compared everything with everything. It is here only to hold the way that replaced it against: both must say the same.</summary>
internal static class OldPlanner
{
    public static IReadOnlyList<PlannedRow> Plan(
        IReadOnlyList<ParsedRow> rows, IReadOnlyList<ExistingRow> existing, int similarDays, IReadOnlySet<int>? insisted = null, bool byCount = false)
    {
        var byBankId = new Dictionary<string, ExistingRow>(StringComparer.Ordinal);
        foreach (var e in existing.Where(e => !e.IsAnswer && e.BankId is not null)) byBankId.TryAdd(e.BankId!, e);
        var unreliable = rows.Where(r => r.BankId is not null).GroupBy(r => r.BankId!, StringComparer.Ordinal)
            .Where(g => g.Select(Key).Distinct().Skip(1).Any()).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        var restarted = Restarted(rows, byBankId, unreliable);
        // What each id pointed at that the row couldn't be.
        var elsewhere = new Dictionary<int, ExistingRow>();
        if (restarted)
        {
            for (var i = 0; i < rows.Count; i++)
            {
                if (rows[i].BankId is { } id && !unreliable.Contains(id) && byBankId.TryGetValue(id, out var here) && SamePurchase(here, rows[i]))
                {
                    elsewhere[i] = here;
                }
            }

            rows = [.. rows.Select(r => r with { BankId = null })];
        }

        var seen = new HashSet<(string BankId, (DateOnly, long, string) Content)>();
        var matched = new HashSet<Guid>();

        var plan = new PlannedRow?[rows.Count];
        var rest = new List<(int Index, ParsedRow Row, string? Id)>(rows.Count);
        // Every id first, so that nothing found by its id is also counted as some other row.
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var id = row.BankId;
            if (id is not null)
            {
                var here = byBankId.GetValueOrDefault(id);
                var isUnreliable = unreliable.Contains(id);
                // One that was saved under such an id, from a file that had it once, is still found by it.
                if (here is not null && (isUnreliable ? (here.Date, here.AmountCents, here.MatchText) != Key(row) : !SameTransaction(here, row)))
                {
                    // The id is taken by something else, so this one can't be saved under it.
                    if (!unreliable.Contains(id)) elsewhere[i] = here;
                    (here, isUnreliable) = (null, true);
                }

                var repeats = !seen.Add((id, Key(row)));
                if (repeats || here is not null)
                {
                    if (here is not null) matched.Add(here.Id);
                    plan[i] = new(row, RowState.AlreadyImported, 1, null, repeats, Recognised: here?.Id);
                    continue;
                }

                if (isUnreliable) row = row with { BankId = null };
            }

            rest.Add((i, row, id));
        }

        // Then by what they say: saved without an id first, then with one the file lacks.
        var fileIds = rows.Select(r => r.BankId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var identical = existing.Where(e => !e.IsAnswer).GroupBy(e => (e.Date, e.AmountCents, e.MatchText))
            .ToDictionary(g => g.Key, g => new Identical(g));
        foreach (var (i, row, _) in rest)
        {
            if (identical.GetValueOrDefault(Key(row))?.TakeExisting(row.BankId is not null, fileIds, matched) is { } match)
            {
                matched.Add(match.Id);
                plan[i] = new(row, RowState.AlreadyImported, match.Occurrence, null, Recognised: match.Id, GivesId: row.BankId is not null && match.BankId is null);
            }
        }

        // Then as someone once said, for what no row is itself.
        var answersById = existing.Where(e => e.IsAnswer && e.BankId is not null).ToLookup(e => e.BankId!, StringComparer.Ordinal);
        var answersBySaying = existing.Where(e => e.IsAnswer).ToLookup(e => (e.Date, e.AmountCents, e.MatchText));
        foreach (var (i, row, id) in rest)
        {
            if (plan[i] is not null || insisted?.Contains(row.Line) == true) continue;
            var answer = (id is null ? null : answersById[id].FirstOrDefault(e => !matched.Contains(e.Id) && SameTransaction(e, row)))
                // With an id of its own, an answer is for that id only.
                ?? answersBySaying[Key(row)].FirstOrDefault(e => !matched.Contains(e.Id) && (row.BankId is null || e.BankId is null));
            if (answer is null) continue;
            matched.Add(answer.Id);
            plan[i] = new(row, RowState.AlreadyImported, 1, null, Recognised: answer.Id, Answered: true);
        }

        foreach (var (i, row, _) in rest)
        {
            if (plan[i] is not null) continue;
            var key = Key(row);
            if (!identical.TryGetValue(key, out var same)) identical[key] = same = new([]);
            var occurrence = row.BankId is null ? same.NextFree() : 1;
            plan[i] = elsewhere.TryGetValue(i, out var pointed) && matched.Add(pointed.Id)
                ? new(row, RowState.PossibleDuplicate, occurrence, pointed.Id, SameBankId: true)
                : new(row, RowState.New, occurrence, null);
        }

        var planned = plan.Select(p => p!).ToArray();
        MarkSimilar(planned, existing.Where(e => !e.IsAnswer && !matched.Contains(e.Id)), similarDays);
        if (byCount) MarkByCount(planned, rest.Select(r => r.Index).Where(i => !planned[i].Answered && !planned[i].SameBankId), existing, matched, similarDays);
        return planned;
    }

    private static bool Restarted(IReadOnlyList<ParsedRow> rows, Dictionary<string, ExistingRow> byBankId, HashSet<string> unreliable)
    {
        var ids = rows.Where(r => r.BankId is not null && !unreliable.Contains(r.BankId)).DistinctBy(r => r.BankId).ToList();
        var elsewhere = ids.Count(r => byBankId.TryGetValue(r.BankId!, out var here) && !SameTransaction(here, r));
        return elsewhere >= ImportPlanner.RestartedIds && elsewhere * 2 > ids.Count;
    }
    private static bool SamePurchase(ExistingRow here, ParsedRow row)
    {
        var (was, now) = (WithoutPending(here.MatchText), WithoutPending(MatchText.From(row.Description)));
        return Math.Sign(here.AmountCents) == Math.Sign(row.AmountCents) && Math.Abs(here.Date.DayNumber - row.Date.DayNumber) <= ImportPlanner.PostedDays
            && (was == now || (was.Length > 0 && now.Length > 0 && (was.StartsWith(now, StringComparison.Ordinal) || now.StartsWith(was, StringComparison.Ordinal))));

        // Banks mark a row so until it is posted.
        static string WithoutPending(string text) => text.StartsWith("PENDING ", StringComparison.Ordinal) ? text["PENDING ".Length..] : text;
    }

    private static bool SameTransaction(ExistingRow here, ParsedRow row) =>
        here.AmountCents == row.AmountCents && Math.Abs(here.Date.DayNumber - row.Date.DayNumber) <= ImportPlanner.SameIdDays;
    public static IReadOnlyList<PlannedRow> Separate(
        ParsedFile file, IReadOnlyList<PlannedRow> plan, IReadOnlyList<ExistingRow> existing, (DateOnly Date, long Cents) opening, long? balance)
    {
        var same = plan.Where(p => p.State == RowState.AlreadyImported).ToList();
        if (same.Count == 0 || balance is not { } now || file.ClosingBalanceCents is not { } closing || file.Rows.Any(r => r.BankId is not null)) return plan;

        var day = file.Rows.Min(r => r.Date);
        // Of an account that is here only the days around the file's are read, and its last transaction.
        var here = existing.Where(e => !e.IsAnswer && e.Date >= day.AddDays(-ImportPlanner.AroundDays)).ToList();
        var withoutId = here.Where(e => e.BankId is null).Select(e => e.Id).ToHashSet();
        if (opening.Date > day || here.Exists(e => e.Date > day)) return plan;
        if (same.Exists(p => p.RepeatsInFile || p.Answered || p.Row.Date != day || !withoutId.Contains(p.Recognised!.Value))) return plan;
        var said = existing.Where(e => e.IsAnswer).Select(e => (e.Date, e.AmountCents, e.MatchText)).ToHashSet();
        if (same.Exists(p => said.Contains(Key(p.Row)))) return plan;

        // One row's balance may be the other way round, which is enough to doubt it by and not to prove anything.
        long[] closings = file.Settles ? [closing] : [closing, -closing];
        var sum = plan.Where(p => p.State == RowState.New).Sum(p => p.Row.AmountCents);
        var similar = plan.Where(p => p.State == RowState.PossibleDuplicate).Sum(p => p.Row.AmountCents);
        if (closings.Any(c => c - now - sum == 0 || c - now - sum == similar || (opening.Date == day && c == opening.Cents))) return plan;
        if (closing != now + file.Rows.Sum(r => r.AmountCents) || AnyCancelOut(here.Select(e => e.AmountCents).Concat(file.Rows.Where(r => r.Date == day).Select(r => r.AmountCents)))) return plan;

        var numbers = new Dictionary<(DateOnly, long, string), int>();
        return [.. plan.Select(p => p.State != RowState.AlreadyImported ? p
            : p with { State = RowState.PossibleDuplicate, Occurrence = NextFree(Key(p.Row)), SimilarTo = p.Recognised, Recognised = null })];

        int NextFree((DateOnly, long, string) key) => numbers[key] = 1 + (numbers.TryGetValue(key, out var number) ? number
            : here.Where(e => (e.Date, e.AmountCents, e.MatchText) == key).Select(e => e.Occurrence).Concat(plan.Where(p => Key(p.Row) == key).Select(p => p.Occurrence)).Max());
    }
    private static bool AnyCancelOut(IEnumerable<long> amounts)
    {
        const int most = 100_000;
        var sums = new HashSet<long>();
        // Money in first: once only money out is left, a sum below nothing never comes back to it.
        foreach (var cents in amounts.Where(a => a != 0).OrderDescending())
        {
            var next = sums.Select(s => s + cents).Append(cents).Where(s => s >= 0).ToList();
            if (next.Contains(0)) return true;
            sums.UnionWith(next);
            if (sums.Count > most) return true;
        }

        return false;
    }
    private static (DateOnly Date, long AmountCents, string MatchText) Key(ParsedRow row) => (row.Date, row.AmountCents, MatchText.From(row.Description));
    private static void MarkSimilar(PlannedRow[] plan, IEnumerable<ExistingRow> unmatched, int similarDays)
    {
        var free = unmatched.GroupBy(e => (e.AmountCents, e.Date)).ToDictionary(g => g.Key, g => new Queue<Guid>(g.Select(e => e.Id)));
        foreach (var offset in Enumerable.Range(0, similarDays + 1).SelectMany(d => d == 0 ? [0] : new[] { -d, d }))
        {
            if (free.Count == 0) return;
            for (var i = 0; i < plan.Length; i++)
            {
                if (plan[i].State == RowState.New && free.TryGetValue((plan[i].Row.AmountCents, plan[i].Row.Date.AddDays(offset)), out var similar)
                    && similar.TryDequeue(out var id))
                {
                    plan[i] = plan[i] with { State = RowState.PossibleDuplicate, SimilarTo = id, IsFar = Math.Abs(offset) > ImportPlanner.AroundDays };
                }
            }
        }
    }
    private static void MarkByCount(PlannedRow[] plan, IEnumerable<int> rows, IReadOnlyList<ExistingRow> existing, HashSet<Guid> matched, int similarDays)
    {
        var mine = rows.Where(i => plan[i].Row.AmountCents != 0).GroupBy(i => plan[i].Row.AmountCents).Where(g => g.Any(i => plan[i].State == RowState.New)).ToList();
        if (mine.Count == 0) return;
        var here = existing.Where(e => !e.IsAnswer).DistinctBy(e => e.Id).ToLookup(e => e.AmountCents);
        foreach (var alike in mine)
        {
            var taken = alike.Where(i => plan[i].State != RowState.New).ToDictionary(i => (plan[i].Recognised ?? plan[i].SimilarTo)!.Value);
            var all = here[alike.Key].Where(e => taken.ContainsKey(e.Id) || !matched.Contains(e.Id)).ToList();
            if (all.Count == taken.Count) continue;
            foreach (var row in alike.Where(i => plan[i].State == RowState.New).ToList())
            {
                // The shortest way from this row to a transaction that nothing accounts for, over rows that could have been paired another way.
                var (from, next) = (new Dictionary<Guid, int>(), new Queue<int>([row]));
                Guid? free = null;
                while (free is null && next.TryDequeue(out var at))
                {
                    foreach (var e in all.Where(e => !from.ContainsKey(e.Id) && CouldBe(e, plan[at].Row)).OrderBy(e => Math.Abs(e.Date.DayNumber - plan[at].Row.Date.DayNumber)))
                    {
                        from[e.Id] = at;
                        if (taken.TryGetValue(e.Id, out var other)) next.Enqueue(other);
                        else
                        {
                            free = e.Id;
                            break;
                        }
                    }
                }

                for (var to = free; to is { } id;)
                {
                    var at = from[id];
                    var before = plan[at].Recognised ?? plan[at].SimilarTo;
                    var isFar = Math.Abs(all.Find(e => e.Id == id)!.Date.DayNumber - plan[at].Row.Date.DayNumber) > ImportPlanner.AroundDays;
                    plan[at] = plan[at].State == RowState.AlreadyImported ? plan[at] with { Recognised = id } : plan[at] with { State = RowState.PossibleDuplicate, SimilarTo = id, IsFar = isFar };
                    taken[id] = at;
                    to = before;
                }
            }
        }

        // The bank gave each of two with an id its own.
        bool CouldBe(ExistingRow e, ParsedRow row) => Math.Abs(e.Date.DayNumber - row.Date.DayNumber) <= similarDays && (row.BankId is null || e.BankId is null);
    }
    private sealed class Identical(IEnumerable<ExistingRow> existing)
    {
        private readonly Queue<ExistingRow> plain = new(existing.Where(e => e.BankId is null).OrderBy(e => e.Occurrence));
        private readonly Queue<ExistingRow> withId = new(existing.Where(e => e.BankId is not null));
        private int last = existing.Where(e => e.BankId is null).Select(e => e.Occurrence).DefaultIfEmpty().Max();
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

            return null;
        }

        public int NextFree() => ++last;
    }
}
