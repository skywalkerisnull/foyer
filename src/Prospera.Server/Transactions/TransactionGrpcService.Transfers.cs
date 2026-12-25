using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Transactions;

/// <summary>Transfers between the household's own accounts, which are neither income nor spending.</summary>
public sealed partial class TransactionGrpcService
{
    /// <summary>How far apart, either way, the two halves of a transfer someone looks for may be. Suggestions stay closer.</summary>
    private const int OtherHalfDays = 45;
    private const int OtherHalvesMax = 50;

    public override async Task<ListTransfersResponse> ListTransfers(ListTransfersRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var after = ReadPageToken(read, request.PageToken);
        read.ThrowIfInvalid();

        // One transaction stands for each: the one that took money out, or the only one there is.
        var query = db.Transactions.AsNoTracking().Where(t => t.TransferAccountId != null || (t.TransferId != null && t.AmountCents < 0));
        var count = await query.CountAsync(ct);
        var (page, next) = await PageAsync(query, after, ct);
        var pairIds = page.Where(t => t.TransferId is not null).Select(t => t.TransferId).ToList();
        var others = await db.Transactions.AsNoTracking().Where(t => pairIds.Contains(t.TransferId) && t.AmountCents > 0).ToListAsync(ct);
        var messages = (await ToMessagesAsync([.. page, .. others], ct)).ToDictionary(m => m.Id);
        var response = new ListTransfersResponse { NextPageToken = next, TotalCount = count };
        foreach (var row in page)
        {
            var message = messages[row.Id.ToString()];
            var other = messages.GetValueOrDefault(message.TransferTransactionId);
            response.Transfers.Add(row.AmountCents < 0 ? new Transfer { Outgoing = message, Incoming = other } : new Transfer { Incoming = message });
        }

        return response;
    }

    public override async Task<ListOtherHalvesResponse> ListOtherHalves(ListOtherHalvesRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("transaction_id", request.TransactionId);
        var row = await db.Transactions.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, ct) ?? throw RpcErrors.NotFound("Transaction");
        if (row.IsTransfer) throw AlreadyTransfer();
        if (row.IsSplit) throw AlreadySplit();
        (await db.Accounts.AsNoTracking().SingleAsync(a => a.Id == row.AccountId, ct)).RequireOpen();

        var (from, to) = (row.Date.AddDays(-OtherHalfDays), row.Date.AddDays(OtherHalfDays));
        var found = row.AmountCents == 0 ? [] : await db.Transactions.AsNoTracking()
            .Where(t => t.TransferId == null && t.TransferAccountId == null && !t.IsSplit && t.AmountCents == -row.AmountCents && t.AccountId != row.AccountId
                && t.Date >= from && t.Date <= to && db.Accounts.Any(a => a.Id == t.AccountId && a.ClosedOn == null))
            .ToListAsync(ct);
        var nearest = found.OrderBy(t => Math.Abs(t.Date.DayNumber - row.Date.DayNumber)).ThenByDescending(t => t.Date).ThenBy(t => t.Id).Take(OtherHalvesMax).ToList();
        return new() { Transactions = { await ToMessagesAsync(nearest, ct) } };
    }

    public override async Task<ListTransferSuggestionsResponse> ListTransferSuggestions(ListTransferSuggestionsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var suggestions = TransferMatcher.Suggest(await CandidatesAsync(ct));
        var ids = suggestions.SelectMany(s => new[] { s.OutId, s.InId }).Distinct().ToList();
        var rows = await db.Transactions.AsNoTracking().Where(t => ids.Contains(t.Id)).ToListAsync(ct);
        var messages = (await ToMessagesAsync(rows, ct)).ToDictionary(m => m.Id);
        var response = new ListTransferSuggestionsResponse();
        foreach (var (outId, inId, unambiguous) in suggestions)
        {
            // One that was removed in between is left out.
            if (messages.TryGetValue(outId.ToString(), out var outgoing) && messages.TryGetValue(inId.ToString(), out var incoming))
            {
                response.Suggestions.Add(new TransferSuggestion { Outgoing = outgoing, Incoming = incoming, Unambiguous = unambiguous });
            }
        }

        return response;
    }

    public override async Task<LinkTransferResponse> LinkTransfer(LinkTransferRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var outId = read.Id("out_id", request.OutId);
        var inId = read.Id("in_id", request.InId);
        if (outId is not null && outId == inId) read.Wrong("in_id", "Choose two different transactions.");
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var (rows, accounts) = await LockAsync([outId!.Value, inId!.Value], ct);
        var (outgoing, incoming) = (rows.Single(r => r.Id == outId), rows.Single(r => r.Id == inId));
        if (outgoing.IsTransfer || incoming.IsTransfer) throw AlreadyTransfer();
        if (outgoing.IsSplit || incoming.IsSplit) throw AlreadySplit();
        if (outgoing.AccountId == incoming.AccountId) throw RpcErrors.Precondition("A transfer is between two different accounts.");
        if (outgoing.AmountCents >= 0 || outgoing.AmountCents != -incoming.AmountCents) throw RpcErrors.Precondition("A transfer takes an amount out of one account and puts the same amount in the other.");
        Link(outgoing, incoming, accounts);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        var messages = await ToMessagesAsync([outgoing, incoming], ct);
        return new() { Outgoing = messages[0], Incoming = messages[1] };
    }

    public override async Task<LinkUnambiguousTransfersResponse> LinkUnambiguousTransfers(LinkUnambiguousTransfersRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var accounts = await db.LockAccountsAsync((await CandidatesAsync(ct)).Select(c => c.AccountId), ct);
        // Asked again now that nothing in these accounts can change. An account that only came up since is left for next time.
        var candidates = (await CandidatesAsync(ct)).ToDictionary(c => c.Id);
        var pairs = TransferMatcher.Suggest([.. candidates.Values])
            .Where(s => s.Unambiguous && accounts.ContainsKey(candidates[s.OutId].AccountId) && accounts.ContainsKey(candidates[s.InId].AccountId)).ToList();
        var ids = pairs.SelectMany(p => new[] { p.OutId, p.InId }).ToList();
        var rows = await db.Transactions.Where(t => ids.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        foreach (var pair in pairs) Link(rows[pair.OutId], rows[pair.InId], accounts);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Count = pairs.Count };
    }

    public override async Task<MarkTransferToAccountResponse> MarkTransferToAccount(MarkTransferToAccountRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var id = read.Id("transaction_id", request.TransactionId);
        var targetId = read.Id("account_id", request.AccountId);
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var accountId = await db.Transactions.Where(t => t.Id == id).Select(t => (Guid?)t.AccountId).SingleOrDefaultAsync(ct) ?? throw RpcErrors.NotFound("Transaction");
        // The other account is locked too, so where its balance comes from can't change meanwhile. Nothing on it changes, so it may be closed.
        var accounts = await db.LockAccountsAsync([accountId, targetId!.Value], ct);
        var target = accounts.GetValueOrDefault(targetId.Value) ?? throw RpcErrors.NotFound("Account");
        accounts[accountId].RequireOpen();
        var row = await db.Transactions.SingleOrDefaultAsync(t => t.Id == id, ct) ?? throw RpcErrors.NotFound("Transaction");
        if (row.IsTransfer) throw AlreadyTransfer();
        if (row.IsSplit) throw AlreadySplit();
        if (target.Source != BalanceSource.Values) throw RpcErrors.Precondition("That account has transactions of its own. Link the matching one instead.");
        changes.Record(RecordTypes.Transaction, row.Id, "marked", [new("transfer_account", null, target.Name)]);
        (row.TransferAccountId, row.CategoryId, row.CategorisedBy) = (target.Id, null, CategorySource.None);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Transaction = await ToMessageAsync(row, ct) };
    }

    public override async Task<UnlinkTransferResponse> UnlinkTransfer(UnlinkTransferRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("transaction_id", request.TransactionId);
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var (rows, accounts) = await LockAsync([id], ct, bothSides: true);
        var row = rows[0];
        if (row.TransferId is not null)
        {
            await UnlinkPairsAsync(rows, accounts, ct);
        }
        else
        {
            if (row.TransferAccountId is not { } targetId) throw RpcErrors.Precondition("This isn't a transfer.");
            var name = await db.Accounts.Where(a => a.Id == targetId).Select(a => a.Name).SingleAsync(ct);
            changes.Record(RecordTypes.Transaction, row.Id, "unlinked", [new("transfer_account", name, null)]);
            row.TransferAccountId = null;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Transaction = await ToMessageAsync(row, ct) };
    }

    private static RpcException AlreadyTransfer() => RpcErrors.Precondition("This is already a transfer. Unlink it first.");

    /// <summary>
    /// Transactions in open accounts that aren't transfers or split, with the opposite amount close enough in date; TransferMatcher
    /// checks the rest. It is one pass over the rows in order of size and date, without a join: after a large import
    /// PostgreSQL has no statistics yet, and would compare every row with every other.
    /// </summary>
    private Task<List<Candidate>> CandidatesAsync(CancellationToken ct) => db.Database.SqlQuery<Candidate>($"""
        SELECT id AS "Id", account_id AS "AccountId", date AS "Date", amount_cents AS "AmountCents"
        FROM (
            SELECT id, account_id, date, amount_cents, min(amount_cents) OVER near AS lowest, max(amount_cents) OVER near AS highest
            FROM transactions
            WHERE transfer_id IS NULL AND transfer_account_id IS NULL AND NOT is_split AND amount_cents <> 0
                AND account_id <> ALL (ARRAY(SELECT id FROM accounts WHERE closed_on IS NOT NULL))
            WINDOW near AS (PARTITION BY abs(amount_cents) ORDER BY date
                RANGE BETWEEN make_interval(days => {TransferMatcher.MaxDaysApart}) PRECEDING AND make_interval(days => {TransferMatcher.MaxDaysApart}) FOLLOWING)
        ) free
        WHERE lowest < 0 AND highest > 0
        """).ToListAsync(ct);

    private void Link(TransactionEntity outgoing, TransactionEntity incoming, IReadOnlyDictionary<Guid, AccountEntity> accounts)
    {
        var id = Guid.CreateVersion7();
        foreach (var row in new[] { outgoing, incoming }) (row.TransferId, row.CategoryId, row.CategorisedBy) = (id, null, CategorySource.None);
        changes.Record(RecordTypes.Transfer, id, "linked", FieldChange.Between([], TransferLinks.Describe(outgoing, incoming, accounts)));
    }

    private Task UnlinkPairsAsync(IReadOnlyList<TransactionEntity> rows, IReadOnlyDictionary<Guid, AccountEntity> accounts, CancellationToken ct) =>
        TransferLinks.ClearAsync(db, changes, rows, accounts, ct);
}

/// <summary>What undoing a transfer between two transactions takes, whoever asks for it.</summary>
internal static class TransferLinks
{
    /// <summary>
    /// Clears the links of these transactions, on both sides, and records it. The accounts of both sides must be locked and
    /// given; one that isn't there means the link was made after they were chosen, which is refused as stale.
    /// </summary>
    public static async Task ClearAsync(
        ProsperaDbContext db, ChangeRecorder changes, IReadOnlyList<TransactionEntity> rows, IReadOnlyDictionary<Guid, AccountEntity> accounts, CancellationToken ct)
    {
        var transferIds = rows.Where(r => r.TransferId is not null).Select(r => r.TransferId).Distinct().ToList();
        if (transferIds.Count == 0) return;
        var sides = await db.Transactions.Where(t => transferIds.Contains(t.TransferId)).ToListAsync(ct);
        if (sides.Any(s => !accounts.ContainsKey(s.AccountId))) throw RpcErrors.Stale();
        foreach (var pair in sides.GroupBy(s => s.TransferId!.Value).ToList())
        {
            var (outgoing, incoming) = (pair.Single(r => r.AmountCents < 0), pair.Single(r => r.AmountCents > 0));
            changes.Record(RecordTypes.Transfer, pair.Key, "unlinked", FieldChange.Between(Describe(outgoing, incoming, accounts), []));
            (outgoing.TransferId, incoming.TransferId) = (null, null);
        }
    }

    /// <summary>What the change record keeps about a transfer.</summary>
    public static RecordedField[] Describe(TransactionEntity outgoing, TransactionEntity incoming, IReadOnlyDictionary<Guid, AccountEntity> accounts) =>
    [
        new("from_account", accounts[outgoing.AccountId].Name),
        new("to_account", accounts[incoming.AccountId].Name),
        RecordedField.Date("date", outgoing.Date),
        RecordedField.Cents("amount_cents", incoming.AmountCents),
    ];
}
