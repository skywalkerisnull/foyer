using Prospera.Contracts.V1;
using Prospera.Server.Imports.Parsing;
using Prospera.Server.Infrastructure;
using Prospera.Server.Transactions;

namespace Prospera.Server.Imports;

/// <summary>An account as it is before any of the files goes in.</summary>
/// <param name="Opened">The day it opens.</param>
/// <param name="OpeningCents">What it opens with.</param>
/// <param name="IsEmpty">Whether it has no transactions.</param>
internal sealed record AccountNow(DateOnly Opened, long OpeningCents, bool IsEmpty)
{
    /// <summary>Nobody has said what it opened with, so a file may.</summary>
    public bool IsUnsaid => IsEmpty && OpeningCents == 0;
}

/// <summary>One file, with what the account has that its rows could be.</summary>
/// <param name="Id">The draft.</param>
/// <param name="File">Null when its columns aren't known.</param>
/// <param name="Existing">What the account has that its rows could be.</param>
/// <param name="BalanceCents">The account's balance now on the file's last date; null when it wasn't open then.</param>
/// <param name="Disagrees">Whether its number isn't the account's.</param>
/// <param name="Elsewhere">How many of its rows are in one other account, when that is most of them.</param>
/// <param name="CanOpen">Whether the file can still be opened.</param>
/// <param name="LatestCents">What the account comes to now with everything on it.</param>
internal sealed record FileToPlan(Guid Id, ParsedFile? File, IReadOnlyList<ExistingRow> Existing, long? BalanceCents = null, bool Disagrees = false, int Elsewhere = 0, bool CanOpen = true,
    long? LatestCents = null);

/// <summary>What importing one file would do.</summary>
internal sealed class FilePlan(Guid id)
{
    public Guid Id { get; } = id;
    public ImportHold Hold { get; set; }
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    public int NewRows { get; set; }
    public int AlreadyHere { get; set; }
    public int Problems { get; set; }
    public int Possible { get; set; }
    public ImportRepeats Repeats { get; set; }
    /// <summary>Its rows that look like repeats and that its balance counts.</summary>
    public IReadOnlyList<ParsedRow> Counted { get; set; } = [];
    public long InCents { get; set; }
    public long OutCents { get; set; }
    public (DateOnly Date, long Cents)? NewOpening { get; set; }
    public long? OutByCents { get; set; }
    public bool HasOpening { get; set; }
    /// <summary>Whether its balance fits both before the files so far and after them, on days that they have too, so that only dates say which.</summary>
    public bool IsPlacedByDates { get; set; }
    /// <summary>What the file by itself says the account opened with, and when; null when it can't say.</summary>
    public (DateOnly Date, long Cents)? Suggests { get; set; }
    public long? ClosingCents { get; set; }
}

/// <summary>
/// Plans the files of one account one after the other, as confirming them in that order would do it. Whatever leaves a doubt that a
/// row is new, or that a balance stays right, makes the file wait for a person. The caller gives the files in the order of <see cref="Order"/>.
/// Two files are joined by their balances, never by their dates: a bank dates a purchase when it was made and runs the balance when it was processed.
/// </summary>
/// <param name="account">Null for one that isn't here yet.</param>
/// <param name="similarDays">How far apart the same amount is a possible duplicate.</param>
/// <param name="ct">Stops the planning.</param>
internal sealed class AccountFiles(AccountNow? account, int similarDays, CancellationToken ct = default)
{
    /// <summary>A quiet week isn't a gap.</summary>
    private const int QuietDays = 7;

    /// <summary>The most of one purchase on a day that a difference is put down to.</summary>
    private const int MostAlike = 9;

    private readonly List<FilePlan> files = [];
    private List<ParsedRow> rows = [];
    private List<ExistingRow> before = [];
    private readonly Dictionary<DateOnly, long?> balances = [];
    private long? latestCents;

    /// <summary>Nothing has said yet what it opens with but the files, so that is worked back from the latest balance they give.</summary>
    private readonly bool isOpen = account is null or { IsUnsaid: true };
    /// <summary>For such an account, the balance after every row so far; null while no file gives it.</summary>
    private long? closing;
    /// <summary>For any other, what it opens with once the files so far are in.</summary>
    private (DateOnly Date, long Cents) opening = account is null ? default : (account.Opened, account.OpeningCents);
    private DateOnly first, last;

    public IReadOnlyList<FilePlan> Files => files;
    /// <summary>What would be saved.</summary>
    public IReadOnlyList<ParsedRow> Rows => rows;
    /// <summary>What the account would open with, when that isn't what it has; null too for a new one while its latest balance has to be asked for.</summary>
    public (DateOnly Date, long Cents)? Opening => rows.Count == 0 ? null
        : isOpen ? closing is { } latest ? (rows.Min(r => r.Date), latest - rows.Sum(r => r.AmountCents)) : null
        : opening != (account!.Opened, account.OpeningCents) ? opening : null;
    /// <summary>Whether what it opens with is settled, by the files or because it is here already.</summary>
    public bool OpeningKnown => account is not null || (rows.Count > 0 && closing is not null);

    /// <summary>
    /// Whether its files go into an account that is here and that nobody gave an opening, and don't settle one: it stays as it is, which someone has to be told.
    /// </summary>
    public bool BalanceUnsaid => account is not null && isOpen && rows.Count > 0 && closing is null;

    /// <summary>
    /// Whether the balance they settle rests on dates: a file has none that can be used, or fits both before the others and after them. A purchase can
    /// have the day it was made on and be processed later, which nothing there would show.
    /// </summary>
    public bool GoesByDates => isOpen && closing is not null && files.Exists(f => f is { Hold: ImportHold.Unspecified, NewRows: > 0 } && (f.ClosingCents is null || f.IsPlacedByDates));

    /// <summary>
    /// The earliest first, and of those that begin together the longest. But what is from before the account's opening goes backwards from it: each then
    /// leads up to a balance that is known.
    /// </summary>
    public static IReadOnlyList<Guid> Order(AccountNow? account, IEnumerable<(Guid Id, DateOnly? From, DateOnly? To)> files)
    {
        var sorted = files.OrderBy(f => f.From ?? DateOnly.MaxValue).ThenByDescending(f => f.To).ToList();
        if (account is null or { IsUnsaid: true }) return [.. sorted.Select(f => f.Id)];
        var early = sorted.Where(f => f.From < account.Opened).OrderByDescending(f => f.From).ThenByDescending(f => f.To);
        return [.. early.Concat(sorted.Where(f => !(f.From < account.Opened))).Select(f => f.Id)];
    }

    public void Add(FileToPlan next)
    {
        var plan = new FilePlan(next.Id);
        files.Add(plan);
        if (!next.CanOpen || next.File is not { } file || (file.Rows.Count == 0 && file.Problems.Count == 0))
        {
            plan.Hold = next.CanOpen ? ImportHold.Columns : ImportHold.Unreadable;
            return;
        }

        plan.Problems = file.Problems.Count;
        if (file.Rows.Count == 0)
        {
            plan.Hold = ImportHold.Problems;
            return;
        }

        (plan.From, plan.To, plan.HasOpening, plan.ClosingCents) = (file.Rows.Min(r => r.Date), file.Rows.Max(r => r.Date), file.ImpliedOpeningCents is not null, file.ClosingBalanceCents);
        if (file is { Settles: true, ImpliedOpeningCents: { } opens }) plan.Suggests = (plan.From.Value, opens);
        balances[plan.To.Value] = next.BalanceCents;
        latestCents ??= next.LatestCents;
        Read(plan, file, next.Existing);
        plan.Hold = next.Disagrees ? ImportHold.Mismatch : plan.Problems > 0 ? ImportHold.Problems : next.Elsewhere > plan.AlreadyHere ? ImportHold.Elsewhere : ImportHold.Unspecified;
        // A row is missing inside the file itself.
        if (plan.Hold == ImportHold.Unspecified && file.ClosingBalanceCents - file.ImpliedOpeningCents - file.Rows.Sum(r => r.AmountCents) is not (null or 0) and var inside) (plan.Hold, plan.OutByCents) = (ImportHold.Balance, inside);
        // The same rows as the only other file, and another balance: one of them isn't this account's, or is wrong.
        if (plan.Hold == ImportHold.Unspecified && isOpen && file.Settles && closing is { } others && file.ClosingBalanceCents is { } its && its != others && plan.NewRows + plan.Possible == 0 && plan.AlreadyHere == rows.Count) (plan.Hold, plan.OutByCents) = (ImportHold.Balance, its - others);
        // By its words it has nothing new, but by its balance some of what it has is another purchase, and it isn't sure enough which.
        if (plan.Hold == ImportHold.Unspecified && plan.NewRows + plan.Possible == 0 && OutByItsOwn(plan, file, next.Existing) is { } own) (plan.Hold, plan.OutByCents) = (ImportHold.Balance, own);
        if (plan.Hold != ImportHold.Unspecified) return;
        if (isOpen) AddToNew(plan, file, next.Existing);
        else AddToKnown(plan, file, next.Existing);
        if (plan.Hold != ImportHold.Unspecified) return;
        // Of two that end on the same day, one may have been made before the day was over: the other has more of it.
        var (row, sameDay) = ImportPlanner.Last(file.Rows);
        if (LastRow is null || (row.Date, sameDay).CompareTo((LastRow.Date, lastRowDay)) >= 0) (LastRow, lastRowDay) = (row, sameDay);
    }

    private int lastRowDay;

    /// <summary>What a file that had nothing new said that the account was out by, which no file after it has settled.</summary>
    private long? outBefore;

    /// <summary>
    /// The latest date on which a file with nothing new said that the account was out, until one that ends then or later comes out. What the account comes to by now can hide that: a purchase
    /// that is missing before it is as much as the same one after it.
    /// </summary>
    private DateOnly? outOn;

    /// <summary>The last row of the files that don't wait, to ask for the balance beside it.</summary>
    public ParsedRow? LastRow { get; private set; }

    /// <summary>What the account comes to on the files' last date, and how far their own balance is from that. The balance is null while it has to be asked for.</summary>
    public (DateOnly On, long? Cents, long? OutBy)? Ending()
    {
        if (rows.Count == 0) return null;
        var those = files.Where(f => f.Hold == ImportHold.Unspecified).ToList();
        var on = those.Max(f => f.To!.Value);
        if (isOpen) return (on, closing ?? (account is null ? null : account.OpeningCents + rows.Sum(r => r.AmountCents)), closing is null ? null : 0);
        var cents = At(on, opening, balances[on], []);
        var said = those.Where(f => f.To == on).Select(f => f.ClosingCents).OfType<long>().ToList();
        if (said.Count == 0) return (on, cents, outBefore);
        // Two can end on that day, one of them before the day was over.
        return said.Contains(cents) ? (on, cents, 0) : Latest([]) is { } all && said.Contains(all) ? (on, all, 0) : (on, cents, said.Select(s => s - cents).MinBy(Math.Abs));
    }

    /// <summary>On an account whose own opening moves with its first file, that file moves it.</summary>
    public void Finish()
    {
        if (account is null || !isOpen || Opening is not { } moved || moved == (account.Opened, account.OpeningCents)) return;
        if (files.Find(f => f.Hold == ImportHold.Unspecified && f.Suggests == moved) is { } its)
        {
            its.NewOpening = moved;
            return;
        }

        // None of them says so by itself, so confirming them one at a time can't: they say that they wait.
        foreach (var file in files.Where(f => f.Hold == ImportHold.Unspecified)) (file.Hold, file.InCents, file.OutCents) = (ImportHold.Opening, 0, 0);
        (rows, closing, LastRow) = ([], null, null);
    }

    /// <summary>The days no file covers, more than a quiet week together, where the balances on both sides don't show that nothing is missing.</summary>
    public IReadOnlyList<(DateOnly From, DateOnly To)> Gaps()
    {
        var gaps = new List<(DateOnly, DateOnly)>();
        FilePlan? previous = null;
        foreach (var file in files.Where(f => f.Hold == ImportHold.Unspecified).OrderBy(f => f.From).ThenBy(f => f.To))
        {
            if (previous is not null && file.From > previous.To!.Value.AddDays(QuietDays + 1) && !(file.HasOpening && previous.ClosingCents is not null)) gaps.Add((previous.To.Value.AddDays(1), file.From!.Value.AddDays(-1)));
            if (previous is null || file.To > previous.To) previous = file;
        }

        return gaps;
    }

    /// <summary>
    /// What a file's balance says about its possible duplicates: with every one of them it comes out, or without any. Null, or anything else, and
    /// someone has to look. Two that cancel out say nothing either way. Nor is it asked of one that is further off than usual: by chance a balance fits
    /// one of so many, so a person says.
    /// </summary>
    /// <param name="difference">The file's balance less the account's with the new rows only.</param>
    /// <param name="plan">The rows.</param>
    public static ImportRepeats Settle(long? difference, IReadOnlyList<PlannedRow> plan)
    {
        var similar = plan.Where(p => p.State == RowState.PossibleDuplicate).Sum(p => p.Row.AmountCents);
        return similar == 0 || plan.Any(p => p.IsFar) ? ImportRepeats.Unspecified : difference == similar ? ImportRepeats.Separate : difference == 0 ? ImportRepeats.TheSame : ImportRepeats.Unspecified;
    }

    /// <summary>
    /// How much every balance from the present opening on would change by, if the account opened as an earlier file says instead. 0 when all its new rows
    /// lead up to that opening, whatever their dates.
    /// </summary>
    public static long Shift((DateOnly Date, long Cents) present, long earlierCents, IReadOnlyCollection<ParsedRow> newRows) =>
        earlierCents + newRows.Sum(r => r.AmountCents) == present.Cents ? 0 : earlierCents + newRows.Where(r => r.Date < present.Date).Sum(r => r.AmountCents) - present.Cents;

    private IReadOnlyList<PlannedRow> Read(FilePlan plan, ParsedFile file, IReadOnlyList<ExistingRow> existing)
    {
        List<ExistingRow> here = [.. existing, .. before];
        var opens = isOpen ? (first, (closing ?? 0) - rows.Sum(r => r.AmountCents)) : opening;
        // With a file of an account that is here waiting, or one that said the account is out, something may be missing from it, and that can be as much as a row.
        var isInDoubt = !isOpen && (outOn is not null || files.Exists(f => f != plan && f.Hold != ImportHold.Unspecified));
        var work = new LongWork(ct);
        var planned = ImportPlanner.Separate(file, ImportPlanner.Plan(file.Rows, here, similarDays, byCount: similarDays >= Feeds.FeedPlan.ApartDays, work: work), here, opens, isInDoubt ? null : Now(plan), work);
        plan.NewRows = planned.Count(p => p.State == RowState.New);
        plan.AlreadyHere = planned.Count(p => p.State == RowState.AlreadyImported);
        plan.Possible = planned.Count - plan.NewRows - plan.AlreadyHere;
        return planned;
    }

    /// <summary>What the account comes to on a file's last date without it; null when nothing says.</summary>
    private long? Now(FilePlan plan) => !isOpen ? At(plan.To!.Value, opening, balances[plan.To.Value], []) : plan.To >= last ? closing : null;

    /// <summary>How far a file with nothing new is out, when that is one of its last day's rows, once or several times; null when it isn't.</summary>
    private long? OutByItsOwn(FilePlan plan, ParsedFile file, IReadOnlyList<ExistingRow> existing)
    {
        List<long?> now = [Now(plan)];
        // The last days' rows can have been processed before it, whatever they are dated.
        if (existing.Concat(before).All(e => e.Date <= plan.To!.Value.AddDays(ImportPlanner.AroundDays))) now.Add(isOpen ? closing : Latest([]));
        ParsedFile[] ways = file.Settles ? [file] : [file, Turned(file)];
        var differences = ways.SelectMany(f => now.Select(n => f.ClosingBalanceCents - n)).ToList();
        if (differences.Contains(0)) return null;
        // More of them may be in no file at all, but not any number: a row of $1.00 would explain every whole dollar.
        return differences.Where(d => file.Rows.Any(r => r.Date == plan.To && r.AmountCents != 0 && d % r.AmountCents == 0 && d / r.AmountCents is > 0 and <= MostAlike)).MinBy(d => Math.Abs(d!.Value));
    }

    /// <summary>
    /// A file of an account whose opening the files settle. It follows those before it when their balance and its new rows come to its own, and leads up to
    /// them when its opening and its new rows come to theirs. Otherwise something between is missing, and only those nearest to today go on.
    /// </summary>
    private void AddToNew(FilePlan plan, ParsedFile file, IReadOnlyList<ExistingRow> existing)
    {
        var planned = Read(plan, file, existing);
        var news = planned.Where(p => p.State == RowState.New).Select(p => p.Row).ToList();
        if (!file.Settles)
        {
            // Nothing in it shows which way round its balance is. The files before it may; without them it says nothing.
            var borne = closing is null || news.Count + plan.Possible == 0 ? null : new[] { file, Turned(file) }.FirstOrDefault(f => IsBorneOut(plan, f, planned, news));
            if (borne is null && closing is not null && news.Count + plan.Possible > 0)
            {
                // The balance there is stays, as it is good without this file.
                (plan.Hold, plan.OutByCents) = (ImportHold.Balance, new[] { file, Turned(file) }.Select(f => f.ClosingBalanceCents - closing - news.Sum(r => r.AmountCents)).OfType<long>().MinBy(Math.Abs));
                return;
            }

            file = borne ?? file with { ClosingBalanceCents = null, ImpliedOpeningCents = null };
            (plan.HasOpening, plan.ClosingCents) = (file.ImpliedOpeningCents is not null, file.ClosingBalanceCents);
        }

        if (account is not null && rows.Count > 0 && news.Count > 0 && (closing is null) != (file.ClosingBalanceCents is null))
        {
            // Nobody is asked for the latest balance of an account that is here, so it is only settled by files that all say theirs. Of those that
            // don't and one that does, the one that does goes on.
            if (closing is not null)
            {
                plan.Hold = ImportHold.Opening;
                return;
            }

            StartAgainWith(plan, file, existing, null);
            return;
        }

        var (from, to, says) = (plan.From!.Value, plan.To!.Value, file.ClosingBalanceCents);
        var next = says;
        if (rows.Count > 0)
        {
            var (follows, leads) = Differences(plan, file, news);
            var sum = news.Sum(r => r.AmountCents);
            if (plan.Possible > 0)
            {
                if (!TrySettle(plan, planned, ref news, [follows, leads])) return;
                // With the repeats the balance counts, or without them.
                sum = news.Sum(r => r.AmountCents);
                if (says - closing - sum != 0) next = closing;
            }
            else if (says is null)
            {
                if (closing is null || news.Count == 0) next = closing;
                // The balance the others give is after these, or it is no longer the latest.
                else if (news.TrueForAll(r => r.Date < first)) next = closing;
                else if (!news.TrueForAll(r => r.Date > last))
                {
                    plan.Hold = ImportHold.Opening;
                    return;
                }
            }
            // It ends another way than the others, within their days, and fits on neither side of them. Of several that are the same, which it has can't be told.
            else if (closing is not null && says != closing && from >= first && to <= last && follows != 0 && leads != 0 && HasSeveralAlike(planned))
            {
                (plan.Hold, plan.OutByCents) = (ImportHold.Balance, follows ?? says - closing);
                return;
            }
            else if ((planned.Count(p => p is { State: RowState.AlreadyImported, RepeatsInFile: false }) >= rows.Count && (closing is null || news.Count > 0)) || follows == 0) next = says; // it has all of theirs and more, or follows them
            // The latest only when nothing of the others can be after it.
            else if (closing is null) next = to > last || (to == last && HasAllUpTo(last, planned)) ? says : null;
            else if (leads == 0 || news.Count == 0) next = closing;
            else if (to < last)
            {
                (plan.Hold, plan.OutByCents) = (ImportHold.Opening, closing - rows.Sum(r => r.AmountCents) - file.ImpliedOpeningCents - sum);
                return;
            }
            else
            {
                StartAgainWith(plan, file, existing, says - closing - sum);
                return;
            }
        }

        // On one day a file can fit before the others and after them, where an account went out and came back. They end differently, and nothing says which it was.
        if (rows.Count > 0 && news.Sum(r => r.AmountCents) != 0 && Differences(plan, file, news) is (0, 0))
        {
            plan.Hold = ImportHold.Opening;
            return;
        }

        plan.IsPlacedByDates = rows.Count > 0 && from <= last && to >= first && says - closing == news.Sum(r => r.AmountCents)
            && closing - rows.Sum(r => r.AmountCents) - file.ImpliedOpeningCents == news.Sum(r => r.AmountCents) && news.Sum(r => r.AmountCents) != 0;
        if (account is not null && next is null && news.Exists(r => r.Date < account.Opened))
        {
            plan.Hold = ImportHold.Opening;
            return;
        }

        (first, last) = rows.Count == 0 ? (from, to) : (from < first ? from : first, to > last ? to : last);
        closing = next;
        Take(plan, planned, news);
    }

    /// <summary>The files before this one wait, and it is the first that goes in.</summary>
    private void StartAgainWith(FilePlan plan, ParsedFile file, IReadOnlyList<ExistingRow> existing, long? outBy)
    {
        foreach (var earlier in files.SkipLast(1).Where(f => f.Hold == ImportHold.Unspecified))
        {
            (earlier.Hold, earlier.OutByCents, earlier.InCents, earlier.OutCents) = (ImportHold.Opening, outBy, 0, 0);
        }

        (rows, before, closing, LastRow, lastRowDay) = ([], [], null, null, 0);
        AddToNew(plan, file, existing);
    }

    /// <summary>With its balance the other way round, as a card that shows its debt as positive means it.</summary>
    private static ParsedFile Turned(ParsedFile file) =>
        file with { ClosingBalanceCents = -file.ClosingBalanceCents, ImpliedOpeningCents = -file.ClosingBalanceCents - file.Rows.Sum(r => r.AmountCents) };

    /// <summary>
    /// How far a file is from following the files so far, and from leading up to them. Null where its dates don't allow it: an account often comes back to a
    /// balance that it had, above all to $0, so a balance that fits says nothing by itself.
    /// </summary>
    private (long? Follows, long? Leads) Differences(FilePlan plan, ParsedFile file, List<ParsedRow> news)
    {
        var sum = news.Sum(r => r.AmountCents);
        return (plan.To >= last ? file.ClosingBalanceCents - closing - sum : null,
            plan.From <= first && plan.To <= last ? closing - rows.Sum(r => r.AmountCents) - file.ImpliedOpeningCents - sum : null);
    }

    /// <summary>Whether a row that is here already has others like it, in the file or here: the same day, amount and words.</summary>
    private bool HasSeveralAlike(IReadOnlyList<PlannedRow> planned)
    {
        var several = rows.Concat(planned.Where(p => p.State != RowState.AlreadyImported).Select(p => p.Row)).CountBy(Alike).Where(c => c.Value > 1).Select(c => c.Key).ToHashSet();
        return planned.Any(p => p.State == RowState.AlreadyImported && several.Contains(Alike(p.Row)));

        static (DateOnly, long, string) Alike(ParsedRow row) => (row.Date, row.AmountCents, MatchText.From(row.Description));
    }

    /// <summary>Whether a file has every row that the files so far have up to a day. One dated earlier can have been processed on the last day, or after.</summary>
    private bool HasAllUpTo(DateOnly day, IReadOnlyList<PlannedRow> planned) => planned.Count(p => p is { State: RowState.AlreadyImported, RepeatsInFile: false } && p.Row.Date <= day) >= rows.Count(r => r.Date <= day);

    /// <summary>Whether the files so far, whose balance is known, bear out the balance of one that can't settle its own.</summary>
    private bool IsBorneOut(FilePlan plan, ParsedFile file, IReadOnlyList<PlannedRow> planned, List<ParsedRow> news)
    {
        var (follows, leads) = Differences(plan, file, news);
        long?[] differences = [follows, leads];
        return plan.Possible == 0 ? differences.Contains(0) : differences.Any(d => Settle(d, planned) != ImportRepeats.Unspecified);
    }

    /// <summary>A file of an account that has transactions, or an opening someone gave.</summary>
    private void AddToKnown(FilePlan plan, ParsedFile file, IReadOnlyList<ExistingRow> existing)
    {
        var planned = Read(plan, file, existing);
        var news = planned.Where(p => p.State == RowState.New).Select(p => p.Row).ToList();
        if (!file.Settles && !FitsKnown(plan, file, planned, news) && FitsKnown(plan, Turned(file), planned, news)) file = Turned(file);
        plan.ClosingCents = file.ClosingBalanceCents;
        var settled = opening;
        List<long?> differences = [];
        if (news.Exists(r => r.Date < opening.Date))
        {
            var shift = file.ImpliedOpeningCents is { } earlier ? Shift(opening, earlier, news) : (long?)null;
            if (shift != 0)
            {
                (plan.Hold, plan.OutByCents) = (ImportHold.Opening, shift);
                return;
            }

            settled = (plan.From!.Value, file.ImpliedOpeningCents!.Value);
            // All of it leads up to what the account opened with, so no later balance changes.
            if (settled.Cents + news.Sum(r => r.AmountCents) == opening.Cents) differences.Add(0);
        }

        if (file.ClosingBalanceCents is { } says)
        {
            // By date, or as the latest: rows of the last days can have been processed later than their dates.
            var by = settled.Cents - opening.Cents;
            differences.Add(says - At(plan.To!.Value, settled, balances[plan.To.Value], news));
            if (Latest(news) is { } all) differences.Add(says - all - by);
        }

        if (plan.Possible > 0)
        {
            if (!TrySettle(plan, planned, ref news, differences)) return;
        }
        else if (news.Count > 0 && differences.Count > 0 && !differences.Contains(0))
        {
            (plan.Hold, plan.OutByCents) = (ImportHold.Balance, differences[0]);
            return;
        }

        // Nothing of it goes in, so it doesn't wait, but what it says still counts. One that ends before the day was over says nothing of the day.
        if (differences.Count > 0 && !(outOn > plan.To))
        {
            if (differences[0] == 0) outOn = null;
            else if (news.Count == 0 && HasAllUpTo(plan.To!.Value, planned)) outOn = plan.To;
        }

        if (differences.Contains(0)) outBefore = null;
        else if (news.Count == 0 && differences.Count > 0 && HasAllUpTo(plan.To!.Value, planned)) outBefore = differences[0];
        if (settled != opening) plan.NewOpening = settled;
        opening = settled;
        Take(plan, planned, news);
    }

    /// <summary>Whether a file's balance comes out on an account that has one, to say which way round a single row's is.</summary>
    private bool FitsKnown(FilePlan plan, ParsedFile file, IReadOnlyList<PlannedRow> planned, List<ParsedRow> news)
    {
        if (file.ClosingBalanceCents is not { } says) return false;
        if (news.Exists(r => r.Date < opening.Date)) return Shift(opening, file.ImpliedOpeningCents!.Value, news) == 0;
        long?[] differences = [says - At(plan.To!.Value, opening, balances[plan.To.Value], news), says - Latest(news)];
        return plan.Possible == 0 ? differences.Contains(0) : differences.Any(d => Settle(d, planned) != ImportRepeats.Unspecified);
    }

    /// <summary>Settles the possible repeats by the first balance that says something, and adds them to the new rows when they are separate; false when none does.</summary>
    private static bool TrySettle(FilePlan plan, IReadOnlyList<PlannedRow> planned, ref List<ParsedRow> news, IEnumerable<long?> differences)
    {
        plan.Repeats = differences.Select(d => Settle(d, planned)).FirstOrDefault(r => r != ImportRepeats.Unspecified);
        if (plan.Repeats == ImportRepeats.Unspecified) plan.Hold = ImportHold.Repeats;
        else if (plan.Repeats == ImportRepeats.Separate)
        {
            news = [.. planned.Where(p => p.State != RowState.AlreadyImported).Select(p => p.Row)];
            plan.Counted = [.. planned.Where(p => p.State == RowState.PossibleDuplicate).Select(p => p.Row)];
        }

        return plan.Hold == ImportHold.Unspecified;
    }

    private void Take(FilePlan plan, IReadOnlyList<PlannedRow> planned, List<ParsedRow> news)
    {
        rows.AddRange(news);
        var saved = news.Select(r => r.Line).ToHashSet();
        before.AddRange(planned.Where(p => saved.Contains(p.Row.Line)).Select(p => new ExistingRow(Guid.CreateVersion7(), p.Row.Date, p.Row.AmountCents, MatchText.From(p.Row.Description), p.Row.BankId, p.Occurrence)));
        (plan.NewRows, plan.InCents, plan.OutCents) = (news.Count, news.Where(r => r.AmountCents > 0).Sum(r => r.AmountCents), -news.Where(r => r.AmountCents < 0).Sum(r => r.AmountCents));
    }

    /// <summary>The balance of an account that is here, on a day, with this opening, the rows so far and these.</summary>
    private long At(DateOnly day, (DateOnly Date, long Cents) from, long? now, IReadOnlyList<ParsedRow> with) =>
        (now is { } cents && day >= account!.Opened ? cents + from.Cents - account.OpeningCents : from.Cents) + rows.Concat(with).Where(r => r.Date <= day).Sum(r => r.AmountCents);

    /// <summary>What it comes to with everything on it, the rows so far and these.</summary>
    private long? Latest(IReadOnlyList<ParsedRow> with) => latestCents + opening.Cents - account!.OpeningCents + rows.Concat(with).Sum(r => r.AmountCents);
}
