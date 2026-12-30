using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Accounts;
using Prospera.Server.Categories;
using Prospera.Server.Data;
using Prospera.Server.Feeds;
using Prospera.Server.Imports.Parsing;
using Prospera.Server.Infrastructure;
using Prospera.Server.Transactions;

namespace Prospera.Server.Imports;

/// <summary>What was fetched for one account at a bank.</summary>
/// <param name="FeedAccountId">Which.</param>
/// <param name="Claim">The round that fetched it. It may only save while it still has the connection.</param>
internal sealed record Fetched(Guid FeedAccountId, Guid Claim, FeedRead Read, FeedBalance? Balance);

/// <summary>What became of it.</summary>
internal enum FetchedState
{
    /// <summary>Another round has the connection by now, or the account isn't fetched for any more. Nothing was saved.</summary>
    Dropped,
    NothingNew,
    Saved,
    Waits,
}

// What bank feeds fetch, which is saved, shown, matched and undone as files are.
public sealed partial class ImportGrpcService
{
    /// <summary>A post from a page that a later fetch has taken the place of. Its ticks are kept: they go by lines, which stay the same.</summary>
    internal const string Newer = "There’s a newer fetch now. What you had ticked still is. Look at what’s new, and save it again.";

    /// <summary>A fetch planned against its account.</summary>
    /// <param name="Lacks">Something that the bank had before isn't in it (<see cref="FeedPlan.Lacks"/>).</param>
    private sealed record FeedReading(FeedAccountEntity Feed, FeedContent Content, ImportReading Reading, FeedPlan Plan, IReadOnlyDictionary<string, Guid> Known, bool Lacks);

    /// <summary>How far apart the same amount is asked about on an account: as far as the household chose, and never less than <see cref="FeedPlan.ApartDays"/> where a feed goes, or went.</summary>
    private async Task<int> SimilarDaysAsync(Guid accountId, CancellationToken ct)
    {
        var chosen = settings.Get(ProsperaSettings.DuplicateDays);
        return chosen >= FeedPlan.ApartDays || !await HasFeedAsync(accountId, ct) ? chosen : FeedPlan.ApartDays;
    }

    private async Task<bool> HasFeedAsync(Guid accountId, CancellationToken ct) =>
        await db.FeedAccounts.AnyAsync(f => f.AccountId == accountId, ct) || await db.FeedIds.AnyAsync(f => f.AccountId == accountId, ct);

    /// <summary>
    /// Takes in what a round fetched. When every row is certain it is saved, as an import; otherwise all of it waits, in the place of the fetch that waited before. Everything is written in one
    /// transaction, with how far the account is now here whole, or nothing is.
    /// </summary>
    internal async Task<FetchedState> TakeInAsync(Fetched fetched, CancellationToken ct)
    {
        Guid? saved = null;
        FetchedState state;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            (state, saved) = await TakeInLockedAsync(fetched, ct);
            if (state != FetchedState.Dropped) await transaction.CommitAsync(ct);
        }

        // Cut off here, ImportLinker does it soon.
        if (saved is { } id) await LinkedAsync(id, ct);
        return state;
    }

    private async Task<(FetchedState State, Guid? Saved)> TakeInLockedAsync(Fetched fetched, CancellationToken ct)
    {
        var (feedId, now) = (fetched.FeedAccountId, time.GetUtcNow());
        // Held until this is written, so that nobody else can take the connection meanwhile.
        var isOurs = (await db.Database.SqlQuery<int>($"SELECT 1 AS \"Value\" FROM feed_turns WHERE claimed_by = {fetched.Claim} AND claimed_until > {now} FOR UPDATE").ToListAsync(ct)).Count > 0;
        if (!isOurs) return (FetchedState.Dropped, null);

        // The imports, then the account, then the feed: the order of every write here. Those that are in as well, since one of them may be given its closing balance, and a correction holds them first.
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM imports WHERE feed_account_id = {feedId} AND state IN ('Draft', 'Confirmed') ORDER BY id FOR NO KEY UPDATE", ct);
        var accountId = await db.FeedAccounts.Where(f => f.Id == feedId).Select(f => f.AccountId).SingleOrDefaultAsync(ct);
        if (accountId is not { } wanted) return (FetchedState.Dropped, null);
        var account = await db.LockAccountAsync(wanted, ct);
        var feed = await LockFeedAsync(feedId, ct);
        if (feed is null || feed.AccountId != account.Id || feed.State is not (FeedAccountState.First or FeedAccountState.On) || account.ClosedOn is not null || account.Source != BalanceSource.Transactions)
        {
            return (FetchedState.Dropped, null);
        }

        var connection = await (from b in db.FeedBanks join c in db.FeedConnections on b.ConnectionId equals c.Id where b.Id == feed.BankId select c).AsNoTracking().SingleAsync(ct);
        if (connection.IsPaused) return (FetchedState.Dropped, null);

        // From here on every id is one that is made with the home's own key.
        fetched = fetched with { Read = (await secrets.FeedPrintsAsync(ct)).Of(fetched.Read) };
        var draft = await db.Imports.SingleOrDefaultAsync(i => i.FeedAccountId == feedId && i.State == ImportState.Draft, ct);
        var before = draft is null ? null : FeedContent.Read(await ContentAsync(draft, ct));
        var today = theirs.Today;
        // One typed in by hand says nothing of the days before it.
        var last = await db.Transactions.Where(t => t.AccountId == account.Id && t.ImportId != null && t.Date <= today).MaxAsync(t => (DateOnly?)t.Date, ct);
        if (FeedDays.IsDoubted(fetched.Read, last, feed.DoubtedOn, today))
        {
            // Nothing is made of it: what waits goes on waiting, and the next fetch begins where this one did.
            (feed.DoubtedOn, feed.FetchedAt, feed.Trouble) = (feed.DoubtedOn ?? today, now, null);
            await db.SaveChangesAsync(ct);
            return (draft is null ? FetchedState.NothingNew : FetchedState.Waits, null);
        }

        if (fetched.Read.Rows.Count > 0) feed.DoubtedOn = null;
        var known = await KnownAsync(account.Id, ct);
        if (feed.MovedOn is null || fetched.Balance?.Cents != feed.BalanceCents || fetched.Read.Rows.Any(r => !known.ContainsKey(r.Id) && before?.Lines.Any(l => l.Id == r.Id) != true)) feed.MovedOn = today;
        var moved = await db.FeedAccounts.Where(f => f.BankId == feed.BankId && f.Id != feed.Id).MaxAsync(f => f.MovedOn, ct) is { } other && other > feed.MovedOn ? other : feed.MovedOn;
        DateOnly? balanceOn = fetched.Balance?.AsOf is { } at ? DateOnly.FromDateTime(household.Local(at)) : null;
        (var covers, (feed.LeapOn, feed.StopFrom, feed.StopUntil)) = FeedDays.Settle(FeedDays.CoversTo(fetched.Read, feed.CoveredTo ?? last, today, balanceOn, moved),
            feed.CoveredTo ?? last, fetched.Read.From, new(feed.LeapOn, feed.StopFrom, feed.StopUntil), today);
        var content = FeedContent.Of(fetched.Read, covers, fetched.Balance?.Cents, balanceOn, before);
        (feed.FetchedAt, feed.Trouble, feed.BalanceCents, feed.BalanceAsOf) = (now, null, fetched.Balance?.Cents, fetched.Balance?.AsOf);

        var similarDays = await SimilarDaysAsync(account.Id, ct);
        await LearnSignsAsync(feed, account, content, similarDays, ct);
        var reading = await PlanFeedAsync(feed, account, content, similarDays, null, ct);
        if (reading.Lacks)
        {
            content = content.Lacking(isInPlaceOfOne: draft is not null);
            reading = await PlanFeedAsync(feed, account, content, similarDays, null, ct);
        }

        if (reading.Plan.Doubts.Count > 0)
        {
            if (draft is null)
            {
                draft = NewFetch(feed, account.Id, connection, now);
                db.Imports.Add(draft);
            }

            draft.CreatedAt = now;
            draft.Content = secrets.Protect(content.ToBytes());
            await MarkAsync(feed, account.Id, content, ct);
            await db.SaveChangesAsync(ct);
            return (FetchedState.Waits, null);
        }

        var saving = FeedSaving.Alone(content, reading.Plan);
        if (saving.IsEmpty(reading.Known))
        {
            if (draft is not null) (draft.State, draft.Content) = (ImportState.Discarded, null);
            await AfterFetchAsync(reading, account, isAnswered: false, ct);
            await db.SaveChangesAsync(ct);
            await CloseAsync(feed, account.Id, content, ct);
            return (FetchedState.NothingNew, null);
        }

        var import = draft ?? NewFetch(feed, account.Id, connection, now);
        if (draft is null) db.Imports.Add(import);
        import.CreatedAt = now;
        await SaveFetchedAsync(import, account, reading, saving, null, isAnswered: false, ct);
        return (FetchedState.Saved, import.Id);
    }

    /// <summary>
    /// Gives the latest import from here the bank's closing balance, when it had none: it was read on the day of its last payment, and a day without news makes no import of its own.
    /// </summary>
    private async Task CloseAsync(FeedAccountEntity feed, Guid accountId, FeedContent content, CancellationToken ct)
    {
        if (content.Closing(feed.BalanceTurned) is not { } closing) return;
        var latest = await db.Imports.Where(i => i.FeedAccountId == feed.Id && i.AccountId == accountId && i.State == ImportState.Confirmed).OrderByDescending(i => i.CreatedAt).ThenByDescending(i => i.Id)
            .Select(i => (Guid?)i.Id).FirstOrDefaultAsync(ct);
        await db.Imports.Where(i => i.Id == latest && i.State == ImportState.Confirmed && i.BankBalanceOn == null)
            .ExecuteUpdateAsync(set => set.SetProperty(i => i.BankBalanceCents, closing.Cents).SetProperty(i => i.BankBalanceOn, closing.On), ct);
    }

    private static ImportEntity NewFetch(FeedAccountEntity feed, Guid accountId, FeedConnectionEntity connection, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(),
        AccountId = accountId,
        FeedAccountId = feed.Id,
        Match = ImportAccountMatch.Chosen,
        // Somebody matched the two, whatever their numbers say.
        MismatchAccepted = true,
        FileNumberPrint = feed.NumberPrint,
        FileBsbPrint = feed.BsbPrint,
        FileLastFour = feed.LastFour,
        FileKind = feed.Kind,
        FileAccountName = feed.Name,
        FileName = connection.Name,
        Format = ImportFormat.Feed,
        State = ImportState.Draft,
        CreatedBy = connection.AddedBy ?? Guid.Empty,
        CreatedAt = now,
    };

    /// <summary>Locks the account at the bank, after the account here. Null when it's gone.</summary>
    private async Task<FeedAccountEntity?> LockFeedAsync(Guid id, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM feed_accounts WHERE id = {id} FOR NO KEY UPDATE", ct);
        return await db.FeedAccounts.SingleOrDefaultAsync(f => f.Id == id, ct);
    }

    /// <summary>The ids that feeds have for an account's transactions.</summary>
    private async Task<Dictionary<string, Guid>> KnownAsync(Guid accountId, CancellationToken ct) =>
        await db.FeedIds.Where(i => i.AccountId == accountId).ToDictionaryAsync(i => i.FeedId, i => i.TransactionId, ct);

    /// <summary>What the account has around the days that were fetched, and wherever an id of the fetch's is, with every id that feeds have for it.</summary>
    private async Task<List<FeedExisting>> HereAsync(FeedAccountEntity feed, Guid accountId, FeedContent content, int similarDays, CancellationToken ct)
    {
        var around = Math.Max(similarDays, FeedPlan.ApartDays);
        var ids = content.Lines.Select(l => l.Id).Distinct().ToList();
        var from = content.Lines.Select(l => l.Date).Append(content.From).Min().AddDays(-around);
        var to = content.To.AddDays(around);
        var rows = await db.Transactions.Where(t => t.AccountId == accountId && ((t.Date >= from && t.Date <= to) || db.FeedIds.Any(i => i.TransactionId == t.Id && ids.Contains(i.FeedId))))
            .OrderBy(t => t.Date).ThenBy(t => t.Id).Select(t => new { t.Id, t.Date, t.AmountCents, t.MatchText, t.Occurrence, FileAt = db.Imports.Where(i => i.Id == t.ImportId && i.Format != ImportFormat.Feed).Select(i => (DateTimeOffset?)i.CreatedAt).FirstOrDefault(),
                IsFromFeed = db.Imports.Any(i => i.Id == t.ImportId && i.Format == ImportFormat.Feed) }).ToListAsync(ct);
        var (provider, today) = (await ProviderOfAsync(feed, ct) + ":", household.Today());
        var here = rows.Select(r => r.Id).ToList();
        var theirIds = (await db.FeedIds.Where(i => here.Contains(i.TransactionId)).OrderBy(i => i.FeedId).Select(i => new { i.TransactionId, i.FeedId, i.GoneOn }).ToListAsync(ct)).ToLookup(i => i.TransactionId);
        return rows.ConvertAll(r => new FeedExisting(r.Id, r.Date, r.AmountCents, r.MatchText, r.Occurrence, [.. theirIds[r.Id].Select(i => i.FeedId)],
            !theirIds.Contains(r.Id) && r.FileAt < feed.SettledAt && r.Date <= feed.CoveredTo && !(r.Date < feed.FetchFrom),
            theirIds[r.Id].Any(i => i.FeedId.StartsWith(provider, StringComparison.Ordinal) && !(i.GoneOn < today)), r.IsFromFeed));
    }

    private async Task<FeedReading> PlanFeedAsync(FeedAccountEntity feed, AccountEntity account, FeedContent content, int similarDays, IReadOnlySet<int>? insisted, CancellationToken ct)
    {
        var provider = await ProviderOfAsync(feed, ct);
        var here = await HereAsync(feed, account.Id, content, similarDays, ct);
        var hereIds = here.Select(e => e.Id).ToList();
        var answers = await db.ImportAnswers.Where(a => hereIds.Contains(a.TransactionId)).OrderBy(a => a.Id)
            .Select(a => new ExistingRow(a.TransactionId, a.Date, a.AmountCents, a.MatchText, a.BankId, 0, true)).ToListAsync(ct);
        var existing = FeedPlan.Existing(provider, content, here, answers);
        // Of what was left out only a print of the bank's words is kept: it is held against those of the words there are now.
        var prints = await secrets.FeedPrintsAsync(ct);
        var said = content.Lines.Select(l => MatchText.From(l.Words)).Distinct().ToDictionary(prints.Words);
        var leftOut = (await db.FeedLeftOut.AsNoTracking().Where(l => l.AccountId == account.Id).OrderBy(l => l.FeedId).ToListAsync(ct))
            .ConvertAll(l => new FeedLeft(l.FeedId, l.Date, l.AmountCents, said.GetValueOrDefault(l.BankWords ?? "", "?"), l.Payment));
        var file = content.ToFile(feed.AmountsTurned, feed.BalanceTurned, leftOut.Select(l => l.FeedId).ToHashSet(StringComparer.Ordinal), await theirs.LatestAsync(ct));
        var balance = await ComesToAsync(account, content.BalanceOn ?? content.To, ct);
        // A bank writes the same notes of no money on every loan.
        var payments = file with { Rows = [.. file.Rows.Where(r => r.AmountCents != 0)] };
        var state = new FeedState(feed.State == FeedAccountState.First, feed.AmountsTurned, feed.BalanceTurned, feed.CoveredTo, account.OpeningDate, feed.UnreadAccepted,
            payments.Rows.Count > 0 && await FindElsewhereAsync(account.Id, payments, ct) is { } elsewhere && elsewhere.Count > payments.Rows.Count(r => existing.Any(e => e.BankId == r.BankId)), feed.ShowNext);
        var plan = FeedPlan.Of(content, file, existing, similarDays, balance, state, insisted, here.Where(e => e.WasPassedOver).Select(e => e.Id).ToHashSet(), leftOut);
        var isFirst = !await db.Transactions.AnyAsync(t => t.AccountId == account.Id, ct);
        return new(feed, content, new(file, plan.Rows, isFirst), plan, await KnownAsync(account.Id, ct), FeedPlan.Lacks(content, here, plan.Rows));
    }

    /// <summary>What the ids of an account at a bank begin with.</summary>
    private async Task<string> ProviderOfAsync(FeedAccountEntity feed, CancellationToken ct) => (await secrets.FeedPrintsAsync(ct)).Provider(
        await (from b in db.FeedBanks join c in db.FeedConnections on b.ConnectionId equals c.Id where b.Id == feed.BankId select c.Provider).SingleAsync(ct));

    /// <summary>What an account comes to at the end of a day; null when it wasn't open then.</summary>
    private async Task<long?> ComesToAsync(AccountEntity account, DateOnly on, CancellationToken ct) =>
        (await balances.DetailAsync(db.Accounts.Where(a => a.Id == account.Id), on, ct)).GetValueOrDefault(account.Id)?.Cents;

    /// <summary>
    /// Finds out which way round the bank signs its amounts and its balance, as far as what is here says so. When payments that are known come the other way round than before, it isn't known any more.
    /// </summary>
    private async Task LearnSignsAsync(FeedAccountEntity feed, AccountEntity account, FeedContent content, int similarDays, CancellationToken ct)
    {
        var here = await HereAsync(feed, account.Id, content, similarDays, ct);
        var (wasKnown, isDebt) = (feed.AmountsTurned is not null, FeedSigns.IsDebt(account.Kind, feed.Kind));
        if (wasKnown)
        {
            var existing = FeedPlan.Existing(await ProviderOfAsync(feed, ct), content, here, []);
            if (FeedSigns.HaveTurned(content.ToFile(feed.AmountsTurned, null, new HashSet<string>(), await theirs.LatestAsync(ct)), existing)) feed.AmountsTurned = null;
        }

        // Known until now, and it no longer fits: then nothing is taken for granted on any account.
        feed.AmountsTurned ??= FeedSigns.Amounts(content.Lines, here, wasKnown || isDebt);
        if (feed.BalanceTurned is not null || content.BalanceCents is null) return;
        long? ours = null;
        if (feed.AmountsTurned is not null && (here.Count > 0 || await db.Transactions.AnyAsync(t => t.AccountId == account.Id, ct)))
        {
            // As it will be once the new ones are in.
            var reading = await PlanFeedAsync(feed, account, content, similarDays, null, ct);
            ours = await ComesToAsync(account, content.BalanceOn ?? content.To, ct) + reading.Plan.Rows.Where(p => p.State == RowState.New).Sum(p => p.Row.AmountCents);
        }

        feed.BalanceTurned = FeedSigns.Balance(content.BalanceCents, ours, isDebt);
    }

    /// <summary>
    /// Saves a fetch: its new rows, with their ids apart from any a file gave; the ids of those that are here already; and what somebody didn't want. The import, the account and the feed are locked.
    /// </summary>
    private async Task SaveFetchedAsync(
        ImportEntity import, AccountEntity account, FeedReading reading, FeedSaving saving, (DateOnly, long)? opening, bool isAnswered, CancellationToken ct)
    {
        await MoveOpeningAsync(import, account, opening, reading.Reading, [.. saving.Saved.Select(s => s.Row)], ct);
        var rules = await db.ActiveRulesAsync(ct);
        var rows = saving.Saved.Select(s => (Transaction: ToTransaction(s.Row with { Row = s.Row.Row with { BankId = null } }, import, rules, new Dictionary<string, Guid>()), s.FeedId)).ToList();
        await NumberAsync(account.Id, rows.ConvertAll(r => r.Transaction), ct);
        db.Transactions.AddRange(rows.Select(r => r.Transaction));
        await TickOlderAsync(import, rows.ConvertAll(r => r.Transaction), ct);

        var ids = await db.FeedIds.Where(i => i.AccountId == account.Id).ToDictionaryAsync(i => i.FeedId, ct);
        var recognised = new HashSet<Guid>();
        // How the bank wrote what a person took for one that is here, so that it can still be said to be another.
        var said = (isAnswered ? saving.SaidSame : []).ToDictionary(p => p.FeedId, p => p.Row.Row, StringComparer.Ordinal);
        foreach (var (id, transaction, isNew) in saving.Same.Select(s => (s.FeedId, s.Transaction, false)).Concat(rows.Select(r => (r.FeedId, r.Transaction.Id, true))))
        {
            if (ids.TryGetValue(id, out var given))
            {
                // Somebody said that the id is another payment's now, so it goes with that one.
                if (isNew && given.TransactionId != transaction) (given.TransactionId, given.ImportId, given.GoneOn, given.SaidDate, given.SaidCents, given.SaidWords) = (transaction, import.Id, null, null, null, null);
                else if (given.TransactionId == transaction) Say(given);
                continue;
            }

            ids[id] = new() { AccountId = account.Id, FeedId = id, TransactionId = transaction, ImportId = import.Id };
            db.FeedIds.Add(ids[id]);
            Say(ids[id]);
            if (!isNew) recognised.Add(transaction);
        }

        void Say(FeedIdEntity one)
        {
            if (said.GetValueOrDefault(one.FeedId) is { } row) (one.SaidDate, one.SaidCents, one.SaidWords) = (row.Date, row.AmountCents, row.Description);
        }

        await RememberFetchedAsync(import, saving, recognised, isAnswered, ct);
        await RememberLeftOutAsync(account.Id, saving, ct);
        var over = FeedPlan.LookedAtAgain(reading.Content, [.. ids.Values.Where(i => i.SaidDate is not null).Select(i => new FeedLeft(i.FeedId, i.SaidDate!.Value, i.SaidCents!.Value, MatchText.From(i.SaidWords!), Guid.NewGuid()))], saving);
        foreach (var id in over) (ids[id].SaidDate, ids[id].SaidCents, ids[id].SaidWords) = (null, null, null);
        await RememberNumberAsync(import, account, ct);

        import.State = ImportState.Confirmed;
        import.Content = null;
        import.RecordsShared = true;
        import.LinkDue = rows.Count > 0 ? time.GetUtcNow() : null;
        import.SavedCount = rows.Count;
        // Not the three weeks that every fetch looks back on.
        import.AlreadyImportedCount = recognised.Count - saving.SaidSame.Count(s => recognised.Contains(s.Row.SimilarTo!.Value));
        import.DuplicatesLeftOutCount = saving.SaidSame.Count;
        import.LeftOutCount = saving.LeftOut.Count;
        import.ProblemCount = reading.Content.Unread.Count;
        var closing = reading.Content.Closing(reading.Feed.BalanceTurned);
        (import.BankBalanceCents, import.BankBalanceOn) = (closing?.Cents, closing?.On);
        changes.Record(RecordTypes.Import, import.Id, "confirmed", FieldChange.Between([], Describe(import, account)));
        await db.SaveChangesAsync(ct);
        await AfterFetchAsync(reading, account, isAnswered, ct);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>What somebody left out, together with the ids it had before; and what they let in after all is left out no more.</summary>
    private async Task RememberLeftOutAsync(Guid accountId, FeedSaving saving, CancellationToken ct)
    {
        var before = await db.FeedLeftOut.Where(l => l.AccountId == accountId).ToListAsync(ct);
        var payments = before.ToDictionary(l => l.FeedId, l => l.Payment, StringComparer.Ordinal);
        var letIn = saving.LetIn.Select(id => payments[id]).ToHashSet();
        db.FeedLeftOut.RemoveRange(before.Where(l => letIn.Contains(l.Payment)));
        var prints = await secrets.FeedPrintsAsync(ct);
        db.FeedLeftOut.AddRange(saving.LeftOut.Select(l => new FeedLeftOutEntity
        {
            AccountId = accountId, FeedId = l.FeedId, Payment = l.Row.LeftOutId is { } id ? payments[id] : Guid.CreateVersion7(), Date = l.Row.Row.Date, AmountCents = l.Row.Row.AmountCents,
            Description = l.Row.Row.Description, BankWords = prints.Words(MatchText.From(l.Row.Row.Description)),
        }));
    }

    /// <summary>Gives each its number after the identical ones without a bank's id, which these all are: a feed's id is kept apart.</summary>
    private async Task NumberAsync(Guid accountId, IReadOnlyList<TransactionEntity> rows, CancellationToken ct)
    {
        var (days, amounts) = (rows.Select(r => r.Date).Distinct().ToList(), rows.Select(r => r.AmountCents).Distinct().ToList());
        var taken = (await db.Transactions.Where(t => t.AccountId == accountId && t.BankId == null && days.Contains(t.Date) && amounts.Contains(t.AmountCents))
            .Select(t => new { t.Date, t.AmountCents, t.MatchText, t.Occurrence }).ToListAsync(ct)).GroupBy(t => (t.Date, t.AmountCents, t.MatchText)).ToDictionary(g => g.Key, g => g.Max(t => t.Occurrence));
        foreach (var row in rows)
        {
            var key = (row.Date, row.AmountCents, row.MatchText);
            row.Occurrence = taken[key] = taken.GetValueOrDefault(key) + 1;
        }
    }

    /// <summary>
    /// What this fetch has too, so that undoing the file keeps it. Not what another fetch brought: every fetch has the last three weeks again, and taking one out would then take nothing out.
    /// </summary>
    private async Task RememberFetchedAsync(ImportEntity import, FeedSaving saving, HashSet<Guid> recognised, bool isAnswered, CancellationToken ct)
    {
        var fromFeeds = (await db.Transactions.Where(t => recognised.Contains(t.Id) && db.Imports.Any(i => i.Id == t.ImportId && i.Format == ImportFormat.Feed)).Select(t => t.Id).ToListAsync(ct)).ToHashSet();
        var wrote = saving.SaidSame.DistinctBy(s => s.Row.SimilarTo!.Value).ToDictionary(s => s.Row.SimilarTo!.Value, s => s.Row.Row);
        db.ImportRecognised.AddRange(recognised.Except(fromFeeds).Select(id => wrote.TryGetValue(id, out var row)
            ? new ImportRecognisedEntity { ImportId = import.Id, TransactionId = id, AsDate = row.Date, AsDescription = row.Description, AsAmountCents = row.AmountCents }
            : new ImportRecognisedEntity { ImportId = import.Id, TransactionId = id }));
        if (!isAnswered) return;
        // The id says it from now on. Only where the bank changed the amount or the day it has to be remembered that this is the same one, under this id.
        db.ImportAnswers.AddRange(saving.SaidSame.Select(s => new ImportAnswerEntity
        {
            Id = Guid.CreateVersion7(), ImportId = import.Id, TransactionId = s.Row.SimilarTo!.Value, Date = s.Row.Row.Date, AmountCents = s.Row.Row.AmountCents,
            MatchText = MatchText.From(s.Row.Row.Description), BankId = s.Row.SameBankId ? s.FeedId : null,
        }));
    }

    /// <summary>What is known of the account at the bank once a fetch is in, or had nothing new: how far it's here whole, what the bank no longer shows, and whether the balances agree.</summary>
    private async Task AfterFetchAsync(FeedReading reading, AccountEntity account, bool isAnswered, CancellationToken ct)
    {
        var (feed, content, today) = (reading.Feed, reading.Content, household.Today());
        if (feed.State == FeedAccountState.First) (feed.State, feed.FetchFrom) = (FeedAccountState.On, content.From);
        // Seen now, or the bank hasn't what was asked for.
        if (isAnswered || content is { IsWhole: true, IsBelieved: true }) feed.ShowNext = false;
        if (content.CoversTo > (feed.CoveredTo ?? DateOnly.MinValue)) feed.CoveredTo = content.CoversTo;
        if (content is { IsWhole: true, IsBelieved: true }) feed.SettledAt = feed.FetchedAt;

        await MarkAsync(feed, account.Id, content, ct);
        await CompareAsync(feed, account, content.BalanceCents, content.BalanceOn, today, ct);
        feed.GoOnWithout(content.Unread, isAnswered);
    }

    /// <summary>How the bank writes what is here by its ids, and what it no longer shows of what it had. That is so whether or not the fetch waits, so that by the next day it is believed.</summary>
    private async Task MarkAsync(FeedAccountEntity feed, Guid accountId, FeedContent content, CancellationToken ct)
    {
        var there = content.Lines.Where(l => !l.IsGone).DistinctBy(l => l.Id).ToDictionary(l => l.Id, StringComparer.Ordinal);
        if (feed.AmountsTurned is { } turned)
        {
            var (prints, ids) = (await secrets.FeedPrintsAsync(ct), there.Keys.ToList());
            foreach (var one in await db.FeedIds.Where(i => i.AccountId == accountId && ids.Contains(i.FeedId)).ToListAsync(ct))
            {
                var line = there[one.FeedId];
                (one.BankDate, one.BankCents, one.BankWords) = (line.Date, turned ? -line.Cents : line.Cents, prints.Words(MatchText.From(line.Words)));
            }
        }

        if (!content.IsWhole) return;
        var (provider, today) = (await ProviderOfAsync(feed, ct) + ":", household.Today());
        var its = await (from i in db.FeedIds join t in db.Transactions on i.TransactionId equals t.Id
                         where i.AccountId == accountId && t.Date >= content.From && t.Date <= content.To && i.FeedId.StartsWith(provider) select i).ToListAsync(ct);
        foreach (var one in its.GroupBy(i => i.TransactionId))
        {
            var isGone = !one.Any(i => there.ContainsKey(i.FeedId));
            foreach (var id in one) id.GoneOn = isGone ? id.GoneOn ?? today : null;
        }
    }

    /// <summary>Counts for how many fetches the bank's balance hasn't been what the account comes to. Nothing is changed to make them agree: a wrong opening and a payment that the bank never listed look the same, so somebody says which it is.</summary>
    private async Task CompareAsync(FeedAccountEntity feed, AccountEntity account, long? bank, DateOnly? on, DateOnly today, CancellationToken ct)
    {
        if (feed.BalanceTurned is not { } turned || bank is not { } cents) return;
        var ours = await ComesToAsync(account, on ?? today, ct);
        if (ours is { } here) feed.Compared(here - (turned ? -cents : cents), today);
    }

    /// <summary>The account at the bank that a waiting fetch is from, locked, after the account here. FAILED_PRECONDITION when it isn't matched to that any more.</summary>
    private async Task<FeedAccountEntity> RequireFeedAsync(ImportEntity import, CancellationToken ct) =>
        (import.FeedAccountId is { } id ? await LockFeedAsync(id, ct) : null) is { } feed && feed.AccountId == import.AccountId
            ? feed : throw RpcErrors.Precondition("This account isn’t fetched from the bank any more.");

    /// <summary>Confirms a waiting fetch as somebody ticked it.</summary>
    private async Task ConfirmFetchedAsync(ImportEntity import, AccountEntity account, ConfirmImportRequest request, (DateOnly, long)? opening, CancellationToken ct)
    {
        var feed = await RequireFeedAsync(import, ct);
        var content = FeedContent.Read(await ContentAsync(import, ct));
        if (feed.AmountsTurned is null && content.HasAmounts) throw RpcErrors.Precondition("Say first which way round the bank writes its amounts.");
        if (feed.BalanceTurned is null && content.BalanceCents is not (null or 0)) throw RpcErrors.Precondition("Say first which way round the bank writes its balance.");

        var (included, excluded) = (request.IncludeLines.ToHashSet(), request.ExcludeLines.ToHashSet());
        var similarDays = await SimilarDaysAsync(account.Id, ct);
        var reading = await PlanFeedAsync(feed, account, content, similarDays, null, ct);
        if (request.PlanToken.Length > 0 && request.PlanToken != PlanToken(reading.Reading)) throw RpcErrors.Stale();
        var insisted = reading.Plan.Rows.Where(p => (p.Answered || p.WasLeftOut) && included.Contains(p.Row.Line)).Select(p => p.Row.Line).ToHashSet();
        if (insisted.Count > 0) reading = await PlanFeedAsync(feed, account, content, similarDays, insisted, ct);
        RequireSaneChoice(reading.Reading, included, excluded);
        await SaveFetchedAsync(import, account, reading, FeedSaving.Of(content, reading.Plan.Rows, included, excluded), opening, isAnswered: request.PlanToken.Length > 0, ct);
    }

    /// <summary>
    /// Somebody took out what a feed brought: nothing more is fetched into that account until somebody starts it again, and then it is shown first. That is so for whatever fetches into it now, which
    /// would otherwise bring the same back under other ids.
    /// </summary>
    /// <param name="earliest">The first day of what goes.</param>
    private async Task StopFeedAsync(ImportEntity import, DateOnly? earliest, CancellationToken ct)
    {
        if (import.Format != ImportFormat.Feed || await db.FeedAccounts.Where(f => f.AccountId == import.AccountId).Select(f => (Guid?)f.Id).SingleOrDefaultAsync(ct) is not { } id
            || await LockFeedAsync(id, ct) is not { } feed || feed.AccountId != import.AccountId) return;
        (feed.State, feed.CoveredTo, feed.SettledAt, feed.OffSince, feed.OffCount, feed.AgreedTo) = (FeedAccountState.TakenOut, null, null, null, 0, null);
        (feed.LeapOn, feed.StopFrom, feed.StopUntil) = (null, null, null);
        await PendingPayments.ForgetAsync(db, [feed.Id], ct);
        // It may have saved nothing, and only found what was here: then the days it began with still count.
        feed.FetchFrom = FeedDays.Again(feed.FetchFrom, earliest);
        foreach (var draft in await db.Imports.Where(i => i.FeedAccountId == id && i.State == ImportState.Draft).ToListAsync(ct)) (draft.State, draft.Content) = (ImportState.Discarded, null);
        // With nothing left that was read that way round, it is asked again.
        if (!await HasSavedAsync(id, ct)) (feed.AmountsTurned, feed.BalanceTurned) = (null, null);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Whether anything that came of an account at a bank is still in. The import being taken out doesn't count.</summary>
    private Task<bool> HasSavedAsync(Guid feedAccount, CancellationToken ct) => db.Imports.AnyAsync(i => i.FeedAccountId == feedAccount && i.State == ImportState.Confirmed, ct);

    /// <summary>
    /// The payments that were taken for the same as the week before's, by a rule that looked a whole week apart, where the bank's balance proves otherwise: with all of them the account comes to just what the
    /// bank says, and without them it doesn't. Everything else stays for a person to say.
    /// </summary>
    internal async Task<IReadOnlyList<(Guid Account, string FeedId)>> WeekApartAsync(CancellationToken ct)
    {
        var taken = await (
            from i in db.FeedIds.AsNoTracking()
            join t in db.Transactions on i.TransactionId equals t.Id
            join f in db.FeedAccounts on i.AccountId equals f.AccountId
            where i.SaidDate == t.Date.AddDays(7) && i.SaidCents == t.AmountCents && f.State == FeedAccountState.On && f.BalanceCents != null && f.BalanceTurned != null
            select new { i.AccountId, i.FeedId, Cents = t.AmountCents, Bank = f.BalanceTurned == true ? -f.BalanceCents!.Value : f.BalanceCents!.Value }).ToListAsync(ct);
        var found = new List<(Guid, string)>();
        foreach (var those in taken.GroupBy(t => t.AccountId))
        {
            var account = await db.Accounts.AsNoTracking().SingleAsync(a => a.Id == those.Key, ct);
            if (account.ClosedOn is not null || account.Source != BalanceSource.Transactions || those.Sum(t => t.Cents) is var all && all == 0) continue;
            if (await ComesToAsync(account, household.Today(), ct) + all == those.First().Bank) found.AddRange(those.Select(t => (those.Key, t.FeedId)));
        }

        return found;
    }

    /// <summary>
    /// A person took a payment of the bank's for one that is here, and says now that it is another: it goes in by itself, into the import that found it, with its id. The one it was taken for stays.
    /// </summary>
    internal async Task SeparateAsync(Guid accountId, string feedId, CancellationToken ct)
    {
        Guid saved;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var importId = await db.FeedIds.Where(i => i.AccountId == accountId && i.FeedId == feedId).Select(i => (Guid?)i.ImportId).SingleOrDefaultAsync(ct) ?? throw RpcErrors.NotFound("Payment");
            var import = await LockAsync(importId, ct);
            var account = RequireTransactions((await db.LockAccountAsync(accountId, ct)).RequireOpen());
            var given = await db.FeedIds.SingleOrDefaultAsync(i => i.AccountId == accountId && i.FeedId == feedId && i.ImportId == importId, ct);
            if (given is not { SaidDate: { } date, SaidCents: { } cents, SaidWords: { } words }) throw RpcErrors.Precondition("This was put in already, or isn’t taken for another any more.");
            if (date < account.OpeningDate) throw RpcErrors.Precondition("This is from before the account opens here. Change when it opens first.");

            var row = ToTransaction(new(new(1, date, cents, words, null), RowState.New, 1, null), import, await db.ActiveRulesAsync(ct), new Dictionary<string, Guid>());
            await NumberAsync(accountId, [row], ct);
            db.Transactions.Add(row);
            var taken = given.TransactionId;
            (given.TransactionId, given.GoneOn, given.SaidDate, given.SaidCents, given.SaidWords) = (row.Id, null, null, null, null);
            import.SavedCount++;
            import.DuplicatesLeftOutCount = Math.Max(0, import.DuplicatesLeftOutCount - 1);
            import.LinkDue = time.GetUtcNow();
            changes.Record(RecordTypes.Transaction, row.Id, "created", FieldChange.Between([], [new("account", account.Name), new("date", date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), new("amount_cents", cents.ToString(CultureInfo.InvariantCulture)), new("description", words)]));
            await db.SaveChangesAsync(ct);
            var match = MatchText.From(words);
            await db.ImportAnswers.Where(a => a.TransactionId == taken && a.Date == date && a.AmountCents == cents && a.MatchText == match).ExecuteDeleteAsync(ct);
            // It no longer has that one, so taking the file out takes it too.
            if (!await db.FeedIds.AnyAsync(i => i.TransactionId == taken && i.ImportId == importId, ct)) await db.ImportRecognised.Where(r => r.ImportId == importId && r.TransactionId == taken).ExecuteDeleteAsync(ct);
            await transaction.CommitAsync(ct);
            saved = importId;
        }

        await LinkedAsync(saved, ct);
    }

    /// <summary>A waiting fetch and what saving it would do, to show.</summary>
    private async Task<FeedReading> ReadFetchAsync(ImportEntity import, CancellationToken ct)
    {
        var feed = await db.FeedAccounts.AsNoTracking().SingleOrDefaultAsync(f => f.Id == import.FeedAccountId && f.AccountId == import.AccountId, ct)
            ?? throw RpcErrors.Precondition("This account isn’t fetched from the bank any more.");
        var account = await db.Accounts.AsNoTracking().SingleAsync(a => a.Id == import.AccountId, ct);
        return await PlanFeedAsync(feed, account, FeedContent.Read(await ContentAsync(import, ct)), await SimilarDaysAsync(account.Id, ct), null, ct);
    }

    /// <summary>What a page says of a waiting fetch, beside its rows.</summary>
    private async Task<ImportFetch> ToMessageAsync(FeedReading reading, CancellationToken ct)
    {
        var (feed, content) = (reading.Feed, reading.Content);
        var asked = feed.AmountsTurned is null ? content.Lines.Where(l => !l.IsGone && l.Cents != 0).MaxBy(l => Math.Abs(l.Cents)) : null;
        var message = new ImportFetch
        {
            FeedAccountId = feed.Id.ToString(), From = content.From.ToProto(), To = content.To.ToProto(), IsWhole = content.IsWhole, UnreadableCount = content.Unread.Count,
            Reasons = { reading.Plan.Doubts.Select(d => d switch
            {
                FeedDoubt.First => FetchReason.First,
                FeedDoubt.Signs => FetchReason.Signs,
                FeedDoubt.MayBeHere => FetchReason.MayBeHere,
                FeedDoubt.Changed => FetchReason.Changed,
                FeedDoubt.Ids => FetchReason.Ids,
                FeedDoubt.Unreadable => FetchReason.Unreadable,
                FeedDoubt.NotWhole => FetchReason.NotWhole,
                FeedDoubt.Old => FetchReason.Old,
                FeedDoubt.Disputed => FetchReason.Disputed,
                FeedDoubt.LeftOut => FetchReason.LeftOut,
                FeedDoubt.Asked => FetchReason.Asked,
                _ => FetchReason.Elsewhere,
            }) },
            AsksAmounts = feed.AmountsTurned is null && content.HasAmounts,
            AsksBalance = feed.BalanceTurned is null && content.BalanceCents is not (null or 0),
            MayTurn = !await HasSavedAsync(feed.Id, ct),
        };
        if (feed.AmountsTurned is { } amounts) message.AmountsTurned = amounts;
        if (feed.BalanceTurned is { } balance && content.BalanceCents is not (null or 0)) message.BalanceTurned = balance;
        if (asked is not null) message.Example = new ImportRow { Line = asked.Line, Date = asked.Date.ToProto(), AmountCents = asked.Cents, Description = asked.Words };
        if (content.BalanceCents is { } bank) message.BankBalanceCents = bank;
        return message;
    }
}
