using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Budgets;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Transactions;

/// <summary>Whose a purchase is.</summary>
public sealed partial class TransactionGrpcService
{
    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<SetForResponse> SetFor(SetForRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        if (request.Ids.Count == 0) read.Wrong("ids", "Choose at least one transaction.");
        if (request.Ids.Count > CategoriseMax) read.Wrong("ids", $"Choose at most {CategoriseMax} transactions at once.");
        var ids = request.Ids.Select(id => read.Id("ids", id) ?? Guid.Empty).Distinct().ToList();
        if (request.Part < 0 || (request.Part > 0 && ids.Count != 1)) read.Wrong("part", "Choose a part of one transaction.");
        var budgetId = read.OptionalId("for_budget_id", request.ForBudgetId);
        if (request.Versions.Count > 0 && request.Versions.Count != request.Ids.Count) read.Wrong("versions", "Give the version of each transaction, or none.");
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var (rows, _) = await LockAsync(ids, ct);
        // Its parts may be newer than the page that says whom all of it was for.
        foreach (var (id, version) in request.Ids.Zip(request.Versions))
        {
            if (rows.First(r => r.Id == Guid.Parse(id)).Version != version) throw RpcErrors.Stale();
        }

        var names = await db.BudgetNamesAsync(ct);
        if (budgetId is { } chosen && !names.ContainsKey(chosen)) throw RpcErrors.Invalid("for_budget_id", "Choose the household or a person.");
        var inBudgets = await new BudgetLines(db).AccountsAsync(ct);
        var income = (await db.Categories.Where(c => c.Kind == CategoryKind.Income).Select(c => c.Id).ToListAsync(ct)).ToHashSet();
        var others = await OtherAccountsAsync(rows, ct);
        var splits = (await db.TransactionSplits.Where(s => ids.Contains(s.TransactionId)).ToListAsync(ct)).ToLookup(s => s.TransactionId);
        var allowed = rows.Where(r => inBudgets.ContainsKey(r.AccountId) && !(r.CategoryId is { } category && income.Contains(category))
            && !(others.TryGetValue(r.Id, out var other) && inBudgets.ContainsKey(other))).ToList();
        foreach (var row in allowed)
        {
            var parts = splits[row.Id].ToList();
            // From before parts always spoke for themselves: what was said of the whole goes into those that say nothing.
            if (parts.Count > 0 && row.ForBudgetId is { } whole)
            {
                foreach (var silent in parts.Where(s => s.ForBudgetId is null)) silent.ForBudgetId = whole;
                (row.ForBudgetId, row.ForChosenBy) = (null, ForSource.None);
            }

            if (request.Part > 0)
            {
                var part = splits[row.Id].FirstOrDefault(s => s.Part == request.Part) ?? throw RpcErrors.Invalid("part", "This has no such part.");
                if (part.ForBudgetId == budgetId) continue;
                Record(row, part.ForBudgetId);
                part.ForBudgetId = budgetId;
                // So that its version changes, as when it is split.
                db.Entry(row).Property(t => t.IsSplit).IsModified = true;
                continue;
            }

            if (parts.Count > 0)
            {
                // What is said of the whole of it is said of each part, where it shows and can be changed.
                if (parts.TrueForAll(s => s.ForBudgetId == budgetId)) continue;
                Record(row, parts.Select(s => s.ForBudgetId).Distinct().ToList() is [var same] ? same : null);
                foreach (var part in parts) part.ForBudgetId = budgetId;
                db.Entry(row).Property(t => t.IsSplit).IsModified = true;
                continue;
            }

            var before = row.ForChosenBy == ForSource.Person || row.ForBudgetId is not null ? row.ForBudgetId : null;
            var source = budgetId is null ? ForSource.None : ForSource.Person;
            if (before == budgetId && row.ForChosenBy == source) continue;
            Record(row, before);
            (row.ForBudgetId, row.ForChosenBy) = (budgetId, source);
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Count = allowed.Count, LeftCount = rows.Count - allowed.Count };

        void Record(TransactionEntity row, Guid? before) =>
            changes.Record(RecordTypes.Transaction, row.Id, "for", [new("for", before is { } old ? names.GetValueOrDefault(old) : null, budgetId is { } now ? names[now] : null)]);
    }

    /// <summary>The account at the other end of each of these that is a transfer.</summary>
    private async Task<Dictionary<Guid, Guid>> OtherAccountsAsync(IReadOnlyList<TransactionEntity> rows, CancellationToken ct)
    {
        var found = rows.Where(r => r.TransferAccountId is not null).ToDictionary(r => r.Id, r => r.TransferAccountId!.Value);
        var transferIds = rows.Where(r => r.TransferId is not null).Select(r => r.TransferId).ToList();
        if (transferIds.Count == 0) return found;
        var sides = await db.Transactions.Where(t => transferIds.Contains(t.TransferId)).Select(t => new { t.Id, t.TransferId, t.AccountId }).ToListAsync(ct);
        foreach (var row in rows.Where(r => r.TransferId is not null))
        {
            if (sides.Find(s => s.TransferId == row.TransferId && s.Id != row.Id) is { } side) found[row.Id] = side.AccountId;
        }

        return found;
    }

    /// <summary>What each purchase, and each part of a split one (0 for a whole one), counts for and why. Those that can't be for another budget are absent.</summary>
    private async Task<Dictionary<(Guid Id, int Part), (Guid Budget, ForReason Why)>> ForAsync(
        IReadOnlyList<TransactionEntity> rows, ILookup<Guid, TransactionSplitEntity> splits, Func<TransactionEntity, Guid?> otherAccount, CancellationToken ct)
    {
        var found = new Dictionary<(Guid, int), (Guid, ForReason)>();
        var sharing = await new BudgetLines(db).SharingAsync(ct);
        if (!sharing.IsOn) return found;
        var income = (await db.Categories.Where(c => c.Kind == CategoryKind.Income).Select(c => c.Id).ToListAsync(ct)).ToHashSet();
        foreach (var row in rows.Where(r => r.Date >= sharing.From && sharing.BudgetByAccount.ContainsKey(r.AccountId)))
        {
            if (otherAccount(row) is { } other && sharing.BudgetByAccount.ContainsKey(other)) continue;
            foreach (var (part, category, said) in row.IsSplit ? splits[row.Id].Select(s => (s.Part, (Guid?)s.CategoryId, s.ForBudgetId)) : [(0, row.CategoryId, null)])
            {
                if (category is { } id && income.Contains(id)) continue;
                var (budget, why) = sharing.Resolve(row.AccountId, category, said ?? Sharing.OwnOf(row), row.Date, otherAccount(row));
                if (why == ForReason.Purchase && said is null && row.ForChosenBy != ForSource.Person) why = row.SettledFor is not null ? ForReason.Payment : ForReason.Rule;
                found[(row.Id, part)] = (budget, why);
            }
        }

        return found;
    }
}
