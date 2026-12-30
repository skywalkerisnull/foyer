using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Accounts;
using Prospera.Server.Data;
using Prospera.Server.Imports;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Feeds;

/// <summary>An account's pending payments, and what it comes to with them.</summary>
/// <param name="Rows">Newest first; none when the list is old.</param>
/// <param name="AfterCents">Our settled balance with the ones shown. Only while that is <see cref="PendingState.Current"/>.</param>
/// <param name="TwiceCents">What of it may be here already.</param>
internal sealed record PendingView(Guid AccountId, DateTimeOffset ReadAt, PendingState State, bool IsWayKnown, IReadOnlyList<PendingRow> Rows, long? AfterCents, long TwiceCents);

/// <summary>
/// The payments that a bank has and hasn't settled. They change and vanish, so they are kept apart from everything else: no transaction, import, balance, budget, forecast or assistant has them. Each
/// answer takes the place of the one before.
/// </summary>
public sealed class PendingPayments(ProsperaDbContext db, ImportSecrets secrets, AccountBalances balances, HouseholdClock household, ISettings settings, TimeProvider time)
{
    /// <summary>Puts a whole answer in the place of an account's list, unless the round has lost the connection meanwhile.</summary>
    internal async Task WriteAsync(Guid feedAccount, Guid claim, IReadOnlyList<FeedPendingRow> rows, CancellationToken ct)
    {
        var prints = await secrets.FeedPrintsAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var now = time.GetUtcNow();
        if ((await db.Database.SqlQuery<int>($"SELECT 1 AS \"Value\" FROM feed_turns WHERE claimed_by = {claim} FOR UPDATE").ToListAsync(ct)).Count == 0) return;
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM feed_accounts WHERE id = {feedAccount} FOR NO KEY UPDATE", ct);
        var isRead = await db.FeedAccounts.Where(f => f.Id == feedAccount && f.AccountId != null && (f.State == FeedAccountState.First || f.State == FeedAccountState.On))
            .ExecuteUpdateAsync(set => set.SetProperty(f => f.PendingReadAt, now), ct) > 0;
        if (!isRead) return;
        await db.FeedPending.Where(p => p.FeedAccountId == feedAccount).ExecuteDeleteAsync(ct);
        db.FeedPending.AddRange(rows.Select((r, place) => new FeedPendingEntity
        {
            FeedAccountId = feedAccount, Place = place, FeedId = r.Id is { } id ? prints.Id(id) : null, Date = r.Date, AmountCents = r.AmountCents, Description = r.Description,
        }));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>Forgets the lists of some accounts at a bank, in whatever transaction there is.</summary>
    internal static async Task ForgetAsync(ProsperaDbContext db, IReadOnlyCollection<Guid> feedAccounts, CancellationToken ct)
    {
        await db.FeedPending.Where(p => feedAccounts.Contains(p.FeedAccountId)).ExecuteDeleteAsync(ct);
        foreach (var feed in db.FeedAccounts.Local.Where(f => feedAccounts.Contains(f.Id))) feed.PendingReadAt = null;
        var loaded = db.FeedAccounts.Local.Select(f => f.Id).ToHashSet();
        var others = feedAccounts.Where(f => !loaded.Contains(f)).ToList();
        if (others.Count > 0) await db.FeedAccounts.Where(f => others.Contains(f.Id) && f.PendingReadAt != null).ExecuteUpdateAsync(set => set.SetProperty(f => f.PendingReadAt, (DateTimeOffset?)null), ct);
    }

    /// <summary>The accounts that have any, with a few questions of the database however many accounts there are. None while they aren't to be shown.</summary>
    /// <param name="only">One account here; null for all.</param>
    internal async Task<IReadOnlyList<PendingView>> ReadAsync(Guid? only, CancellationToken ct)
    {
        if (!settings.Get(ProsperaSettings.ShowPending)) return [];
        var feeds = await (
            from f in db.FeedAccounts.AsNoTracking()
            join a in db.Accounts on f.AccountId equals a.Id
            where f.PendingReadAt != null && a.ClosedOn == null && a.Source == BalanceSource.Transactions && (only == null || a.Id == only) && db.FeedPending.Any(p => p.FeedAccountId == f.Id)
            orderby a.Name, a.Id
            select f).ToListAsync(ct);
        if (feeds.Count == 0) return [];

        var (feedIds, accounts, today) = (feeds.ConvertAll(f => f.Id), feeds.ConvertAll(f => f.AccountId!.Value), household.Today());
        var rows = (await db.FeedPending.AsNoTracking().Where(p => feedIds.Contains(p.FeedAccountId)).OrderBy(p => p.Place).ToListAsync(ct)).ToLookup(p => p.FeedAccountId);
        var waiting = (await db.Imports.Where(i => i.FeedAccountId != null && feedIds.Contains(i.FeedAccountId.Value) && i.State == ImportState.Draft).Select(i => i.FeedAccountId!.Value).ToListAsync(ct)).ToHashSet();
        var (from, to) = (rows.SelectMany(r => r).Min(r => r.Date).AddDays(-PendingPlan.NearDays), rows.SelectMany(r => r).Max(r => r.Date).AddDays(PendingPlan.NearDays));
        // One that is dated later than today isn't in the balance, so nothing counts twice for it.
        var settled = (await db.Transactions.Where(t => accounts.Contains(t.AccountId) && t.Date >= from && t.Date <= to && t.Date <= today)
            .Select(t => new { t.AccountId, Row = new SettledRow(t.Id, t.Date, t.AmountCents, t.MatchText) }).ToListAsync(ct)).ToLookup(t => t.AccountId, t => t.Row);
        var ids = rows.SelectMany(r => r).Select(r => r.FeedId).OfType<string>().Distinct().ToList();
        var known = (await db.FeedIds.Where(i => accounts.Contains(i.AccountId) && ids.Contains(i.FeedId)).Select(i => new { i.AccountId, i.FeedId, i.TransactionId }).ToListAsync(ct)).ToLookup(i => i.AccountId);

        var views = new List<PendingView>();
        foreach (var feed in feeds)
        {
            var (account, isWayKnown, readAt) = (feed.AccountId!.Value, feed.AmountsTurned is not null, feed.PendingReadAt!.Value);
            var all = rows[feed.Id].Select(r => new PendingRow(r.FeedId, r.Date, feed.AmountsTurned == true ? -r.AmountCents : r.AmountCents, r.Description)).ToList();
            var (shown, twice) = PendingPlan.Of(all, settled[account], known[account].ToDictionary(i => i.FeedId, i => i.TransactionId, StringComparer.Ordinal), isWayKnown);
            if (shown.Count == 0) continue;
            var state = PendingPlan.StateOf((readAt, DateOnly.FromDateTime(household.Local(readAt))), feed.FetchedAt, feed.SettledAt, feed.CoveredTo, shown.Max(r => r.Date), waiting.Contains(feed.Id), isWayKnown, today);
            views.Add(new(account, readAt, state, isWayKnown, state == PendingState.Old ? [] : shown, null, state == PendingState.Current ? twice : 0));
        }

        var current = views.Where(v => v.State == PendingState.Current).Select(v => v.AccountId).ToList();
        if (current.Count == 0) return views;
        var ours = await balances.DetailAsync(db.Accounts.Where(a => current.Contains(a.Id)), today, ct);
        return views.ConvertAll(v => v.State == PendingState.Current && ours.TryGetValue(v.AccountId, out var balance) ? v with { AfterCents = balance.Cents + v.Rows.Sum(r => r.Cents) } : v);
    }

    internal static PendingAccount ToMessage(PendingView view)
    {
        var message = new PendingAccount
        {
            AccountId = view.AccountId.ToString(), ReadAt = Google.Protobuf.WellKnownTypes.Timestamp.FromDateTimeOffset(view.ReadAt), IsWayKnown = view.IsWayKnown, TwiceCents = view.TwiceCents,
            Doubt = view.State switch
            {
                PendingState.Current => PendingDoubt.Unspecified,
                PendingState.Old => PendingDoubt.Old,
                PendingState.Waits => PendingDoubt.Waits,
                PendingState.Behind => PendingDoubt.Behind,
                PendingState.WayUnknown => PendingDoubt.WayUnknown,
                _ => PendingDoubt.NotWhole,
            },
            Payments = { view.Rows.Select(r => new PendingPayment { Date = r.Date.ToProto(), AmountCents = view.IsWayKnown ? r.Cents : Math.Abs(r.Cents), Description = r.Words }) },
        };
        if (view.AfterCents is { } after) message.AfterPendingCents = after;
        return message;
    }
}
