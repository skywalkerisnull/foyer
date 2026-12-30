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
    public bool IsFromFeed { get; init; }
    public DateOnly? GoneOn { get; set; }
    public bool WasPassedOver { get; set; }
    public int Occurrence { get; init; } = 1;
    public List<string> FeedIds { get; } = [];
    /// <summary>Its line in the file or the fetch that it came from.</summary>
    public int Line { get; init; }
    /// <summary>For a test that knows which payment each row is: the one this was made of.</summary>
    public int Of { get; set; } = -1;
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
internal sealed class InventedLedger(long opening = 0, bool isDebt = false)
{
    public const string Provider = "example";
    private readonly List<FeedLeft> leftOut = [];
    private readonly List<ExistingRow> answers = [];
    private FeedContent? waiting;

    public List<Kept> All { get; } = [];
    public DateOnly? CoveredTo { get; set; }
    public bool IsFirst { get; set; } = true;
    public bool? AmountsTurned { get; set; } = false;
    public bool? BalanceTurned { get; set; } = false;
    public DateOnly? Begins { get; set; }
    public IReadOnlyList<string> Unread { get; private set; } = [];
    public DateOnly? DoubtedOn { get; private set; }
    public bool ShowNext { get; private set; }
    public FeedStop Stop { get; private set; }
    public bool IsOff { get; private set; }
    public DateOnly? AgreedTo { get; private set; }
    public IReadOnlyList<FeedLeft> LeftOut => leftOut;
    /// <summary>How the bank last wrote what goes by an id.</summary>
    private readonly Dictionary<string, (DateOnly Date, long Cents, string Words)> bank = new(StringComparer.Ordinal);
    /// <summary>What a person took for one that was here, by its id.</summary>
    public Dictionary<string, (Guid For, ParsedRow Row)> Said { get; } = new(StringComparer.Ordinal);
    private DateOnly? Last => All.Where(k => k.IsFromFile || k.IsFromFeed).Select(k => (DateOnly?)k.Date).Max();
    public DateOnly? MovedOn { get; private set; }

    public long ComesTo(DateOnly on) => opening + All.Where(k => k.Date <= on).Sum(k => k.Cents);

    public static FeedRow Row(string id, DateOnly date, long cents, string words) => new(FeedIds.Of(Provider, id)!, date, cents, words);

    public DateOnly From(DateOnly today) => FeedDays.From(IsFirst, Begins, Last, CoveredTo, today, Stop, IsOff ? AgreedTo : null);

    /// <summary>What a fetch would do. When it waits, it is saved only if somebody says which of its rows to include and which to leave out.</summary>
    public TakenIn Fetch(FeedRead read, DateOnly today, FeedBalance? balance = null, Func<IReadOnlyList<PlannedRow>, (IEnumerable<int> Include, IEnumerable<int> LeaveOut)>? person = null, string provider = Provider)
    {
        if (FeedDays.IsDoubted(read, Last, DoubtedOn, today))
        {
            DoubtedOn ??= today;
            return new(null, [], []);
        }

        if (read.Rows.Count > 0) DoubtedOn = null;
        var known = All.SelectMany(k => k.FeedIds).ToHashSet(StringComparer.Ordinal);
        if (MovedOn is null || read.Rows.Any(r => !known.Contains(r.Id))) MovedOn = today;
        DateOnly? on = balance?.AsOf is { } at ? DateOnly.FromDateTime(at.DateTime) : null;
        (var covers, Stop) = FeedDays.Settle(FeedDays.CoversTo(read, CoveredTo ?? Last, today, on, MovedOn), CoveredTo ?? Last, read.From, Stop, today);
        var content = FeedContent.Of(read, covers, balance?.Cents, on, waiting);
        var here = All.ConvertAll(k => new FeedExisting(k.Id, k.Date, k.Cents, MatchText.From(k.Words), k.Occurrence, k.FeedIds, k.WasPassedOver, k.FeedIds.Exists(i => i.StartsWith(provider + ":", StringComparison.Ordinal)) && !(k.GoneOn < today), k.IsFromFeed));
        var existing = FeedPlan.Existing(provider, content, here, answers);
        // As the app does where nobody has said it yet.
        AmountsTurned ??= FeedSigns.Amounts(content.Lines, here, isDebt);
        if (BalanceTurned is null && content.BalanceCents is { } cents)
            BalanceTurned = FeedSigns.Balance(cents, AmountsTurned is null || All.Count == 0 ? null : ComesTo(content.BalanceOn ?? content.To) + PlanIt(null).Rows.Where(r => r.State == RowState.New).Sum(r => r.Row.AmountCents), isDebt);
        var plan = PlanIt(null);
        if (FeedPlan.Lacks(content, here, plan.Rows))
        {
            content = content.Lacking(isInPlaceOfOne: waiting is not null);
            plan = PlanIt(null);
        }

        FeedPlan PlanIt(IReadOnlySet<int>? insisted) => FeedPlan.Of(content, content.ToFile(AmountsTurned, BalanceTurned, leftOut.Select(l => l.FeedId).ToHashSet(StringComparer.Ordinal), today), existing, ImportPlanner.AroundDays,
            ComesTo(content.BalanceOn ?? content.To), new(IsFirst, AmountsTurned, BalanceTurned, CoveredTo, DateOnly.MinValue, Unread, false, ShowNext), insisted,
            here.Where(e => e.WasPassedOver).Select(e => e.Id).ToHashSet(), leftOut);

        FeedSaving saving;
        if (plan.Doubts.Count == 0) saving = FeedSaving.Alone(content, plan);
        else if (person is null)
        {
            waiting = content;
            Mark(content, today);
            return new(plan, plan.Rows, []);
        }
        else
        {
            var (include, leave) = person(plan.Rows);
            var included = include.ToHashSet();
            if (plan.Rows.Any(p => p.WasLeftOut && included.Contains(p.Row.Line))) plan = PlanIt(included);
            saving = FeedSaving.Of(content, plan.Rows, included, leave.ToHashSet());
            foreach (var (row, id) in saving.SaidSame) Said[id] = (row.SimilarTo!.Value, row.Row);
            Unread = content.Unread;
            ShowNext = false;
        }

        var saved = saving.Saved.Select(s => Add(s.Row.Row, s.FeedId, null)).ToList();
        foreach (var (id, transaction) in saving.Same.Where(s => !known.Contains(s.FeedId))) All.Single(k => k.Id == transaction).FeedIds.Add(id);
        answers.AddRange(saving.SaidSame.Select(s => new ExistingRow(s.Row.SimilarTo!.Value, s.Row.Row.Date, s.Row.Row.AmountCents, MatchText.From(s.Row.Row.Description), s.Row.SameBankId ? s.FeedId : null, 0, true)));
        var payments = leftOut.ToDictionary(l => l.FeedId, l => l.Payment);
        var letIn = saving.LetIn.Select(id => payments[id]).ToHashSet();
        leftOut.RemoveAll(l => letIn.Contains(l.Payment));
        leftOut.AddRange(saving.LeftOut.Select(l => new FeedLeft(l.FeedId, l.Row.Row.Date, l.Row.Row.AmountCents, MatchText.From(l.Row.Row.Description), l.Row.LeftOutId is { } id ? payments[id] : Guid.NewGuid())));
        foreach (var id in FeedPlan.LookedAtAgain(content, [.. Said.Select(s => new FeedLeft(s.Key, s.Value.Row.Date, s.Value.Row.AmountCents, MatchText.From(s.Value.Row.Description), Guid.NewGuid()))], saving)) Said.Remove(id);
        Mark(content, today);
        if (IsFirst) Begins = content.From;
        (IsFirst, waiting) = (false, null);
        if (content.CoversTo > (CoveredTo ?? DateOnly.MinValue)) CoveredTo = content.CoversTo;
        if (BalanceTurned is { } turned && content.BalanceCents is { } says)
        {
            IsOff = ComesTo(content.BalanceOn ?? today) != (turned ? -says : says);
            if (!IsOff) AgreedTo = CoveredTo;
        }

        if (content is { IsWhole: true, IsBelieved: true }) foreach (var k in All.Where(k => k.IsFromFile)) k.WasPassedOver = k.FeedIds.Count == 0 && k.Date <= CoveredTo && k.Date >= Begins;
        return new(plan, plan.Rows, saved);
    }

    /// <summary>What the bank no longer shows, as the app marks it.</summary>
    private void Mark(FeedContent content, DateOnly today)
    {
        foreach (var line in content.Lines.Where(l => !l.IsGone)) bank[line.Id] = (line.Date, AmountsTurned == true ? -line.Cents : line.Cents, MatchText.From(line.Words));
        if (!content.IsWhole) return;
        var there = content.Lines.Where(l => !l.IsGone).Select(l => l.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var k in All.Where(k => k.FeedIds.Count > 0 && k.Date >= content.From && k.Date <= content.To)) k.GoneOn = k.FeedIds.Exists(there.Contains) ? null : k.GoneOn ?? today;
    }

    /// <summary>Somebody deletes one that a feed brought.</summary>
    public void Delete(Kept kept)
    {
        All.Remove(kept);
        answers.RemoveAll(a => a.Id == kept.Id);
        foreach (var (id, _) in Said.Where(s => s.Value.For == kept.Id).ToList()) Said.Remove(id);
        var payment = Guid.NewGuid();
        leftOut.AddRange(kept.FeedIds.Select(i => new FeedLeft(i, bank[i].Date, bank[i].Cents, bank[i].Words, payment)));
    }

    /// <summary>Somebody wants back what was left out: they see the next fetch first.</summary>
    public void BringBack(string id)
    {
        var payment = leftOut.Single(l => l.FeedId == id);
        var from = leftOut.Where(l => l.Payment == payment.Payment).Min(l => l.Date);
        leftOut.RemoveAll(l => l.Payment == payment.Payment);
        if (CoveredTo > from) CoveredTo = from;
        if (Begins > from) Begins = from;
        ShowNext = true;
    }

    /// <summary>Somebody says that one they took for another is a payment of its own.</summary>
    public Kept Separate(string id)
    {
        Said.Remove(id, out var said);
        All.Single(k => k.Id == said.For).FeedIds.Remove(id);
        answers.RemoveAll(a => a.Id == said.For && a.Date == said.Row.Date && a.AmountCents == said.Row.AmountCents);
        return Add(said.Row with { BankId = null }, id, null);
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
        var kept = new Kept { Date = row.Date, Cents = row.AmountCents, Words = row.Description, BankId = bankId, IsFromFile = isFile, IsFromFeed = feedId is not null, Occurrence = last + 1, Line = row.Line };
        if (feedId is not null) kept.FeedIds.Add(feedId);
        All.Add(kept);
        return kept;
    }
}
