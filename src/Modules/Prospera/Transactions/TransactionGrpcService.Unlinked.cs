using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Accounts;
using Prospera.Server.Budgets;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Transactions;

/// <summary>What payments that aren't linked may have wrong in a budget.</summary>
public sealed partial class TransactionGrpcService
{
    public override async Task<GetUnlinkedPaymentsResponse> GetUnlinkedPayments(GetUnlinkedPaymentsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("budget_id", request.BudgetId);
        var response = new GetUnlinkedPaymentsResponse();
        // A budget nobody has opened has no start yet, so nothing to be wrong.
        if (await db.Budgets.AsNoTracking().Where(b => b.Id == id).Select(b => (DateOnly?)b.StartWeek).SingleOrDefaultAsync(ct) is not { } start) return response;
        var ours = (await budgetLines.AccountsAsync(ct)).Where(a => a.Value == id).Select(a => a.Key).ToHashSet();
        if (ours.Count == 0) return response;

        var rules = TransferRules.Of(home);
        response.Missing.AddRange(await ToMissingAsync((await MissingSides.FindAsync(db, clock.Today(), rules, ct)).Where(t => ours.Contains(t.AccountId) && t.Date >= start), ct));
        var open = (await TransferCandidates.SuggestAsync(db, rules, ct)).Where(s => s.IsOpen).ToList();
        var kinds = await db.Accounts.AsNoTracking().Where(a => a.ClosedOn == null && a.Source == BalanceSource.Transactions).Select(a => new { a.Id, a.Kind }).ToListAsync(ct);
        var owed = kinds.Where(a => a.Kind.IsDebt()).Select(a => a.Id).ToList();
        var suggested = open.SelectMany(s => new[] { s.OutId, s.InId }).Distinct().ToArray();
        // Money into a card or loan is a payment to it, unless a person said otherwise.
        var rows = await db.Transactions.AsNoTracking()
            .Where(t => suggested.Contains(t.Id)
                || owed.Contains(t.AccountId) && t.Date >= start && t.AmountCents > 0 && t.TransferId == null && t.TransferAccountId == null && !t.IsSplit
                    && t.CategorisedBy != CategorySource.Person && t.LinkedBy != LinkSource.Undone)
            .ToDictionaryAsync(t => t.Id, ct);

        // One that was removed in between is left out.
        var groups = TransferMatcher.Groups(open.Where(s => rows.ContainsKey(s.OutId) && rows.ContainsKey(s.InId))).Select(g => (g.Count, Ids: g.Outs.Concat(g.Ins).ToList())).ToList();
        var paired = groups.SelectMany(g => g.Ids).ToHashSet();
        foreach (var (count, ids) in groups.Concat(rows.Keys.Where(id => !paired.Contains(id)).Select(id => (Count: 1, Ids: new List<Guid> { id }))))
        {
            var here = ids.Select(id => rows[id]).Where(r => ours.Contains(r.AccountId) && r.Date >= start).ToList();
            // A side that waits for the other counts as a transfer already.
            if (here.All(r => r.IsTransfer)) continue;
            response.Count += count;
            response.TotalCents += count * Math.Abs(here[0].AmountCents);
            foreach (var row in here.Where(r => !r.IsTransfer))
            {
                if (row.CategoryId is null) response.UnsortedCents += Math.Abs(row.AmountCents);
                else if (row.AmountCents < 0) response.SpendingCents -= row.AmountCents;
                else response.MoneyInCents += row.AmountCents;
            }
        }

        return response;
    }

    public override async Task<ListMissingSidesResponse> ListMissingSides(ListMissingSidesRequest request, ServerCallContext context) =>
        new() { Missing = { await ToMissingAsync(await MissingSides.FindAsync(db, clock.Today(), TransferRules.Of(home), context.CancellationToken), context.CancellationToken) } };

    private async Task<IEnumerable<MissingSide>> ToMissingAsync(IEnumerable<TransactionEntity> rows, CancellationToken ct)
    {
        var found = rows.ToList();
        if (found.Count == 0) return [];
        var ids = found.Select(t => t.TransferAccountId!.Value).Concat(found.Select(t => t.AccountId)).Distinct().ToArray();
        var names = await db.Accounts.Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Name, ct);
        return found.Select(t => new MissingSide
        {
            TransactionId = t.Id.ToString(), Date = t.Date.ToProto(), AmountCents = t.AmountCents, Description = t.Description,
            AccountId = t.AccountId.ToString(), AccountName = names[t.AccountId], OtherAccountId = t.TransferAccountId.ToString(), OtherAccountName = names[t.TransferAccountId!.Value],
        });
    }
}
