using System.Data;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Accounts;
using Prospera.Server.Data;
using Prospera.Server.Forecasts;
using Prospera.Server.Infrastructure;
using Prospera.Server.Transactions;

namespace Prospera.Server.Budgets;

/// <summary>Which accounts the budgets spend from: what a change would do, and which accounts money only passes through.</summary>
public sealed partial class BudgetGrpcService
{
    public override async Task<PreviewBudgetAccountResponse> PreviewBudgetAccount(PreviewBudgetAccountRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("account_id", request.AccountId);
        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var account = (await db.Accounts.AsNoTracking().Include(a => a.Shares).SingleOrDefaultAsync(a => a.Id == id, ct) ?? throw RpcErrors.NotFound("Account")).RequireOpen();
        RequireTransactions(account);
        var now = await lines.AccountsAsync(ct);
        var then = now.Where(a => a.Key != id).ToDictionary();
        var budgetId = BudgetLines.BudgetOf(account, request.InBudget);
        if (budgetId is { } into) then[id] = into;

        var response = new PreviewBudgetAccountResponse { BudgetId = budgetId?.ToString() ?? "" };
        var today = clock.Today();
        foreach (var budget in (await db.Budgets.AsNoTracking().Include(b => b.Person).ToListAsync(ct)).OrderBy(b => b.PersonId is not null).ThenBy(b => b.Person?.CreatedAt).ThenBy(b => b.Id))
        {
            var scheme = await lines.SchemeAsync(budget, ct);
            var (before, after) = (await CountedAsync(scheme), await CountedAsync(scheme.With(then)));
            response.Changes.AddRange(before.Keys.Union(after.Keys)
                .Select(what => new BudgetAccountChange
                {
                    BudgetId = budget.Id.ToString(), Kind = what.Kind, EnvelopeId = what.EnvelopeId?.ToString() ?? "",
                    BeforeCents = before.GetValueOrDefault(what), AfterCents = after.GetValueOrDefault(what),
                })
                .Where(c => c.BeforeCents != c.AfterCents)
                .OrderBy(c => c.Kind).ThenByDescending(c => Math.Abs(c.AfterCents - c.BeforeCents)).ThenBy(c => c.EnvelopeId, StringComparer.Ordinal));
            response.NamingEnvelopeIds.AddRange(scheme.Envelopes.Where(e => !(e.ArchivedFrom <= today) && e.Accounts.Any(a => a.AccountId == id)).Select(e => e.Id.ToString()));
        }

        await moment.CommitAsync(ct);
        return response;

        async Task<Dictionary<Counted, long>> CountedAsync(BudgetScheme scheme) =>
            (await lines.TotalsAsync(scheme, [], today, ct)).GroupBy(t => new Counted(t.Kind, t.EnvelopeId)).ToDictionary(g => g.Key, g => g.Sum(t => t.AmountCents));
    }

    public override async Task<SuggestBudgetAccountsResponse> SuggestBudgetAccounts(SuggestBudgetAccountsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var today = clock.Today();
        var from = today.AddDays(1 - (7 * PassThrough.Weeks));
        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var response = new SuggestBudgetAccountsResponse { From = from.ToProto(), To = today.ToProto() };
        var inBudgets = await lines.AccountsAsync(ct);
        var chosen = await db.BudgetAccounts.Select(a => a.AccountId).ToListAsync(ct);
        // One that someone has said something about isn't asked about again.
        var accounts = (await db.Accounts.AsNoTracking().Include(a => a.Shares).Where(a => a.ClosedOn == null && a.Source == BalanceSource.Transactions && !chosen.Contains(a.Id)).ToListAsync(ct))
            .Where(a => a.Kind.HoldsCash() && !inBudgets.ContainsKey(a.Id)).OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ThenBy(a => a.Id).ToList();
        if (accounts.Count > 0)
        {
            var ids = accounts.Select(a => a.Id).ToList();
            var rows = (await (from t in db.Transactions.AsNoTracking().WithoutStraightThrough(db).Where(t => ids.Contains(t.AccountId) && t.Date >= @from && t.Date <= today)
                               from pair in db.Transactions.Where(p => p.TransferId != null && p.TransferId == t.TransferId && p.Id != t.Id).DefaultIfEmpty()
                               select new { t.AccountId, t.AmountCents, Other = t.TransferAccountId ?? (Guid?)pair.AccountId }).ToListAsync(ct)).ToLookup(r => r.AccountId);
            foreach (var account in accounts)
            {
                var (into, outOf) = (rows[account.Id].Where(r => r.AmountCents > 0).ToList(), rows[account.Id].Where(r => r.AmountCents < 0));
                var passed = new PassThrough(into.Sum(r => r.AmountCents), into.Where(r => IsBudgets(r.Other)).Sum(r => r.AmountCents), -outOf.Where(r => !IsBudgets(r.Other)).Sum(r => r.AmountCents));
                if (!passed.IsHolding) continue;
                response.Suggestions.Add(new BudgetAccountSuggestion
                {
                    AccountId = account.Id.ToString(), BudgetId = BudgetLines.BudgetOf(account, true)!.Value.ToString(), InCents = passed.InCents, FromBudgetsCents = passed.FromBudgetsCents, PassedOnCents = passed.PassedOnCents,
                });
            }
        }

        await moment.CommitAsync(ct);
        return response;

        bool IsBudgets(Guid? other) => other is { } id && inBudgets.ContainsKey(id);
    }

    private static void RequireTransactions(AccountEntity account)
    {
        if (account.Source != BalanceSource.Transactions) throw RpcErrors.Precondition("This account's balance doesn't come from transactions, so there is no spending to see.");
    }
}
