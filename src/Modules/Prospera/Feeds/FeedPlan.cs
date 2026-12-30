using Prospera.Contracts.V1;
using Prospera.Server.Accounts;
using Prospera.Server.Imports;
using Prospera.Server.Imports.Parsing;
using Prospera.Server.Transactions;

namespace Prospera.Server.Feeds;

/// <summary>Why a fetch waits for somebody instead of being saved by itself.</summary>
internal enum FeedDoubt
{
    /// <summary>It is the account's first, or the first since somebody took out what was fetched.</summary>
    First,
    /// <summary>Nobody knows yet which way round the bank signs its amounts, or its balance.</summary>
    Signs,
    /// <summary>A payment may be one that is here already, and no balance settles it.</summary>
    MayBeHere,
    /// <summary>A payment that is here has another amount now, or a day that is far from the one it had.</summary>
    Changed,
    /// <summary>The bank uses its ids for other payments than before.</summary>
    Ids,
    /// <summary>Some couldn't be read.</summary>
    Unreadable,
    /// <summary>The answer isn't all there was.</summary>
    NotWhole,
    /// <summary>A payment turned up in days that were already here whole, or from before the account opens.</summary>
    Old,
    /// <summary>Most of them are in another account.</summary>
    Elsewhere,
    /// <summary>The bank says two things about which way the money of a payment went.</summary>
    Disputed,
    /// <summary>A payment looks like one that somebody left out or deleted, under another id.</summary>
    LeftOut,
    /// <summary>Somebody brought a payment back, and was told that they see the fetch first.</summary>
    Asked,
}

/// <summary>An id of a payment that a person left out or deleted, or took for another, with how the bank wrote it.</summary>
/// <param name="Payment">One for all the ids of the payment.</param>
internal sealed record FeedLeft(string FeedId, DateOnly Date, long AmountCents, string MatchText, Guid Payment);

/// <summary>A transaction in the account, with the ids that feeds have for it.</summary>
/// <param name="WasPassedOver">It came from a file, and a fetch since then had its day whole and nothing that was it. So a payment that turns up later and looks just the same is another one, unless somebody says otherwise.</param>
/// <param name="IsShown">The provider had it when it last answered whole, or hasn't lacked it before today.</param>
/// <param name="IsFromFeed">Its day is the feed's own, and not a file's or a person's.</param>
internal sealed record FeedExisting(Guid Id, DateOnly Date, long AmountCents, string MatchText, int Occurrence, IReadOnlyList<string> FeedIds, bool WasPassedOver = false, bool IsShown = false, bool IsFromFeed = false);

/// <summary>
/// What a fetch would do. The rows are planned as a file's are (<see cref="ImportPlanner"/>). What is a feed's own is which id a transaction here has: a feed's, never a file's; and that nothing is
/// saved without somebody unless every row is certain.
/// </summary>
/// <param name="Rows">Every row, in the file's order.</param>
/// <param name="Repeats">What the bank's balance says of the possible repeats.</param>
/// <param name="Doubts">Why it waits. None, and it can be saved by itself.</param>
internal sealed record FeedPlan(IReadOnlyList<PlannedRow> Rows, ImportRepeats Repeats, IReadOnlyList<FeedDoubt> Doubts)
{
    /// <summary>
    /// How far apart a payment may be in a file and in a feed: a bank gives the day of the purchase in one and that of its posting in the other. The household's own choice counts when that is more.
    /// Less than a week, or what is paid every week would look like the week before's. A protection, not a setting.
    /// </summary>
    public const int ApartDays = 6;

    /// <summary>How late a payment may turn up in days that were here whole already.</summary>
    public const int LateDays = 7;

    /// <summary>
    /// What the planner compares with. A transaction goes by the feed's id that the fetch has for it. When a whole answer for its day has none of its ids, the provider gave it another, or it's gone: then it
    /// counts as if it had none, so that the same day, amount and words are still the same payment. So does one whose ids are another provider's.
    /// </summary>
    public static IReadOnlyList<ExistingRow> Existing(string provider, FeedContent content, IEnumerable<FeedExisting> here, IEnumerable<ExistingRow> answers)
    {
        var fetched = content.Lines.Where(l => !l.IsGone).Select(l => l.Id).ToHashSet(StringComparer.Ordinal);
        return
        [
            .. here.Select(e => new ExistingRow(e.Id, e.Date, e.AmountCents, e.MatchText, IdOf(e), e.Occurrence)),
            // What was said of a file's row holds for the same words from a feed. A file's id says nothing here.
            .. answers.Select(a => a.BankId is null || IsIts(a.BankId) ? a : a with { BankId = null }),
        ];

        bool IsIts(string id) => id.StartsWith(provider + ":", StringComparison.Ordinal);

        string? IdOf(FeedExisting e) => e.FeedIds.FirstOrDefault(fetched.Contains)
            ?? (content.IsWhole && e.Date >= content.From && e.Date <= content.To ? null : e.FeedIds.FirstOrDefault(IsIts));
    }

    /// <summary>Whether the bank gave something before in these days that isn't in this answer, under any id. Once it isn't there the next day either, it is taken to be gone.</summary>
    /// <param name="rows">What the answer's rows are here: a payment with another id by now is one of them.</param>
    public static bool Lacks(FeedContent content, IEnumerable<FeedExisting> here, IReadOnlyList<PlannedRow> rows)
    {
        if (!content.IsWhole) return false;
        var there = content.Lines.Where(l => !l.IsGone).Select(l => l.Id).ToHashSet(StringComparer.Ordinal);
        var known = rows.Select(p => p.Recognised ?? p.SimilarTo).OfType<Guid>().ToHashSet();
        // A file can have its day a few days from the feed's, which may be one that wasn't asked for.
        return here.Any(e => e.IsShown && e.Date >= (e.IsFromFeed ? content.From : content.From.AddDays(ApartDays)) && e.Date <= content.To && !known.Contains(e.Id) && !e.FeedIds.Any(there.Contains));
    }

    /// <param name="content">What was fetched.</param>
    /// <param name="file">It as a file (<see cref="FeedContent.ToFile"/>).</param>
    /// <param name="existing">What the account has (<see cref="Existing"/>).</param>
    /// <param name="similarDays">The household's choice.</param>
    /// <param name="balance">What the account comes to on the day of the bank's balance without this; null when that isn't known.</param>
    /// <param name="state">What is known of the account at the bank.</param>
    /// <param name="insisted">Rows to save whatever was said before.</param>
    /// <param name="passedOver">The transactions that an earlier fetch passed over (<see cref="FeedExisting.WasPassedOver"/>): the same day, amount and words aren't enough to be one of those.</param>
    /// <param name="leftOut">What somebody left out: a provider can give it another id, and another provider does.</param>
    /// <param name="ct">Stops the planning.</param>
    public static FeedPlan Of(
        FeedContent content, ParsedFile file, IReadOnlyList<ExistingRow> existing, int similarDays, long? balance, FeedState state, IReadOnlySet<int>? insisted = null, IReadOnlySet<Guid>? passedOver = null,
        IReadOnlyList<FeedLeft>? leftOut = null, CancellationToken ct = default)
    {
        IReadOnlyList<PlannedRow> rows = [.. ImportPlanner.Plan(file.Rows, existing, Math.Max(similarDays, ApartDays), insisted, byCount: true, work: new(ct))
            .Select(p => p is { State: RowState.AlreadyImported, GivesId: true, Recognised: { } id } && passedOver?.Contains(id) == true
                ? p with { State = RowState.PossibleDuplicate, Occurrence = 1, SimilarTo = id, Recognised = null, GivesId = false } : p)];
        rows = LeftBefore(content, Notes(rows, existing), leftOut ?? [], insisted);
        var doubts = new List<FeedDoubt>();
        if (state.IsFirst) doubts.Add(FeedDoubt.First);
        if ((state.AmountsTurned is null && content.HasAmounts) || (state.BalanceTurned is null && content.BalanceCents is not (null or 0))) doubts.Add(FeedDoubt.Signs);

        var repeats = ImportRepeats.Unspecified;
        // Every row came with an id, so one without had an id that can't be gone by: other than where the bank only changed what that payment says.
        if (rows.Any(p => p.Row.BankId is null && !p.SameBankId && p.Row.AmountCents != 0)) doubts.Add(FeedDoubt.Ids);
        else if (rows.Any(p => p.SameBankId)) doubts.Add(FeedDoubt.Changed);
        else if (rows.Any(p => p.State == RowState.PossibleDuplicate))
        {
            var added = rows.Where(p => p.State == RowState.New).Sum(p => p.Row.AmountCents);
            repeats = AccountFiles.Settle(file.ClosingBalanceCents - balance - added, rows);
            if (repeats == ImportRepeats.Unspecified) doubts.Add(FeedDoubt.MayBeHere);
        }

        // What somebody has already gone on without isn't asked about again each day.
        if (Beyond(content.Unread, state.UnreadAccepted) || file.Problems.Any(p => p.Reason != FeedContent.Gone)) doubts.Add(FeedDoubt.Unreadable);
        if (!content.IsWhole || content.HasLost) doubts.Add(FeedDoubt.NotWhole);
        if (rows.Any(p => p.State != RowState.AlreadyImported && !p.SameBankId && ((p.Row.AmountCents != 0 && p.Row.Date < state.CoveredTo?.AddDays(-LateDays)) || p.Row.Date < state.OpensOn))) doubts.Add(FeedDoubt.Old);
        if (state.IsElsewhere) doubts.Add(FeedDoubt.Elsewhere);
        var disputed = content.Lines.Where(l => l is { IsDisputed: true, IsGone: false }).Select(l => l.Line).ToHashSet();
        // Once it is in, somebody has looked at it.
        if (rows.Any(p => p.State != RowState.AlreadyImported && disputed.Contains(p.Row.Line))) doubts.Add(FeedDoubt.Disputed);
        if (rows.Any(p => p.WasLeftOut)) doubts.Add(FeedDoubt.LeftOut);
        if (state.ShowNext && rows.Any(p => p.State != RowState.AlreadyImported || p.WasLeftOut)) doubts.Add(FeedDoubt.Asked);
        return new(rows, repeats, doubts);
    }

    /// <summary>Whether some couldn't be read that nobody has gone on without. The same number of others isn't the same ones.</summary>
    private static bool Beyond(IReadOnlyList<string> unread, IReadOnlyList<string> accepted)
    {
        var left = accepted.ToList();
        return unread.Any(print => !left.Remove(print));
    }

    /// <summary>
    /// The rows that are like something somebody left out, whose own id isn't in the fetch any more. They wait without a tick, and stay left out unless somebody ticks them. Another provider writes a
    /// payment in other words and may give it another day, so there the amount within a few days is enough.
    /// </summary>
    private static IReadOnlyList<PlannedRow> LeftBefore(FeedContent content, IReadOnlyList<PlannedRow> rows, IReadOnlyList<FeedLeft> leftOut, IReadOnlySet<int>? insisted)
    {
        if (leftOut.Count == 0) return rows;
        var ids = content.Lines.Where(l => !l.IsGone).ToDictionary(l => l.Line, l => l.Id);
        var free = NotIn(content, leftOut);
        return [.. rows.Select(p =>
        {
            if (p.State == RowState.AlreadyImported || p.SameBankId || TakeLike(free, p.Row, ids[p.Row.Line]) is not { } same) return p;
            if (insisted?.Contains(p.Row.Line) == true) return p with { LeftOutId = same.FeedId };
            return p with { State = RowState.AlreadyImported, SimilarTo = null, Recognised = null, GivesId = false, IsFar = false, LeftOutId = same.FeedId };
        })];
    }

    /// <summary>
    /// The ids of what somebody took for one that is here, and that came again under another id and was saved or taken for one anew. What was said of the old id is over: with both, one payment could be
    /// put in twice.
    /// </summary>
    public static IReadOnlyList<string> LookedAtAgain(FeedContent content, IReadOnlyList<FeedLeft> said, FeedSaving saving)
    {
        var free = NotIn(content, said);
        return [.. saving.Saved.Concat(saving.SaidSame).Select(s => TakeLike(free, s.Row.Row, s.FeedId)?.FeedId).OfType<string>()];
    }

    /// <summary>Those payments of which no id is in the fetch.</summary>
    private static List<FeedLeft> NotIn(FeedContent content, IReadOnlyList<FeedLeft> payments)
    {
        var there = content.Lines.Where(l => !l.IsGone).Select(l => l.Id).ToHashSet(StringComparer.Ordinal);
        var known = payments.Where(l => there.Contains(l.FeedId)).Select(l => l.Payment).ToHashSet();
        return [.. payments.Where(l => !known.Contains(l.Payment))];
    }

    /// <summary>The one that a row under another id is like. It answers for no other row then.</summary>
    private static FeedLeft? TakeLike(List<FeedLeft> free, ParsedRow row, string id)
    {
        var (words, provider) = (MatchText.From(row.Description), Provider(id));
        var same = free.Where(l => l.AmountCents == row.AmountCents
            && (l.AmountCents == 0 || Provider(l.FeedId) == provider ? (l.Date, l.MatchText) == (row.Date, words) : Apart(l) <= ApartDays)).MinBy(Apart);
        if (same is not null) free.RemoveAll(l => l.Payment == same.Payment);
        return same;

        static string Provider(string id) => id[..(id.IndexOf(':', StringComparison.Ordinal) + 1)];
        int Apart(FeedLeft l) => Math.Abs(l.Date.DayNumber - row.Date.DayNumber);
    }

    /// <summary>
    /// The rows of no money, which are notes from the bank. The amount says nothing of which is which, so one is here already only when it says the same within the days, and is otherwise new: nobody is asked
    /// about it. One that had an amount before is still something that the bank changed.
    /// </summary>
    private static IReadOnlyList<PlannedRow> Notes(IReadOnlyList<PlannedRow> rows, IReadOnlyList<ExistingRow> existing)
    {
        var here = existing.Where(e => !e.IsAnswer).DistinctBy(e => e.Id).ToDictionary(e => e.Id);
        if (!rows.Any(IsOpen)) return rows;
        var taken = rows.Where(p => !IsOpen(p)).Select(p => p.Recognised ?? p.SimilarTo).OfType<Guid>().ToHashSet();
        var free = here.Values.Where(e => e.AmountCents == 0 && !taken.Contains(e.Id)).ToList();
        return [.. rows.Select(p =>
        {
            if (!IsOpen(p)) return p;
            var words = MatchText.From(p.Row.Description);
            var same = free.Where(e => e.MatchText == words && Apart(e, p) <= ApartDays).MinBy(e => Apart(e, p));
            if (same is null) return p with { State = RowState.New, SimilarTo = null, SameBankId = false, IsFar = false };
            free.Remove(same);
            return p with { State = RowState.AlreadyImported, Recognised = same.Id, SimilarTo = null, SameBankId = false, IsFar = false, GivesId = same.BankId is null };
        })];

        bool IsOpen(PlannedRow p) => p.Row.AmountCents == 0 && p.State != RowState.AlreadyImported && !(p.SameBankId && here[p.SimilarTo!.Value].AmountCents != 0);
        static int Apart(ExistingRow e, PlannedRow p) => Math.Abs(e.Date.DayNumber - p.Row.Date.DayNumber);
    }
}

/// <summary>What is known of an account at a bank before a fetch is planned.</summary>
internal sealed record FeedState(bool IsFirst, bool? AmountsTurned, bool? BalanceTurned, DateOnly? CoveredTo, DateOnly OpensOn, IReadOnlyList<string> UnreadAccepted, bool IsElsewhere, bool ShowNext = false);

/// <summary>Which way round a bank signs things, found out from what is here already. Null when that doesn't say.</summary>
internal static class FeedSigns
{
    /// <summary>The fewest payments that must agree, with none against.</summary>
    public const int Enough = 3;

    /// <summary>Whether an account is one where it isn't documented which way round a bank writes. Either side can say so: a bank's card can be matched to an account that was set up here as an everyday one.</summary>
    /// <param name="atBank">Null when the bank doesn't say, or says nothing that is known.</param>
    public static bool IsDebt(AccountKind here, AccountKind? atBank) => here.IsDebt() || atBank?.IsDebt() == true;

    /// <summary>Whether the amounts are the other way round. A payment that has something here both ways says nothing.</summary>
    /// <param name="lines">As the bank signs them.</param>
    /// <param name="here">The account's, with money in positive.</param>
    /// <param name="isDebt">On a card or a loan it isn't documented which way a purchase is signed, so somebody is asked. Elsewhere money in is above nothing, as documented, unless something here says otherwise.</param>
    public static bool? Amounts(IEnumerable<FeedLine> lines, IEnumerable<FeedExisting> here, bool isDebt)
    {
        var free = here.Where(e => e.AmountCents != 0).ToList();
        var (same, turned) = (0, 0);
        foreach (var line in lines.Where(l => l is { IsGone: false, IsDisputed: false } && l.Cents != 0))
        {
            var (straight, other) = (Near(line, line.Cents), Near(line, -line.Cents));
            if ((straight is null) == (other is null)) continue;
            free.Remove((straight ?? other)!);
            if (straight is not null) same++;
            else turned++;
        }

        return same >= Enough && turned == 0 ? false : turned >= Enough && same == 0 ? true : isDebt || turned > 0 ? null : false;

        FeedExisting? Near(FeedLine line, long cents) => free.Where(e => e.AmountCents == cents && Math.Abs(e.Date.DayNumber - line.Date.DayNumber) <= ImportPlanner.AroundDays)
            .MinBy(e => Math.Abs(e.Date.DayNumber - line.Date.DayNumber));
    }

    /// <summary>Whether payments known by their ids now come the other way round than they are here, so that it has to be found out again.</summary>
    public static bool HaveTurned(ParsedFile file, IReadOnlyList<ExistingRow> existing)
    {
        var known = existing.Where(e => e is { IsAnswer: false, BankId: not null }).DistinctBy(e => e.BankId).ToDictionary(e => e.BankId!, StringComparer.Ordinal);
        var pairs = file.Rows.Where(r => r.AmountCents != 0 && known.ContainsKey(r.BankId!)).Select(r => (r.AmountCents, Here: known[r.BankId!].AmountCents)).ToList();
        return pairs.Count(p => p.AmountCents == -p.Here) >= Enough && !pairs.Exists(p => p.AmountCents == p.Here);
    }

    /// <summary>Whether the balance is the other way round.</summary>
    /// <param name="bank">As the bank signs it.</param>
    /// <param name="ours">What the account comes to here with what was fetched; null when that isn't known.</param>
    /// <param name="isDebt">On a card or a loan it isn't documented whether what is owed is above or below nothing. Elsewhere it's documented.</param>
    public static bool? Balance(long? bank, long? ours, bool isDebt) => bank is not { } cents || cents == 0 ? null
        : ours == cents ? false
        : ours == -cents ? true
        : isDebt ? null : false;
}

/// <summary>The last time that an answer said the account is here whole for many more days than before, as after a long stop.</summary>
/// <param name="LeapOn">When it first did: not believed that day. Null once it isn't so many.</param>
/// <param name="From">Where that fetch began.</param>
/// <param name="Until">The last day on which a fetch still begins there.</param>
internal readonly record struct FeedStop(DateOnly? LeapOn, DateOnly? From, DateOnly? Until);

/// <summary>Which days to fetch, and how far an account is here whole.</summary>
internal static class FeedDays
{
    /// <summary>How far before what is here whole each fetch begins again, for what was posted late or put right.</summary>
    public const int LookBack = 21;

    /// <summary>How far before the last payment here the first fetch begins: enough to see how both write the same thing, and few enough to look through.</summary>
    public const int FirstLookBack = 14;

    /// <summary>How far back an account that has no payments begins, unless somebody chooses.</summary>
    public const int NewLookBack = 90;

    /// <summary>The most that can be chosen.</summary>
    public const int Most = 730;

    /// <summary>For how many days after a long stop each fetch goes on beginning where the first one after it did: the company may still lack some of those days.</summary>
    public const int AfterStop = 30;

    /// <summary>How far back a fetch begins at most because the bank's balance differs. Some never agree, as the bank counts what is still on its way.</summary>
    public const int WhileOff = 90;

    /// <summary>A bank that shows nothing new anywhere for longer than this may be giving old answers.</summary>
    public const int Still = 7;

    /// <summary>Where a feed begins again after what it brought was taken out: the earlier of where it began and the first day of what goes.</summary>
    public static DateOnly? Again(DateOnly? began, DateOnly? earliest) => new[] { began, earliest }.Min();

    /// <summary>
    /// Whether an answer with nothing at all in it isn't believed: the account had something lately, and this is the first day that there is nothing. A provider that has lost its way answers so too.
    /// </summary>
    /// <param name="last">The last payment here that came from a bank.</param>
    /// <param name="doubtedOn">When it first was so.</param>
    public static bool IsDoubted(FeedRead read, DateOnly? last, DateOnly? doubtedOn, DateOnly today) =>
        read.Rows.Count == 0 && read.Unreadable == 0 && last >= read.From.AddDays(-LookBack) && !(doubtedOn < today);

    /// <summary>
    /// How far the account is taken to be here whole. An answer that would move it on by more days than the next fetch looks back isn't believed the first day: a provider can be some days behind, and what
    /// it hasn't yet would then be from before the next fetch begins. So the next one begins once more where this one did.
    /// </summary>
    /// <param name="covers">How far the answer says.</param>
    /// <param name="here">How far it was, or the last payment here from a bank; null when there is neither.</param>
    /// <param name="began">Where the answer begins. After such a leap the fetches of the next days begin there too.</param>
    /// <param name="stop">What is known of the last leap.</param>
    public static (DateOnly? CoversTo, FeedStop Stop) Settle(DateOnly? covers, DateOnly? here, DateOnly began, FeedStop stop, DateOnly today) =>
        covers is null ? (null, stop)
        : !(covers > here?.AddDays(LookBack)) ? (covers, stop with { LeapOn = null })
        : (stop.LeapOn < today ? covers : null, new(stop.LeapOn ?? today, began, today.AddDays(AfterStop)));

    /// <param name="isFirst">The fetch is shown before it is saved.</param>
    /// <param name="begins">Before the first fetch, where somebody chose that it begins, or what was taken out began. Afterwards where it did begin: what is before that came some other way, and isn't fetched.</param>
    /// <param name="last">The account's last payment here that came from a bank. One typed in by hand says nothing of the days before it.</param>
    /// <param name="coveredTo">How far it's here whole.</param>
    /// <param name="today">The day at home.</param>
    /// <param name="stop">The last long stop: for some days after it a fetch begins before it.</param>
    /// <param name="agreedTo">Only while the bank's balance differs: how far it was here whole when it last agreed. What makes them differ is from after that, so a fetch begins before it.</param>
    public static DateOnly From(bool isFirst, DateOnly? begins, DateOnly? last, DateOnly? coveredTo, DateOnly today, FeedStop stop = default, DateOnly? agreedTo = null)
    {
        DateOnly first;
        if (isFirst) first = new[] { begins, last?.AddDays(-FirstLookBack) }.Min() ?? today.AddDays(-NewLookBack);
        else
        {
            first = (coveredTo ?? last ?? today).AddDays(-LookBack);
            if (agreedTo?.AddDays(-LookBack) is { } agreed && agreed < first) first = Min(first, Max(agreed, today.AddDays(-WhileOff)));
            if (stop.Until >= today && stop.From < first) first = stop.From.Value;
            if (first < begins) first = begins.Value;
        }

        return first > today ? today : first < today.AddDays(-Most) ? today.AddDays(-Most) : first;
    }

    private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;

    private static DateOnly Max(DateOnly a, DateOnly b) => a > b ? a : b;

    /// <summary>
    /// How far the account is here whole once a fetch is saved. Null when it says nothing of that: when it isn't all there was, or begins after days that nothing was fetched for. Never today, which isn't
    /// over. Never past the day the bank's balance is from, nor long past the last time that anything moved at the bank: a provider can go on answering with what it had weeks ago.
    /// </summary>
    /// <param name="read">The answer.</param>
    /// <param name="here">The last day that is here: how far it was whole, or for a first fetch the last payment. Null when there is neither.</param>
    /// <param name="today">The day at home.</param>
    /// <param name="balanceOn">The day the bank's balance is from.</param>
    /// <param name="movedOn">When anything last moved in any account of the bank.</param>
    public static DateOnly? CoversTo(FeedRead read, DateOnly? here, DateOnly today, DateOnly? balanceOn, DateOnly? movedOn)
    {
        if (!read.IsWhole || read.From > here?.AddDays(1) || (balanceOn ?? movedOn) is null) return null;
        var end = Min(read.To, today.AddDays(-1));
        end = balanceOn is { } on ? Min(end, on.AddDays(-1)) : Min(end, movedOn!.Value.AddDays(Still));
        return end < read.From ? null : end;
    }
}

/// <summary>What saving a fetch comes to, by somebody's ticks or, when there is no doubt, by itself.</summary>
/// <param name="Saved">The rows that become transactions, by their lines, each with its id.</param>
/// <param name="Same">The ids of rows that are transactions here, whoever or whatever said so, with those. From then on they're certain.</param>
/// <param name="SaidSame">The possible repeats that were left out as the transaction they resemble.</param>
/// <param name="LeftOut">The new rows that somebody didn't want, and those left out before that have another id now. No fetch brings them back.</param>
internal sealed record FeedSaving(
    IReadOnlyList<(PlannedRow Row, string FeedId)> Saved, IReadOnlyList<(string FeedId, Guid Transaction)> Same, IReadOnlyList<(PlannedRow Row, string FeedId)> SaidSame,
    IReadOnlyList<(PlannedRow Row, string FeedId)> LeftOut)
{
    /// <summary>Whether there is anything to write down. A day without news makes no import.</summary>
    public bool IsEmpty(IReadOnlyDictionary<string, Guid> known) => Saved.Count == 0 && LeftOut.Count == 0 && Same.All(s => known.GetValueOrDefault(s.FeedId) == s.Transaction);

    /// <summary>An id each of the payments that were left out before, and that somebody let in now.</summary>
    public IReadOnlyList<string> LetIn => [.. Saved.Select(s => s.Row.LeftOutId).OfType<string>()];

    /// <param name="content">What was fetched, for each row's id: the planner takes away those that can't be gone by.</param>
    /// <param name="rows">The plan.</param>
    /// <param name="included">The possible repeats, and rows that were said to be here before, that are separate all the same.</param>
    /// <param name="excluded">The new rows to leave out.</param>
    public static FeedSaving Of(FeedContent content, IReadOnlyList<PlannedRow> rows, IReadOnlySet<int> included, IReadOnlySet<int> excluded)
    {
        var ids = content.Lines.ToDictionary(l => l.Line, l => l.Id);
        var saved = ImportPlanner.Choose(rows, p => p.State switch
        {
            RowState.New => !excluded.Contains(p.Row.Line),
            RowState.PossibleDuplicate => included.Contains(p.Row.Line),
            _ => false,
        });
        var saidSame = rows.Where(p => p.State == RowState.PossibleDuplicate && !included.Contains(p.Row.Line)).ToList();
        return new([.. saved.Select(With)],
            [.. rows.Where(p => p is { State: RowState.AlreadyImported, Recognised: not null }).Select(p => (ids[p.Row.Line], p.Recognised!.Value)).Concat(saidSame.Select(p => (ids[p.Row.Line], p.SimilarTo!.Value)))],
            [.. saidSame.Select(With)], [.. rows.Where(p => p.WasLeftOut || (p.State == RowState.New && excluded.Contains(p.Row.Line))).Select(With)]);

        (PlannedRow, string) With(PlannedRow p) => (p, ids[p.Row.Line]);
    }

    /// <summary>What goes in by itself, when the plan has no doubts.</summary>
    public static FeedSaving Alone(FeedContent content, FeedPlan plan) => Of(content, plan.Rows,
        plan.Repeats == ImportRepeats.Separate ? plan.Rows.Where(p => p.State == RowState.PossibleDuplicate).Select(p => p.Row.Line).ToHashSet() : [], new HashSet<int>());
}
