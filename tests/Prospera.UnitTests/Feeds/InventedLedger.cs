using Prospera.Contracts.V1;
using Prospera.Server.Feeds;
using Prospera.Server.Imports;
using Prospera.Server.Imports.Parsing;
using Prospera.Server.Transactions;

namespace Prospera.UnitTests.Feeds;

/// <summary>A transaction in the ledger, with the ids it has from files and from feeds, kept apart.</summary>
internal sealed class Kept
{
    public Guid Id { get; } = Guid.NewGuid();
    public required DateOnly Date { get; init; }
    public required long Cents { get; init; }
    public required string Words { get; init; }
    public string? BankId { get; set; }
    public bool IsFromFile { get; init; }
    public bool WasPassedOver { get; set; }
    public int Occurrence { get; init; } = 1;
    public List<string> FeedIds { get; } = [];
}

/// <summary>What a fetch or a file came to.</summary>
internal sealed record TakenIn(FeedPlan? Plan, IReadOnlyList<PlannedRow> Rows, IReadOnlyList<Kept> Saved)
{
    public bool Waits => Plan is { Doubts.Count: > 0 };
    public int Similar => Rows.Count(r => r.State == RowState.PossibleDuplicate);
}

/// <summary>
/// An account in memory that takes in files and fetches by the app's own rules: what they mean is decided by <see cref="ImportPlanner"/>, <see cref="FeedPlan"/> and <see cref="FeedSaving"/>, and only
/// the writing down is here instead of in the database.
/// </summary>
internal sealed class InventedLedger(long opening = 0)
{
    public const string Provider = "example";
    private readonly HashSet<string> leftOut = new(StringComparer.Ordinal);
    private readonly List<ExistingRow> answers = [];
    private FeedContent? waiting;

    public List<Kept> All { get; } = [];
    public DateOnly? CoveredTo { get; set; }
    public bool IsFirst { get; set; } = true;
    public bool? AmountsTurned { get; set; } = false;
    public bool? BalanceTurned { get; set; } = false;
    public DateOnly? Begins { get; set; }
    public int Unreadable { get; private set; }
    public DateOnly? MovedOn { get; private set; }

    public long ComesTo(DateOnly on) => opening + All.Where(k => k.Date <= on).Sum(k => k.Cents);

    public static FeedRow Row(string id, DateOnly date, long cents, string words) => new(FeedIds.Of(Provider, id)!, date, cents, words);

    public DateOnly From(DateOnly today) => FeedDays.From(IsFirst, Begins, All.Count == 0 ? null : All.Max(k => k.Date), CoveredTo, today);

    /// <summary>What a fetch would do. When it waits, it is saved only if somebody says which of its rows to include and which to leave out.</summary>
    public TakenIn Fetch(FeedRead read, DateOnly today, FeedBalance? balance = null, Func<IReadOnlyList<PlannedRow>, (IEnumerable<int> Include, IEnumerable<int> LeaveOut)>? person = null)
    {
        var known = All.SelectMany(k => k.FeedIds).ToHashSet(StringComparer.Ordinal);
        if (MovedOn is null || read.Rows.Any(r => !known.Contains(r.Id))) MovedOn = today;
        DateOnly? on = balance?.AsOf is { } at ? DateOnly.FromDateTime(at.DateTime) : null;
        var covers = FeedDays.CoversTo(read, CoveredTo ?? (All.Count == 0 ? null : All.Max(k => k.Date)), today, on, MovedOn);
        var content = FeedContent.Of(read, covers, balance?.Cents, on, waiting);
        var here = All.ConvertAll(k => new FeedExisting(k.Id, k.Date, k.Cents, MatchText.From(k.Words), k.Occurrence, k.FeedIds, k.WasPassedOver));
        var existing = FeedPlan.Existing(Provider, content, here, answers);
        var file = content.ToFile(AmountsTurned, BalanceTurned, leftOut, today);
        var plan = FeedPlan.Of(content, file, existing, ImportPlanner.AroundDays, ComesTo(content.BalanceOn ?? content.To), new(IsFirst, AmountsTurned, BalanceTurned, CoveredTo, DateOnly.MinValue, Unreadable, false), passedOver: here.Where(e => e.WasPassedOver).Select(e => e.Id).ToHashSet());
        FeedSaving saving;
        if (plan.Doubts.Count == 0) saving = FeedSaving.Alone(content, plan);
        else if (person is null)
        {
            waiting = content;
            return new(plan, plan.Rows, []);
        }
        else
        {
            var (include, leave) = person(plan.Rows);
            saving = FeedSaving.Of(content, plan.Rows, include.ToHashSet(), leave.ToHashSet());
            Unreadable = content.Unreadable;
        }

        var saved = saving.Saved.Select(s => Add(s.Row.Row, s.FeedId, null)).ToList();
        foreach (var (id, transaction) in saving.Same.Where(s => !known.Contains(s.FeedId))) All.Single(k => k.Id == transaction).FeedIds.Add(id);
        answers.AddRange(saving.SaidSame.Where(s => s.Row.SameBankId).Select(s => new ExistingRow(s.Row.SimilarTo!.Value, s.Row.Row.Date, s.Row.Row.AmountCents, MatchText.From(s.Row.Row.Description), s.FeedId, 0, true)));
        leftOut.UnionWith(saving.LeftOut.Select(l => l.FeedId));
        if (IsFirst) Begins = content.From;
        (IsFirst, waiting) = (false, null);
        if (content.CoversTo > (CoveredTo ?? DateOnly.MinValue)) CoveredTo = content.CoversTo;
        if (content.IsWhole) foreach (var k in All.Where(k => k.IsFromFile)) k.WasPassedOver = k.FeedIds.Count == 0 && k.Date <= CoveredTo && k.Date >= Begins;
        return new(plan, plan.Rows, saved);
    }

    /// <summary>Brings in a file, as one is once a feed goes to the account. Its balance settles the possible repeats when it can, and otherwise a person does.</summary>
    public TakenIn File(ParsedFile file, Func<IReadOnlyList<PlannedRow>, IEnumerable<int>> person)
    {
        var existing = All.Select(k => new ExistingRow(k.Id, k.Date, k.Cents, MatchText.From(k.Words), k.BankId, k.Occurrence)).ToList();
        var rows = ImportPlanner.Plan(file.Rows, existing, FeedPlan.ApartDays, byCount: true);
        var added = rows.Where(r => r.State == RowState.New).Sum(r => r.Row.AmountCents);
        var repeats = AccountFiles.Settle(file.Rows.Count == 0 ? null : file.ClosingBalanceCents - ComesTo(file.Rows.Max(r => r.Date)) - added, rows);
        var included = repeats switch { ImportRepeats.TheSame => [], ImportRepeats.Separate => rows.Where(r => r.State == RowState.PossibleDuplicate).Select(r => r.Row.Line).ToHashSet(), _ => person(rows).ToHashSet() };
        foreach (var row in rows.Where(r => r.GivesId)) All.Single(k => k.Id == row.Recognised).BankId = row.Row.BankId;
        return new(null, rows, [.. ImportPlanner.Choose(rows, r => r.State == RowState.New || included.Contains(r.Row.Line)).Select(r => Add(r.Row, null, r.Row.BankId, isFile: true))]);
    }

    public Kept Add(DateOnly date, long cents, string words) => Add(new(1, date, cents, words, null), null, null);

    private Kept Add(ParsedRow row, string? feedId, string? bankId, bool isFile = false)
    {
        var text = MatchText.From(row.Description);
        var last = All.Where(k => k.BankId is null && k.Date == row.Date && k.Cents == row.AmountCents && MatchText.From(k.Words) == text).Select(k => k.Occurrence).DefaultIfEmpty().Max();
        var kept = new Kept { Date = row.Date, Cents = row.AmountCents, Words = row.Description, BankId = bankId, IsFromFile = isFile, Occurrence = last + 1 };
        if (feedId is not null) kept.FeedIds.Add(feedId);
        All.Add(kept);
        return kept;
    }
}
