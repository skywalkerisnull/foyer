using Google.Protobuf.WellKnownTypes;
using Microsoft.AspNetCore.Authorization;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Accounts;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Transactions;

/// <summary>Transfers that are certain from those people confirmed: what they are, linking them, and undoing that together.</summary>
public sealed partial class TransactionGrpcService
{
    public override async Task<ListLearntTransfersResponse> ListLearntTransfers(ListLearntTransfersRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var plan = await LearntTransfers.PlanAsync(db, await LearntTransfers.ReadAsync(db, ct), null, ct);
        var response = new ListLearntTransfersResponse();
        if (plan.IsEmpty) return response;
        var ids = plan.Pairs.SelectMany(p => new[] { p.OutId, p.InId }).Concat(plan.OneSided.Select(s => s.Id)).ToArray();
        var sides = await db.Transactions.Where(t => ids.Contains(t.Id)).Select(t => new { t.Id, t.AccountId, IsOut = t.AmountCents < 0 }).ToDictionaryAsync(t => t.Id, ct);
        // One that was removed in between is left out.
        var ways = plan.Pairs.Where(p => sides.ContainsKey(p.OutId) && sides.ContainsKey(p.InId)).Select(p => (From: sides[p.OutId].AccountId, To: sides[p.InId].AccountId, Waits: false))
            .Concat(plan.OneSided.Where(s => sides.ContainsKey(s.Id)).Select(s => sides[s.Id] is { IsOut: true } paid ? (From: paid.AccountId, To: s.OtherAccountId, Waits: true) : (From: s.OtherAccountId, To: sides[s.Id].AccountId, Waits: true)));
        response.Routes.AddRange(ways.GroupBy(w => (w.From, w.To))
            .Select(g => new LearntRoute { FromAccountId = g.Key.From.ToString(), ToAccountId = g.Key.To.ToString(), Count = g.Count(), WaitingCount = g.Count(w => w.Waits) })
            .OrderByDescending(r => r.Count).ThenBy(r => r.FromAccountId, StringComparer.Ordinal).ThenBy(r => r.ToAccountId, StringComparer.Ordinal));
        // What is taken by its words alone is shown, each one, before anyone says yes to it.
        var other = plan.OneSided.ToDictionary(o => o.Id, o => o.OtherAccountId.ToString());
        foreach (var side in await NewestAsync([.. other.Keys], ct))
        {
            var (from, to) = side.AmountCents < 0 ? (side.AccountId, other[Guid.Parse(side.Id)]) : (other[Guid.Parse(side.Id)], side.AccountId);
            response.Routes.Single(r => r.FromAccountId == from && r.ToAccountId == to).Waiting.Add(side);
        }

        return response;
    }

    public override async Task<ListAlikeTransactionsResponse> ListAlikeTransactions(ListAlikeTransactionsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var id = read.Id("transaction_id", request.TransactionId);
        var accountId = read.OptionalId("account_id", request.AccountId);
        read.ThrowIfInvalid();
        var one = await db.Transactions.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, ct) ?? throw RpcErrors.NotFound("Transaction");
        var words = await LearntTransfers.WordsAsync(db, ct);
        var alike = await LearntTransfers.AlikeAsync(db, one, words, ct);
        if (accountId is { } other && alike.Count > 0)
        {
            var plan = await LearntTransfers.AlikePlanAsync(db, one, other, ct);
            var goes = plan.Pairs.SelectMany(p => new[] { p.OutId, p.InId }).Concat(plan.OneSided.Select(s => s.Id)).ToHashSet();
            alike = [.. alike.Where(goes.Contains)];
        }

        return new() { Transactions = { await NewestAsync(alike, ct) } };
    }

    private async Task<IReadOnlyList<Transaction>> NewestAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) => ids.Count == 0 ? []
        : await ToMessagesAsync(await db.Transactions.AsNoTracking().Where(t => ids.Contains(t.Id)).OrderByDescending(t => t.Date).ThenByDescending(t => t.Id).ToListAsync(ct), ct);

    /// <summary>
    /// The account of a person's that isn't here yet and is only a name, made when there is none. It opens on the day of the oldest transaction there is, so that what
    /// goes there waits for its other side. The caller has a database transaction open.
    /// </summary>
    private async Task<Guid> NamedAccountAsync(Guid personId, CancellationToken ct)
    {
        // Two who ask at once get the same one.
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM people WHERE id = {personId} FOR UPDATE", ct);
        var person = await db.People.AsNoTracking().SingleOrDefaultAsync(p => p.Id == personId, ct) ?? throw RpcErrors.NotFound("Person");
        var there = await db.Accounts.Where(NamedAccounts.IsOnlyAName(db)).Where(a => a.Shares.Any(s => s.PersonId == personId)).OrderBy(a => a.Id).Select(a => (Guid?)a.Id).FirstOrDefaultAsync(ct);
        if (there is { } found) return found;
        var today = clock.Today();
        var oldest = await db.Transactions.MinAsync(t => (DateOnly?)t.Date, ct) is { } first && first < today ? first : today;
        const string ending = "'s account";
        var name = person.DisplayName.Length + ending.Length <= AccountEntity.NameMax ? person.DisplayName : person.DisplayName[..(AccountEntity.NameMax - ending.Length)];
        var added = await accountService.AddAsync(new()
        {
            Name = name + ending, Kind = AccountKind.Transaction, Source = BalanceSource.Transactions, OpeningDate = oldest.ToProto(),
            Owners = { new AccountOwner { PersonId = personId.ToString(), BasisPoints = OwnershipShares.Whole } },
        }, ct);
        return added.Id;
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<LinkLearntTransfersResponse> LinkLearntTransfers(LinkLearntTransfersRequest request, ServerCallContext context)
    {
        await current.RequireAsync(context.CancellationToken);
        return new() { Lot = await linker.LinkLearntAsync(request.OneSide, context.CancellationToken) };
    }

    private const int LotsListed = 10;

    public override async Task<ListLinkedLotsResponse> ListLinkedLots(ListLinkedLotsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var older = db.LinkLots.AsNoTracking();
        if (request.PageToken.Length > 0)
        {
            var id = RpcErrors.ParseId("page_token", request.PageToken);
            var last = await db.LinkLots.AsNoTracking().SingleOrDefaultAsync(l => l.Id == id, ct) ?? throw RpcErrors.NotFound("What was linked");
            older = older.Where(l => l.At < last.At || (l.At == last.At && l.Id.CompareTo(last.Id) < 0));
        }

        var lots = await older.Where(l => db.Transactions.Any(t => t.LinkLotId == l.Id && t.LinkedBy == (l.Origin == LinkLotOrigin.ZeroedOut ? LinkSource.Person : LinkSource.Prospera))).OrderByDescending(l => l.At).ThenByDescending(l => l.Id).Take(LotsListed + 1).ToListAsync(ct);
        var response = new ListLinkedLotsResponse { NextPageToken = lots.Count > LotsListed ? lots[LotsListed - 1].Id.ToString() : "" };
        foreach (var lot in lots.Take(LotsListed))
        {
            var left = await LeftOfAsync(lot, tracked: false, ct);
            if (left.Count == 0) continue;
            response.Lots.Add(new LinkedLot
            {
                Count = left.Count, WaitingCount = left.Marked.Count, Token = lot.Id.ToString(), LinkedAt = Timestamp.FromDateTimeOffset(lot.At),
                Origin = lot.Origin switch
                {
                    LinkLotOrigin.Arrived => LinkedLotOrigin.Arrived,
                    LinkLotOrigin.Asked => LinkedLotOrigin.Asked,
                    LinkLotOrigin.Followed => LinkedLotOrigin.Followed,
                    LinkLotOrigin.ZeroedOut => LinkedLotOrigin.ZeroedOut,
                    _ => LinkedLotOrigin.Alike,
                },
            });
        }

        return response;
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<UndoLinkedLotResponse> UndoLinkedLot(UndoLinkedLotRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("token", request.Token);
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var accounts = await db.LockAccountsAsync(await db.Accounts.Select(a => a.Id).ToListAsync(ct), ct);
        var lot = await db.LinkLots.AsNoTracking().SingleOrDefaultAsync(l => l.Id == id, ct) ?? throw RpcErrors.NotFound("What was linked");
        var left = await LeftOfAsync(lot, tracked: true, ct);
        // Those a person said were like another may only have been said of the wrong account: they can be said again.
        var forGood = lot.Origin != LinkLotOrigin.Alike;
        await TransferLinks.ClearAsync(db, changes, left.Linked, accounts, ct, undone: forGood, waiting: left.WaitAgain);
        if (left.Marked.Count > 0)
        {
            foreach (var row in left.Marked)
            {
                changes.Record(RecordTypes.Transaction, row.Id, "unlinked", [new("transfer_account", accounts[row.TransferAccountId!.Value].Name, null)]);
                (row.TransferAccountId, row.LinkedBy, row.LinkedReason, row.LinkLotId) = (null, forGood ? LinkSource.Undone : LinkSource.None, "", null);
            }

            await PaymentSettler.DissolveAsync(db, changes, left.Marked, ct);
            await ClearedCategories.RestoreAsync(db, changes, left.Marked, ct);
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Count = left.Count };
    }

    /// <summary>What a lot still has that nobody changed since, and is on open accounts.</summary>
    /// <param name="Linked">Both sides of each of its links.</param>
    /// <param name="WaitAgain">Those of them that were marked before, by a person or an earlier lot.</param>
    /// <param name="Marked">What it marked that still waits.</param>
    private sealed record LeftOfLot(IReadOnlyList<TransactionEntity> Linked, IReadOnlyCollection<Guid> WaitAgain, IReadOnlyList<TransactionEntity> Marked)
    {
        public int Count => (Linked.Count / 2) + Marked.Count;
    }

    private async Task<LeftOfLot> LeftOfAsync(LinkLotEntity lot, bool tracked, CancellationToken ct)
    {
        var transactions = tracked ? db.Transactions : db.Transactions.AsNoTracking();
        var open = transactions.Where(t => db.Accounts.Any(a => a.Id == t.AccountId && a.ClosedOn == null));
        // What a person has said since is theirs, even where an older version of Prospera left the lot's id on it. What a person zeroed out together was theirs from the start.
        var by = lot.Origin == LinkLotOrigin.ZeroedOut ? LinkSource.Person : LinkSource.Prospera;
        var made = await open.Where(t => t.LinkLotId == lot.Id && t.LinkedBy == by && (t.TransferId != null || t.TransferAccountId != null)).ToListAsync(ct);
        var ids = made.Where(t => t.TransferId is not null).Select(t => t.TransferId).Distinct().ToArray();
        var sides = await open.Where(t => ids.Contains(t.TransferId)).ToListAsync(ct);
        var others = sides.Where(s => s.LinkedBy == LinkSource.Prospera).Select(s => s.LinkLotId).OfType<Guid>().Distinct().ToArray();
        var later = await db.LinkLots.Where(l => others.Contains(l.Id) && l.Id != lot.Id && l.At > lot.At).Select(l => l.Id).ToListAsync(ct);
        // One it only marked, and that a later lot found the other side of, is that lot's to undo.
        var pairs = sides.GroupBy(s => s.TransferId).Where(p => p.Count() == 2 && !p.Any(s => s.LinkedBy == LinkSource.Prospera && s.LinkLotId is { } its && later.Contains(its))).ToList();
        return new([.. pairs.SelectMany(p => p)], [.. pairs.SelectMany(p => p).Where(s => s.LinkLotId != lot.Id || s.LinkedBy != by).Select(s => s.Id)], [.. made.Where(t => t.TransferId is null)]);
    }
}
