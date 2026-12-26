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
        var ours = (await new BudgetLines(db).AccountsAsync(ct)).Where(a => a.Value == id).Select(a => a.Key).ToHashSet();
        if (ours.Count == 0) return response;

        var suggestions = TransferMatcher.Suggest(await TransferCandidates.FreeAsync(db, ct));
        var kinds = await db.Accounts.AsNoTracking().Where(a => a.ClosedOn == null && a.Source == BalanceSource.Transactions).Select(a => new { a.Id, a.Kind }).ToListAsync(ct);
        var owed = kinds.Where(a => a.Kind.IsDebt()).Select(a => a.Id).ToList();
        var suggested = suggestions.SelectMany(s => new[] { s.OutId, s.InId }).Distinct().ToArray();
        var rows = await db.Transactions.AsNoTracking()
            .Where(t => suggested.Contains(t.Id)
                || owed.Contains(t.AccountId) && t.Date >= start && t.AmountCents > 0 && t.TransferId == null && t.TransferAccountId == null && !t.IsSplit
                    && t.CategorisedBy != CategorySource.Person)
            .ToDictionaryAsync(t => t.Id, ct);

        // Rows that could be each other's other side are looked at together.
        var group = rows.Keys.ToDictionary(k => k, k => k);
        Guid Of(Guid row) => group[row] == row ? row : group[row] = Of(group[row]);
        var pairs = suggestions.Where(s => rows.ContainsKey(s.OutId) && rows.ContainsKey(s.InId)).ToList();
        foreach (var pair in pairs) group[Of(pair.OutId)] = Of(pair.InId);

        foreach (var payment in rows.Values.GroupBy(r => Of(r.Id)))
        {
            // Someone who undid a link has said what it is.
            var sides = payment.Where(r => r.LinkedBy != LinkSource.Undone).ToList();
            var here = sides.Where(r => ours.Contains(r.AccountId) && r.Date >= start).ToList();
            if (here.Count == 0) continue;
            var (outs, ins) = (sides.Count(r => r.AmountCents < 0), sides.Count(r => r.AmountCents > 0));
            var count = Math.Max(1, Math.Min(outs, ins));
            response.Count += count;
            response.TotalCents += count * Math.Abs(sides[0].AmountCents);
            foreach (var row in here)
            {
                if (row.CategoryId is null) response.UnsortedCents += Math.Abs(row.AmountCents);
                else if (row.AmountCents < 0) response.SpendingCents -= row.AmountCents;
                else response.MoneyInCents += row.AmountCents;
            }
        }

        return response;
    }
}
