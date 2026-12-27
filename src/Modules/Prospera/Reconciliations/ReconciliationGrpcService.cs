using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;
using Prospera.Server.Transactions;

namespace Prospera.Server.Reconciliations;

/// <summary>
/// Reconciling accounts with their bank statements. Every write locks the account first, so what was checked about its
/// transactions still holds when it commits.
/// </summary>
[Authorize(Policy = ProsperaPolicies.Member)]
public sealed partial class ReconciliationGrpcService(ProsperaDbContext db, CurrentPerson current, ChangeRecorder changes, PersonClock theirs,
    TransactionGrpcService transactions, PaymentLinker linker)
    : ReconciliationService.ReconciliationServiceBase
{
    private const int TickMax = 1000;

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<StartReconciliationResponse> StartReconciliation(StartReconciliationRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var accountId = read.Id("account_id", request.AccountId);
        var day = read.PastDay("statement_date", request.StatementDate, await theirs.LatestAsync(ct), "Enter the statement's date.");
        var cents = read.Cents("closing_cents", request.ClosingCents);
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var account = RequireReconcilable((await db.LockAccountAsync(accountId!.Value, ct)).RequireOpen());
        if (await db.Reconciliations.AnyAsync(r => r.AccountId == account.Id && !r.IsFinished, ct))
        {
            throw RpcErrors.Precondition("A reconciliation is already under way for this account. Carry on with that one, or discard it.");
        }

        await RequireNewDateAsync(account, day!.Value, ct);
        var row = new ReconciliationEntity { Id = Guid.CreateVersion7(), AccountId = account.Id, StatementDate = day.Value, ClosingCents = cents };
        db.Reconciliations.Add(row);
        Record(account, "reconcile_started", row.StatementDate, cents);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Reconciliation = await ToMessageAsync(account, row, ct) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<UpdateReconciliationResponse> UpdateReconciliation(UpdateReconciliationRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        var read = new Fields();
        var day = read.PastDay("statement_date", request.StatementDate, await theirs.LatestAsync(ct), "Enter the statement's date.");
        var cents = read.Cents("closing_cents", request.ClosingCents);
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var (row, account) = await LockAsync(id, ct);
        RequireUnderWay(row, request.Version);
        await RequireNewDateAsync(account, day!.Value, ct);
        (row.StatementDate, row.ClosingCents) = (day.Value, cents);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Reconciliation = await ToMessageAsync(account, row, ct) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<TickTransactionsResponse> TickTransactions(TickTransactionsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        var read = new Fields();
        if (!request.All && request.TransactionIds.Count == 0) read.Wrong("transaction_ids", "Choose at least one transaction.");
        if (request.TransactionIds.Count > TickMax) read.Wrong("transaction_ids", $"Choose at most {TickMax} transactions at once.");
        var ids = request.TransactionIds.Select(t => read.Id("transaction_ids", t) ?? Guid.Empty).Distinct().ToList();
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var (row, _) = await LockAsync(id, ct);
        if (row.IsFinished) throw RpcErrors.Precondition("This reconciliation is already finished.");
        var ticked = db.ReconciliationTicks.Where(k => k.ReconciliationId == row.Id);
        int changed;
        if (!request.Ticked)
        {
            if (!request.All) ticked = ticked.Where(k => ids.Contains(k.TransactionId));
            changed = await ticked.ExecuteDeleteAsync(ct);
        }
        else
        {
            var wanted = db.Unreconciled().Where(t => t.AccountId == row.AccountId && t.Date <= row.StatementDate);
            if (!request.All)
            {
                wanted = wanted.Where(t => ids.Contains(t.Id));
                if (await wanted.CountAsync(ct) != ids.Count) throw RpcErrors.Precondition("That can't be ticked for this statement. It may have changed.");
            }

            var added = await wanted.Where(t => !db.ReconciliationTicks.Any(k => k.TransactionId == t.Id && k.ReconciliationId == row.Id)).Select(t => t.Id).ToListAsync(ct);
            // A tick left on a finished statement by a date since moved past it gives way to this one.
            await db.ReconciliationTicks.Where(k => added.Contains(k.TransactionId)).ExecuteDeleteAsync(ct);
            db.ReconciliationTicks.AddRange(added.Select(t => new ReconciliationTickEntity { TransactionId = t, ReconciliationId = row.Id }));
            changed = added.Count;
        }

        if (changed > 0) row.Revision++;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new();
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<AddToReconciliationResponse> AddToReconciliation(AddToReconciliationRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        var read = new Fields();
        var transactionId = read.Id("transaction_id", request.TransactionId);
        var date = read.PastDay("date", request.Date, await theirs.LatestAsync(ct), "Enter a date.");
        var cents = TransactionGrpcService.ReadAmount(read, request.AmountCents);
        var description = TransactionGrpcService.ReadDescription(read, request.Description);
        var categoryId = read.OptionalId("category_id", request.CategoryId);
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var accountId = await db.Reconciliations.Where(r => r.Id == id).Select(r => (Guid?)r.AccountId).SingleOrDefaultAsync(ct)
            ?? throw RpcErrors.Precondition("This reconciliation has been discarded, so nothing was added.");
        var account = RequireReconcilable((await db.LockAccountAsync(accountId, ct)).RequireOpen());
        // Sent again: the first one did it.
        if (await db.Transactions.AsNoTracking().SingleOrDefaultAsync(t => t.Id == transactionId, ct) is { } sent)
        {
            if ((sent.AccountId, sent.Date, sent.AmountCents, sent.Description) != (accountId, date!.Value, cents, description))
            {
                throw RpcErrors.Precondition("That form was already sent with other details. Check the list, then add what is missing.");
            }

            return new() { Ticked = await db.ReconciliationTicks.AnyAsync(k => k.TransactionId == sent.Id && k.ReconciliationId == id, ct) };
        }

        var row = await db.Reconciliations.SingleOrDefaultAsync(r => r.Id == id, ct)
            ?? throw RpcErrors.Precondition("This reconciliation has been discarded, so nothing was added.");
        if (row.IsFinished) throw RpcErrors.Precondition("This reconciliation is already finished, so nothing was added.");
        var added = await transactions.AddAsync(account, transactionId!.Value, date!.Value, cents, description, categoryId, "", ct);
        // One dated after the statement isn't on it.
        var ticked = added.Date <= row.StatementDate;
        if (ticked)
        {
            db.ReconciliationTicks.Add(new ReconciliationTickEntity { TransactionId = added.Id, ReconciliationId = row.Id });
            row.Revision++;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await linker.LinkAsync([added.Id], ct);
        return new() { Ticked = ticked };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<FinishReconciliationResponse> FinishReconciliation(FinishReconciliationRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var (row, account) = await LockAsync(id, ct);
        // The second of a double click: the first one did it.
        if (row.IsFinished) return new();
        if (row.Version != request.Version) throw RpcErrors.Stale();
        if ((await ToMessageAsync(account, row, ct)).DifferenceCents != 0)
        {
            throw RpcErrors.Precondition("The ticked transactions don't come to the statement's balance yet, so it can't be finished.");
        }

        // One whose date was moved past the statement's after it was ticked isn't on it.
        await db.ReconciliationTicks
            .Where(k => k.ReconciliationId == row.Id && db.Transactions.Any(t => t.Id == k.TransactionId && t.Date > row.StatementDate))
            .ExecuteDeleteAsync(ct);
        var value = await db.RecordedValues.SingleOrDefaultAsync(v => v.AccountId == account.Id && v.Date == row.StatementDate, ct);
        row.ValueBeforeCents = value?.AmountCents;
        if (value is null) db.RecordedValues.Add(value = new RecordedValueEntity { AccountId = account.Id, Date = row.StatementDate });
        value.AmountCents = row.ClosingCents;
        row.IsFinished = true;
        Record(account, "reconciled", row.StatementDate, row.ClosingCents);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new();
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<DiscardReconciliationResponse> DiscardReconciliation(DiscardReconciliationRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var (row, account) = await LockAsync(id, ct);
        RequireUnderWay(row, request.Version);
        db.Reconciliations.Remove(row);
        Record(account, "reconcile_discarded", row.StatementDate, row.ClosingCents);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new();
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<UndoReconciliationResponse> UndoReconciliation(UndoReconciliationRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var (row, account) = await LockAsync(id, ct);
        if (!row.IsFinished) throw RpcErrors.Precondition("This reconciliation isn't finished.");
        if (row.Version != request.Version) throw RpcErrors.Stale();
        if (await db.Reconciliations.AnyAsync(r => r.AccountId == account.Id && !r.IsFinished, ct))
        {
            throw RpcErrors.Precondition("Finish or discard the reconciliation that is under way first.");
        }

        if (await db.Reconciliations.AnyAsync(r => r.AccountId == account.Id && r.StatementDate > row.StatementDate, ct))
        {
            throw RpcErrors.Precondition("Undo the later statements first: each one builds on those before it.");
        }

        var value = await db.RecordedValues.SingleOrDefaultAsync(v => v.AccountId == account.Id && v.Date == row.StatementDate, ct);
        if (value is not null)
        {
            row.ClosingCents = value.AmountCents;
            if (row.ValueBeforeCents is { } before) value.AmountCents = before;
            else db.RecordedValues.Remove(value);
        }

        (row.IsFinished, row.ValueBeforeCents) = (false, null);
        Record(account, "reconcile_undone", row.StatementDate, row.ClosingCents);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new();
    }

    /// <summary>Locks a reconciliation's account, then loads it as it is now.</summary>
    private async Task<(ReconciliationEntity Row, AccountEntity Account)> LockAsync(Guid id, CancellationToken ct)
    {
        var accountId = await db.Reconciliations.Where(r => r.Id == id).Select(r => (Guid?)r.AccountId).SingleOrDefaultAsync(ct) ?? throw RpcErrors.NotFound("Reconciliation");
        var account = RequireReconcilable((await db.LockAccountAsync(accountId, ct)).RequireOpen());
        var row = await db.Reconciliations.SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw RpcErrors.NotFound("Reconciliation");
        return (row, account);
    }

    private static void RequireUnderWay(ReconciliationEntity row, uint version)
    {
        if (row.IsFinished) throw RpcErrors.Precondition("This reconciliation is already finished.");
        if (row.Version != version) throw RpcErrors.Stale();
    }

    private static AccountEntity RequireReconcilable(AccountEntity account) =>
        account.Source == BalanceSource.Transactions ? account
        : throw RpcErrors.Precondition("This account's balance comes from recorded values, so there is nothing to reconcile.");

    private async Task RequireNewDateAsync(AccountEntity account, DateOnly day, CancellationToken ct)
    {
        if (day < account.OpeningDate) throw RpcErrors.Invalid("statement_date", "This is before the account's opening date.");
        if (await db.Reconciliations.AnyAsync(r => r.AccountId == account.Id && r.IsFinished && r.StatementDate >= day, ct))
        {
            throw RpcErrors.Invalid("statement_date", "Choose a date after the last reconciled statement.");
        }
    }

    private void Record(AccountEntity account, string action, DateOnly date, long cents) =>
        changes.Record(RecordTypes.Account, account.Id, action,
            FieldChange.Between([], [RecordedField.Date("date", date), RecordedField.Cents("amount_cents", cents)]));
}
