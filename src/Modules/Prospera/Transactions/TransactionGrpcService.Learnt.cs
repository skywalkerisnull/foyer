using System.Globalization;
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
        var plan = await LearntTransfers.PlanAsync(db, await LearntTransfers.RoutesAsync(db, ct), null, ct);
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
        return response;
    }

    public override async Task<CountAlikeTransactionsResponse> CountAlikeTransactions(CountAlikeTransactionsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var id = read.Id("transaction_id", request.TransactionId);
        var accountId = read.OptionalId("account_id", request.AccountId);
        read.ThrowIfInvalid();
        var one = await db.Transactions.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, ct) ?? throw RpcErrors.NotFound("Transaction");
        if (accountId is not { } other) return new() { Count = (await LearntTransfers.AlikeAsync(db, one, ct)).Count };
        var plan = await LearntTransfers.AlikePlanAsync(db, one, other, ct);
        return new() { Count = plan.Pairs.Count + plan.OneSided.Count };
    }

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
        return new() { Lot = await linker.LinkLearntAsync(context.CancellationToken) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<UndoLinkedLotResponse> UndoLinkedLot(UndoLinkedLotRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var parts = request.Token.Split('-');
        if (parts.Length != 2 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var first)
            || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var last))
        {
            throw RpcErrors.Invalid("token", "This isn't something Prospera linked together.");
        }

        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var accounts = await db.LockAccountsAsync(await db.Accounts.Select(a => a.Id).ToListAsync(ct), ct);
        // The change record says which they were. A link has an id of its own, so one that was undone and made again isn't among them.
        var made = await db.Changes.Where(c => c.Id >= first && c.Id <= last
                && ((c.RecordType == RecordTypes.Transfer && c.Action == PaymentLinker.Linked) || (c.RecordType == RecordTypes.Transaction && c.Action == PaymentLinker.Marked))
                && c.Fields.Any(f => f.Field == PaymentLinker.By && f.New == PaymentLinker.Name))
            .Select(c => new { c.RecordType, c.RecordId }).ToListAsync(ct);
        var transferIds = made.Where(c => c.RecordType == RecordTypes.Transfer).Select(c => (Guid?)c.RecordId).ToArray();
        var markedIds = made.Where(c => c.RecordType == RecordTypes.Transaction).Select(c => c.RecordId).ToArray();
        // Nothing on a closed account changes.
        var linked = (await db.Transactions.Where(t => transferIds.Contains(t.TransferId)).ToListAsync(ct))
            .GroupBy(t => t.TransferId).Where(p => p.All(t => accounts[t.AccountId].ClosedOn is null)).SelectMany(p => p).ToList();
        // A mark has no id of its own: one that was undone and made again since has a later change.
        var marked = (await db.Transactions.Where(t => markedIds.Contains(t.Id) && t.TransferId == null && t.TransferAccountId != null
                && !db.Changes.Any(c => c.RecordId == t.Id && c.Id > last && (c.Action == PaymentLinker.Marked || c.Action == "unlinked"))).ToListAsync(ct))
            .Where(t => accounts[t.AccountId].ClosedOn is null).ToList();
        await TransferLinks.ClearAsync(db, changes, linked, accounts, ct, undone: true);
        await UnmarkAsync(marked, accounts, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Count = linked.Count / 2 + marked.Count };
    }

    /// <summary>Undoes marks on transactions whose other side isn't here. Their own accounts are locked.</summary>
    private async Task UnmarkAsync(IReadOnlyList<TransactionEntity> rows, IReadOnlyDictionary<Guid, AccountEntity> accounts, CancellationToken ct)
    {
        if (rows.Count == 0) return;
        foreach (var row in rows)
        {
            changes.Record(RecordTypes.Transaction, row.Id, "unlinked", [new("transfer_account", accounts[row.TransferAccountId!.Value].Name, null)]);
            (row.TransferAccountId, row.LinkedBy, row.LinkedReason) = (null, LinkSource.Undone, "");
        }

        await PaymentSettler.DissolveAsync(db, changes, rows, ct);
        await ClearedCategories.RestoreAsync(db, changes, rows, ct);
    }
}
