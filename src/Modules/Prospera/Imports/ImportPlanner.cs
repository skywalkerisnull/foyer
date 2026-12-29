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
/// <paramref name="Answered"/> says that it is only that transaction because someone left the row out as a repeat of it.
/// <paramref name="SameBankId"/> says that a possible duplicate is one because the bank gave both the same id, and <paramref name="IsFar"/> that it is one only because the household asks about more days than <see cref="ImportPlanner.AroundDays"/>.
/// <paramref name="LeftOutId"/> is the feed's id of the one like it that somebody left out. It then counts as imported although it is no transaction here (<see cref="WasLeftOut"/>), until somebody ticks it.
/// </summary>
public sealed record PlannedRow(
    ParsedRow Row, RowState State, int Occurrence, Guid? SimilarTo, bool RepeatsInFile = false, Guid? Recognised = null, bool GivesId = false, bool Answered = false, bool SameBankId = false,
    bool IsFar = false, string? LeftOutId = null)
{
    public bool WasLeftOut => LeftOutId is not null && State == RowState.AlreadyImported;
}

/// <summary>Tells a file's new rows from those already in the account.</summary>
public static class ImportPlanner
{
    /// <summary>
    /// How far from its date a purchase may have been processed, for what a file's balance says, and for the same one in two files. How far apart two may be
    /// for one to be asked about as a repeat of the other is <see cref="ProsperaSettings.DuplicateDays"/>, which is never fewer.
    /// </summary>
    public const int AroundDays = 3;

    /// <summary>How far a bank may move the date of a transaction it keeps the id of. Further, and the id was used again.</summary>
    public const int SameIdDays = 7;

    /// <summary>The fewest ids that must point at something else before a file's ids are taken to have started again.</summary>
    public const int RestartedIds = 3;

    /// <summary>How long a purchase may take to be posted, for one whose id started again to still be asked about.</summary>
    public const int PostedDays = 14;

    /// <summary>A file's last row by date and, on that date, by the file's order, with how many have that date. Most banks put the newest first.</summary>
    public static (ParsedRow Row, int SameDay) Last(IReadOnlyList<ParsedRow> rows)
    {
        var day = rows.Max(r => r.Date);
        var those = rows.Where(r => r.Date == day).ToList();
        return (rows[0].Date >= rows[^1].Date ? those[0] : those[^1], those.Count);
    }

    /// <summary>What the rows add up to, with one the file has twice under one of the bank's ids counted once, as it is saved.</summary>
    public static long Total(IReadOnlyList<ParsedRow> rows) =>
        rows.Where(r => r.BankId is null).Sum(r => r.AmountCents) + rows.Where(r => r.BankId is not null).DistinctBy(r => (r.BankId, Key(r))).Sum(r => r.AmountCents);

    /// <summary>
    /// Plans the rows, in their order. A bank id decides by itself, and a row that repeats one exactly is passed over. Otherwise
    /// identical rows are counted: when the file has three and the account two, one is new. A row with an id is only counted
    /// against transactions saved without one, since another id means another transaction; a row without one is counted against
    /// those too whose id the file doesn't have. Some banks give one id to different transactions, at once or later: those rows are
    /// planned, and saved, as if they had none, so that none is lost. One whose id points at a transaction with another amount or
    /// a far date may still be that one, posted, so it is a possible duplicate of it. When most of a file's ids point elsewhere,
    /// the bank starts them again, and none of them is gone by, except to ask about a row that looks like the same purchase as the
    /// one its id points to. What someone once answered comes after the rows themselves, for
    /// transactions no row has taken, and not for the lines insisted on. Each transaction accounts for one row at most.
    /// </summary>
    /// <param name="rows">The file's.</param>
    /// <param name="existing">What the account has that they could be.</param>
    /// <param name="similarDays">How far apart the same amount is a possible duplicate. More only adds to them: those with fewer stay.</param>
    /// <param name="insisted">Lines to import whatever was answered before.</param>
    /// <param name="byCount">Also ask about a new row when the account has as many of its amount around those days as the file: see <see cref="MarkByCount"/>.</param>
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
        return elsewhere >= RestartedIds && elsewhere * 2 > ids.Count;
    }

    /// <summary>The same way the money went, not long apart, and the same words or one the start of the other's.</summary>
    private static bool SamePurchase(ExistingRow here, ParsedRow row)
    {
        var (was, now) = (WithoutPending(here.MatchText), WithoutPending(MatchText.From(row.Description)));
        return Math.Sign(here.AmountCents) == Math.Sign(row.AmountCents) && Math.Abs(here.Date.DayNumber - row.Date.DayNumber) <= PostedDays
            && (was == now || (was.Length > 0 && now.Length > 0 && (was.StartsWith(now, StringComparison.Ordinal) || now.StartsWith(was, StringComparison.Ordinal))));

        // Banks mark a row so until it is posted.
        static string WithoutPending(string text) => text.StartsWith("PENDING ", StringComparison.Ordinal) ? text["PENDING ".Length..] : text;
    }

    private static bool SameTransaction(ExistingRow here, ParsedRow row) =>
        here.AmountCents == row.AmountCents && Math.Abs(here.Date.DayNumber - row.Date.DayNumber) <= SameIdDays;

    /// <summary>
    /// The plan, with rows that were taken for transactions here made possible duplicates of them where the file's balance counts them again: someone
    /// bought the same thing twice in a day, one file ends between the two and the other goes on from there. <see cref="AccountFiles.Settle"/> then
    /// finds them separate. Only where the whole file goes on, to the cent, from what the account comes to, and nothing else explains that:
    /// <list type="bullet">
    /// <item>every row it has in common with the account is of the file's first day, which is the last day here, and was found by its words alone;</item>
    /// <item>the balance doesn't come out with those rows passed over;</item>
    /// <item>nothing of those days, here or in the file, comes to nothing together: the account may then have been at that same balance before, and the file be from before the rest of what is here;</item>
    /// <item>the file doesn't lead up to the opening instead, and nobody has said that a row is the one here.</item>
    /// </list>
    /// </summary>
    /// <param name="file">The file.</param>
    /// <param name="plan">Its rows, as <see cref="Plan"/> has them.</param>
    /// <param name="existing">What they were planned against.</param>
    /// <param name="opening">When the account opens, and with what.</param>
    /// <param name="balance">What it comes to on the file's last date without the file; null when that isn't known.</param>
    public static IReadOnlyList<PlannedRow> Separate(
        ParsedFile file, IReadOnlyList<PlannedRow> plan, IReadOnlyList<ExistingRow> existing, (DateOnly Date, long Cents) opening, long? balance)
    {
        var same = plan.Where(p => p.State == RowState.AlreadyImported).ToList();
        if (same.Count == 0 || balance is not { } now || file.ClosingBalanceCents is not { } closing || file.Rows.Any(r => r.BankId is not null)) return plan;

        var day = file.Rows.Min(r => r.Date);
        // Of an account that is here only the days around the file's are read, and its last transaction.
        var here = existing.Where(e => !e.IsAnswer && e.Date >= day.AddDays(-AroundDays)).ToList();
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

    /// <summary>Whether some of the amounts come to nothing together. So many that it can't be told count as if they do.</summary>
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

    /// <summary>
    /// The chosen rows of a plan, none of them already imported. Identical rows are numbered again without the gaps that the
    /// ones not chosen would leave, so a later import counts them right.
    /// </summary>
    public static IReadOnlyList<PlannedRow> Choose(IReadOnlyList<PlannedRow> plan, Func<PlannedRow, bool> isChosen)
    {
        var numbers = plan.Where(p => p.State != RowState.AlreadyImported && p.Row.BankId is null).GroupBy(p => Key(p.Row))
            .ToDictionary(g => g.Key, g => new Queue<int>(g.Select(p => p.Occurrence).Order()));
        return [.. plan.Where(isChosen).Select(p => p.Row.BankId is null ? p with { Occurrence = numbers[Key(p.Row)].Dequeue() } : p)];
    }

    private static (DateOnly Date, long AmountCents, string MatchText) Key(ParsedRow row) => (row.Date, row.AmountCents, MatchText.From(row.Description));

    /// <summary>Pairs new rows with transactions the file doesn't account for: the nearest dates first, and each only once.</summary>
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
                    plan[i] = plan[i] with { State = RowState.PossibleDuplicate, SimilarTo = id, IsFar = Math.Abs(offset) > AroundDays };
                }
            }
        }
    }

    /// <summary>
    /// Pairs as many rows as can be with a transaction of the same amount, each with one of its own within the days, whatever pairs were made before by the same words or the nearest day. A coffee a day that
    /// one source has by the day it was bought and the other by the day it was posted looks the same on every day but the last two, which seem new: the two that nothing accounts for are at the other end. Each row
    /// that seemed new and can be paired after all, once others move along, is a possible duplicate. Those that were found by their words stay found, as another of the same.
    /// </summary>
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
                    var isFar = Math.Abs(all.Find(e => e.Id == id)!.Date.DayNumber - plan[at].Row.Date.DayNumber) > AroundDays;
                    plan[at] = plan[at].State == RowState.AlreadyImported ? plan[at] with { Recognised = id } : plan[at] with { State = RowState.PossibleDuplicate, SimilarTo = id, IsFar = isFar };
                    taken[id] = at;
                    to = before;
                }
            }
        }

        // The bank gave each of two with an id its own.
        bool CouldBe(ExistingRow e, ParsedRow row) => Math.Abs(e.Date.DayNumber - row.Date.DayNumber) <= similarDays && (row.BankId is null || e.BankId is null);
    }

    /// <summary>The transactions identical to some rows, and the occurrence numbers in use among those without a bank id.</summary>
    private sealed class Identical(IEnumerable<ExistingRow> existing)
    {
        private readonly Queue<ExistingRow> plain = new(existing.Where(e => e.BankId is null).OrderBy(e => e.Occurrence));
        private readonly Queue<ExistingRow> withId = new(existing.Where(e => e.BankId is not null));
        private int last = existing.Where(e => e.BankId is null).Select(e => e.Occurrence).DefaultIfEmpty().Max();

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

            return null;
        }

        public int NextFree() => ++last;
    }
}
