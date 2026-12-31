using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Transactions;

/// <summary>Splitting one transaction between categories. Like any choice of category, it isn't in the change record.</summary>
public sealed partial class TransactionGrpcService
{
    private const int PartsMax = 20;

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<SplitTransactionResponse> SplitTransaction(SplitTransactionRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        var read = new Fields();
        if (request.Parts.Count < 2) read.Wrong("parts", "Split it into at least two parts.");
        if (request.Parts.Count > PartsMax) read.Wrong("parts", $"Use at most {PartsMax} parts.");
        var parts = request.Parts.Take(PartsMax).Select((part, i) => new TransactionSplitEntity
        {
            TransactionId = id,
            Part = i + 1,
            AmountCents = ReadAmount(read, part.AmountCents, Field(i, "amount_cents")),
            CategoryId = ReadCategory(read, part.CategoryId, Field(i, "category_id")),
            Note = ReadNote(read, part.Note, Field(i, "note")),
            ForBudgetId = read.OptionalId(Field(i, "for_budget_id"), part.ForBudgetId),
        }).ToList();
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var row = (await LockAsync([id], ct)).Rows[0];
        if (row.Version != request.Version) throw RpcErrors.Stale();
        if (row.IsTransfer) throw RpcErrors.Precondition("A transfer has no category, so it can't be split. Unlink it first.");
        for (var i = 0; i < parts.Count; i++)
        {
            if (Math.Sign(parts[i].AmountCents) != Math.Sign(row.AmountCents)) read.Wrong(Field(i, "amount_cents"), "Every part goes the same way as the transaction, in or out.");
        }

        read.ThrowIfInvalid();
        // How much is left over is for the page to say: this message is logged.
        if (parts.Sum(p => p.AmountCents) != row.AmountCents) throw RpcErrors.Invalid("parts", "The parts have to total the transaction's amount.");

        var budgets = await db.Budgets.Select(b => b.Id).ToListAsync(ct);
        if (parts.Exists(p => p.ForBudgetId is { } id && !budgets.Contains(id))) throw RpcErrors.Invalid("for_budget_id", "Choose the household or a person.");

        // One that is archived may stay where it already is.
        var before = await db.TransactionSplits.Where(s => s.TransactionId == id).Select(s => s.CategoryId).ToListAsync(ct);
        var active = await db.Categories.Where(c => !c.Archived).Select(c => c.Id).ToListAsync(ct);
        var allowed = active.Concat(before).ToHashSet();
        if (row.CategoryId is { } whole) allowed.Add(whole);
        for (var i = 0; i < parts.Count; i++)
        {
            if (!allowed.Contains(parts[i].CategoryId)) read.Wrong(Field(i, "category_id"), "Choose a category that isn't archived.");
        }

        read.ThrowIfInvalid();
        await db.TransactionSplits.Where(s => s.TransactionId == id).ExecuteDeleteAsync(ct);
        db.TransactionSplits.AddRange(parts);
        (row.CategoryId, row.CategorisedBy, row.MoneyBack, row.IsSplit) = (null, CategorySource.None, MoneyBackKind.None, true);
        // Each part says for itself whom it is for, so nothing is left behind them that a part couldn't be changed from.
        (row.ForBudgetId, row.ForChosenBy) = (null, ForSource.None);
        return new() { Transaction = await SaveSplitAsync(row, transaction, ct) };

        static string Field(int index, string name) => $"parts[{index}].{name}";

        static Guid ReadCategory(Fields read, string value, string field)
        {
            if (value.Length == 0) read.Wrong(field, "Choose a category.");
            return read.Id(field, value) ?? Guid.Empty;
        }
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<UnsplitTransactionResponse> UnsplitTransaction(UnsplitTransactionRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var row = (await LockAsync([id], ct)).Rows[0];
        if (row.Version != request.Version) throw RpcErrors.Stale();
        if (!row.IsSplit) throw RpcErrors.Precondition("This isn't split.");
        // What all its parts were for, the whole of it is.
        var said = await db.TransactionSplits.Where(s => s.TransactionId == id).Select(s => s.ForBudgetId).Distinct().ToListAsync(ct);
        if (said is [{ } all]) (row.ForBudgetId, row.ForChosenBy) = (all, ForSource.Person);
        await db.TransactionSplits.Where(s => s.TransactionId == id).ExecuteDeleteAsync(ct);
        row.IsSplit = false;
        return new() { Transaction = await SaveSplitAsync(row, transaction, ct) };
    }

    /// <summary>Saves the transaction even when only its parts changed, so its version changes and an older copy is refused.</summary>
    private async Task<Transaction> SaveSplitAsync(TransactionEntity row, Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction, CancellationToken ct)
    {
        db.Entry(row).Property(t => t.IsSplit).IsModified = true;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return await ToMessageAsync(row, ct);
    }

    private static RpcException AlreadySplit() => RpcErrors.Precondition("This is split between categories. Remove the split first.");
}
